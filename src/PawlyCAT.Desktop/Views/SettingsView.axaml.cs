using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.Services;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Views;

public partial class SettingsView : UserControl
{
    private AccountViewModel? _cloudAccount;

    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateCloudPanel();
        Unloaded += (_, _) => DetachCloudPanel();
        DataContextChanged += (_, _) => UpdateCloudPanel();
        SettingsPages.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, SettingsPages))
                UpdateCloudPanel();
        };
    }

    private void UpdateCloudPanel()
    {
        var account = SettingsPages.SelectedIndex == 0 && TopLevel.GetTopLevel(this) is Window &&
            DataContext is SettingsViewModel model ? model.Account : null;
        if (ReferenceEquals(account, _cloudAccount))
            return;
        DetachCloudPanel();
        _cloudAccount = account;
        if (account is not null)
        {
            account.PropertyChanged += OnCloudAccountChanged;
            account.EnterCloudStoragePanel();
        }
    }

    private void DetachCloudPanel()
    {
        if (_cloudAccount is { } account)
        {
            _cloudAccount = null;
            account.PropertyChanged -= OnCloudAccountChanged;
            account.LeaveCloudStoragePanel();
        }
        ClearVaultPassphrases();
    }

    private void OnCloudAccountChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_cloudAccount is { } account && (e.PropertyName == nameof(AccountViewModel.IsOnline) && !account.IsOnline ||
            e.PropertyName == nameof(AccountViewModel.ShowsVaultPassphrase) && !account.ShowsVaultPassphrase))
            ClearVaultPassphrases();
    }

    private void ClearVaultPassphrases()
    {
        CloudVaultPassphrase.Text = null;
        CloudVaultPassphraseRepeat.Text = null;
    }

    private async void OnRefreshCloudStorage(object? sender, RoutedEventArgs e)
    {
        if (_cloudAccount is { } account)
        {
            ClearVaultPassphrases();
            await account.RefreshCloudStorageAsync();
        }
    }

    private async void OnUploadCloudWorkload(object? sender, RoutedEventArgs e)
    {
        if (_cloudAccount is { } account)
            await account.SyncWorkloadAsync(toCloud: true);
    }

    private async void OnRestoreCloudWorkload(object? sender, RoutedEventArgs e)
    {
        if (_cloudAccount is { } account)
            await account.SyncWorkloadAsync(toCloud: false);
    }

    private async void OnSubmitCloudVaultPassphrase(object? sender, RoutedEventArgs e)
    {
        if (_cloudAccount is not { CanUseCloudStorage: true } account)
            return;
        var passphrase = CloudVaultPassphrase.Text ?? string.Empty;
        var repeatPassphrase = CloudVaultPassphraseRepeat.Text;
        ClearVaultPassphrases();
        await account.SubmitVaultPassphraseAsync(passphrase, repeatPassphrase);
    }

    private async void OnUploadCloudApiVault(object? sender, RoutedEventArgs e)
    {
        if (_cloudAccount is { } account)
            await account.PushReviewedApiVaultAsync();
    }

    private void OnRequestCloudVaultRestore(object? sender, RoutedEventArgs e)
    {
        _cloudAccount?.RequestCloudVaultRestore();
        CloudVaultPassphrase.Focus();
    }

    private void OnCancelCloudVaultRestore(object? sender, RoutedEventArgs e)
    {
        ClearVaultPassphrases();
        _cloudAccount?.CancelCloudVaultRestore();
    }

    private async void OnDeleteCloudWorkload(object? sender, RoutedEventArgs e) =>
        await WithCloudAccountAsync((account, window) => account.RemoveCloudItemAsync(window, vault: false));

    private async void OnDeleteCloudApiVault(object? sender, RoutedEventArgs e) =>
        await WithCloudAccountAsync((account, window) => account.RemoveCloudItemAsync(window, vault: true));

    private async void OnSaveCloudMaxDocumentLimit(object? sender, RoutedEventArgs e)
    {
        if (_cloudAccount is { } account)
            await account.SaveCloudMaxDocumentLimitAsync();
    }

    private async void OnManageCloudDocumentPassword(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CloudStorageDocumentItemViewModel item })
            await WithCloudAccountAsync((account, window) => account.ManageCloudDocumentPasswordAsync(window, item));
    }

    private async void OnConvertCloudDocumentToLocal(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CloudStorageDocumentItemViewModel item })
            await WithCloudAccountAsync((account, window) => account.ConvertCloudDocumentToLocalAsync(window, item));
    }

    private async void OnDeleteCloudDocument(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CloudStorageDocumentItemViewModel item })
            await WithCloudAccountAsync((account, window) => account.DeleteCloudDocumentAsync(window, item));
    }

    private Task WithCloudAccountAsync(Func<AccountViewModel, Window, Task> action) =>
        TopLevel.GetTopLevel(this) is Window owner && DataContext is SettingsViewModel model
            ? action(model.Account, owner) : Task.CompletedTask;

    private static FilePickerFileType BackupType => new(Loc.T("Loc.Data.Backup")) { Patterns = ["*.pawlybackup"] };

    private async void OnOpenDataFolder(object? sender, RoutedEventArgs e) => await TryRunDataActionAsync((_, settings) =>
    {
        using var process = Process.Start(new ProcessStartInfo(settings.DataDirectory) { UseShellExecute = true });
        return Task.CompletedTask;
    });

    private async void OnBackupData(object? sender, RoutedEventArgs e) => await TryRunDataActionAsync(async (window, settings) =>
    {
        if (!await DesktopPrivacyDialog.ShowAsync(window, Loc.T("Loc.Data.Backup"),
                Loc.T("Loc.Data.BackupPrompt"), Loc.T("Loc.Data.Continue")))
            return;

        var output = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.T("Loc.Data.Backup"),
            SuggestedFileName = $"PawlyCAT-{DateTime.Now:yyyyMMdd-HHmm}.pawlybackup",
            DefaultExtension = "pawlybackup",
            FileTypeChoices = [BackupType],
            ShowOverwritePrompt = true
        });
        if (output?.TryGetLocalPath() is not { } destination)
            return;

        await settings.FlushPendingSavesAsync();
        var snapshot = settings.GetPortableSettings();
        LocalDataStatus.Text = Loc.T("Loc.Data.Busy");
        await Task.Run(() => new DesktopDataBackup(settings.DataDirectory).Write(destination, snapshot));
        LocalDataStatus.Text = Loc.T("Loc.Data.BackupDone");
    });

    private async void OnRestoreData(object? sender, RoutedEventArgs e) => await TryRunDataActionAsync(async (window, settings) =>
    {
        var selected = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("Loc.Data.Restore"),
            FileTypeFilter = [BackupType]
        });
        if (selected.FirstOrDefault()?.TryGetLocalPath() is not { } source ||
            !await DesktopPrivacyDialog.ShowAsync(window, Loc.T("Loc.Data.Restore"),
                Loc.T("Loc.Data.RestorePrompt"), Loc.T("Loc.Data.Continue")))
            return;

        LocalDataStatus.Text = Loc.T("Loc.Data.Busy");
        await Task.Run(() => new DesktopDataBackup(settings.DataDirectory).StageRestore(source));
        LocalDataStatus.Text = Loc.T("Loc.Data.RestoreReady");
    });

    private async void OnReviewDiagnostics(object? sender, RoutedEventArgs e) => await TryRunDataActionAsync(async (window, _) =>
    {
        var report = JsonSerializer.Serialize(new
        {
            schema = 1,
            appVersion = (DataContext as SettingsViewModel)?.Updates.CurrentVersion ?? typeof(SettingsView).Assembly.GetName().Version?.ToString(),
            operatingSystem = Environment.OSVersion.Version.ToString(),
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            runtimeVersion = Environment.Version.ToString()
        }, new JsonSerializerOptions { WriteIndented = true });
        if (!await DesktopPrivacyDialog.ShowAsync(window, Loc.T("Loc.Data.Diagnostics"),
                Loc.T("Loc.Data.DiagnosticsPrompt"), Loc.T("Loc.Data.SaveDiagnostics"), report))
            return;

        var output = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.T("Loc.Data.SaveDiagnostics"),
            SuggestedFileName = "PawlyCAT-diagnostics.json",
            DefaultExtension = "json",
            ShowOverwritePrompt = true
        });
        if (output?.TryGetLocalPath() is { } destination)
        {
            await File.WriteAllTextAsync(destination, report);
            LocalDataStatus.Text = Loc.T("Loc.Data.DiagnosticsDone");
        }
    });

    private async Task TryRunDataActionAsync(Func<Window, DesktopSettingsService, Task> action)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || DataContext is not SettingsViewModel model)
            return;
        LocalDataActions.IsEnabled = false;
        LocalDataStatus.Text = null;
        try
        {
            await action(owner, model.DataSettings);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
            Microsoft.Data.Sqlite.SqliteException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            LocalDataStatus.Text = Loc.T("Loc.Data.ActionFailed");
        }
        finally
        {
            LocalDataActions.IsEnabled = true;
        }
    }

    private void OnViewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not SettingsViewModel vm)
            return;

        if (vm.FormatModal.IsOpen)
        {
            vm.FormatModal.Cancel();
            e.Handled = true;
        }
    }
}
