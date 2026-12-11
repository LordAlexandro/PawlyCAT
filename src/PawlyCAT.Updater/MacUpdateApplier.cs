using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using PawlyCAT.Core.Updates;

namespace PawlyCAT.Updater;

[SupportedOSPlatform("macos")]
internal static class MacUpdateApplier
{
    private const int CurrentWorkingDirectory = -2;
    private const uint RenameSwap = 2;
    private const string MainExecutable = "Contents/MacOS/PawlyCAT.Desktop";
    private static readonly UnixFileMode PrivateDirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    public static async Task ApplyAsync(string app, string diskImage, string digest, int parentPid, string stage)
    {
        if (!Path.IsPathFullyQualified(app) || !Path.IsPathFullyQualified(stage) || !Path.IsPathFullyQualified(diskImage))
            throw new InvalidDataException("macOS update paths must be absolute.");

        app = Path.GetFullPath(app);
        stage = Path.GetFullPath(stage);
        diskImage = Path.GetFullPath(diskImage);
        if (!string.Equals(Path.GetDirectoryName(diskImage), stage, StringComparison.Ordinal) ||
            Path.GetExtension(diskImage) != ".dmg" ||
            File.GetUnixFileMode(stage) != PrivateDirectoryMode ||
            (File.GetAttributes(stage) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The macOS update staging directory is invalid.");

        var requestPath = Path.Combine(stage, "request.json");
        var request = UpdateInstallation.Read<MacUpdateRequest>(requestPath);
        if (request is null || request.AppBundlePath != app || !MacUpdateProtocol.IsValidBuild(request.Build))
            throw new InvalidDataException("The macOS update request does not match the installed app.");
        var acknowledgement = Path.Combine(stage, "startup-ok");
        if (File.Exists(acknowledgement) || parentPid <= 0 || parentPid == Environment.ProcessId)
            throw new InvalidDataException("The macOS update handoff is invalid.");
        var lockPath = Path.Combine(Path.GetDirectoryName(stage)!, "install.lock");
        using var writerLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            await ApplyLockedAsync(app, diskImage, digest, parentPid, stage, request.Build, acknowledgement);
        }
        catch (Exception)
        {
            try
            {
                await WaitForParentAsync(parentPid);
                if (Directory.Exists(app))
                    StartApp(app, ["--update-failed"]).Dispose();
            }
            catch (Exception error) when (error is IOException or Win32Exception or OperationCanceledException) { }
            throw;
        }
    }

    private static async Task ApplyLockedAsync(string app, string diskImage, string digest, int parentPid, string stage,
        MacUpdateBuild requestedBuild, string acknowledgement)
    {
        EnsurePawlyCATBundle(app);
        var installedBuild = ReadBuild(app);
        if (installedBuild.RuntimeId != requestedBuild.RuntimeId || !MacUpdateProtocol.IsNewer(installedBuild, requestedBuild))
            throw new InvalidDataException("The update does not advance the installed macOS build.");
        if ((File.GetAttributes(diskImage) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The update image must be a regular file.");
        using (var image = new FileStream(diskImage, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var actualHash = await SHA256.HashDataAsync(image);
            if (digest.Length != 64 || !CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(digest), actualHash))
                throw new CryptographicException("The macOS update image changed after download.");
        }

        // Prepare on the same filesystem so the two app directories can be swapped atomically.
        var work = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(app)!,
            ".pawlycat-update-" + Guid.NewGuid().ToString("N")), PrivateDirectoryMode).FullName;
        var mount = Directory.CreateDirectory(Path.Combine(stage, "mounted"), PrivateDirectoryMode).FullName;
        var candidate = Path.Combine(work, "PawlyCAT.app");
        var keepBackup = false;
        try
        {
            try
            {
                await RunAsync("/usr/bin/hdiutil", ["attach", "-readonly", "-nobrowse", "-mountpoint", mount, diskImage]);
                var source = Path.Combine(mount, "PawlyCAT.app");
                EnsurePawlyCATBundle(source);
                await RunAsync("/usr/bin/ditto", [source, candidate]);
                await RunAsync("/usr/bin/codesign", ["--verify", "--deep", "--strict", candidate]);
                if (ReadBuild(candidate) != requestedBuild)
                    throw new InvalidDataException("The update image does not contain the requested macOS build.");
            }
            finally
            {
                try { await RunAsync("/usr/bin/hdiutil", ["detach", mount]); }
                catch (Exception exception) when (exception is IOException or Win32Exception) { }
            }

            await WaitForParentAsync(parentPid);
            Swap(app, candidate);
            keepBackup = true;
            Process? launched = null;
            try
            {
                launched = StartApp(app, ["--pawlycat-mac-update-ack", acknowledgement]);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                while (!File.Exists(acknowledgement))
                {
                    if (launched.HasExited)
                        throw new IOException("The updated PawlyCAT process stopped during startup.");
                    await Task.Delay(100, timeout.Token);
                }
                if (UpdateInstallation.Read<MacUpdateBuild>(acknowledgement) != requestedBuild)
                    throw new InvalidDataException("The updated build did not acknowledge startup.");
                keepBackup = false;
            }
            catch
            {
                if (launched is { HasExited: false })
                {
                    launched.Kill();
                    await launched.WaitForExitAsync();
                }
                Swap(app, candidate);
                keepBackup = false;
                throw;
            }
            finally
            {
                launched?.Dispose();
            }
        }
        finally
        {
            if (!keepBackup)
            {
                try { Directory.Delete(work, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        try { Directory.Delete(stage, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static MacUpdateBuild ReadBuild(string app)
    {
        var build = UpdateInstallation.Read<MacUpdateBuild>(Path.Combine(app, MacUpdateProtocol.BuildResource));
        return build is not null && MacUpdateProtocol.IsValidBuild(build)
            ? build
            : throw new InvalidDataException("The macOS application build metadata is invalid.");
    }

    private static void EnsurePawlyCATBundle(string path)
    {
        if (!Path.GetExtension(path).Equals(".app", StringComparison.OrdinalIgnoreCase) ||
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
            !File.Exists(Path.Combine(path, MainExecutable)))
            throw new InvalidDataException("Expected a PawlyCAT application bundle.");

        using var reader = XmlReader.Create(Path.Combine(path, "Contents", "Info.plist"),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 128 * 1024 });
        var items = XDocument.Load(reader).Root?.Element("dict")?.Elements().ToArray() ?? [];
        var bundleId = Array.FindIndex(items, element => element.Name == "key" && element.Value == "CFBundleIdentifier");
        if (bundleId < 0 || bundleId + 1 >= items.Length || items[bundleId + 1].Value != "top.pawlycat.desktop")
            throw new InvalidDataException("The application bundle identifier is invalid.");
    }

    private static async Task WaitForParentAsync(int parentPid)
    {
        Process parent;
        try { parent = Process.GetProcessById(parentPid); }
        catch (ArgumentException) { return; }
        using (parent)
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
            await parent.WaitForExitAsync(timeout.Token);
    }

    private static async Task RunAsync(string executable, string[] arguments)
    {
        using var process = Start(executable, arguments);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            throw new IOException($"macOS update tool timed out: {Path.GetFileName(executable)}.");
        }
        if (process.ExitCode != 0)
            throw new IOException($"macOS update tool failed: {Path.GetFileName(executable)}.");
    }

    private static Process StartApp(string app, string[] arguments) =>
        Start(Path.Combine(app, MainExecutable), arguments, Path.Combine(app, "Contents", "MacOS"));

    private static Process Start(string executable, string[] arguments, string? appWorkingDirectory = null)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        if (appWorkingDirectory is not null)
        {
            start.WorkingDirectory = appWorkingDirectory;
            start.Environment.Remove("DOTNET_BUNDLE_EXTRACT_BASE_DIR");
        }
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new IOException("Could not start the macOS update process.");
    }

    private static void Swap(string app, string candidate)
    {
        if (RenameAtX(CurrentWorkingDirectory, app, CurrentWorkingDirectory, candidate, RenameSwap) != 0)
            throw new IOException("Could not atomically replace the installed PawlyCAT bundle.",
                new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "renameatx_np", SetLastError = true)]
    private static extern int RenameAtX(int fromDirectory, [MarshalAs(UnmanagedType.LPUTF8Str)] string from,
        int toDirectory, [MarshalAs(UnmanagedType.LPUTF8Str)] string to, uint flags);
}
