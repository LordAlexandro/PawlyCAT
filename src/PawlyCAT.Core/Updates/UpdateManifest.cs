using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PawlyCAT.Core.Updates;

public sealed record SignedUpdate(string Payload, string KeyId, string Signature);
public sealed record UpdateKey(string Id, string PublicKey);
public sealed record UpdateKeyDirectory(long Sequence, DateTimeOffset ExpiresAt, IReadOnlyList<UpdateKey> Keys);
public sealed record UpdateFile(string Path, string Sha256, long Size, long CompressedSize);
public sealed record UpdateRuntimeFile(string Path, string Sha256, long Size);
public sealed record UpdateInstaller(string Path, string Sha256, long Size);
public sealed record UpdateManifest(
    int SchemaVersion, long ReleaseSequence, string Version, DateTimeOffset PublishedAt,
    DateTimeOffset ExpiresAt, string RuntimeId, string RuntimeVersion, int MinUpdaterVersion,
    string? ReleaseNotes, UpdateInstaller? Installer, IReadOnlyList<UpdateFile> Files,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<UpdateRuntimeFile>? RuntimeFiles = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MinimumSupportedVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool InstallerOnly = false);
public sealed record AppVersionInfo(string Version, string RuntimeVersion, string RuntimeId);

public static class UpdateConfiguration
{
    public static string? FeedBaseUrl => Metadata("PawlyCAT.UpdateFeed");
    public static string? TrustedRootKey => Metadata("PawlyCAT.UpdateRootKey");
    internal static string? VerificationInstance => Metadata("PawlyCAT.UpdateVerificationInstance");

    public static string? ResolveInstallRoot(string baseDirectory)
    {
        var directory = new DirectoryInfo(baseDirectory);
        return directory.Name.Equals("app", StringComparison.OrdinalIgnoreCase) &&
            directory.Parent is { } root &&
            File.Exists(Path.Combine(root.FullName, "PawlyCAT.exe"))
            ? root.FullName : null;
    }

    private static string? Metadata(string key) => typeof(UpdateConfiguration).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == key)?.Value;
}

public static class UpdateProtocol
{
    public const int Version = 1;
    // Version 3 checks process images without enumerating modules during shutdown.
    public const int UpdaterVersion = 3;
    public const int MaxMetadataBytes = 2 * 1024 * 1024;
    public const string Platform = "win-x64";
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);

    public static SignedUpdate Sign<T>(T data, string keyId, ECDsa key)
    {
        RequireP256(key);
        var content = JsonSerializer.SerializeToUtf8Bytes(data, Json);
        var signature = key.SignData(content, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new(Convert.ToBase64String(content), keyId, Convert.ToBase64String(signature));
    }

    public static T Verify<T>(SignedUpdate signed, string publicKey, out string digest)
    {
        if (string.IsNullOrEmpty(signed.Payload) || string.IsNullOrEmpty(signed.Signature))
            throw new InvalidDataException("Update signature metadata is incomplete.");
        var bytes = Convert.FromBase64String(signed.Payload);
        var signature = Convert.FromBase64String(signed.Signature);
        var keyBytes = Convert.FromBase64String(publicKey);
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(keyBytes, out var consumed);
        RequireP256(key);
        if (bytes.Length > MaxMetadataBytes || consumed != keyBytes.Length || signature.Length != 64 ||
            !key.VerifyData(bytes, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new InvalidDataException("Update signature is invalid.");
        digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException("Update metadata is empty.");
    }

    public static UpdateManifest VerifyManifest(
        SignedUpdate signedKeys, SignedUpdate signedManifest, string rootKey, DateTimeOffset now,
        out UpdateKeyDirectory keys, out string keyDigest, out string manifestDigest, bool requireFresh = true)
    {
        keys = VerifyKeyDirectory(signedKeys, rootKey, now, out keyDigest, requireFresh);
        var publishers = keys.Keys.ToDictionary(key => key.Id, StringComparer.Ordinal);
        if (!publishers.TryGetValue(signedManifest.KeyId, out var publisher))
            throw new InvalidDataException("The update publisher is unknown.");
        var manifest = Verify<UpdateManifest>(signedManifest, publisher.PublicKey, out manifestDigest);
        if (manifest.SchemaVersion != Version || manifest.ReleaseSequence <= 0 ||
            manifest.RuntimeId != Platform || manifest.MinUpdaterVersion <= 0 ||
            !IsVersion(manifest.Version) || !IsVersion(manifest.RuntimeVersion) ||
            manifest.PublishedAt > now.AddMinutes(5) || manifest.ExpiresAt <= manifest.PublishedAt ||
            (requireFresh && manifest.ExpiresAt <= now) || manifest.Files is not { Count: > 0 })
            throw new InvalidDataException("The update manifest is invalid, incompatible, or expired.");
        ValidateMinimumVersion(manifest.Version, manifest.MinimumSupportedVersion);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var blobSizes = new Dictionary<string, (long Size, long CompressedSize)>(StringComparer.Ordinal);
        foreach (var file in manifest.Files)
        {
            if (!IsManagedPath(file.Path) || !IsSha256(file.Sha256) ||
                file.Size < 0 || file.CompressedSize <= 0 || !paths.Add(file.Path))
                throw new InvalidDataException("The manifest contains an invalid file entry.");
            var sizes = (file.Size, file.CompressedSize);
            if (!blobSizes.TryAdd(file.Sha256, sizes) && blobSizes[file.Sha256] != sizes)
                throw new InvalidDataException("The manifest declares inconsistent sizes for the same blob.");
        }
        if (!paths.Contains("app/version.json") || !paths.Contains("app/PawlyCAT.Desktop.exe") ||
            !paths.Contains("PawlyCAT.exe") || !paths.Contains("pawlycat-cli.exe"))
            throw new InvalidDataException("The manifest omits required launch files.");
        CheckForOverlappingPaths(paths);
        if (manifest.Installer is { } installer &&
            (!IsSafeRelativePath(installer.Path) || !installer.Path.StartsWith("installers/", StringComparison.Ordinal) ||
             !installer.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !IsSha256(installer.Sha256) || installer.Size <= 0))
            throw new InvalidDataException("The full installer entry is invalid.");
        if (manifest.RuntimeFiles is { } runtimeFiles)
        {
            var runtimePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in runtimeFiles)
                if (!IsRuntimePath(file.Path, manifest.RuntimeVersion) || !IsSha256(file.Sha256) || file.Size <= 0 ||
                    !runtimePaths.Add(file.Path))
                    throw new InvalidDataException("The manifest contains an invalid private runtime file entry.");
            if (!runtimePaths.Contains($"runtime/host/fxr/{manifest.RuntimeVersion}/hostfxr.dll") ||
                !runtimePaths.Contains($"runtime/shared/Microsoft.NETCore.App/{manifest.RuntimeVersion}/coreclr.dll"))
                throw new InvalidDataException("The manifest omits required private runtime files.");
            CheckForOverlappingPaths(runtimePaths);
        }
        return manifest;
    }

    public static void ValidateMinimumVersion(string release, string? minimum)
    {
        if (minimum is not null && (!IsVersion(minimum) || CompareDisplayVersions(minimum, release) > 0))
            throw new InvalidDataException("The minimum supported version must be a valid version at or below the signed release.");
    }

    public static UpdateKeyDirectory VerifyKeyDirectory(SignedUpdate signedKeys, string rootKey, DateTimeOffset now,
        out string keyDigest, bool requireFresh = true)
    {
        var keys = Verify<UpdateKeyDirectory>(signedKeys, rootKey, out keyDigest);
        if (keys.Sequence <= 0 || (requireFresh && keys.ExpiresAt <= now) || keys.Keys is not { Count: > 0 } ||
            keys.Keys.Any(key => key is null || string.IsNullOrWhiteSpace(key.Id) || string.IsNullOrWhiteSpace(key.PublicKey)) ||
            keys.Keys.Select(key => key.Id).Distinct(StringComparer.Ordinal).Count() != keys.Keys.Count)
            throw new InvalidDataException("The update key directory is invalid or expired.");
        return keys;
    }

    private static void CheckForOverlappingPaths(HashSet<string> paths)
    {
        foreach (var path in paths)
        {
            for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
                if (paths.Contains(path[..slash]))
                    throw new InvalidDataException("Manifest paths overlap as a file and directory.");
        }
    }

    public static void CheckSequence(long sequence, string digest, long previousSequence, string? previousDigest)
    {
        if (sequence < previousSequence ||
            (sequence == previousSequence && previousDigest != null && previousDigest != digest))
            throw new InvalidDataException("Update metadata was rolled back or republished under the same sequence.");
    }

    public static string BaselineDigest(UpdateManifest manifest) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(manifest with { Installer = null }, Json)));

    public static void CheckInstalledSequence(UpdateManifest incoming, string incomingDigest, UpdateManifest installed, string installedDigest)
    {
        // An offline installer cannot contain a signed hash of its own packaged bytes.
        if (incoming.ReleaseSequence == installed.ReleaseSequence &&
            (incoming.Installer is null) != (installed.Installer is null) && BaselineDigest(incoming) == BaselineDigest(installed))
            return;
        CheckSequence(incoming.ReleaseSequence, incomingDigest, installed.ReleaseSequence, installedDigest);
    }

    public static bool IsSha256(string? value) => value is { Length: 64 } &&
        value.All(ch => ch is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    public static bool IsManagedPath(string? path) => IsSafeRelativePath(path) &&
        (path is "PawlyCAT.exe" or "pawlycat-cli.exe" ||
         (path!.StartsWith("app/", StringComparison.Ordinal) &&
          !path.StartsWith("app/.pawlycat-", StringComparison.OrdinalIgnoreCase)));

    public static bool IsRuntimePath(string? path, string version) => IsSafeRelativePath(path) &&
        (path!.StartsWith($"runtime/host/fxr/{version}/", StringComparison.Ordinal) ||
         path.StartsWith($"runtime/shared/Microsoft.NETCore.App/{version}/", StringComparison.Ordinal));

    public static bool HasCompatibleRuntime(UpdateManifest previous, UpdateManifest next) =>
        previous.RuntimeVersion == next.RuntimeVersion &&
        (previous.RuntimeFiles is null || next.RuntimeFiles is null ||
         previous.RuntimeFiles.OrderBy(item => item.Path, StringComparer.Ordinal)
             .SequenceEqual(next.RuntimeFiles.OrderBy(item => item.Path, StringComparer.Ordinal)));

    private static bool IsSafeRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 240)
            return false;
        foreach (var part in path.Split('/'))
        {
            if (part.Length == 0 || part[0] is ' ' || part[^1] is ' ' or '.' ||
                part.Any(ch => !(char.IsAsciiLetterOrDigit(ch) || ch is ' ' or '_' or '-' or '.')))
                return false;
            var device = part.Split('.')[0].ToUpperInvariant();
            if (device is "CON" or "PRN" or "AUX" or "NUL" ||
                (device.Length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT")) &&
                 device[^1] is >= '0' and <= '9'))
                return false;
        }
        return true;
    }

    public static bool IsVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64)
            return false;
        var parts = value.Split('-', 2);
        return System.Version.TryParse(parts[0], out var version) && version.Build >= 0 &&
            version.Revision < 0 && (parts.Length == 1 ||
                (parts[1].Length > 0 && parts[1].All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '.')));
    }

    public static string? FormatDisplayVersion(string? version) =>
        version is not null && version.EndsWith("-preview", StringComparison.Ordinal) && IsVersion(version)
            ? $"preview.{version[..^"-preview".Length]}"
            : version;

    internal static int CompareDisplayVersions(string left, string right)
    {
        var leftParts = left.Split('-', 2);
        var rightParts = right.Split('-', 2);
        var releaseOrder = System.Version.Parse(leftParts[0]).CompareTo(System.Version.Parse(rightParts[0]));
        if (releaseOrder != 0 || leftParts.Length == 1 || rightParts.Length == 1)
            return releaseOrder != 0 ? releaseOrder : rightParts.Length.CompareTo(leftParts.Length);

        var leftPreview = leftParts[1].Split('.');
        var rightPreview = rightParts[1].Split('.');
        for (var index = 0; index < Math.Min(leftPreview.Length, rightPreview.Length); index++)
        {
            var order = ComparePrereleaseIdentifier(leftPreview[index], rightPreview[index]);
            if (order != 0)
                return order;
        }

        return leftPreview.Length.CompareTo(rightPreview.Length);
    }

    private static int ComparePrereleaseIdentifier(string left, string right)
    {
        var leftNumeric = left.Length > 0 && left.All(char.IsAsciiDigit);
        var rightNumeric = right.Length > 0 && right.All(char.IsAsciiDigit);
        if (leftNumeric != rightNumeric)
            return leftNumeric ? -1 : 1;
        if (!leftNumeric)
            return string.CompareOrdinal(left, right);

        left = left.TrimStart('0');
        right = right.TrimStart('0');
        var digitCount = left.Length.CompareTo(right.Length);
        return digitCount != 0 ? digitCount : string.CompareOrdinal(left, right);
    }

    private static void RequireP256(ECDsa key)
    {
        if (key.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
            throw new CryptographicException("PawlyCAT updates require ECDSA P-256.");
    }
}
