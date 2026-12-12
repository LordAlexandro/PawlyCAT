using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;

namespace PawlyCAT.Desktop.ViewModels;

internal static class DesktopStorageHelper
{
    public static Window? GetActiveWindow()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return null;
        }

        return desktop.Windows.FirstOrDefault(w => w.IsActive) ?? desktop.MainWindow;
    }

    public static IStorageProvider? GetActiveStorageProvider()
        => GetActiveWindow()?.StorageProvider;
}
