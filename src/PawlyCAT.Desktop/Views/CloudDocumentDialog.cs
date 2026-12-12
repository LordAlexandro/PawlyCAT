using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PawlyCAT.Core.Accounts;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.Views;

internal sealed record CloudMoveToCloudDialogResult(bool Confirmed, string? SecondaryPassword);
internal sealed record CloudPasswordChangeDialogResult(bool Confirmed, string? CurrentPassword, string? NewPassword);

internal static class CloudDocumentDialog
{
    public static async Task<string?> ShowUnlockAsync(Window owner, string documentName, string? errorText = null)
    {
        var passwordBox = CreatePasswordBox(Loc.T("Loc.CloudDocs.PasswordPlaceholder"));
        var errorLabel = CreateErrorLabel(errorText);

        var cancel = CreateGhostButton(Loc.T("Loc.Common.Cancel"), isCancel: true);
        var confirm = CreatePrimaryButton(Loc.T("Loc.CloudDocs.UnlockAction"), isDefault: true);

        var panel = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(22),
            Children =
            {
                new TextBlock
                {
                    Text = documentName,
                    FontSize = 14,
                    FontWeight = FontWeight.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                },
                passwordBox,
                errorLabel,
                CreateActionRow(cancel, confirm)
            }
        };

        var dialog = CreateDialogWindow(Loc.T("Loc.CloudDocs.UnlockTitle"), 420, panel);
        dialog.Opened += (_, _) => passwordBox.Focus();
        cancel.Click += (_, _) =>
        {
            passwordBox.Text = null;
            dialog.Close(null);
        };
        confirm.Click += (_, _) =>
        {
            var password = passwordBox.Text ?? string.Empty;
            if (!CloudDocumentCrypto.IsValidPassword(password))
            {
                ShowError(errorLabel, Loc.T("Loc.CloudDocs.PasswordRuleError"));
                passwordBox.Focus();
                return;
            }

            passwordBox.Text = null;
            dialog.Close(password);
        };

        return await dialog.ShowDialog<string?>(owner);
    }

    public static async Task<CloudMoveToCloudDialogResult> ShowConvertToCloudAsync(Window owner, string documentName)
    {
        var enablePassword = new CheckBox
        {
            Content = Loc.T("Loc.CloudDocs.EnableSecondaryPassword"),
            IsChecked = false
        };
        var passwordBox = CreatePasswordBox(Loc.T("Loc.CloudDocs.PasswordPlaceholder"));
        var repeatBox = CreatePasswordBox(Loc.T("Loc.CloudDocs.RepeatPasswordPlaceholder"));
        var passwordFields = new StackPanel
        {
            Spacing = 8,
            IsVisible = false,
            Children = { passwordBox, repeatBox }
        };
        var errorLabel = CreateErrorLabel(null);

        enablePassword.IsCheckedChanged += (_, _) =>
        {
            var show = enablePassword.IsChecked == true;
            passwordFields.IsVisible = show;
            if (!show)
            {
                passwordBox.Text = null;
                repeatBox.Text = null;
                ShowError(errorLabel, null);
            }
            else
            {
                passwordBox.Focus();
            }
        };

        var cancel = CreateGhostButton(Loc.T("Loc.Common.Cancel"), isCancel: true);
        var confirm = CreatePrimaryButton(Loc.T("Loc.CloudDocs.MoveToCloudConfirm"), isDefault: true);

        var panel = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(22),
            Children =
            {
                new TextBlock
                {
                    Text = documentName,
                    FontSize = 14,
                    FontWeight = FontWeight.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                },
                enablePassword,
                passwordFields,
                errorLabel,
                CreateActionRow(cancel, confirm)
            }
        };

        var dialog = CreateDialogWindow(Loc.T("Loc.CloudDocs.MoveToCloudTitle"), 430, panel);
        cancel.Click += (_, _) =>
        {
            passwordBox.Text = null;
            repeatBox.Text = null;
            dialog.Close(new CloudMoveToCloudDialogResult(false, null));
        };
        confirm.Click += (_, _) =>
        {
            if (enablePassword.IsChecked != true)
            {
                passwordBox.Text = null;
                repeatBox.Text = null;
                dialog.Close(new CloudMoveToCloudDialogResult(true, null));
                return;
            }

            var password = passwordBox.Text ?? string.Empty;
            var repeat = repeatBox.Text ?? string.Empty;
            if (!CloudDocumentCrypto.IsValidPassword(password))
            {
                ShowError(errorLabel, Loc.T("Loc.CloudDocs.PasswordRuleError"));
                passwordBox.Focus();
                return;
            }

            if (!string.Equals(password, repeat, StringComparison.Ordinal))
            {
                ShowError(errorLabel, Loc.T("Loc.CloudDocs.PasswordMismatchError"));
                repeatBox.Focus();
                return;
            }

            passwordBox.Text = null;
            repeatBox.Text = null;
            dialog.Close(new CloudMoveToCloudDialogResult(true, password));
        };

        return await dialog.ShowDialog<CloudMoveToCloudDialogResult?>(owner)
            ?? new CloudMoveToCloudDialogResult(false, null);
    }

    public static async Task<CloudPasswordChangeDialogResult> ShowManagePasswordAsync(
        Window owner,
        string documentName,
        bool isCurrentlyEncrypted,
        string? errorText = null)
    {
        var currentBox = CreatePasswordBox(Loc.T("Loc.CloudDocs.CurrentPasswordPlaceholder"));
        currentBox.IsVisible = isCurrentlyEncrypted;

        var newBox = CreatePasswordBox(Loc.T(isCurrentlyEncrypted
            ? "Loc.CloudDocs.NewPasswordOptionalPlaceholder"
            : "Loc.CloudDocs.NewPasswordPlaceholder"));
        var repeatBox = CreatePasswordBox(Loc.T("Loc.CloudDocs.RepeatPasswordPlaceholder"));
        var errorLabel = CreateErrorLabel(errorText);

        var statusBadge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(7, 2),
            CornerRadius = new CornerRadius(2),
            BorderThickness = new Thickness(1)
        };
        statusBadge.Classes.Add("pawly-subtle-pill");
        statusBadge.Child = new TextBlock
        {
            Text = Loc.T(isCurrentlyEncrypted ? "Loc.CloudDocs.BadgeLocked" : "Loc.CloudDocs.BadgeUnlocked"),
            FontSize = 11
        };

        var cancel = CreateGhostButton(Loc.T("Loc.Common.Cancel"), isCancel: true);
        var confirm = CreatePrimaryButton(Loc.T("Loc.CloudDocs.SavePasswordAction"), isDefault: true);

        var panel = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(22),
            Children =
            {
                new TextBlock
                {
                    Text = documentName,
                    FontSize = 14,
                    FontWeight = FontWeight.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                },
                statusBadge,
                currentBox,
                newBox,
                repeatBox,
                errorLabel,
                CreateActionRow(cancel, confirm)
            }
        };

        var dialog = CreateDialogWindow(Loc.T("Loc.CloudDocs.ManagePasswordTitle"), 430, panel);
        dialog.Opened += (_, _) =>
        {
            if (isCurrentlyEncrypted)
                currentBox.Focus();
            else
                newBox.Focus();
        };

        cancel.Click += (_, _) =>
        {
            currentBox.Text = null;
            newBox.Text = null;
            repeatBox.Text = null;
            dialog.Close(new CloudPasswordChangeDialogResult(false, null, null));
        };

        confirm.Click += (_, _) =>
        {
            string? currentPassword = null;
            if (isCurrentlyEncrypted)
            {
                currentPassword = currentBox.Text ?? string.Empty;
                if (!CloudDocumentCrypto.IsValidPassword(currentPassword))
                {
                    ShowError(errorLabel, Loc.T("Loc.CloudDocs.CurrentPasswordRequired"));
                    currentBox.Focus();
                    return;
                }
            }

            var newPassword = newBox.Text ?? string.Empty;
            var repeatPassword = repeatBox.Text ?? string.Empty;

            if (!isCurrentlyEncrypted && string.IsNullOrEmpty(newPassword))
            {
                ShowError(errorLabel, Loc.T("Loc.CloudDocs.PasswordRuleError"));
                newBox.Focus();
                return;
            }

            if (!string.IsNullOrEmpty(newPassword))
            {
                if (!CloudDocumentCrypto.IsValidPassword(newPassword))
                {
                    ShowError(errorLabel, Loc.T("Loc.CloudDocs.PasswordRuleError"));
                    newBox.Focus();
                    return;
                }

                if (!string.Equals(newPassword, repeatPassword, StringComparison.Ordinal))
                {
                    ShowError(errorLabel, Loc.T("Loc.CloudDocs.PasswordMismatchError"));
                    repeatBox.Focus();
                    return;
                }
            }

            currentBox.Text = null;
            newBox.Text = null;
            repeatBox.Text = null;
            dialog.Close(new CloudPasswordChangeDialogResult(
                true,
                currentPassword,
                string.IsNullOrEmpty(newPassword) ? null : newPassword));
        };

        return await dialog.ShowDialog<CloudPasswordChangeDialogResult?>(owner)
            ?? new CloudPasswordChangeDialogResult(false, null, null);
    }

    private static TextBox CreatePasswordBox(string watermark) => new()
    {
        PasswordChar = '•',
        MaxLength = 512,
        IsUndoEnabled = false,
        Watermark = watermark
    };

    private static TextBlock CreateErrorLabel(string? errorText)
    {
        var label = new TextBlock
        {
            Text = errorText ?? string.Empty,
            IsVisible = !string.IsNullOrWhiteSpace(errorText),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        label.Classes.Add("account-feedback");
        label.Classes.Add("error");
        if (Application.Current?.TryFindResource("PawlyDangerBrush", out var brush) == true && brush is IBrush danger)
            label.Foreground = danger;
        return label;
    }

    private static void ShowError(TextBlock label, string? message)
    {
        label.Text = message ?? string.Empty;
        label.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    private static Button CreateGhostButton(string text, bool isCancel = false)
    {
        var button = new Button { Content = text, IsCancel = isCancel };
        button.Classes.Add("pawly-ghost");
        return button;
    }

    private static Button CreatePrimaryButton(string text, bool isDefault = false)
    {
        var button = new Button { Content = text, IsDefault = isDefault };
        button.Classes.Add("pawly-primary");
        return button;
    }

    private static StackPanel CreateActionRow(params Control[] buttons)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 4, 0, 0)
        };
        foreach (var button in buttons)
            row.Children.Add(button);
        return row;
    }

    private static Window CreateDialogWindow(string title, double width, Control content) => new()
    {
        Title = title,
        Width = width,
        MaxHeight = 540,
        SizeToContent = SizeToContent.Height,
        CanResize = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Content = content
    };
}
