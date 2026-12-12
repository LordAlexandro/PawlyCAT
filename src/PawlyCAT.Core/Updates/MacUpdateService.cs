using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace PawlyCAT.Core.Updates;

[SupportedOSPlatform("macos")]
public sealed class MacUpdateService : IDesktopUpdateService
{
    private const UnixFileMode PrivateDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const string HelperName = "PawlyCAT.Updater";
    private const string RequestName = "request.json";
    private const string ReadyName = "startup-ok";
    private const string PatchName = "update.pcdelta";

    private readonly string _bundle;
    private readonly string _stagingRoot;
    private readonly MacUpdateBuild _installed;
    private readonly Uri? _feed;
    private readonly string? _rootKey;
    private readonly string _watermark;
    private readonly string _lockPath;
    private Candidate? _candidate;

    private MacUpdateService(string bundle, string dataDirectory, MacUpdateBuild installed, string? feedBaseUrl,
        string? trustedRootKey)
    {
        _bundle = bundle;
        _stagingRoot = Path.Combine(Path.GetFullPath(dataDirectory), "mac-updates");
        _installed = installed;
        _rootKey = trustedRootKey;
        _watermark = Path.Combine(_stagingRoot, $"highest-{installed.RuntimeId}.json");
        _lockPath = Path.Combine(_stagingRoot, $"watermark-{installed.RuntimeId}.lock");
        if (Uri.TryCreate(feedBaseUrl?.TrimEnd('/') + "/", UriKind.Absolute, out var feed) &&
            feed.Scheme == Uri.UriSchemeHttps && feed.Host.Length > 0 && feed.UserInfo.Length == 0 &&
            feed.Query.Length == 0 && feed.Fragment.Length == 0)
            _feed = feed;
    }

    public static MacUpdateService? TryCreate(string baseDirectory, string dataDirectory, string? feedBaseUrl,
        string? trustedRootKey)
    {
        var binaries = new DirectoryInfo(baseDirectory);
        if (binaries.Name != "MacOS" || binaries.Parent is not { Name: "Contents", Parent: { } bundle } ||
            !bundle.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
            return null;

        var runtimeId = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "osx-arm64",
            Architecture.X64 => "osx-x64",
            _ => null
        };
        try
        {
            var resource = Path.Combine(bundle.FullName, MacUpdateProtocol.BuildResource);
            EnsurePlainPath(resource);
            if (UpdateInstallation.Read<MacUpdateBuild>(resource) is not { } build ||
                build.RuntimeId != runtimeId || !MacUpdateProtocol.IsValidBuild(build))
                return null;
            return new(bundle.FullName, dataDirectory, build, feedBaseUrl, trustedRootKey);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidDataException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public bool IsConfigured => _feed is not null && !string.IsNullOrWhiteSpace(_rootKey);
    public string CurrentVersion => _installed.Version;

    public async Task<UpdateCheck> CheckAsync(CancellationToken cancellationToken)
    {
        using var network = ClientNetworkAccess.BeginRequest(cancellationToken);
        cancellationToken = network.Token;
        if (!IsConfigured)
            throw new InvalidOperationException("No signed macOS update feed is configured.");

        if (_candidate?.Stage is { } previousStage)
            TryDeleteStage(previousStage);
        _candidate = null;
        SignedUpdate signedManifest;
        try
        {
            signedManifest = await UpdateService.ReadMetadataAsync(new Uri(_feed!, "manifest.json"), cancellationToken);
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return new(UpdateStatus.SourceUnavailable);
        }

        var signedKeys = await UpdateService.ReadMetadataAsync(new Uri(_feed!, "keys.json"), cancellationToken);
        var manifest = MacUpdateProtocol.VerifyManifest(signedKeys, signedManifest, _rootKey!, _installed.RuntimeId,
            DateTimeOffset.UtcNow, out var watermark, out var expiresAt);
        var available = MacUpdateProtocol.IsNewer(_installed, manifest.ToBuild());

        EnsurePrivateDirectory(_stagingRoot, create: true);
        using (AcquireLock())
        {
            EnsureCurrentWatermark(watermark);
            UpdateInstallation.Write(_watermark, watermark);
        }

        if (!available)
            return new(UpdateStatus.UpToDate, _installed.Version);

        var required = manifest.MinimumSupportedVersion is { } minimum &&
            UpdateProtocol.CompareDisplayVersions(_installed.Version, minimum) < 0;
        if (manifest.InstallerOnly)
            return new(UpdateStatus.FullInstaller, manifest.Version, manifest.ReleaseNotes,
                new Uri(_feed!, manifest.Installer.Path), IsRequired: required);

        var patch = MacUpdateProtocol.SelectPatch(manifest, _installed);
        if (patch is null)
            return new(UpdateStatus.SourceUnavailable);
        if (!File.Exists(HelperPath))
            return new(UpdateStatus.FullInstaller, manifest.Version, manifest.ReleaseNotes,
                new Uri(_feed!, manifest.Installer.Path), IsRequired: required);

        var result = new UpdateCheck(UpdateStatus.Available, manifest.Version, manifest.ReleaseNotes,
            new Uri(_feed!, patch.Path), patch.Size, IsRequired: required);
        _candidate = new(result, manifest, patch, watermark, expiresAt);
        return result;
    }

    public async Task DownloadAsync(UpdateCheck check, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        using var network = ClientNetworkAccess.BeginRequest(cancellationToken);
        cancellationToken = network.Token;
        if (_candidate is not { Stage: null } candidate || !ReferenceEquals(candidate.Check, check) || check.Installer is null)
            throw new InvalidOperationException("Check for a macOS update before downloading.");

        EnsureFresh(candidate);
        EnsurePrivateDirectory(_stagingRoot);
        var stage = Path.Combine(_stagingRoot, Guid.NewGuid().ToString("N"));
        EnsurePrivateDirectory(stage, create: true);
        try
        {
            var image = candidate.Patch;
            using var response = await UpdateService.Http.GetAsync(check.Installer,
                HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is { } length && length != image.Size)
                throw new InvalidDataException("Unexpected macOS update patch length.");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(20));
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
            await using var output = new FileStream(Path.Combine(stage, PatchName),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
            var received = await UpdateService.ReadBoundedAsync(input, output, image.Size, timeout.Token,
                progress is null ? null : bytes => progress.Report(new(bytes, image.Size)));
            if (received != image.Size)
                throw new InvalidDataException("The macOS update patch is incomplete.");
            output.Position = 0;
            var digest = await SHA256.HashDataAsync(output, timeout.Token);
            if (Convert.ToHexStringLower(digest) != image.Sha256)
                throw new InvalidDataException("The macOS update patch hash is invalid.");
            output.Flush(flushToDisk: true);
            cancellationToken.ThrowIfCancellationRequested();
            candidate.Stage = stage;
        }
        finally
        {
            if (candidate.Stage is null)
                TryDeleteStage(stage);
        }
    }

    public bool StartApply(UpdateCheck check, int parentPid)
    {
        if (_candidate is not { Stage: { } stage } candidate || !ReferenceEquals(candidate.Check, check))
            return false;

        EnsureFresh(candidate);
        EnsurePrivateDirectory(stage);
        using var updateLock = AcquireLock();
        EnsureCurrentWatermark(candidate.Watermark);
        var image = Path.Combine(stage, PatchName);
        EnsurePlainPath(image);
        if (!File.Exists(image))
        {
            candidate.Stage = null;
            TryDeleteStage(stage);
            throw new FileNotFoundException("Download the macOS update patch again.", image);
        }

        var helper = Path.Combine(stage, HelperName);
        EnsurePlainPath(HelperPath);
        if (!File.Exists(HelperPath))
            throw new InvalidOperationException("The macOS updater is missing from the installed app.");
        EnsurePlainPath(helper);
        File.Copy(HelperPath, helper, overwrite: true);
        File.SetUnixFileMode(helper, PrivateDirectoryMode);
        UpdateInstallation.Write(Path.Combine(stage, RequestName), new MacUpdateRequest(_bundle, candidate.Manifest.ToBuild()));

        var start = new ProcessStartInfo(helper) { WorkingDirectory = stage, UseShellExecute = false };
        start.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(stage, "runtime");
        foreach (var argument in new[] { "apply-macos", _bundle, image, candidate.Patch.Sha256,
                     parentPid.ToString(System.Globalization.CultureInfo.InvariantCulture), stage })
            start.ArgumentList.Add(argument);
        using var child = Process.Start(start);
        if (child is null)
            return false;

        _candidate = null;
        return true;
    }

    public bool AcknowledgeLaunch(string[] args)
    {
        var index = Array.IndexOf(args, "--pawlycat-mac-update-ack");
        if (index < 0 || index == args.Length - 1 || !Path.IsPathFullyQualified(args[index + 1]))
            return false;

        var marker = Path.GetFullPath(args[index + 1]);
        var stage = Path.GetDirectoryName(marker);
        if (stage is null || Path.GetFileName(marker) != ReadyName ||
            Path.GetDirectoryName(stage) != _stagingRoot || !IsStageName(Path.GetFileName(stage)))
            return false;

        EnsurePrivateDirectory(stage);
        var requestPath = Path.Combine(stage, RequestName);
        EnsurePlainPath(requestPath);
        EnsurePlainPath(marker);
        if (UpdateInstallation.Read<MacUpdateRequest>(requestPath) is not { } request ||
            request.AppBundlePath != _bundle || request.Build != _installed)
            return false;

        UpdateInstallation.Write(marker, _installed);
        return true;
    }

    private string HelperPath => Path.Combine(_bundle, "Contents", "MacOS", HelperName);

    private void EnsureCurrentWatermark(UpdateWatermark offered)
    {
        EnsurePlainPath(_watermark);
        if (UpdateInstallation.Read<UpdateWatermark>(_watermark) is not { } highest)
            return;
        UpdateProtocol.CheckSequence(offered.KeySequence, offered.KeyDigest, highest.KeySequence, highest.KeyDigest);
        UpdateProtocol.CheckSequence(offered.ReleaseSequence, offered.ReleaseDigest, highest.ReleaseSequence, highest.ReleaseDigest);
    }

    private static void EnsureFresh(Candidate candidate)
    {
        if (candidate.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new InvalidOperationException("The macOS update information expired. Check for updates again.");
    }

    private FileStream AcquireLock()
    {
        EnsurePlainPath(_lockPath);
        return new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static bool IsStageName(string value) =>
        Guid.TryParseExact(value, "N", out var id) && id.ToString("N") == value;

    private static void EnsurePlainPath(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("A macOS update path crosses a symbolic link.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static void EnsurePrivateDirectory(string directory, bool create = false)
    {
        EnsurePlainPath(directory);
        if (create)
            Directory.CreateDirectory(directory, PrivateDirectoryMode);
        if (!Directory.Exists(directory) || File.GetUnixFileMode(directory) != PrivateDirectoryMode)
            throw new IOException("The macOS update directory must have private permissions.");
    }

    private static void TryDeleteStage(string stage)
    {
        try
        {
            EnsurePrivateDirectory(stage);
            Directory.Delete(stage, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    private sealed record Candidate(UpdateCheck Check, MacUpdateManifest Manifest, UpdateInstaller Patch, UpdateWatermark Watermark,
        DateTimeOffset ExpiresAt)
    {
        public string? Stage { get; set; }
    }
}
