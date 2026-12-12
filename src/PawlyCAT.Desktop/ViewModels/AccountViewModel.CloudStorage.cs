using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using PawlyCAT.Core;
using PawlyCAT.Core.Accounts;
using PawlyCAT.Core.Analytics;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.Services;
using PawlyCAT.Desktop.Views;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class AccountViewModel
{
    private const string StorageLocale = "Loc.CloudStorage.";
    private static readonly byte[] FingerprintKey = RandomNumberGenerator.GetBytes(32);
    private readonly PawlyCATRuntime _runtime;
    private readonly CloudDocumentService _cloudDocuments;
    private readonly DesktopCloudWorkloadStore _workloadStore;
    private CancellationTokenSource? _cloudPanelSession;
    private bool _refreshWhenIdle;
    private CloudStorageStatus? _cloud;
    private int _cloudMaxDocumentMb = 20;
    private WorkloadReview? _workloadReview;
    private ApiReview? _apiReview;
    private string? _matchedApiVersion;
    private bool _requestingVaultRestore;
    private bool _requestingVaultUpload;
    private string? _cloudFeedback;

    public ObservableCollection<CloudStorageDocumentItemViewModel> CloudDocuments { get; } = [];

    internal event EventHandler? WorkloadChanged;

    internal CloudWorkloadSnapshot? GetEffectiveWorkload(TranslationActivitySummaryDto device)
    {
        if (_snapshot.Profile is not { } profile)
            return null;

        var local = CloudWorkloadActivity.FromDevice(device);
        var effective = _workloadStore.Effective(profile.Id, local);
        return ReferenceEquals(local, effective) ? null : effective;
    }

    public bool CanUseCloudStorage => IsOnline && !IsBusy;
    public bool HasCloudStatus => _cloud is not null;
    public bool ShowCloudMaxDocumentLimit => IsOnline && _cloud is not null;
    public bool HasCloudWorkload => _cloud?.WorkloadVersion is not null;
    public bool HasCloudVault => _cloud?.ApiVaultVersion is not null;
    public bool HasCloudDocuments => CloudDocuments.Count > 0;
    public bool ShowEmptyCloudDocuments => _cloud is not null && CloudDocuments.Count == 0;
    public bool CanDeleteCloudWorkload => CanUseCloudStorage && HasCloudWorkload;
    public bool CanDeleteCloudVault => CanUseCloudStorage && HasCloudVault;
    public string CloudQuotaLabel => _cloud is { } cloud
        ? Loc.F(StorageLocale + "Quota", FormatSize(cloud.UsedBytes), FormatSize(cloud.QuotaBytes))
        : CloudText("InitialQuota");
    public string? CloudQuotaBreakdownLabel => _cloud is { } cloud
        ? Loc.F(StorageLocale + "DocumentsBreakdown", cloud.DocumentCount, FormatSize(cloud.DocumentsUsedBytes))
        : null;
    public double CloudQuotaPercent => _cloud is { QuotaBytes: > 0 } cloud ?
        Math.Clamp(100d * cloud.UsedBytes / cloud.QuotaBytes, 0d, 100d) : 0;
    public double CloudMaxDocumentMb
    {
        get => _cloudMaxDocumentMb;
        set
        {
            var clamped = Math.Clamp((int)Math.Round(value), 1, 50);
            if (_cloudMaxDocumentMb == clamped)
                return;
            _cloudMaxDocumentMb = clamped;
            OnPropertyChanged(nameof(CloudMaxDocumentMb));
            OnPropertyChanged(nameof(CloudMaxDocumentLimitValueText));
            OnPropertyChanged(nameof(CanSaveMaxDocumentLimit));
        }
    }
    public string CloudMaxDocumentLimitValueText => $"{_cloudMaxDocumentMb} MB";
    public bool CanSaveMaxDocumentLimit => CanUseCloudStorage && _cloud is { } cloud &&
        _cloudMaxDocumentMb is >= 1 and <= 50 && _cloudMaxDocumentMb * 1_000_000 != cloud.MaxDocumentBytes;
    public bool HasWorkloadComparison => _workloadReview is { Matches: false };
    public bool CanRestoreCloudWorkload => HasWorkloadComparison && _workloadReview?.Cloud is not null;
    public bool CloudWorkloadSynced => _workloadReview is { Matches: true };
    public string CloudWorkloadLabel => CloudWorkloadSynced ?
        CloudText(_workloadReview!.Cloud?.Days is null ? "SyncedTotalsOnly" : "Synced") :
        _workloadReview is { } review ? CloudText(review.Cloud is null ? "NoWorkload" : "Different") : CloudText("RefreshHint");
    public string? LocalWorkloadComparison => _workloadReview is { } workload ? FormatWorkload(workload.Local, includeDate: false) : null;
    public string RemoteWorkloadComparison => _workloadReview?.Cloud is { } workload ?
        FormatWorkload(workload, includeDate: true) : CloudText("NoWorkload");
    public string? RawWorkloadComparison => _workloadReview is { } workload ?
        Loc.F(StorageLocale + "RawWorkload", FormatWorkload(workload.Device, includeDate: false)) : null;

    public bool HasApiComparison => _apiReview is not null;
    public bool CanUploadCloudVault => _apiReview?.Local is not null;
    public bool CanRestoreCloudVault => _apiReview?.Cloud is not null;
    public bool CloudVaultSynced => _matchedApiVersion is not null;
    public bool ShowsVaultPassphrase => _cloud is not null && !CloudVaultSynced &&
        (RequestingVaultAction || _apiReview is null && HasCloudVault);
    public bool RequiresNewVaultPassphrase => _requestingVaultUpload;
    public bool RequestingVaultAction => _requestingVaultRestore || _requestingVaultUpload;
    public string VaultPassphraseHint => CloudText(_requestingVaultRestore ? "RestorePassphraseHelp" : "PassphraseHelp");
    public string VaultPassphraseAction => CloudText(_requestingVaultRestore ? "CloudToLocal" :
        _requestingVaultUpload ? "SaveEncrypted" : "UnlockAndCompare");
    public string CloudVaultLabel => CloudVaultSynced ? CloudText("Synced") : _cloud is null ? CloudText("RefreshHint") :
        CloudText(HasApiComparison ? (HasCloudVault ? "Different" : "NoVault") : HasCloudVault ? "VaultSaved" : "NoVault");
    public string LocalApiComparison => _apiReview?.Local is { } local ? FormatApi(local) : CloudText("NoLocalApi");
    public string RemoteApiComparison => _apiReview?.Cloud is { } cloud ? FormatApi(cloud) : CloudText("NoVault");
    public string? ApiKeyComparison => _apiReview?.SameKey is bool same ? CloudText(same ? "KeysMatch" : "KeysDiffer") : null;
    public bool ShowsApiKeyComparison => ApiKeyComparison is not null;
    public string? CloudFeedback => _cloudFeedback is null ? null : CloudText(_cloudFeedback);
    public bool HasCloudFeedback => _cloudFeedback is not null;
    public bool HasCloudFeedbackError { get; private set; }

    private void InitializeCloudStorage()
    {
        PropertyChanged += OnCloudAccountChanged;
        _settings.AgentSettingsChanged += OnCloudApiSettingsChanged;
    }

    internal void EnterCloudStoragePanel()
    {
        if (_cloudPanelSession is not null)
            return;
        _cloudPanelSession = new();
        TryRefreshCloudStorageWhenOnline();
    }

    internal void LeaveCloudStoragePanel()
    {
        var session = _cloudPanelSession;
        _cloudPanelSession = null;
        _refreshWhenIdle = false;
        session?.Cancel();
        session?.Dispose();
        SetCloudStatus(null);
        SetCloudFeedback(null);
    }

    private void DisposeCloudStorage()
    {
        PropertyChanged -= OnCloudAccountChanged;
        _settings.AgentSettingsChanged -= OnCloudApiSettingsChanged;
        LeaveCloudStoragePanel();
    }

    private void OnCloudAccountChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IsOnline) && IsOnline || e.PropertyName == nameof(IsBusy) && !IsBusy && _refreshWhenIdle)
            TryRefreshCloudStorageWhenOnline();
    }

    private void TryRefreshCloudStorageWhenOnline()
    {
        if (_cloudPanelSession is null || !IsOnline || _lifetime.IsCancellationRequested)
            return;
        _refreshWhenIdle = IsBusy;
        if (!_refreshWhenIdle)
            _ = RefreshCloudStorageAsync();
    }

    private void OnCloudApiSettingsChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
            ResetApiComparison();
        else
            Dispatcher.UIThread.Post(ResetApiComparison);
    }

    private void ResetApiComparison()
    {
        var local = _settings.GetLlmApiConfiguration();
        _apiReview = _cloud is { HasApiVault: false } && local.IsValid ?
            new(Fingerprint(local), Summary(local), null, null, null, null) : null;
        _matchedApiVersion = null;
        _requestingVaultRestore = false;
        _requestingVaultUpload = false;
        NotifyCloudStorageDisplay();
    }

    internal Task RefreshCloudStorageAsync() => RunCloudAsync(async (id, ct) =>
    {
        var cloud = await _account.ReadStorageAsync(id, ct);
        var device = await ReadDeviceWorkloadAsync(ct);
        var docs = await _cloudDocuments.ListCloudDocumentsAsync(id, projectId: null, ct);
        var effective = _workloadStore.Effective(id, device);
        ct.ThrowIfCancellationRequested();
        _workloadReview = new(effective, device, cloud.Workload, cloud.WorkloadVersion);
        SetCloudStatus(cloud);
        SetCloudDocuments(docs);
    });

    internal Task SaveCloudMaxDocumentLimitAsync() => RunCloudAsync(async (id, ct) =>
    {
        if (_cloud is not { } current)
            return;
        var limitBytes = Math.Clamp(_cloudMaxDocumentMb, 1, 50) * 1_000_000;
        var updated = await _account.PutMaxDocumentBytesAsync(id, limitBytes, current.SettingsVersion, ct);
        ct.ThrowIfCancellationRequested();
        SetCloudStatus(updated);
        SetCloudFeedback("LimitSaved");
    });

    internal Task ManageCloudDocumentPasswordAsync(Window owner, CloudStorageDocumentItemViewModel item) => RunCloudAsync(async (id, ct) =>
    {
        string? errorText = null;
        while (true)
        {
            var prompt = await CloudDocumentDialog.ShowManagePasswordAsync(owner, item.Name, item.IsEncrypted, errorText);
            if (!prompt.Confirmed)
                return;

            try
            {
                var result = await _cloudDocuments.UpdateSecondaryPasswordAsync(
                    id, item.Summary, prompt.CurrentPassword, prompt.NewPassword, ct);
                ct.ThrowIfCancellationRequested();
                SetCloudStatus(result.Storage);
                var docs = await _cloudDocuments.ListCloudDocumentsAsync(id, projectId: null, ct);
                ct.ThrowIfCancellationRequested();
                SetCloudDocuments(docs);
                SetCloudFeedback("DocPasswordUpdated");
                return;
            }
            catch (CryptographicException) when (!ct.IsCancellationRequested)
            {
                errorText = CloudText("DocUnlockFailed");
            }
        }
    });

    internal Task ConvertCloudDocumentToLocalAsync(Window owner, CloudStorageDocumentItemViewModel item) => RunCloudAsync(async (id, ct) =>
    {
        string? password = null;
        string? errorText = null;
        while (true)
        {
            if (item.IsEncrypted)
            {
                password = await CloudDocumentDialog.ShowUnlockAsync(owner, item.Name, errorText);
                if (password is null)
                    return;
            }

            try
            {
                var (_, storage) = await _cloudDocuments.ConvertCloudToLocalAsync(id, item.Summary, password, ct);
                ct.ThrowIfCancellationRequested();
                SetCloudStatus(storage);
                var docs = await _cloudDocuments.ListCloudDocumentsAsync(id, projectId: null, ct);
                ct.ThrowIfCancellationRequested();
                SetCloudDocuments(docs);
                SetCloudFeedback("DocMovedToLocal");
                return;
            }
            catch (CryptographicException) when (item.IsEncrypted && !ct.IsCancellationRequested)
            {
                errorText = CloudText("DocUnlockFailed");
            }
        }
    });

    internal Task DeleteCloudDocumentAsync(Window owner, CloudStorageDocumentItemViewModel item) => RunCloudAsync(async (id, ct) =>
    {
        if (!await DesktopPrivacyDialog.ShowAsync(
                owner,
                CloudText("DeleteCloud"),
                Loc.F(StorageLocale + "DeleteDocConfirm", item.Name),
                CloudText("DeleteCloud")))
            return;

        var storage = await _cloudDocuments.DeleteCloudDocumentAsync(id, item.Id, item.Summary.Version, ct);
        ct.ThrowIfCancellationRequested();
        SetCloudStatus(storage);
        var docs = await _cloudDocuments.ListCloudDocumentsAsync(id, projectId: null, ct);
        ct.ThrowIfCancellationRequested();
        SetCloudDocuments(docs);
        SetCloudFeedback("DocDeleted");
    });

    internal Task SyncWorkloadAsync(bool toCloud) => RunCloudAsync(async (id, ct) =>
    {
        if (_workloadReview is not { Matches: false } review)
            return;
        var device = await ReadDeviceWorkloadAsync(ct);
        if (!CloudWorkloadActivity.Matches(review.Local, _workloadStore.Effective(id, device)))
            throw new AccountRequestException("storage_changed");

        if (toCloud)
        {
            var updated = await _account.PutWorkloadAsync(id, review.Local, review.Version, ct);
            ct.ThrowIfCancellationRequested();
            _workloadReview = review with { Cloud = updated.Workload, Version = updated.WorkloadVersion };
            SetCloudStatus(updated);
        }
        else if (review.Cloud is { } restored && review.Version is { } revision)
        {
            var latestDevice = device;
            var status = await _account.ApplyStorageAsync(id, vault: false, revision, async () =>
            {
                latestDevice = await ReadDeviceWorkloadAsync(ct).ConfigureAwait(false);
                if (!CloudWorkloadActivity.Matches(review.Local, _workloadStore.Effective(id, latestDevice)))
                    throw new AccountRequestException("storage_changed");
                ct.ThrowIfCancellationRequested();
                _workloadStore.Restore(id, restored, latestDevice);
            }, ct);
            WorkloadChanged?.Invoke(this, EventArgs.Empty);
            ct.ThrowIfCancellationRequested();
            _workloadReview = new(_workloadStore.Effective(id, latestDevice), latestDevice, status.Workload, status.WorkloadVersion);
            SetCloudStatus(status);
        }
    });

    internal Task SubmitVaultPassphraseAsync(string passphrase, string? repeat) => _requestingVaultRestore
        ? RestoreVaultAsync(passphrase)
        : _requestingVaultUpload ? CreateApiVaultAsync(passphrase, repeat) : CompareApiVaultAsync(passphrase);

    private Task CompareApiVaultAsync(string passphrase) => RunCloudAsync(async (id, ct) =>
    {
        if (_cloud?.ApiVaultVersion is not { } revision || !CheckVaultPassphrase(passphrase, null, requireRepeat: false))
            return;
        var cloud = await _account.ReadStorageAsync(id, ct);
        ct.ThrowIfCancellationRequested();
        SetCloudStatus(cloud);
        if (revision != cloud.ApiVaultVersion)
            throw new AccountRequestException("storage_changed");
        var local = _settings.GetLlmApiConfiguration();
        var bytes = await _account.ReadVaultAsync(id, revision, ct);
        var remote = await Task.Run(() => CloudApiVault.Decrypt(bytes, passphrase, id), ct);

        if (local == remote)
        {
            ct.ThrowIfCancellationRequested();
            EnsureLocalConfig(Fingerprint(local));
            ShowVaultSynced(cloud.ApiVaultVersion);
            return;
        }

        var encrypt = local.IsValid ? await Task.Run(() => CloudApiVault.Encrypt(local, passphrase, id), ct) : null;
        ct.ThrowIfCancellationRequested();
        var fingerprint = Fingerprint(local);
        EnsureLocalConfig(fingerprint);
        _apiReview = new(fingerprint, Summary(local), Summary(remote), encrypt, cloud.ApiVaultVersion,
            local.IsValid ? local.ApiKey == remote.ApiKey : null);
        NotifyCloudStorageDisplay();
    });

    internal Task PushReviewedApiVaultAsync()
    {
        if (!CanUseCloudStorage || _apiReview is not { Local: not null } review)
            return Task.CompletedTask;
        if (review.EncryptedUpload is not { } bytes)
        {
            _requestingVaultUpload = true;
            SetCloudFeedback(null);
            NotifyCloudStorageDisplay();
            return Task.CompletedTask;
        }

        return RunCloudAsync((id, ct) => UploadReviewedVaultAsync(id, review, bytes, ct));
    }

    private Task CreateApiVaultAsync(string passphrase, string? repeat) => RunCloudAsync(async (id, ct) =>
    {
        if (_apiReview is not { Version: null, Local: not null } review ||
            !CheckVaultPassphrase(passphrase, repeat, requireRepeat: true))
            return;
        var local = _settings.GetLlmApiConfiguration();
        if (Fingerprint(local) != review.Fingerprint)
            throw new AccountRequestException("storage_changed");
        var bytes = await Task.Run(() => CloudApiVault.Encrypt(local, passphrase, id), ct);
        await UploadReviewedVaultAsync(id, review, bytes, ct);
    });

    private async Task UploadReviewedVaultAsync(string id, ApiReview review, byte[] bytes, CancellationToken ct)
    {
        EnsureLocalConfig(review.Fingerprint);
        var updated = await _account.PutVaultAsync(id, bytes, review.Version, ct);
        ct.ThrowIfCancellationRequested();
        SetCloudStatus(updated);
        EnsureLocalConfig(review.Fingerprint);
        ShowVaultSynced(updated.ApiVaultVersion);
    }

    internal void RequestCloudVaultRestore()
    {
        if (CanUseCloudStorage && CanRestoreCloudVault)
        {
            _requestingVaultRestore = true;
            SetCloudFeedback(null);
            NotifyCloudStorageDisplay();
        }
    }

    internal void CancelCloudVaultRestore()
    {
        _requestingVaultRestore = false;
        _requestingVaultUpload = false;
        SetCloudFeedback(null);
        NotifyCloudStorageDisplay();
    }

    private Task RestoreVaultAsync(string passphrase) => RunCloudAsync(async (id, ct) =>
    {
        if (_apiReview is not { Version: { } revision } review || !CheckVaultPassphrase(passphrase, null, requireRepeat: false))
            return;
        EnsureLocalConfig(review.Fingerprint);
        var bytes = await _account.ReadVaultAsync(id, revision, ct);
        var restored = await Task.Run(() => CloudApiVault.Decrypt(bytes, passphrase, id), ct);
        var status = await _account.ApplyStorageAsync(id, vault: true, revision, async () =>
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ct.ThrowIfCancellationRequested();
                EnsureLocalConfig(review.Fingerprint);
                _settings.RestoreLlmApiConfiguration(restored);
            });
        }, ct);
        ct.ThrowIfCancellationRequested();
        SetCloudStatus(status);
        ShowVaultSynced(status.ApiVaultVersion);
    });

    private bool CheckVaultPassphrase(string passphrase, string? repeat, bool requireRepeat)
    {
        if (!CloudApiVault.IsValidPassphrase(passphrase))
        {
            SetCloudFeedback("PassphraseInvalid", isError: true);
            return false;
        }
        if (requireRepeat && passphrase != repeat)
        {
            SetCloudFeedback("PassphrasesDiffer", isError: true);
            return false;
        }
        return true;
    }

    private void EnsureLocalConfig(string fingerprint)
    {
        if (Fingerprint(_settings.GetLlmApiConfiguration()) != fingerprint)
            throw new AccountRequestException("storage_changed");
    }

    private void ShowVaultSynced(string? revision)
    {
        _apiReview = null;
        _requestingVaultRestore = false;
        _requestingVaultUpload = false;
        _matchedApiVersion = revision;
        NotifyCloudStorageDisplay();
    }

    internal Task RemoveCloudItemAsync(Window owner, bool vault) => RunCloudAsync(async (id, ct) =>
    {
        var cloud = await _account.ReadStorageAsync(id, ct);
        ct.ThrowIfCancellationRequested();
        SetCloudStatus(cloud);
        if ((vault ? cloud.ApiVaultVersion : cloud.WorkloadVersion) is not { } revision ||
            !await DesktopPrivacyDialog.ShowAsync(owner, CloudText("DeleteCloud"),
                CloudText(vault ? "DeleteApiConfirm" : "DeleteWorkloadConfirm"), CloudText("DeleteCloud")))
            return;

        var updated = await _account.DeleteStorageItemAsync(id, vault, revision, ct);
        ct.ThrowIfCancellationRequested();
        if (!vault && _workloadReview is { } workload)
            _workloadReview = workload with { Cloud = null, Version = null };
        SetCloudStatus(updated);
        SetCloudFeedback(vault ? "ApiDeleted" : "WorkloadDeleted");
    });

    private async Task RunCloudAsync(Func<string, CancellationToken, Task> action)
    {
        if (!CanUseCloudStorage || _snapshot.Profile is not { } profile || _lifetime.IsCancellationRequested ||
            _cloudPanelSession is not { } session)
            return;
        using var combined = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, session.Token);
        var token = combined.Token;
        _busyKey = null;
        OnPropertyChanged(nameof(BusyStatus));
        IsBusy = true;
        SetCloudFeedback("Working");
        try
        {
            await action(profile.Id, token);
            if (_cloudFeedback == "Working")
                SetCloudFeedback(null);
        }
        catch (AccountRequestException exception) when (!token.IsCancellationRequested)
        {
            if (exception.Code == "invalid_access_token")
                SetSnapshot(new(AccountState.ReauthenticationRequired));
            if (exception.Code is "storage_changed" or "api_vault_not_found" or "document_not_found")
                SetCloudStatus(null);
            SetCloudFeedback(exception.Code switch
            {
                "invalid_access_token" or "storage_account_changed" => "AccountChanged",
                "storage_changed" or "api_vault_not_found" or "document_not_found" => "Changed",
                "storage_quota_exceeded" => "QuotaExceeded",
                "document_size_limit_exceeded" => "DocSizeLimitExceeded",
                "project_not_found" => "ProjectNotFound",
                "storage_offline" => "Offline",
                "rate_limited" => "RateLimited",
                _ => "RequestFailed"
            }, isError: true);
        }
        catch (CryptographicException) when (!token.IsCancellationRequested)
        {
            SetCloudFeedback("VaultUnlockFailed", isError: true);
        }
        catch (Exception exception) when (token.IsCancellationRequested && exception is OperationCanceledException or
            ObjectDisposedException or AccountRequestException or CryptographicException)
        {
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or JsonException or
            UnauthorizedAccessException or OverflowException or Microsoft.Data.Sqlite.SqliteException or OperationCanceledException)
        {
            if (!token.IsCancellationRequested)
                SetCloudFeedback("RequestFailed", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<CloudWorkloadSnapshot> ReadDeviceWorkloadAsync(CancellationToken ct)
    {
        var summary = await _runtime.GetTranslationActivityAsync(cancellationToken: ct);
        return CloudWorkloadActivity.FromDevice(summary);
    }

    internal static string FormatCloudSize(long size) => FormatSize(size);

    private static string FormatSize(long size) => size >= 1_000_000
        ? $"{size / 1_000_000d:0.##} MB" : size >= 1000 ? $"{size / 1000d:0.##} KB" : $"{size} B";

    private static string FormatWorkload(CloudWorkloadSnapshot workload, bool includeDate)
    {
        var totals = Loc.F(StorageLocale + "Counts", workload.WordCount, workload.SegmentCount);
        var stats = workload.Days is { } days
            ? Loc.F(StorageLocale + "WorkloadDays", totals, days.Count)
            : Loc.F(StorageLocale + "WorkloadTotalsOnly", totals);
        return includeDate ? Loc.F(StorageLocale + "SavedWorkload", stats,
            workload.CapturedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)) : stats;
    }

    private static string Fingerprint(LlmApiConfiguration api)
    {
        var serialized = JsonSerializer.SerializeToUtf8Bytes(new[] { api.Endpoint, api.Model, api.ApiKey });
        try { return Convert.ToHexString(HMACSHA256.HashData(FingerprintKey, serialized)); }
        finally { CryptographicOperations.ZeroMemory(serialized); }
    }

    private static ApiSummary? Summary(LlmApiConfiguration? config) => config is { IsValid: true }
        ? new(config.Endpoint, config.Model) : null;
    private static string FormatApi(ApiSummary config) => Loc.F(StorageLocale + "ApiSummary", config.Endpoint, config.Model);
    private static string CloudText(string key) => Loc.T(StorageLocale + key);

    private void SetCloudStatus(CloudStorageStatus? value)
    {
        _cloud = value;
        if (value is null)
        {
            CloudDocuments.Clear();
        }
        else
        {
            _cloudMaxDocumentMb = Math.Clamp((int)Math.Round(value.MaxDocumentBytes / 1_000_000d), 1, 50);
        }
        if (value is null || _workloadReview?.Version != value.WorkloadVersion)
            _workloadReview = null;
        if (value is null || _apiReview is { } review && review.Version != value.ApiVaultVersion ||
            _matchedApiVersion is { } matched && matched != value.ApiVaultVersion ||
            !value.HasApiVault && _apiReview is null)
            ResetApiComparison();
        NotifyCloudStorageDisplay();
        OnPropertyChanged(nameof(HasCloudStatus));
        OnPropertyChanged(nameof(ShowCloudMaxDocumentLimit));
        OnPropertyChanged(nameof(HasCloudWorkload));
        OnPropertyChanged(nameof(HasCloudVault));
        OnPropertyChanged(nameof(HasCloudDocuments));
        OnPropertyChanged(nameof(ShowEmptyCloudDocuments));
        OnPropertyChanged(nameof(CanDeleteCloudWorkload));
        OnPropertyChanged(nameof(CanDeleteCloudVault));
        OnPropertyChanged(nameof(CloudMaxDocumentMb));
        OnPropertyChanged(nameof(CloudMaxDocumentLimitValueText));
        OnPropertyChanged(nameof(CanSaveMaxDocumentLimit));
    }

    private void SetCloudDocuments(IReadOnlyList<CloudDocumentSummary> docs)
    {
        CloudDocuments.Clear();
        foreach (var doc in docs.OrderByDescending(d => d.UpdatedAt))
            CloudDocuments.Add(new CloudStorageDocumentItemViewModel(doc));
        OnPropertyChanged(nameof(HasCloudDocuments));
        OnPropertyChanged(nameof(ShowEmptyCloudDocuments));
    }

    private void SetCloudFeedback(string? value, bool isError = false)
    {
        _cloudFeedback = value;
        HasCloudFeedbackError = isError;
        OnPropertyChanged(nameof(CloudFeedback));
        OnPropertyChanged(nameof(HasCloudFeedback));
        OnPropertyChanged(nameof(HasCloudFeedbackError));
    }

    private void NotifyCloudStorageDisplay()
    {
        OnPropertyChanged(nameof(CloudQuotaLabel));
        OnPropertyChanged(nameof(CloudQuotaBreakdownLabel));
        OnPropertyChanged(nameof(CloudQuotaPercent));
        OnPropertyChanged(nameof(HasCloudStatus));
        OnPropertyChanged(nameof(ShowCloudMaxDocumentLimit));
        OnPropertyChanged(nameof(CloudMaxDocumentMb));
        OnPropertyChanged(nameof(CloudMaxDocumentLimitValueText));
        OnPropertyChanged(nameof(CanSaveMaxDocumentLimit));
        OnPropertyChanged(nameof(HasCloudDocuments));
        OnPropertyChanged(nameof(ShowEmptyCloudDocuments));
        foreach (var item in CloudDocuments)
            item.RefreshLocalization();
        OnPropertyChanged(nameof(CloudWorkloadLabel));
        OnPropertyChanged(nameof(HasWorkloadComparison));
        OnPropertyChanged(nameof(CanRestoreCloudWorkload));
        OnPropertyChanged(nameof(CloudWorkloadSynced));
        OnPropertyChanged(nameof(LocalWorkloadComparison));
        OnPropertyChanged(nameof(RemoteWorkloadComparison));
        OnPropertyChanged(nameof(RawWorkloadComparison));
        OnPropertyChanged(nameof(CloudVaultLabel));
        OnPropertyChanged(nameof(HasApiComparison));
        OnPropertyChanged(nameof(CanUploadCloudVault));
        OnPropertyChanged(nameof(CanRestoreCloudVault));
        OnPropertyChanged(nameof(CloudVaultSynced));
        OnPropertyChanged(nameof(ShowsVaultPassphrase));
        OnPropertyChanged(nameof(RequiresNewVaultPassphrase));
        OnPropertyChanged(nameof(RequestingVaultAction));
        OnPropertyChanged(nameof(VaultPassphraseHint));
        OnPropertyChanged(nameof(VaultPassphraseAction));
        OnPropertyChanged(nameof(LocalApiComparison));
        OnPropertyChanged(nameof(RemoteApiComparison));
        OnPropertyChanged(nameof(ApiKeyComparison));
        OnPropertyChanged(nameof(ShowsApiKeyComparison));
        OnPropertyChanged(nameof(CloudFeedback));
    }

    private sealed record WorkloadReview(CloudWorkloadSnapshot Local, CloudWorkloadSnapshot Device,
        CloudWorkloadSnapshot? Cloud, string? Version)
    {
        public bool Matches => CloudWorkloadActivity.Matches(Local, Cloud);
    }

    private sealed record ApiSummary(string Endpoint, string Model);
    private sealed record ApiReview(string Fingerprint, ApiSummary? Local, ApiSummary? Cloud,
        byte[]? EncryptedUpload, string? Version, bool? SameKey);
}

public sealed class CloudStorageDocumentItemViewModel : ViewModelBase
{
    public CloudStorageDocumentItemViewModel(CloudDocumentSummary summary)
    {
        Summary = summary;
        SizeText = AccountViewModel.FormatCloudSize(summary.TotalBytes);
    }

    public CloudDocumentSummary Summary { get; }
    public string Id => Summary.Id;
    public string Name => Summary.Name;
    public string FormatBadge => Summary.Format.ToUpperInvariant();
    public string LanguagePairText => $"{Summary.SourceLang} → {Summary.TargetLang}";
    public string ProgressText => $"{Summary.ConfirmedCount}/{Summary.SegmentCount}";
    public string SizeText { get; }
    public bool IsEncrypted => Summary.IsEncrypted;
    public string EncryptedBadgeText => Loc.T("Loc.CloudDocs.BadgeLocked");

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(EncryptedBadgeText));
    }
}
