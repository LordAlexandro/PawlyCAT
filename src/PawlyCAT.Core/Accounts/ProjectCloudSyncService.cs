using System.Diagnostics;
using PawlyCAT.Core.Projects;

namespace PawlyCAT.Core.Accounts;

public sealed record ProjectSyncSummary(int Pushed, int CreatedLocally, int UpdatedLocally, int DeletedLocally,
    DateTimeOffset LastSyncedAt, bool NotModified = false);

public sealed class ProjectSyncStateChangedEventArgs(bool isSyncing, DateTimeOffset? lastSyncedAt, string? lastError) : EventArgs
{
    public bool IsSyncing { get; } = isSyncing;
    public DateTimeOffset? LastSyncedAt { get; } = lastSyncedAt;
    public string? LastError { get; } = lastError;
}

/// <summary>Synchronizes project metadata and deletions, but never uploads local documents or library data.</summary>
public sealed class ProjectCloudSyncService : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(1200);
    private readonly PawlyCATRuntime _runtime;
    private readonly AccountService _accountService;
    private readonly TimeSpan _pollInterval;
    private readonly IDisposable[] _subscriptions;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _synchronization = new(1);
    private readonly AsyncLocal<object?> _remoteEvent = new();
    private ActiveSync? _active;
    private bool _disposed;

    public ProjectCloudSyncService(PawlyCATRuntime runtime, AccountService accountService, TimeSpan? pollInterval = null)
    {
        _runtime = runtime;
        _accountService = accountService;
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(60);
        if (_pollInterval <= TimeSpan.Zero || _pollInterval.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(pollInterval));
        _subscriptions =
        [
            runtime.Events.Subscribe<ProjectCreatedEvent>(change => Schedule(change)),
            runtime.Events.Subscribe<ProjectSettingsUpdatedEvent>(change => Schedule(change)),
            runtime.Events.Subscribe<ProjectOpenedEvent>(change => Schedule(change)),
            runtime.Events.Subscribe<ProjectDeletedEvent>(change => Schedule(change, change.ProjectId)),
        ];
    }

    public event EventHandler<ProjectSyncStateChangedEventArgs>? SyncStateChanged;

    public void Start(string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_active?.AccountId == accountId) return;
            StopCore();
            var active = _active = new(accountId);
            _ = Task.Run(() => PollAsync(active));
        }
    }

    public void Stop()
    {
        lock (_gate) StopCore();
    }

    private void StopCore()
    {
        var active = _active;
        _active = null;
        if (active is null) return;
        active.Lifetime.Cancel();
        active.Lifetime.Dispose();
    }

    public Task<ProjectSyncSummary> SyncNowAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return SyncAsync(_active ?? throw new InvalidOperationException("Project sync has not been started."), ct);
        }
    }

    private void Schedule(object change, string? deletedId = null)
    {
        if (ReferenceEquals(_remoteEvent.Value, change)) return;
        lock (_gate)
        {
            if (_active is not { } active) return;
            if (deletedId is not null)
                _runtime.ProjectStore.MarkCloudDeletionAsync(active.AccountId, deletedId, CancellationToken.None).GetAwaiter().GetResult();
            var generation = ++active.Generation;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(Debounce, active.Token).ConfigureAwait(false);
                    if (generation == Volatile.Read(ref active.Generation))
                        await SyncInBackgroundAsync(active).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (active.Token.IsCancellationRequested) { }
            });
        }
    }

    private async Task PollAsync(ActiveSync active)
    {
        try
        {
            using var timer = new PeriodicTimer(_pollInterval);
            do { await SyncInBackgroundAsync(active).ConfigureAwait(false); }
            while (await timer.WaitForNextTickAsync(active.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (active.Token.IsCancellationRequested) { }
    }

    private async Task SyncInBackgroundAsync(ActiveSync active)
    {
        try { await SyncAsync(active, active.Token).ConfigureAwait(false); }
        catch (Exception) { /* SyncAsync already reported the error to observers. */ }
    }

    private async Task<ProjectSyncSummary> SyncAsync(ActiveSync active, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(active.Token, ct);
        var cancel = linked.Token;
        await _synchronization.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            Notify(active, true, null);
            ProjectSyncSummary result;
            try { result = await MergeAsync(active, cancel).ConfigureAwait(false); }
            catch (AccountRequestException error) when (error.Code == "storage_changed")
            {
                active.CatalogVersion = null;
                result = await MergeAsync(active, cancel).ConfigureAwait(false);
            }
            active.LastSyncedAt = result.LastSyncedAt;
            Notify(active, false, null);
            return result;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Notify(active, false, null);
            throw;
        }
        catch (Exception ex)
        {
            active.CatalogVersion = null;
            Notify(active, false, ex is AccountRequestException error ? error.Code : "project_sync_failed");
            throw;
        }
        finally { _synchronization.Release(); }
    }

    private async Task<ProjectSyncSummary> MergeAsync(ActiveSync state, CancellationToken ct)
    {
        var store = _runtime.ProjectStore;
        var local = (await store.ListAsync(ct).ConfigureAwait(false)).ToDictionary(project => project.Id, StringComparer.Ordinal);
        var ledger = await store.ReadCloudSyncAsync(state.AccountId, ct).ConfigureAwait(false);
        var baseline = state.LocalBaseline;
        var unchanged = baseline is not null && local.Count == baseline.Count &&
            local.All(pair => baseline.TryGetValue(pair.Key, out var previous) && previous == pair.Value) &&
            !ledger.Values.Any(row => row.DeletedAt is not null && row.CloudVersion is null);
        var catalog = await _accountService.ReadProjectsAsync(state.AccountId, unchanged ? state.CatalogVersion : null, ct)
            .ConfigureAwait(false);
        if (catalog is null) return new(0, 0, 0, 0, DateTimeOffset.UtcNow, NotModified: true);

        var remote = catalog.Projects.ToDictionary(project => project.Id, StringComparer.Ordinal);
        var pushed = 0;
        var created = 0;
        var updated = 0;
        var deleted = 0;
        var retry = false;
        foreach (var id in local.Keys.Union(remote.Keys).Union(ledger.Keys))
        {
            ct.ThrowIfCancellationRequested();
            local.TryGetValue(id, out var onDevice);
            remote.TryGetValue(id, out var inCloud);
            ledger.TryGetValue(id, out var row);
            if (onDevice is null && row?.DeletedAt is not null && row.CloudVersion is null && inCloud?.DeletedAt is null)
            {
                // Explicit local deletions take precedence over the active row; If-Match prevents races.
                await _accountService.DeleteCloudProjectAsync(state.AccountId, id, inCloud?.Version, ct).ConfigureAwait(false);
                pushed++;
                retry = true; // Read the server-assigned tombstone and its version on the next pass.
                continue;
            }
            if (inCloud?.DeletedAt is { } cloudDeletion &&
                (onDevice is null || Milliseconds(cloudDeletion) >= Milliseconds(onDevice.UpdatedAt)))
            {
                if (onDevice is not null)
                {
                    if (!await store.DeleteLocallyIfExistsAsync(id, ct, onDevice).ConfigureAwait(false)) { retry = true; continue; }
                    local.Remove(id);
                    deleted++;
                    PublishRemote(new ProjectDeletedEvent(id));
                }
                if (row?.CloudVersion != inCloud.Version)
                    await store.SaveCloudSyncAsync(state.AccountId, id, inCloud.Version, cloudDeletion, ct).ConfigureAwait(false);
                continue;
            }
            if (onDevice is null && inCloud is null) continue;

            var desired = onDevice is not null && (inCloud is null || inCloud.DeletedAt is not null ||
                    Milliseconds(onDevice.UpdatedAt) > Milliseconds(inCloud.UpdatedAt))
                ? ToCloudProject(onDevice) : inCloud!;
            // Opening a project must synchronize recency without replacing newer metadata from another device.
            if (onDevice?.LastOpenedAt is { } opened && (desired.LastOpenedAt is not { } remoteOpened ||
                Milliseconds(opened) > Milliseconds(remoteOpened)))
                desired = desired with { LastOpenedAt = opened };
            if (inCloud?.LastOpenedAt is { } fromCloud && (desired.LastOpenedAt is not { } candidate ||
                Milliseconds(fromCloud) > Milliseconds(candidate)))
                desired = desired with { LastOpenedAt = fromCloud };

            if (inCloud is null || desired != inCloud)
            {
                var result = await _accountService.UpsertCloudProjectAsync(state.AccountId, desired, inCloud?.Version, ct).ConfigureAwait(false);
                desired = result.Project;
                pushed++;
            }
            var wasPulled = onDevice is not null && inCloud is not null && Milliseconds(inCloud.UpdatedAt) > Milliseconds(onDevice.UpdatedAt);
            if (onDevice is null || !Matches(onDevice, desired))
            {
                var applied = await store.UpsertFromCloudAsync(desired, ct, onDevice, verifyExpected: true).ConfigureAwait(false);
                if (applied is null) { retry = true; continue; }
                var settings = await store.GetSettingsAsync(id, ct).ConfigureAwait(false);
                local[id] = settings.Project;
                if (applied.Value)
                {
                    created++;
                    PublishRemote(new ProjectCreatedEvent(settings.Project));
                }
                else if (onDevice is not null)
                {
                    // An acknowledged upload may only normalize the server's revision clock.
                    if (wasPulled || onDevice.Name != settings.Project.Name || onDevice.Description != settings.Project.Description ||
                        Milliseconds(onDevice.LastOpenedAt) != Milliseconds(settings.Project.LastOpenedAt))
                    {
                        updated++;
                        PublishRemote(new ProjectSettingsUpdatedEvent(settings));
                    }
                }
            }
            if (row?.CloudVersion != desired.Version || row.DeletedAt is not null)
                await store.SaveCloudSyncAsync(state.AccountId, id, desired.Version, null, ct, trackedActiveProject: true).ConfigureAwait(false);
        }
        state.LocalBaseline = retry ? null : local;
        // Do not cache mutation response versions: a competing device may have changed another project.
        state.CatalogVersion = retry ? null : catalog.ProjectsVersion;
        return new(pushed, created, updated, deleted, DateTimeOffset.UtcNow);
    }

    internal static CloudProjectDto ToCloudProject(ProjectDto project) => new(project.Id, project.Name, project.SourceLang,
        project.TargetLang, project.Description, project.CreatedAt, project.UpdatedAt, project.LastOpenedAt, null, "");

    private static long? Milliseconds(DateTimeOffset? at) => at?.ToUnixTimeMilliseconds();
    private static bool Matches(ProjectDto local, CloudProjectDto remote) => local.Name == remote.Name &&
        local.Description == remote.Description && Milliseconds(local.UpdatedAt) == Milliseconds(remote.UpdatedAt) &&
        Milliseconds(local.LastOpenedAt) == Milliseconds(remote.LastOpenedAt);

    private void PublishRemote<T>(T change) where T : class
    {
        var previous = _remoteEvent.Value;
        _remoteEvent.Value = change;
        try { _runtime.Events.Publish(change); }
        finally { _remoteEvent.Value = previous; }
    }

    private void Notify(ActiveSync active, bool isSyncing, string? error)
    {
        lock (_gate)
        {
            if (_active != active) return;
        }
        var state = new ProjectSyncStateChangedEventArgs(isSyncing, active.LastSyncedAt, error);
        foreach (var listener in SyncStateChanged?.GetInvocationList() ?? [])
        {
            try { ((EventHandler<ProjectSyncStateChangedEventArgs>)listener)(this, state); }
            catch (Exception ex) { Debug.WriteLine(ex); }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            StopCore();
        }
        foreach (var subscription in _subscriptions) subscription.Dispose();
    }

    private sealed class ActiveSync
    {
        public ActiveSync(string accountId)
        {
            AccountId = accountId;
            Token = Lifetime.Token;
        }

        public string AccountId { get; }
        public CancellationTokenSource Lifetime { get; } = new();
        public CancellationToken Token { get; }
        public int Generation;
        public DateTimeOffset? LastSyncedAt;
        public string? CatalogVersion;
        public Dictionary<string, ProjectDto>? LocalBaseline;
    }
}
