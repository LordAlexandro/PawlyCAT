using System.Diagnostics;
using PawlyCAT.Updater;

namespace PawlyCAT.Tests.Updates;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class WindowsUpdateProcessTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RunningProcessBlocksOnlyItsOwnInstallation(bool desktop)
    {
        if (!OperatingSystem.IsWindows()) return;
        var other = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "pawlycat.exe");
        var self = Environment.ProcessPath!.ToUpperInvariant();
        WindowsUpdateProcess.WaitIfUsingInstallation(Environment.ProcessId, other, other);
        Assert.Throws<IOException>(() => WindowsUpdateProcess.WaitIfUsingInstallation(
            Environment.ProcessId, desktop ? self : other, desktop ? other : self));
    }

    [Fact]
    public void ShortLivedProcessCanExitDuringOrBeforeInspection()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        for (var i = 0; i < 12; i++)
        {
            using var process = Process.Start(new ProcessStartInfo(path, "/d /c exit 0")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            })!;
            var pid = process.Id;
            WindowsUpdateProcess.WaitIfUsingInstallation(pid, path, path);
            Assert.True(process.WaitForExit(5000));
            WindowsUpdateProcess.WaitIfUsingInstallation(pid, path, path);
        }
    }
}
