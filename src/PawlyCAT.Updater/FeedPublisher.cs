using System.IO.Compression;
using System.Security.Cryptography;
using PawlyCAT.Core.Updates;

namespace PawlyCAT.Updater;

internal static class FeedPublisher
{
    public static void CreateKeys(string directory)
    {
        Directory.CreateDirectory(directory);
        using var root = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var publisher = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        WriteNew(Path.Combine(directory, "root.pem"), root.ExportPkcs8PrivateKeyPem());
        WriteNew(Path.Combine(directory, "release.pem"), publisher.ExportPkcs8PrivateKeyPem());
        Console.WriteLine(Convert.ToBase64String(root.ExportSubjectPublicKeyInfo()));
    }

    public static void CreateKey(string directory, string role)
    {
        if (role is not ("root" or "release"))
            throw new ArgumentException("Choose either the root or release signing key role.");
        Directory.CreateDirectory(directory);
        var privatePath = Path.Combine(directory, role + ".pem");
        var publicPath = Path.Combine(directory, role + "-public.txt");
        if (File.Exists(privatePath) || File.Exists(publicPath))
            throw new IOException("A signing key file already exists for this role.");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        WriteNew(privatePath, key.ExportPkcs8PrivateKeyPem());
        WriteNew(publicPath, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    }

    public static void AuthorizePublisher(string rootPath, string publisherPublicPath, string destination,
        long sequence, string? previousKeysPath)
    {
        using var root = LoadKey(rootPath);
        var publisherSpki = Convert.FromBase64String(File.ReadAllText(publisherPublicPath).Trim());
        using var publisher = ECDsa.Create();
        publisher.ImportSubjectPublicKeyInfo(publisherSpki, out var consumed);
        if (consumed != publisherSpki.Length || publisher.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
            throw new InvalidDataException("The publisher must supply a P-256 public key.");
        var previous = previousKeysPath is null ? null : UpdateInstallation.Read<SignedUpdate>(previousKeysPath)
            ?? throw new InvalidDataException("The previous signed key directory is missing.");
        var now = DateTimeOffset.UtcNow;
        var signed = SignKeyDirectory(root, sequence, DescribeKey(publisher), now, previous, allowReuse: false);
        WriteNew(destination, System.Text.Json.JsonSerializer.Serialize(signed, UpdateProtocol.Json));
    }

    public static void VerifyObjects(string feedDirectory, UpdateManifest manifest)
    {
        var feed = new UpdateInstallation(feedDirectory);
        Span<byte> buffer = stackalloc byte[16 * 1024];
        foreach (var item in manifest.Files.DistinctBy(item => item.Sha256))
        {
            var blob = feed.Resolve($"blobs/{item.Sha256}.br");
            using var compressed = File.OpenRead(blob);
            if (compressed.Length != item.CompressedSize)
                throw new InvalidDataException($"The compressed feed object has an unexpected size [{item.Sha256}].");
            using var decoder = new BrotliStream(compressed, CompressionMode.Decompress);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var remaining = item.Size;
            int read;
            while ((read = decoder.Read(buffer)) > 0)
            {
                remaining -= read;
                if (remaining < 0)
                    throw new InvalidDataException($"The feed object expands past its signed size [{item.Sha256}].");
                hash.AppendData(buffer[..read]);
            }
            if (remaining != 0 || Convert.ToHexStringLower(hash.GetHashAndReset()) != item.Sha256)
                throw new InvalidDataException($"The feed object does not match its signed size and SHA-256 [{item.Sha256}].");
        }

        if (manifest.Installer is { } full && !UpdateInstallation.Matches(feed.Resolve(full.Path), full.Size, full.Sha256))
            throw new InvalidDataException("The full installer differs from its signed size and SHA-256.");
    }

    public static void Publish(string releaseRoot, string outputRoot, string rootPath, string releaseKeyPath,
        long releaseSequence, long keySequence, string? installerPath, string? releaseNotes, string? signedKeysPath,
        string? minimumSupportedVersion, bool installerOnly)
    {
        if (releaseSequence <= 0 || keySequence <= 0)
            throw new ArgumentOutOfRangeException(nameof(releaseSequence), "Update sequences must be positive.");
        var installation = new UpdateInstallation(releaseRoot);
        var version = UpdateInstallation.Read<AppVersionInfo>(installation.VersionFile)
            ?? throw new InvalidDataException("The release has no app/version.json.");
        if (!UpdateProtocol.IsVersion(version.Version) || version.RuntimeId != UpdateProtocol.Platform ||
            !UpdateProtocol.IsVersion(version.RuntimeVersion))
            throw new InvalidDataException("Only valid win-x64 releases can be published.");
        UpdateProtocol.ValidateMinimumVersion(version.Version, minimumSupportedVersion);
        using var publisher = LoadKey(releaseKeyPath);
        var publishingKey = DescribeKey(publisher);
        var keyId = publishingKey.Id;
        var now = DateTimeOffset.UtcNow;
        var previousKeys = UpdateInstallation.Read<SignedUpdate>(Path.Combine(outputRoot, "keys.json"));
        string rootSpki;
        SignedUpdate signedKeys;
        if (signedKeysPath is null)
        {
            using var root = LoadKey(rootPath);
            signedKeys = SignKeyDirectory(root, keySequence, publishingKey, now, previousKeys, allowReuse: true);
            rootSpki = Convert.ToBase64String(root.ExportSubjectPublicKeyInfo());
        }
        else
        {
            rootSpki = File.ReadAllText(rootPath).Trim();
            signedKeys = UpdateInstallation.Read<SignedUpdate>(signedKeysPath)
                ?? throw new InvalidDataException("The signed key directory is missing.");
        }
        var activeKeys = UpdateProtocol.VerifyKeyDirectory(signedKeys, rootSpki, now, out var keyDigest);
        if (activeKeys.Sequence != keySequence || activeKeys.Keys[0] != publishingKey)
            throw new InvalidDataException("The signed key directory does not authorize this publisher and sequence.");
        if (previousKeys is not null)
        {
            var priorDirectory = UpdateProtocol.VerifyKeyDirectory(previousKeys, rootSpki, now, out var priorDigest, requireFresh: false);
            UpdateProtocol.CheckSequence(keySequence, keyDigest, priorDirectory.Sequence, priorDigest);
        }
        Directory.CreateDirectory(outputRoot);
        var blobs = Directory.CreateDirectory(Path.Combine(outputRoot, "blobs")).FullName;
        var discovered = Directory.EnumerateFiles(installation.Resolve("app"), "*", SearchOption.AllDirectories)
            .Concat(new[] { installation.Resolve("PawlyCAT.exe"), installation.Resolve("pawlycat-cli.exe") });
        var records = new List<UpdateFile>();
        foreach (var localPath in discovered.Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(installation.Root, localPath).Replace('\\', '/');
            if (relative.StartsWith("app/.pawlycat-", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!UpdateProtocol.IsManagedPath(relative))
                throw new InvalidDataException($"Unsupported file path [{relative}].");
            var file = installation.Resolve(relative);
            var hash = UpdateInstallation.Hash(file);
            var blob = Path.Combine(blobs, hash + ".br");
            if (File.Exists(blob))
            {
                using var encoded = File.OpenRead(blob);
                using var decoder = new BrotliStream(encoded, CompressionMode.Decompress);
                if (Convert.ToHexStringLower(SHA256.HashData(decoder)) != hash)
                    throw new InvalidDataException($"An immutable feed blob has different content [{hash}].");
            }
            else
            {
                UpdateInstallation.WriteAtomically(blob, output =>
                {
                    using var raw = File.OpenRead(file);
                    using var encoder = new BrotliStream(output, CompressionLevel.SmallestSize, leaveOpen: true);
                    raw.CopyTo(encoder);
                });
            }
            records.Add(new(relative, hash, new FileInfo(file).Length, new FileInfo(blob).Length));
        }
        var runtimeFiles = Directory.EnumerateFiles(installation.Resolve("runtime"), "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(installation.Root, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .Select(relative =>
            {
                if (!UpdateProtocol.IsRuntimePath(relative, version.RuntimeVersion))
                    throw new InvalidDataException($"The release contains an unexpected runtime file [{relative}].");
                var file = installation.Resolve(relative);
                return new UpdateRuntimeFile(relative, UpdateInstallation.Hash(file), new FileInfo(file).Length);
            }).ToArray();
        using (var stream = typeof(FeedPublisher).Assembly.GetManifestResourceStream("desktop-runtime.json")!)
        using (var pin = System.Text.Json.JsonDocument.Parse(stream))
        {
            var listing = string.Join("\n", runtimeFiles.Select(f => $"{f.Path} {f.Sha256}"));
            var hash = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(listing)));
            if (pin.RootElement.GetProperty("version").GetString() != version.RuntimeVersion ||
                pin.RootElement.GetProperty("windowsFileSetSha256").GetString() != hash)
                throw new InvalidDataException("Windows runtime no longer matches the pinned baseline.");
        }
        var manifestPath = Path.Combine(outputRoot, "manifest.json");
        var manifest = new UpdateManifest(UpdateProtocol.Version, releaseSequence, version.Version, now, now.AddDays(30),
            version.RuntimeId, version.RuntimeVersion, UpdateProtocol.UpdaterVersion, releaseNotes, null, records, runtimeFiles,
            minimumSupportedVersion, installerOnly);
        var completingBaseline = false;
        UpdateManifest? previous = null;
        if (UpdateInstallation.Read<SignedUpdate>(manifestPath) is { } prior)
        {
            var priorKeys = previousKeys ?? signedKeys;
            previous = UpdateProtocol.VerifyManifest(priorKeys, prior, rootSpki, now, out _, out _, out _, requireFresh: false);
            if (!UpdateProtocol.HasCompatibleRuntime(previous, manifest) ||
                previous.RuntimeFiles is null ||
                (previous.MinUpdaterVersion < manifest.MinUpdaterVersion && !installerOnly))
                throw new InvalidDataException("The previous Windows release cannot apply this delta.");
            if (previous.ReleaseSequence == releaseSequence && previous.Installer is null && installerPath is not null &&
                prior.KeyId == keyId && priorKeys == signedKeys && previous.Version == manifest.Version && previous.InstallerOnly == manifest.InstallerOnly &&
                previous.RuntimeVersion == manifest.RuntimeVersion && previous.Files.SequenceEqual(records) &&
                previous.RuntimeFiles is not null && previous.RuntimeFiles.SequenceEqual(runtimeFiles) &&
                (minimumSupportedVersion is null || previous.MinimumSupportedVersion == minimumSupportedVersion) &&
                (releaseNotes is null || previous.ReleaseNotes == releaseNotes))
            {
                manifest = previous;
                completingBaseline = true;
            }
            else if (previous.ReleaseSequence >= releaseSequence)
                throw new InvalidDataException("Publish a release sequence greater than the existing manifest.");
        }
        if (installerPath != null)
            manifest = manifest with { Installer = AddInstaller(outputRoot, releaseSequence, installerPath) };
        var signedManifest = UpdateProtocol.Sign(manifest, keyId, publisher);
        _ = UpdateProtocol.VerifyManifest(signedKeys, signedManifest, rootSpki, now, out _, out _, out _);
        UpdateInstallation.Write(Path.Combine(outputRoot, "keys.json"), signedKeys);
        if (!completingBaseline)
            UpdateInstallation.Write(Path.Combine(outputRoot, "installed-bundle.json"), new UpdateBundle(signedKeys, signedManifest));
        UpdateInstallation.Write(manifestPath, signedManifest);
        Console.WriteLine($"Released sequence {releaseSequence}, {records.Count} files, {records.Sum(item => item.CompressedSize)} compressed bytes.");
        if (previous is not null && !completingBaseline)
        {
            var priorFiles = previous.Files.ToDictionary(item => item.Path, item => item.Sha256, StringComparer.OrdinalIgnoreCase);
            var changed = records.Where(item => !priorFiles.TryGetValue(item.Path, out var hash) || hash != item.Sha256)
                .DistinctBy(item => item.Sha256).ToArray();
            Console.WriteLine($"From release {previous.ReleaseSequence}: {changed.Length} changed blobs, {changed.Sum(item => item.CompressedSize)} download bytes.");
        }
        if (manifest.Installer is { } full)
            Console.WriteLine($"Full installer: {full.Size} download bytes.");
    }

    public static void PublishMac(string imagePath, string outputRoot, string rootPath, string signedKeysPath,
        string releaseKeyPath, MacUpdateBuild build, string targetApp, string[] baselines, string? installerNotice = null, string? minimumVersion = null)
    {
        var image = new FileInfo(imagePath);
        if (!MacUpdateProtocol.IsValidBuild(build) || !image.Exists || image.Extension != ".dmg")
            throw new InvalidDataException("Expected a macOS DMG and valid bundle metadata.");

        var root = File.ReadAllText(rootPath).Trim();
        var signedKeys = UpdateInstallation.Read<SignedUpdate>(signedKeysPath)
            ?? throw new InvalidDataException("The signed key directory is missing.");
        using var publisher = LoadKey(releaseKeyPath);
        var publisherKey = DescribeKey(publisher);
        var now = DateTimeOffset.UtcNow;
        var keys = UpdateProtocol.VerifyKeyDirectory(signedKeys, root, now, out var keysDigest);
        if (keys.Keys[0] != publisherKey)
            throw new InvalidDataException("The signed key directory does not authorize this publisher.");
        var keysPath = Path.Combine(outputRoot, "keys.json");
        var manifestPath = Path.Combine(outputRoot, "manifest.json");
        var previousKeys = UpdateInstallation.Read<SignedUpdate>(keysPath);
        if (previousKeys is not null)
        {
            var prior = UpdateProtocol.VerifyKeyDirectory(previousKeys, root, now, out var priorDigest, requireFresh: false);
            UpdateProtocol.CheckSequence(keys.Sequence, keysDigest, prior.Sequence, priorDigest);
        }
        MacUpdateBuild? previousBuild = null;
        if (UpdateInstallation.Read<SignedUpdate>(manifestPath) is { } previous)
        {
            var prior = MacUpdateProtocol.VerifyManifest(previousKeys ?? signedKeys, previous, root, build.RuntimeId,
                now, out _, out _, requireFresh: false);
            previousBuild = prior.ToBuild();
            if (!MacUpdateProtocol.IsNewer(previousBuild, build))
                throw new InvalidDataException("Advance both the build and sequence to replace an existing macOS feed.");
        }

        var installerOnly = !string.IsNullOrWhiteSpace(installerNotice);
        if (previousBuild is null || (installerOnly ? baselines.Length != 0 : baselines.Length is 0 or > 128) ||
            UpdateInstallation.Read<MacUpdateBuild>(Path.Combine(targetApp, MacUpdateProtocol.BuildResource)) != build)
            throw new InvalidDataException("Supply the previous signed feed, signed target app and installed baselines.");
        var deltas = new List<MacDelta>();
        var folder = Directory.CreateDirectory(Path.Combine(outputRoot, "deltas")).FullName;
        foreach (var baseline in baselines)
        {
            var from = UpdateInstallation.Read<MacUpdateBuild>(Path.Combine(baseline, MacUpdateProtocol.BuildResource));
            if (from is null || from.RuntimeId != build.RuntimeId || !MacUpdateProtocol.IsValidBuild(from) ||
                !MacUpdateProtocol.IsNewer(from, build))
                throw new InvalidDataException("Invalid source app for delta.");
            var scratch = Directory.CreateTempSubdirectory("pawlycat-delta-");
            try
            {
                var patch = Path.Combine(scratch.FullName, "patch");
                MacBundleDelta.Create(baseline, targetApp, patch);
                var size = new FileInfo(patch).Length;
                if (size <= 0 || size >= image.Length)
                    throw new InvalidDataException("The patch must be smaller than the DMG.");
                var rebuilt = Path.Combine(scratch.FullName, "PawlyCAT.app");
                MacBundleDelta.Apply(baseline, patch, rebuilt);
                foreach (var file in Directory.EnumerateFiles(targetApp, "*", SearchOption.AllDirectories))
                {
                    var copy = Path.Combine(rebuilt, Path.GetRelativePath(targetApp, file));
                    if (!UpdateInstallation.Matches(copy, new FileInfo(file).Length, UpdateInstallation.Hash(file)))
                        throw new InvalidDataException("Reconstructed file mismatch.");
                }
                var hash = UpdateInstallation.Hash(patch);
                var path = $"deltas/{hash}.pcdelta";
                var destination = Path.Combine(outputRoot, path);
                if (!File.Exists(destination)) UpdateInstallation.CopyAtomically(patch, destination);
                if (!UpdateInstallation.Matches(destination, size, hash))
                    throw new InvalidDataException("Invalid existing patch.");
                deltas.Add(new(from, new(path, hash, size)));
                Console.WriteLine($"Delta from sequence {from.ReleaseSequence}: {size} bytes.");
            }
            finally { scratch.Delete(recursive: true); }
        }
        if (!installerOnly && !deltas.Any(d => d.From == previousBuild))
            throw new InvalidDataException("The previous signed release needs a matching delta.");
        var name = $"PawlyCAT-{UpdateProtocol.FormatDisplayVersion(build.Version)}-{build.RuntimeId}-rev{build.Revision}-seq{build.ReleaseSequence}.dmg";
        var installer = new UpdateInstaller($"installers/{name}", UpdateInstallation.Hash(image.FullName), image.Length);
        var expiresAt = now.AddDays(30) < keys.ExpiresAt ? now.AddDays(30) : keys.ExpiresAt;
        var manifest = new MacUpdateManifest(UpdateProtocol.Version, build.ReleaseSequence, build.Version, build.Revision,
            now, expiresAt, build.RuntimeId, installerNotice, installer, installerOnly ? null : deltas.ToArray(), installerOnly, minimumVersion);
        var signed = UpdateProtocol.Sign(manifest, publisherKey.Id, publisher);
        _ = MacUpdateProtocol.VerifyManifest(signedKeys, signed, root, build.RuntimeId, now, out _, out _);

        var target = Path.Combine(outputRoot, "installers", name);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (!File.Exists(target))
            UpdateInstallation.CopyAtomically(image.FullName, target);
        if (!UpdateInstallation.Matches(target, installer.Size, installer.Sha256))
            throw new InvalidDataException("The macOS feed image does not match the signed installer.");
        UpdateInstallation.Write(keysPath, signedKeys);
        UpdateInstallation.Write(manifestPath, signed);
        Console.WriteLine($"Prepared {build.RuntimeId} sequence {build.ReleaseSequence}, revision {build.Revision}.");
    }

    private static SignedUpdate SignKeyDirectory(ECDsa root, long sequence, UpdateKey publisher, DateTimeOffset now,
        SignedUpdate? current, bool allowReuse)
    {
        if (sequence <= 0)
            throw new ArgumentOutOfRangeException(nameof(sequence), "The key sequence must be positive.");
        if (current == null)
            return UpdateProtocol.Sign(new UpdateKeyDirectory(sequence, now.AddDays(90), [publisher]), "root", root);
        var rootKey = Convert.ToBase64String(root.ExportSubjectPublicKeyInfo());
        var prior = UpdateProtocol.VerifyKeyDirectory(current, rootKey, now, out _, requireFresh: false);
        if (sequence < prior.Sequence)
            throw new InvalidDataException("The key directory sequence would go backward.");
        if (sequence == prior.Sequence)
        {
            if (!allowReuse || prior.ExpiresAt <= now || prior.Keys[0] != publisher)
                throw new InvalidDataException("Advance the key sequence to renew or change the signing key.");
            return current;
        }
        // Keep the preceding publisher during rotation so clients can read the old manifest while it is being replaced.
        var keys = new[] { publisher }.Concat(prior.Keys.Take(1)).DistinctBy(key => key.Id).ToArray();
        return UpdateProtocol.Sign(new UpdateKeyDirectory(sequence, now.AddDays(90), keys), "root", root);
    }

    private static UpdateKey DescribeKey(ECDsa key)
    {
        var spki = key.ExportSubjectPublicKeyInfo();
        return new(Convert.ToHexStringLower(SHA256.HashData(spki)), Convert.ToBase64String(spki));
    }

    private static UpdateInstaller AddInstaller(string output, long sequence, string file)
    {
        var fixture = new FileInfo(file);
        if (!fixture.Exists || !fixture.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The full installer must be an existing Windows executable.");
        var hash = UpdateInstallation.Hash(fixture.FullName);
        var relative = $"installers/{sequence}/PawlyCAT-win-x64.exe";
        var destination = Path.Combine(output, relative.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(destination))
        {
            if (UpdateInstallation.Hash(destination) != hash)
                throw new InvalidDataException("An immutable full installer cannot be replaced.");
        }
        else
        {
            UpdateInstallation.CopyAtomically(fixture.FullName, destination);
        }
        return new(relative, hash, fixture.Length);
    }

    private static ECDsa LoadKey(string file)
    {
        var key = ECDsa.Create();
        try { key.ImportFromPem(file == "-" ? Console.In.ReadToEnd() : File.ReadAllText(file)); return key; }
        catch { key.Dispose(); throw; }
    }

    private static void WriteNew(string path, string content)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(file);
        writer.Write(content);
    }
}
