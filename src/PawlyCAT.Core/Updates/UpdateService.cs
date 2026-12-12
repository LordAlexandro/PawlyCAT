using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace PawlyCAT.Core.Updates;

public enum UpdateStatus { UpToDate, Available, FullInstaller, SourceUnavailable }
public sealed record UpdateCheck(UpdateStatus Status, string? Version = null, string? Notes = null, Uri? Installer = null, long DownloadBytes = 0, bool IsRequired = false);
public sealed record UpdateProgress(long ReceivedBytes, long TotalBytes);

public interface IDesktopUpdateService
{
    bool IsConfigured { get; }
    string? CurrentVersion { get; }
    Task<UpdateCheck> CheckAsync(CancellationToken cancellationToken);
    Task DownloadAsync(UpdateCheck check, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken);
    bool StartApply(UpdateCheck check, int parentPid);
}

public sealed class UpdateService : IDesktopUpdateService
{
    internal static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(10)
    }) { Timeout = TimeSpan.FromSeconds(60) };

    private readonly UpdateInstallation _installation;
    private readonly Func<UpdateInstallation, bool> _isRegistered;
    private readonly Uri? _feed;
    private readonly string? _rootKey;
    private readonly bool _loopback;
    private Candidate? _candidate;

    public UpdateService(string installRoot, string dataDirectory, string? feedBaseUrl, string? trustedRootKey, bool allowLoopbackHttp = false)
        : this(installRoot, feedBaseUrl, trustedRootKey, allowLoopbackHttp, install => install.IsRegistered())
    {
    }

    internal UpdateService(string installRoot, string? feedBaseUrl, string? trustedRootKey, bool allowLoopbackHttp,
        Func<UpdateInstallation, bool> isRegistered)
    {
        _installation = new UpdateInstallation(installRoot);
        _isRegistered = isRegistered;
        _rootKey = UpdateConfiguration.TrustedRootKey ?? trustedRootKey;
        _loopback = allowLoopbackHttp;
        if (Uri.TryCreate(feedBaseUrl?.TrimEnd('/') + "/", UriKind.Absolute, out var configured) &&
            configured.UserInfo.Length == 0 && configured.Query.Length == 0 && configured.Fragment.Length == 0 &&
            (configured.Scheme == Uri.UriSchemeHttps || (allowLoopbackHttp && configured.IsLoopback && configured.Scheme == Uri.UriSchemeHttp)))
            _feed = configured;
    }

    public bool IsConfigured => _feed != null && !string.IsNullOrWhiteSpace(_rootKey);
    public string? CurrentVersion => UpdateInstallation.Read<AppVersionInfo>(_installation.VersionFile)?.Version;

    public async Task<UpdateCheck> CheckAsync(CancellationToken cancellationToken)
    {
        using var network = ClientNetworkAccess.BeginRequest(cancellationToken);
        cancellationToken = network.Token;
        if (_feed is null || _rootKey is null)
            throw new InvalidOperationException("No signed update feed is configured.");
        _candidate = null;
        var signedManifest = await ReadMetadataAsync(new Uri(_feed, "manifest.json"), cancellationToken);
        // A new directory can still verify the old manifest during a key rotation.
        var signedKeys = await ReadMetadataAsync(new Uri(_feed, "keys.json"), cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var manifest = UpdateProtocol.VerifyManifest(signedKeys, signedManifest, _rootKey, now,
            out var keys, out var keyDigest, out var manifestDigest);
        var installer = manifest.Installer is { } full ? new Uri(_feed, full.Path) : null;
        var current = UpdateInstallation.Read<AppVersionInfo>(_installation.VersionFile);
        var required = current is not null && UpdateProtocol.IsVersion(current.Version) &&
            manifest.MinimumSupportedVersion is { } minimum && UpdateProtocol.CompareDisplayVersions(current.Version, minimum) < 0;
        var locallyNewer = current is not null && UpdateProtocol.IsVersion(current.Version) &&
            UpdateProtocol.CompareDisplayVersions(current.Version, manifest.Version) > 0;
        if (!_isRegistered(_installation) || current?.RuntimeId != UpdateProtocol.Platform)
            return locallyNewer ? new(UpdateStatus.UpToDate, current!.Version) :
                new(UpdateStatus.FullInstaller, manifest.Version, manifest.ReleaseNotes, installer, IsRequired: required);

        using var mutex = _installation.AcquireLock();
        try
        {
            EnsureNoUpdateInProgress();
            var installed = UpdateInstallation.Read<UpdateBundle>(_installation.CurrentBundle);
            if (installed == null)
            {
                if (locallyNewer && !File.Exists(_installation.Highest))
                    return new(UpdateStatus.UpToDate, current.Version);
                if (current.Version != manifest.Version || current.RuntimeVersion != manifest.RuntimeVersion ||
                    !manifest.Files.All(item => UpdateInstallation.Matches(_installation.Resolve(item.Path), item)) ||
                    !(manifest.RuntimeFiles ?? []).All(item => UpdateInstallation.Matches(
                        _installation.Resolve(item.Path), item.Size, item.Sha256)))
                    return new(UpdateStatus.FullInstaller, manifest.Version, manifest.ReleaseNotes, installer, IsRequired: required);
                // A fresh installer can adopt this signed release once its entire installed payload matches.
                installed = new UpdateBundle(signedKeys, signedManifest);
                _installation.CopyRunner();
                UpdateInstallation.Write(_installation.CurrentBundle, installed);
            }
            var prior = UpdateProtocol.VerifyManifest(installed.Keys, installed.Manifest, _rootKey, now,
                out var priorKeys, out var priorKeyDigest, out var priorDigest, requireFresh: false);
            UpdateProtocol.CheckSequence(keys.Sequence, keyDigest, priorKeys.Sequence, priorKeyDigest);
            UpdateProtocol.CheckInstalledSequence(manifest, manifestDigest, prior, priorDigest);
            if (UpdateInstallation.Read<UpdateWatermark>(_installation.Highest) is { } watermark)
            {
                UpdateProtocol.CheckSequence(keys.Sequence, keyDigest, watermark.KeySequence, watermark.KeyDigest);
                UpdateProtocol.CheckSequence(manifest.ReleaseSequence, manifestDigest, watermark.ReleaseSequence, watermark.ReleaseDigest);
            }
            UpdateInstallation.Write(_installation.Highest,
                new UpdateWatermark(keys.Sequence, keyDigest, manifest.ReleaseSequence, manifestDigest, UpdateProtocol.BaselineDigest(manifest)));

            if (!UpdateProtocol.HasCompatibleRuntime(prior, manifest) || manifest.RuntimeVersion != current.RuntimeVersion ||
                manifest.MinUpdaterVersion > UpdateProtocol.UpdaterVersion ||
                (manifest.InstallerOnly && manifest.ReleaseSequence > prior.ReleaseSequence) ||
                !File.Exists(_installation.Resolve("app/PawlyCAT.Updater.exe")))
                return new(UpdateStatus.FullInstaller, manifest.Version, manifest.ReleaseNotes, installer, IsRequired: required);
            var changed = manifest.Files.Where(item => !UpdateInstallation.Matches(_installation.Resolve(item.Path), item))
                .DistinctBy(item => item.Sha256).ToArray();
            if (changed.Length == 0 && manifest.ReleaseSequence == prior.ReleaseSequence)
                return new(UpdateStatus.UpToDate, current.Version);
            var result = new UpdateCheck(UpdateStatus.Available, manifest.Version, manifest.ReleaseNotes,
                installer, changed.Sum(item => item.CompressedSize), required);
            _candidate = new(result, new(signedKeys, signedManifest), changed);
            return result;
        }
        catch (UnauthorizedAccessException)
        {
            return new(UpdateStatus.FullInstaller, manifest.Version, manifest.ReleaseNotes, installer, IsRequired: required);
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    public async Task DownloadAsync(UpdateCheck check, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        using var network = ClientNetworkAccess.BeginRequest(cancellationToken);
        cancellationToken = network.Token;
        if (_candidate is not { } candidate || !ReferenceEquals(candidate.Check, check) || _feed is null)
            throw new InvalidOperationException("Check for updates before downloading.");
        long complete = 0;
        await Parallel.ForEachAsync(candidate.Files, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = cancellationToken },
            async (item, ct) =>
            {
                var staged = _installation.DataFile(item.Sha256);
                if (!UpdateInstallation.Matches(staged, item))
                    await DownloadBlobAsync(item, staged, ct);
                progress?.Report(new(Interlocked.Add(ref complete, item.CompressedSize), check.DownloadBytes));
            });
        candidate.IsDownloaded = true;
    }

    public bool StartApply(UpdateCheck check, int parentPid)
    {
        if (_candidate is not { IsDownloaded: true } candidate || !ReferenceEquals(check, candidate.Check))
            return false;
        using var mutex = _installation.AcquireLock();
        try
        {
            EnsureNoUpdateInProgress();
            foreach (var item in candidate.Files)
                if (!File.Exists(_installation.DataFile(item.Sha256)))
                    throw new FileNotFoundException("Downloaded update files are no longer available. Download the update again.");
            _installation.CopyRunner();
            using var parent = Process.GetProcessById(parentPid);
            var request = new UpdateRequest(parentPid, parent.StartTime.ToUniversalTime().Ticks,
                Guid.NewGuid().ToString("N"), _loopback, _installation.InstallationId);
            UpdateInstallation.Write(_installation.CandidateBundle, candidate.Bundle);
            UpdateInstallation.Write(_installation.Request, request);
            var info = _installation.StartInfo(_installation.Runner);
            info.ArgumentList.Add("--apply");
            info.ArgumentList.Add(_installation.Root);
            if (_loopback && _rootKey != null)
                info.Environment["PAWLYCAT_DEBUG_UPDATE_ROOT"] = _rootKey;
            try
            {
                using var child = Process.Start(info);
                if (child != null)
                    return true;
            }
            catch
            {
                File.Delete(_installation.Request);
                throw;
            }
            File.Delete(_installation.Request);
            return false;
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private void EnsureNoUpdateInProgress()
    {
        if (File.Exists(_installation.Pending) || File.Exists(_installation.Request))
            throw new IOException("A PawlyCAT update is already in progress.");
    }

    public static bool AcknowledgePendingLaunch(string installRoot, string[] args)
    {
        var index = Array.IndexOf(args, "--update-transaction");
        if (index < 0 || index == args.Length - 1)
            return false;
        var location = new UpdateInstallation(installRoot);
        if (UpdateInstallation.Read<UpdateJournal>(location.Pending) is not { Committed: false } journal ||
            args[index + 1] != journal.Nonce || journal.InstallationId != location.InstallationId)
            return false;
        UpdateInstallation.Write(location.Ready, journal.Nonce);
        return true;
    }

    internal static async Task<SignedUpdate> ReadMetadataAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var reply = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        reply.EnsureSuccessStatusCode();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await using var input = await reply.Content.ReadAsStreamAsync(timeout.Token);
        using var memory = new MemoryStream();
        await ReadBoundedAsync(input, memory, UpdateProtocol.MaxMetadataBytes, timeout.Token);
        return JsonSerializer.Deserialize<SignedUpdate>(memory.ToArray(), UpdateProtocol.Json)
            ?? throw new InvalidDataException("Update metadata is empty.");
    }

    private async Task DownloadBlobAsync(UpdateFile item, string destination, CancellationToken cancellationToken)
    {
        using var reply = await Http.GetAsync(new Uri(_feed!, $"blobs/{item.Sha256}.br"),
            HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        reply.EnsureSuccessStatusCode();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        if (reply.Content.Headers.ContentLength is { } length && length != item.CompressedSize)
            throw new InvalidDataException("Unexpected update blob length.");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N");
        try
        {
            await using var input = await reply.Content.ReadAsStreamAsync(timeout.Token);
            await using (var compressed = new FileStream(temporary + ".br", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                if (await ReadBoundedAsync(input, compressed, item.CompressedSize, timeout.Token) != item.CompressedSize)
                    throw new InvalidDataException("The compressed update is incomplete.");
                compressed.Position = 0;
                await using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await using var decoder = new BrotliStream(compressed, CompressionMode.Decompress, leaveOpen: true);
                if (await ReadBoundedAsync(decoder, output, item.Size, timeout.Token) != item.Size)
                    throw new InvalidDataException("Unexpected decompressed update length.");
                output.Flush(flushToDisk: true);
            }
            if (!UpdateInstallation.Matches(temporary, item))
                throw new InvalidDataException("Update SHA-256 mismatch.");
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
            File.Delete(temporary + ".br");
        }
    }

    internal static async Task<long> ReadBoundedAsync(Stream source, Stream destination, long maxBytes, CancellationToken ct,
        Action<long>? report = null)
    {
        var buffer = new byte[64 * 1024];
        long total = 0;
        int count;
        while ((count = await source.ReadAsync(buffer, ct)) != 0)
        {
            if (count > maxBytes - total)
                throw new InvalidDataException("Update data exceeds its declared size.");
            await destination.WriteAsync(buffer.AsMemory(0, count), ct);
            total += count;
            report?.Invoke(total);
        }
        return total;
    }

    private sealed record Candidate(UpdateCheck Check, UpdateBundle Bundle, IReadOnlyList<UpdateFile> Files)
    {
        public bool IsDownloaded { get; set; }
    }
}
