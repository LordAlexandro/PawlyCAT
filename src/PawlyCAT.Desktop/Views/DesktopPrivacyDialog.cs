using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.Views;

internal static class DesktopPrivacyDialog
{
    public static Task<bool> ShowAsync(Window owner, string title, string message, string action, string? preview = null)
    {
        var dismiss = new Button { Content = Loc.T("Loc.Data.Close"), IsCancel = true };
        var approve = new Button { Content = action };
        var panel = new StackPanel
        {
            Spacing = 14,
            Margin = new Thickness(24),
            Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap } }
        };
        if (preview is not null)
            panel.Children.Add(new TextBox { Text = preview, IsReadOnly = true, AcceptsReturn = true, MinHeight = 100 });
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { dismiss, approve }
        });

        var dialog = new Window
        {
            Title = title,
            Width = 530,
            MaxHeight = 600,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = panel }
        };
        dismiss.Click += (_, _) => dialog.Close(false);
        approve.Click += (_, _) => dialog.Close(true);
        return dialog.ShowDialog<bool>(owner);
    }
}
