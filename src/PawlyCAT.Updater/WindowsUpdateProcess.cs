using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace PawlyCAT.Updater;

[SupportedOSPlatform("windows")]
internal static class WindowsUpdateProcess
{
    private const uint QueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x100000;
    private const int InvalidParameter = 87;
    private const uint WaitTimeout = 258;

    public static void WaitIfUsingInstallation(int pid, string app, string cli)
    {
        // MainModule enumerates the target's loader data, which can disappear during shutdown.
        // Query and wait on one kernel handle so a recycled PID cannot change the target.
        using var handle = OpenProcess(QueryLimitedInformation | Synchronize, false, pid);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            if (error == InvalidParameter && pid > 0)
                return; // The process exited after the snapshot.
            throw new Win32Exception(error);
        }
        if (Exited(handle, 0))
            return;

        var path = new char[32768];
        var length = path.Length;
        if (!QueryFullProcessImageNameW(handle, 0, path, ref length))
        {
            var error = Marshal.GetLastWin32Error();
            if (Exited(handle, 1000))
                return;
            throw new Win32Exception(error);
        }
        var file = path.AsSpan(0, length);
        if ((file.Equals(app, StringComparison.OrdinalIgnoreCase) ||
             file.Equals(cli, StringComparison.OrdinalIgnoreCase)) && !Exited(handle, 1000))
            throw new IOException("Another PawlyCAT process is using the installation.");
    }

    private static bool Exited(SafeProcessHandle handle, uint milliseconds) =>
        WaitForSingleObject(handle, milliseconds) switch
        {
            0 => true,
            WaitTimeout => false,
            _ => throw new Win32Exception(Marshal.GetLastWin32Error())
        };

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int pid);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags,
        [Out] char[] path, ref int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
}
