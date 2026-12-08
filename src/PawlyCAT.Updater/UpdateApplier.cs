using System.Diagnostics;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Text.Json;
using PawlyCAT.Core.Updates;

namespace PawlyCAT.Updater;

[SupportedOSPlatform("windows")]
public sealed class UpdateApplier(UpdateInstallation installation, string rootKey)
{
    public void Apply()
    {
        var request = UpdateInstallation.Read<UpdateRequest>(installation.Request)
            ?? throw new InvalidDataException("The update request is missing.");
        if (!Guid.TryParseExact(request.Nonce, "N", out _) || request.InstallationId != installation.InstallationId)
            throw new InvalidDataException("Invalid update request identifier.");
        try
        {
            WaitForParent(request.ParentPid, request.ParentStartedUtcTicks);
            WaitForApplication();
        }
        catch
        {
            File.Delete(installation.Request);
            throw;
        }
        try
        {
            WithLock(() => ApplyUnderLock(request));
        }
        catch
        {
            if (!File.Exists(installation.Pending))
            {
                File.Delete(installation.Request);
                using var oldProcess = Launch("--update-failed");
            }
            throw;
        }
    }

    public void Recover(int launcherPid)
    {
        WaitForParent(launcherPid, null);
        WithLock(() =>
        {
            var journal = UpdateInstallation.Read<UpdateJournal>(installation.Pending);
            if (journal is not null)
            {
                if (journal.InstallationId != installation.InstallationId)
                    throw new InvalidDataException("The update journal belongs to another installation.");
                WaitForApplication();
                if (!journal.Committed)
                    Restore(journal);
            }
            Cleanup();
            using var child = Launch(journal is { Committed: false } ? "--update-failed" : null);
        });
    }

    public void RegisterBaseline(string file, string? retiredRuntimeList, bool installerOwnsLock = false)
    {
        WithLock(() =>
        {
            var bundle = ReadBundle(file);
            var release = Verify(bundle, fresh: false);
            foreach (var item in release.Files)
                if (!UpdateInstallation.Matches(installation.Resolve(item.Path), item))
                    throw new InvalidDataException($"The installed release is missing or has changed [{item.Path}].");
            foreach (var item in release.RuntimeFiles ?? [])
                if (!UpdateInstallation.Matches(installation.Resolve(item.Path), item.Size, item.Sha256))
                    throw new InvalidDataException($"The installed runtime is missing or has changed [{item.Path}].");
            var previous = ValidateBaseline(bundle, release, out _);
            if (retiredRuntimeList is not null)
                RecordRetiredRuntime(previous?.RuntimeFiles, release.RuntimeFiles, retiredRuntimeList);
            if (previous is not null)
            {
                var currentPaths = release.Files.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var item in previous.Files.Where(item => !currentPaths.Contains(item.Path)))
                    File.Delete(installation.Resolve(item.Path));
            }
            UpdateInstallation.Write(installation.CurrentBundle, bundle);
            installation.SetRegisteredVersion(release.Version);
            installation.CopyRunner();
        }, installerOwnsLock);
    }

    public void CheckBaseline(string file)
    {
        WithLock(() =>
        {
            WaitForApplication();
            var bundle = ReadBundle(file);
            var release = Verify(bundle, fresh: false);
            var previous = ValidateBaseline(bundle, release, out var needsRepair);
            if (previous is not null || needsRepair)
            {
                var ownership = previous ?? ReadOwnedRelease(installation.Resolve("app/.pawlycat-baseline.json"))?.Release;
                var owned = (ownership?.Files ?? []).Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var item in release.Files)
                {
                    var target = installation.Resolve(item.Path);
                    if (File.Exists(target) && !owned.Contains(item.Path) &&
                        (!needsRepair || !UpdateInstallation.Matches(target, item)))
                        throw new IOException($"The installer would overwrite an unmanaged file [{item.Path}].");
                }
                if ((ownership?.RuntimeFiles is not null || needsRepair) && release.RuntimeFiles is { } incomingRuntime)
                {
                    var ownedRuntime = (ownership?.RuntimeFiles ?? []).Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var item in incomingRuntime)
                    {
                        var target = installation.Resolve(item.Path);
                        if (File.Exists(target) && !ownedRuntime.Contains(item.Path) &&
                            (!needsRepair || !UpdateInstallation.Matches(target, item.Size, item.Sha256)))
                            throw new IOException($"The installer would overwrite an unmanaged runtime file [{item.Path}].");
                    }
                }
            }
        }, installerOwnsLock: true);
    }

    private void RecordRetiredRuntime(IReadOnlyList<UpdateRuntimeFile>? previous,
        IReadOnlyList<UpdateRuntimeFile>? current, string destination)
    {
        if (previous is null || current is null)
            return;
        var currentPaths = current.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var retired = previous.Where(item => !currentPaths.Contains(item.Path) &&
            UpdateInstallation.Matches(installation.Resolve(item.Path), item.Size, item.Sha256)).ToArray();
        var retiredFolders = retired.SelectMany(item => Parents(item.Path))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(path => path.Length);
        // Setup removes these after this process exits and releases any loaded host DLLs.
        File.WriteAllLines(destination, retired.Select(item => "F" + item.Path.Replace('/', '\\'))
            .Concat(retiredFolders.Select(path => "D" + path.Replace('/', '\\'))));
    }

    private UpdateManifest? ValidateBaseline(UpdateBundle bundle, UpdateManifest release, out bool needsRepair)
    {
        if (UpdateInstallation.Read<UpdateWatermark>(installation.Highest) is { } watermark)
            ValidateWatermark(bundle, release, watermark, allowOfflineBaseline: true);
        var current = ReadOwnedRelease(installation.CurrentBundle);
        needsRepair = current is null && (File.Exists(installation.CurrentBundle) || File.Exists(installation.Runner));
        var trustedRelease = current ?? (needsRepair ? ReadOwnedRelease(installation.Resolve("app/.pawlycat-baseline.json")) : null);
        if (trustedRelease is not { } prior)
            return null;
        var keys = UpdateProtocol.Verify<UpdateKeyDirectory>(bundle.Keys, rootKey, out var keyDigest);
        UpdateProtocol.CheckSequence(keys.Sequence, keyDigest, prior.Keys.Sequence, prior.KeyDigest);
        UpdateProtocol.CheckInstalledSequence(release, ManifestDigest(bundle), prior.Release, prior.ReleaseDigest);
        return current?.Release;
    }

    public bool Uninstall(bool installerOwnsLock = false)
    {
        var completed = false;
        WithLock(() =>
        {
            WaitForApplication();
            if (UpdateInstallation.Read<UpdateJournal>(installation.Pending) is { Committed: false } pending)
                Restore(pending);
            if (ReadOwnedRelease(installation.CurrentBundle) is not { } current)
            {
                var baseline = ReadOwnedRelease(installation.Resolve("app/.pawlycat-baseline.json"));
                foreach (var item in baseline?.Release.Files ?? [])
                {
                    var path = installation.Resolve(item.Path);
                    if (UpdateInstallation.Matches(path, item))
                        File.Delete(path);
                }
                return;
            }
            var release = current.Release;
            foreach (var item in release.Files)
                File.Delete(installation.Resolve(item.Path));
            foreach (var directory in release.Files.Select(item => item.Path).SelectMany(Parents)
                         .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(item => item.Length))
            {
                var path = installation.Resolve(directory);
                if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                    Directory.Delete(path);
            }
            Cleanup();
            File.Delete(installation.CurrentBundle);
            File.Delete(installation.Highest);
            completed = true;
        }, installerOwnsLock);
        return completed;
    }

    private (UpdateManifest Release, UpdateKeyDirectory Keys, string KeyDigest, string ReleaseDigest)? ReadOwnedRelease(string path)
    {
        try
        {
            var bundle = ReadBundle(path);
            var release = UpdateProtocol.VerifyManifest(bundle.Keys, bundle.Manifest, rootKey, DateTimeOffset.UtcNow,
                out var keys, out var keyDigest, out var releaseDigest, requireFresh: false);
            return (release, keys, keyDigest, releaseDigest);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or FormatException or CryptographicException or ArgumentException)
        {
            // A damaged receipt provides no ownership evidence for uninstall or repair.
            return null;
        }
    }

    private static IEnumerable<string> Parents(string path)
    {
        while (path.LastIndexOf('/') is var index && index >= 0)
        {
            path = path[..index];
            yield return path;
        }
    }

    private void ApplyUnderLock(UpdateRequest request)
    {
        if (request.InstallationId != installation.InstallationId)
            throw new InvalidDataException("The update request belongs to another installation.");
        if (File.Exists(installation.Pending))
            throw new InvalidOperationException("Recover the interrupted update before installing another.");
        var previousBundle = ReadBundle(installation.CurrentBundle);
        var candidateBundle = ReadBundle(installation.CandidateBundle);
        var previous = Verify(previousBundle, fresh: false);
        var next = Verify(candidateBundle);
        if (UpdateInstallation.Read<UpdateWatermark>(installation.Highest) is { } watermark)
            ValidateWatermark(candidateBundle, next, watermark);
        UpdateProtocol.CheckInstalledSequence(next, ManifestDigest(candidateBundle), previous, ManifestDigest(previousBundle));
        if (!UpdateProtocol.HasCompatibleRuntime(previous, next) || next.MinUpdaterVersion > UpdateProtocol.UpdaterVersion)
            throw new InvalidDataException("The update is incompatible or attempts to roll back the installation.");
        var before = previous.Files.ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase);
        var after = next.Files.ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase);
        var operations = new List<UpdateOperation>();
        foreach (var item in next.Files)
        {
            var target = installation.Resolve(item.Path);
            if (File.Exists(target) && !before.ContainsKey(item.Path))
                throw new IOException($"The update would overwrite an unmanaged file [{item.Path}].");
            if (!UpdateInstallation.Matches(target, item))
            {
                if (!UpdateInstallation.Matches(installation.DataFile(item.Sha256), item))
                    throw new InvalidDataException($"The staged file did not pass verification [{item.Path}].");
                operations.Add(new(item.Path, File.Exists(target) ? UpdateInstallation.Hash(target) : null, item.Sha256));
            }
        }
        foreach (var item in previous.Files)
        {
            var target = installation.Resolve(item.Path);
            if (!after.ContainsKey(item.Path) && File.Exists(target))
                operations.Add(new(item.Path, UpdateInstallation.Hash(target), null));
        }

        var backupBytes = operations.Where(item => item.OriginalHash != null)
            .Sum(item => new FileInfo(installation.Resolve(item.Path)).Length);
        var largestReplacement = operations.Where(item => item.TargetHash != null)
            .Select(item => after[item.Path].Size).DefaultIfEmpty().Max();
        var disk = new DriveInfo(Path.GetPathRoot(installation.Root)!);
        if (backupBytes + largestReplacement + 2L * 1024 * 1024 > disk.AvailableFreeSpace)
            throw new IOException("There is not enough free space to back up and apply the update.");

        foreach (var item in operations.Where(item => item.OriginalHash != null))
        {
            using var file = File.Open(installation.Resolve(item.Path), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        UpdateInstallation.Write(installation.PriorBundle, previousBundle);
        foreach (var item in operations.Where(item => item.OriginalHash != null))
        {
            var path = BackupPath(item.Path);
            UpdateInstallation.CopyAtomically(installation.Resolve(item.Path), path);
            if (UpdateInstallation.Hash(path) != item.OriginalHash)
                throw new IOException($"The previous file changed while it was being backed up [{item.Path}].");
        }
        var journal = new UpdateJournal(request.Nonce, previous.Version, operations, 0, false, request.InstallationId);
        UpdateInstallation.Write(installation.Pending, journal);
        File.Delete(installation.Ready);
        Process? updatedProcess = null;
        try
        {
            foreach (var item in operations)
            {
                var target = installation.Resolve(item.Path);
                if (item.TargetHash != null)
                {
                    var staged = installation.DataFile(item.TargetHash);
                    if (!UpdateInstallation.Matches(staged, after[item.Path]))
                        throw new InvalidDataException($"The staged file changed [{item.Path}].");
                    UpdateInstallation.CopyAtomically(staged, target);
                }
                else
                {
                    File.Delete(target);
                }
                journal = journal with { AppliedCount = journal.AppliedCount + 1 };
                UpdateInstallation.Write(installation.Pending, journal);
            }
            updatedProcess = Launch("--updated-from", journal.PreviousVersion, "--update-transaction", journal.Nonce)
                ?? throw new IOException("The updated desktop process did not start.");
            AwaitReadiness(updatedProcess, journal.Nonce);
            UpdateInstallation.Write(installation.CurrentBundle, candidateBundle);
            SaveWatermark(candidateBundle, next);
            installation.SetRegisteredVersion(next.Version);
            UpdateInstallation.Write(installation.Pending, journal with { Committed = true });
        }
        catch
        {
            if (updatedProcess is { HasExited: false })
            {
                updatedProcess.Kill(entireProcessTree: true);
                updatedProcess.WaitForExit();
            }
            Restore(journal);
            Cleanup();
            throw;
        }
        finally
        {
            updatedProcess?.Dispose();
        }
        try
        {
            Cleanup();
        }
        catch (IOException error)
        {
            File.AppendAllText(installation.Resolve($"{UpdateInstallation.StateFolder}/updater.log"),
                $"{DateTimeOffset.UtcNow:O} Update committed; deferred cleanup: {error.Message}{Environment.NewLine}");
        }
    }

    private void AwaitReadiness(Process process, string nonce)
    {
        var clock = Stopwatch.StartNew();
        while (!process.HasExited && clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (UpdateInstallation.Read<string>(installation.Ready) == nonce)
                return;
            Thread.Sleep(125);
        }
        throw new IOException("The updated desktop process did not become ready.");
    }

    private void Restore(UpdateJournal journal)
    {
        if (journal.InstallationId != installation.InstallationId)
            throw new InvalidDataException("The update journal belongs to another installation.");
        var previous = ReadBundle(installation.PriorBundle);
        var prior = Verify(previous, fresh: false);
        var candidate = ReadBundle(installation.CandidateBundle);
        var next = Verify(candidate, fresh: false);
        var oldPaths = prior.Files.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newFiles = next.Files.ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var item in journal.Operations)
        {
            if (!UpdateProtocol.IsManagedPath(item.Path) ||
                (item.OriginalHash != null && (!oldPaths.Contains(item.Path) ||
                 !UpdateProtocol.IsSha256(item.OriginalHash) || UpdateInstallation.Hash(BackupPath(item.Path)) != item.OriginalHash)) ||
                (item.TargetHash != null && (!newFiles.TryGetValue(item.Path, out var file) || item.TargetHash != file.Sha256)) ||
                (item.OriginalHash == null && item.TargetHash == null))
                throw new InvalidDataException("The local recovery journal or backup is inconsistent.");
        }
        foreach (var item in journal.Operations.Reverse())
        {
            var target = installation.Resolve(item.Path);
            if (item.OriginalHash != null)
            {
                if (!File.Exists(target) || UpdateInstallation.Hash(target) != item.OriginalHash)
                    UpdateInstallation.CopyAtomically(BackupPath(item.Path), target);
            }
            else if (File.Exists(target) && UpdateInstallation.Hash(target) == item.TargetHash)
                File.Delete(target);
        }
        UpdateInstallation.Write(installation.CurrentBundle, previous);
        installation.SetRegisteredVersion(prior.Version);
    }

    private void Cleanup()
    {
        File.Delete(installation.Request);
        File.Delete(installation.Ready);
        File.Delete(installation.Pending);
        File.Delete(installation.CandidateBundle);
        File.Delete(installation.PriorBundle);
        // Transaction directories hold only updater-owned data. Never traverse a reparse point.
        RemoveDirectory(installation.Backups);
        RemoveDirectory(installation.Resolve($"{UpdateInstallation.StateFolder}/staging"));
    }

    private static void RemoveDirectory(string path)
    {
        if (!Directory.Exists(path))
            return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("An updater directory contains an unexpected link.");
            if ((attributes & FileAttributes.Directory) != 0)
                RemoveDirectory(entry);
            else
                File.Delete(entry);
        }
        Directory.Delete(path);
    }

    private Process? Launch(params string?[] arguments)
    {
        var info = installation.StartInfo(installation.Resolve("app/PawlyCAT.Desktop.exe"));
        foreach (var argument in arguments)
            if (argument != null)
                info.ArgumentList.Add(argument);
        return Process.Start(info);
    }

    private void WithLock(Action action, bool installerOwnsLock = false)
    {
        if (!installation.IsRegistered())
            throw new InvalidOperationException("Only a registered Windows installation can be updated.");
        if (installerOwnsLock)
        {
            using var expected = Mutex.OpenExisting(installation.LockName);
            if (expected.WaitOne(0))
            {
                expected.ReleaseMutex();
                throw new InvalidOperationException("The Windows installer must hold the installation lock.");
            }
            action();
            return;
        }
        using var mutex = installation.AcquireLock();
        try { action(); }
        finally { mutex.ReleaseMutex(); }
    }

    private static void WaitForParent(int pid, long? expectedStarted)
    {
        Process parent;
        try { parent = Process.GetProcessById(pid); }
        catch (ArgumentException) { return; }
        using (parent)
        {
            if ((expectedStarted is null || parent.StartTime.ToUniversalTime().Ticks == expectedStarted) &&
                !parent.WaitForExit(15_000))
                throw new IOException("PawlyCAT did not exit before the update timeout.");
        }
    }

    private void WaitForApplication()
    {
        var app = installation.Resolve("app/PawlyCAT.Desktop.exe");
        var cli = installation.Resolve("app/pawlycat.exe");
        foreach (var name in new[] { "PawlyCAT.Desktop", "pawlycat" })
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                try
                {
                    var file = process.MainModule?.FileName;
                    if ((string.Equals(file, app, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(file, cli, StringComparison.OrdinalIgnoreCase)) && !process.WaitForExit(1000))
                        throw new IOException("Another PawlyCAT process is using the installation.");
                }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
        }
    }

    private static UpdateBundle ReadBundle(string path) =>
        UpdateInstallation.Read<UpdateBundle>(path) is { Keys: not null, Manifest: not null } bundle
            ? bundle : throw new InvalidDataException("The signed update bundle is missing or incomplete.");

    private UpdateManifest Verify(UpdateBundle bundle, bool fresh = true) => UpdateProtocol.VerifyManifest(
        bundle.Keys, bundle.Manifest, rootKey, DateTimeOffset.UtcNow, out _, out _, out _, fresh);

    private string BackupPath(string path) => installation.Resolve($"{UpdateInstallation.StateFolder}/backup/{path}");

    private void SaveWatermark(UpdateBundle bundle, UpdateManifest manifest)
    {
        var keys = UpdateProtocol.Verify<UpdateKeyDirectory>(bundle.Keys, rootKey, out var keyHash);
        if (UpdateInstallation.Read<UpdateWatermark>(installation.Highest) is { } previous)
            ValidateWatermark(bundle, manifest, previous);
        UpdateInstallation.Write(installation.Highest, new UpdateWatermark(keys.Sequence, keyHash,
            manifest.ReleaseSequence, ManifestDigest(bundle), UpdateProtocol.BaselineDigest(manifest)));
    }

    private void ValidateWatermark(UpdateBundle bundle, UpdateManifest manifest, UpdateWatermark watermark, bool allowOfflineBaseline = false)
    {
        var keys = UpdateProtocol.Verify<UpdateKeyDirectory>(bundle.Keys, rootKey, out var keyHash);
        UpdateProtocol.CheckSequence(keys.Sequence, keyHash, watermark.KeySequence, watermark.KeyDigest);
        if (allowOfflineBaseline && manifest.Installer is null && manifest.ReleaseSequence == watermark.ReleaseSequence &&
            UpdateProtocol.BaselineDigest(manifest) == watermark.BaselineDigest)
            return;
        UpdateProtocol.CheckSequence(manifest.ReleaseSequence, ManifestDigest(bundle), watermark.ReleaseSequence, watermark.ReleaseDigest);
    }

    private static string ManifestDigest(UpdateBundle bundle) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Convert.FromBase64String(bundle.Manifest.Payload)));
}
