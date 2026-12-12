namespace PawlyCAT.Core.Updates;

public sealed record MacUpdateBuild(string Version, string RuntimeId, int Revision, long ReleaseSequence);

public sealed record MacDelta(MacUpdateBuild From, UpdateInstaller Patch);

public sealed record MacUpdateManifest(
    int SchemaVersion, long ReleaseSequence, string Version, int Revision, DateTimeOffset PublishedAt,
    DateTimeOffset ExpiresAt, string RuntimeId, string? ReleaseNotes, UpdateInstaller Installer,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    MacDelta[]? Deltas = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool InstallerOnly = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? MinimumSupportedVersion = null)
{
    public MacUpdateBuild ToBuild() => new(Version, RuntimeId, Revision, ReleaseSequence);
}

public sealed record MacUpdateRequest(string AppBundlePath, MacUpdateBuild Build);

public static class MacUpdateProtocol
{
    public const string BuildResource = "Contents/Resources/mac-update.json";
    private const long MaxInstallerBytes = 2L * 1024 * 1024 * 1024;

    public static bool IsValidBuild(MacUpdateBuild build) =>
        UpdateProtocol.IsVersion(build.Version) && build.RuntimeId is "osx-arm64" or "osx-x64" &&
        build.Revision is > 0 and <= 99 && build.ReleaseSequence > 0;

    public static MacUpdateManifest VerifyManifest(SignedUpdate signedKeys, SignedUpdate signedManifest,
        string rootKey, string runtimeId, DateTimeOffset now, out UpdateWatermark watermark, out DateTimeOffset expiresAt,
        bool requireFresh = true)
    {
        var keys = UpdateProtocol.VerifyKeyDirectory(signedKeys, rootKey, now, out var keyDigest, requireFresh);
        var publisher = keys.Keys.FirstOrDefault(key => key.Id == signedManifest.KeyId)
            ?? throw new InvalidDataException("The update publisher is unknown.");
        var manifest = UpdateProtocol.Verify<MacUpdateManifest>(signedManifest, publisher.PublicKey, out var manifestDigest);
        if (manifest.SchemaVersion != UpdateProtocol.Version || !IsValidBuild(manifest.ToBuild()) ||
            manifest.RuntimeId != runtimeId || manifest.PublishedAt == default ||
            manifest.PublishedAt > now.AddMinutes(5) || manifest.ExpiresAt <= manifest.PublishedAt ||
            (requireFresh && manifest.ExpiresAt <= now) || manifest.Installer is not { } image ||
            !IsInstallerPath(image.Path) || !UpdateProtocol.IsSha256(image.Sha256) ||
            image.Size is <= 0 or > MaxInstallerBytes)
            throw new InvalidDataException("The macOS update manifest is invalid, incompatible, or expired.");

        UpdateProtocol.ValidateMinimumVersion(manifest.Version, manifest.MinimumSupportedVersion);
        if (manifest.InstallerOnly && (manifest.Deltas is not null || string.IsNullOrWhiteSpace(manifest.ReleaseNotes)))
            throw new InvalidDataException("An installer-only release requires a notice and no deltas.");
        if (manifest.Deltas is { } deltas)
        {
            var seen = new HashSet<long>();
            if (deltas.Length is 0 or > 128)
                throw new InvalidDataException("Invalid macOS delta count.");
            foreach (var delta in deltas)
            {
                if (delta?.From is not { } from || !IsValidBuild(from) || from.RuntimeId != runtimeId ||
                    !seen.Add(from.ReleaseSequence) || !IsNewer(from, manifest.ToBuild()) ||
                    delta.Patch is not { } patch || patch.Size <= 0 || patch.Size >= image.Size ||
                    !UpdateProtocol.IsSha256(patch.Sha256) || patch.Path != $"deltas/{patch.Sha256}.pcdelta")
                    throw new InvalidDataException("Incompatible macOS delta.");
            }
        }

        watermark = new(keys.Sequence, keyDigest, manifest.ReleaseSequence, manifestDigest);
        expiresAt = keys.ExpiresAt < manifest.ExpiresAt ? keys.ExpiresAt : manifest.ExpiresAt;
        return manifest;
    }

    internal static UpdateInstaller? SelectPatch(MacUpdateManifest manifest, MacUpdateBuild installed) =>
        manifest.Deltas?.SingleOrDefault(delta => delta.From == installed)?.Patch;

    internal static bool IsNewer(MacUpdateBuild installed, MacUpdateBuild offered)
    {
        UpdateProtocol.CheckSequence(offered.ReleaseSequence, "", installed.ReleaseSequence, null);
        var versionOrder = UpdateProtocol.CompareDisplayVersions(offered.Version, installed.Version);
        var buildOrder = versionOrder == 0 ? offered.Revision.CompareTo(installed.Revision) : versionOrder;
        if (buildOrder == 0 && offered.ReleaseSequence == installed.ReleaseSequence)
            return false;
        if (buildOrder <= 0 || offered.ReleaseSequence <= installed.ReleaseSequence)
            throw new InvalidDataException("The macOS update revision and sequence do not advance together.");
        return true;
    }

    private static bool IsInstallerPath(string? path)
    {
        const string prefix = "installers/";
        if (path is null || path.Length > 240 || !path.StartsWith(prefix, StringComparison.Ordinal) ||
            !path.EndsWith(".dmg", StringComparison.Ordinal))
            return false;

        var fileName = path.AsSpan(prefix.Length, path.Length - prefix.Length - ".dmg".Length);
        if (fileName.IsEmpty || !char.IsAsciiLetterOrDigit(fileName[0]))
            return false;
        foreach (var character in fileName)
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_'))
                return false;
        return true;
    }
}
