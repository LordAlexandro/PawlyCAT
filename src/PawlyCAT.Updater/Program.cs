using PawlyCAT.Core.Updates;
using PawlyCAT.Updater;

try
{
    if (args is ["apply-macos", var macApp, var macDiskImage, var macHash, var macParent, var macStage]
        && OperatingSystem.IsMacOS())
    {
        await MacUpdateApplier.ApplyAsync(macApp, macDiskImage, macHash,
            int.Parse(macParent, System.Globalization.CultureInfo.InvariantCulture), macStage);
        return 0;
    }

    if (args is ["--generate-keys", var directory])
    {
        FeedPublisher.CreateKeys(directory);
        return 0;
    }
    if (args is ["--generate-signing-key", var roleDirectory, var role])
    {
        FeedPublisher.CreateKey(roleDirectory, role);
        return 0;
    }
    if (args.Length is 5 or 6 && args[0] == "--authorize-publisher")
    {
        FeedPublisher.AuthorizePublisher(args[1], args[2], args[3], long.Parse(args[4]), args.ElementAtOrDefault(5));
        return 0;
    }
    if (args is ["--publish-macos-installer", var image, var folder, var rootFile, var keysFilePath,
        var publisher, var rid, var version, var revision, var sequence, var target, var notice, var floor])
    {
        FeedPublisher.PublishMac(image, folder, rootFile, keysFilePath, publisher,
            new MacUpdateBuild(version, rid, int.Parse(revision, System.Globalization.CultureInfo.InvariantCulture),
                long.Parse(sequence, System.Globalization.CultureInfo.InvariantCulture)), target, [], File.ReadAllText(notice), floor == "-" ? null : floor);
        return 0;
    }
    if (args is ["--publish-macos-feed", var macImage, var macOutput, var macRoot, var macKeys,
        var macPublisher, var macRuntime, var macVersion, var macRevision, var macSequence, var targetApp, .. var bases])
    {
        var minimumMac = bases is ["--minimum-supported-version", _, ..] ? bases[1] : null;
        if (minimumMac is not null) bases = bases[2..];
        FeedPublisher.PublishMac(macImage, macOutput, macRoot, macKeys, macPublisher,
            new MacUpdateBuild(macVersion, macRuntime, int.Parse(macRevision, System.Globalization.CultureInfo.InvariantCulture),
                long.Parse(macSequence, System.Globalization.CultureInfo.InvariantCulture)), targetApp, bases, minimumVersion: minimumMac);
        return 0;
    }
    if (args.Length >= 7 && args[0] == "--publish-feed")
    {
        string? installer = null;
        string? notes = null;
        string? signedKeys = null;
        string? minimumSupportedVersion = null;
        var installerOnly = false;
        for (var i = 7; i < args.Length; i += 2)
        {
            if (i + 1 == args.Length)
                throw new ArgumentException($"Missing value for {args[i]}.");
            switch (args[i])
            {
                case "--delivery" when args[i + 1] is "full" or "delta":
                    installerOnly = args[i + 1] == "full";
                    break;
                case "--installer" when installer is null:
                    installer = args[i + 1];
                    break;
                case "--notes" when notes is null:
                    notes = File.ReadAllText(args[i + 1]);
                    break;
                case "--signed-keys" when signedKeys is null:
                    signedKeys = args[i + 1];
                    break;
                case "--minimum-supported-version" when minimumSupportedVersion is null:
                    minimumSupportedVersion = args[i + 1];
                    break;
                default:
                    throw new ArgumentException($"Unexpected feed option {args[i]}.");
            }
        }
        FeedPublisher.Publish(args[1], args[2], args[3], args[4], long.Parse(args[5]), long.Parse(args[6]),
            installer, notes, signedKeys, minimumSupportedVersion, installerOnly);
        return 0;
    }
    if (args.Length >= 4 && args[0] == "--verify-feed")
    {
        var options = args[4..];
        if (options.Any(option => option is not ("--allow-expired" or "--verify-files")))
            throw new ArgumentException("Unknown feed verification option.");
        var keys = UpdateInstallation.Read<SignedUpdate>(args[1])
            ?? throw new InvalidDataException("Missing key directory.");
        var manifest = UpdateInstallation.Read<SignedUpdate>(args[2])
            ?? throw new InvalidDataException("Missing manifest.");
        var verified = UpdateProtocol.VerifyManifest(keys, manifest, File.ReadAllText(args[3]).Trim(),
            DateTimeOffset.UtcNow, out var keyDirectory, out var keysDigest, out var releaseDigest,
            requireFresh: !options.Contains("--allow-expired"));
        if (options.Contains("--verify-files"))
            FeedPublisher.VerifyObjects(Path.GetDirectoryName(Path.GetFullPath(args[2]))!, verified);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            keyDirectory.Sequence, keysDigest, publisherId = manifest.KeyId, activePublisherId = keyDirectory.Keys[0].Id,
            verified.ReleaseSequence, verified.Version, verified.RuntimeVersion, verified.RuntimeFiles, verified.MinUpdaterVersion, verified.InstallerOnly, verified.MinimumSupportedVersion, releaseDigest, verified.Files, verified.Installer
        }, UpdateProtocol.Json));
        return 0;
    }
    if (args is ["--verify-published-keys", var keysFile, var publicRootFile])
    {
        var signedKeys = UpdateInstallation.Read<SignedUpdate>(keysFile)
            ?? throw new InvalidDataException("Missing key directory.");
        var publishedKeys = UpdateProtocol.VerifyKeyDirectory(signedKeys, File.ReadAllText(publicRootFile).Trim(),
            DateTimeOffset.UtcNow, out var digest, requireFresh: false);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            publishedKeys.Sequence, keysDigest = digest, activePublisherId = publishedKeys.Keys[0].Id
        }, UpdateProtocol.Json));
        return 0;
    }
    if (!OperatingSystem.IsWindows() || args.Length < 2)
        throw new ArgumentException("Expected a Windows installer or feed generation command.");
    var installation = new UpdateInstallation(args[1]);
    var rootKey = UpdateConfiguration.TrustedRootKey;
#if DEBUG
    rootKey ??= Environment.GetEnvironmentVariable("PAWLYCAT_DEBUG_UPDATE_ROOT");
#endif
    if (string.IsNullOrWhiteSpace(rootKey))
        throw new InvalidOperationException("The updater does not have a trusted release root.");
    var applier = new UpdateApplier(installation, rootKey);
    switch (args[0])
    {
        case "--apply":
            applier.Apply();
            break;
        case "--recover":
            applier.Recover(int.Parse(args[2]));
            break;
        case "--register":
            applier.RegisterBaseline(installation.Resolve("app/.pawlycat-baseline.json"), args.ElementAtOrDefault(2), installerOwnsLock: true);
            break;
        case "--check-baseline":
            applier.CheckBaseline(args[2]);
            break;
        case "--uninstall-managed":
            if (!applier.Uninstall(installerOwnsLock: true))
                return 3;
            break;
        default:
            throw new ArgumentException("Unknown updater command.");
    }
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    try
    {
        if (args.Length >= 2 && args[0] is "--apply" or "--recover" or "--register" or "--check-baseline" or "--uninstall-managed")
        {
            var installation = new UpdateInstallation(args[1]);
            if (installation.IsRegistered())
            {
                Directory.CreateDirectory(installation.State);
                File.AppendAllText(installation.Resolve($"{UpdateInstallation.StateFolder}/updater.log"),
                    $"{DateTimeOffset.UtcNow:O} {args[0]} {error.Message}{Environment.NewLine}");
            }
        }
    }
    catch { }
    return 1;
}
