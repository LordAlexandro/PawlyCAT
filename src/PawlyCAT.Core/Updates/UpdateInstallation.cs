using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace PawlyCAT.Core.Updates;

public sealed record UpdateBundle(SignedUpdate Keys, SignedUpdate Manifest);
public sealed record UpdateWatermark(long KeySequence, string KeyDigest, long ReleaseSequence, string ReleaseDigest, string? BaselineDigest = null);
public sealed record UpdateRequest(int ParentPid, long ParentStartedUtcTicks, string Nonce, bool AllowLoopbackHttp, string? InstallationId = null);
public sealed record UpdateOperation(string Path, string? OriginalHash, string? TargetHash);
public sealed record UpdateJournal(string Nonce, string PreviousVersion, IReadOnlyList<UpdateOperation> Operations,
    int AppliedCount, bool Committed, string? InstallationId = null);

public sealed class UpdateInstallation
{
    public const string StateFolder = ".pawlycat-update";
    public const string LegacyLockName = @"Local\PawlyCAT.Installation.v1";
    public static string RegistryKey => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PawlyCAT" +
        (Guid.TryParseExact(UpdateConfiguration.VerificationInstance, "N", out var instance) ? "." + instance.ToString("N") : "");
    private static readonly string[] RunnerFiles =
    [
        "PawlyCAT.Updater.exe", "PawlyCAT.Updater.dll",
        "PawlyCAT.Updater.deps.json", "PawlyCAT.Updater.runtimeconfig.json"
    ];

    public UpdateInstallation(string root) => Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    public string Root { get; }
    public string VersionFile => Resolve("app/version.json");
    public string State => Resolve(StateFolder);
    public string CurrentBundle => Resolve($"{StateFolder}/installed.json");
    public string CandidateBundle => Resolve($"{StateFolder}/candidate.json");
    public string Highest => Resolve($"{StateFolder}/highest.json");
    public string Pending => Resolve($"{StateFolder}/pending.json");
    public string Request => Resolve($"{StateFolder}/request.json");
    public string Backups => Resolve($"{StateFolder}/backup");
    public string PriorBundle => Resolve($"{StateFolder}/previous.json");
    public string Ready => Resolve($"{StateFolder}/ready");
    public string Runner => Resolve($"{StateFolder}/runner/PawlyCAT.Updater.exe");
    public string? InstallationId => OperatingSystem.IsWindows() ? ReadInstallationId() : null;
    public string LockName => InstallationId is { } id ? $"{LegacyLockName}.{id}" : LegacyLockName;

    public string Resolve(string relative)
    {
        if (relative.Contains('\\') || relative.Split('/').Any(part => part is "" or "." or ".."))
            throw new InvalidDataException("Invalid update filesystem path.");
        var fullPath = Path.GetFullPath(relative.Replace('/', Path.DirectorySeparatorChar), Root);
        if (!fullPath.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Update path escapes its installation.");
        // Check all existing ancestors. Missing files are expected during install and rollback.
        for (var path = fullPath; path != null; path = Path.GetDirectoryName(path))
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("An update path crosses a reparse point.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return fullPath;
    }

    public bool IsRegistered() => OperatingSystem.IsWindows() && IsRegisteredOnWindows();

    [SupportedOSPlatform("windows")]
    private bool IsRegisteredOnWindows()
    {
        using var entry = OpenRegistration();
        return entry is not null;
    }

    [SupportedOSPlatform("windows")]
    private string? ReadInstallationId()
    {
        using var entry = OpenRegistration();
        return entry?.GetValue("InstallId") is string { Length: 38 } id && Guid.TryParseExact(id, "B", out var value) && value != Guid.Empty
            ? id : null;
    }

    [SupportedOSPlatform("windows")]
    private RegistryKey? OpenRegistration(bool writable = false)
    {
        var entry = Registry.CurrentUser.OpenSubKey(RegistryKey, writable);
        if (entry?.GetValue("InstallLocation") is string folder && Path.IsPathFullyQualified(folder) &&
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).Equals(Root, StringComparison.OrdinalIgnoreCase))
            return entry;
        entry?.Dispose();
        return null;
    }

    [SupportedOSPlatform("windows")]
    public void SetRegisteredVersion(string version)
    {
        using var entry = OpenRegistration(writable: true)
            ?? throw new InvalidOperationException("The update installation is not registered or writable.");
        entry.SetValue("DisplayVersion", version);
    }

    public Mutex AcquireLock()
    {
        var name = LockName;
        var mutex = new Mutex(false, name);
        bool acquired;
        try
        {
            acquired = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
        }
        if (acquired && name == LockName)
            return mutex;
        if (acquired)
            mutex.ReleaseMutex();
        mutex.Dispose();
        throw new IOException("Another PawlyCAT update is in progress.");
    }

    public ProcessStartInfo StartInfo(string executable)
    {
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Root, UseShellExecute = false, CreateNoWindow = true
        };
        info.Environment["DOTNET_ROOT"] = Resolve("runtime");
        info.Environment["DOTNET_ROOT_X64"] = info.Environment["DOTNET_ROOT"];
        info.Environment["DOTNET_MULTILEVEL_LOOKUP"] = "0";
        return info;
    }

    public void CopyRunner()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Runner)!);
        foreach (var name in RunnerFiles)
            CopyAtomically(Resolve($"app/{name}"), Resolve($"{StateFolder}/runner/{name}"));
    }

    public string DataFile(string digest)
    {
        if (!UpdateProtocol.IsSha256(digest))
            throw new InvalidDataException("Invalid update content identifier.");
        return Resolve($"{StateFolder}/staging/{digest}");
    }

    public static T? Read<T>(string file) where T : class =>
        File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(file), UpdateProtocol.Json) : null;

    public static void Write<T>(string file, T value) =>
        WriteAtomically(file, output => JsonSerializer.Serialize(output, value, UpdateProtocol.Json));

    public static void CopyAtomically(string source, string destination) =>
        WriteAtomically(destination, output =>
        {
            using var input = File.OpenRead(source);
            input.CopyTo(output);
        });

    public static void WriteAtomically(string destination, Action<FileStream> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(output);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public static string Hash(string file)
    {
        using var source = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(source));
    }

    public static bool Matches(string file, UpdateFile item) =>
        Matches(file, item.Size, item.Sha256);

    public static bool Matches(string file, long size, string hash) =>
        File.Exists(file) && new FileInfo(file).Length == size && Hash(file) == hash;
}
