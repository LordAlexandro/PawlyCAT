using System.Runtime.InteropServices;
using PawlyCAT.Core.Updates;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Services;

internal static class DesktopUpdateStartup
{
    internal static IDesktopUpdateService? CreateService(string dataDirectory)
    {
        if (OperatingSystem.IsMacOS())
            return MacUpdateService.TryCreate(AppContext.BaseDirectory, dataDirectory,
                UpdateConfiguration.FeedBaseUrl, UpdateConfiguration.TrustedRootKey);

        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return null;

        var root = UpdateConfiguration.ResolveInstallRoot(AppContext.BaseDirectory);
        if (root is null)
            return null;

        var feedUrl = UpdateConfiguration.FeedBaseUrl;
        var trustedRootKey = UpdateConfiguration.TrustedRootKey;
        var allowLoopback = false;
#if DEBUG
        if (string.IsNullOrWhiteSpace(feedUrl) && string.IsNullOrWhiteSpace(trustedRootKey))
        {
            feedUrl = Environment.GetEnvironmentVariable("PAWLYCAT_UPDATE_FEED");
            trustedRootKey = Environment.GetEnvironmentVariable("PAWLYCAT_UPDATE_ROOT_KEY");
            allowLoopback = true;
        }
#endif
        return new UpdateService(root, dataDirectory, feedUrl, trustedRootKey, allowLoopback);
    }

    internal static async Task OnWindowReadyAsync(string[] args, UpdateViewModel updates)
    {
        if (OperatingSystem.IsMacOS())
        {
            if (Array.IndexOf(args, "--update-failed") >= 0)
                AppToastService.Instance.ShowWarning(Loc.T("Loc.Update.RolledBack"));
            else if (updates.AcknowledgeMacLaunch(args) && updates.CurrentVersion is { } version)
                AppToastService.Instance.ShowSuccess(Loc.F("Loc.Update.Applied", version));
            return;
        }

        var root = UpdateConfiguration.ResolveInstallRoot(AppContext.BaseDirectory);
        if (root is null)
            return;

        var index = Array.IndexOf(args, "--updated-from");
        if (Array.IndexOf(args, "--update-failed") >= 0)
        {
            AppToastService.Instance.ShowWarning(Loc.T("Loc.Update.RolledBack"));
            return;
        }

        try
        {
            if (!UpdateService.AcknowledgePendingLaunch(root, args) || index < 0 || index == args.Length - 1)
                return;

            var pending = new UpdateInstallation(root).Pending;
            for (var attempt = 0; attempt < 200; attempt++)
            {
                if (!File.Exists(pending))
                {
                    AppToastService.Instance.ShowSuccess(Loc.F("Loc.Update.Applied", UpdateProtocol.FormatDisplayVersion(args[index + 1])));
                    return;
                }

                await Task.Delay(150);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidDataException or System.Text.Json.JsonException)
        {
            // A failed readiness acknowledgement leaves recovery to the updater.
        }
    }
}
