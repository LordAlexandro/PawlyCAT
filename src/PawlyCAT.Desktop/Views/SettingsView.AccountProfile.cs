using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Views;

public partial class SettingsView
{
    private async void OnChooseAccountAvatar(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel model || TopLevel.GetTopLevel(this) is not { } window)
            return;

        var account = model.Account;
        var revision = account.ProfileEditorRevision;
        try
        {
            var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.T("Loc.Account.ChooseAvatar"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(Loc.T("Loc.Account.AvatarFiles"))
                {
                    Patterns = ["*.jpg", "*.jpeg", "*.png", "*.webp"]
                }]
            });
            if (files.FirstOrDefault() is not { } file)
                return;

            using (file)
            await using (var stream = await file.OpenReadAsync())
                await account.ChooseProfileAvatarAsync(stream, revision);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            account.ReportAvatarPickerFailure(revision);
        }
    }
}
