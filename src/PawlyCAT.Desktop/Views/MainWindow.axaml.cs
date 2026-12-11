using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.Services;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Views;

public partial class MainWindow : Window
{
    private bool _initialized;
    private bool _preparingUpdate;
    private bool _restartForUpdate;
    internal string[] StartupArguments { get; init; } = [];

    public MainWindow()
    {
        InitializeComponent();
        UpdateThemeIcons();
        ActualThemeVariantChanged += (_, _) => UpdateThemeIcons();
        Activated += (_, _) =>
        {
            if (_initialized && DataContext is MainWindowViewModel viewModel)
                _ = viewModel.Settings.Account.RefreshProfileIfDueAsync();
        };
    }

    private void UpdateThemeIcons()
    {
        var isDark = ActualThemeVariant == ThemeVariant.Dark;
        var iconKey = isDark ? "PawlyIconTheme" : "PawlyIconSun";
        if (Application.Current?.TryFindResource(iconKey, out var res) == true && res is Geometry geo)
        {
            if (TopThemeIcon is not null)
                TopThemeIcon.Data = geo;
            if (SidebarThemeIcon is not null)
                SidebarThemeIcon.Data = geo;
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            var box = PiGlobalSearchTextBox;
            box.Focus();
            box.SelectAll();
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_preparingUpdate && !_restartForUpdate)
        {
            e.Cancel = true;
            return;
        }

        if (DataContext is MainWindowViewModel viewModel
            && viewModel.TryBlockClosingForPendingHiddenDraft())
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);

        if (_restartForUpdate && !e.Cancel && DataContext is MainWindowViewModel updateViewModel)
        {
            e.Cancel = !updateViewModel.Settings.Updates.StartApply();
            if (!e.Cancel && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        }
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (_initialized)
        {
            return;
        }

        _initialized = true;
        if (DataContext is MainWindowViewModel viewModel)
        {
            var updates = viewModel.Settings.Updates;
            var account = viewModel.Settings.Account;
            updates.RestartRequested += OnUpdateRestartRequested;
            var accountRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            accountRefreshTimer.Tick += (_, _) => _ = account.RefreshProfileIfDueAsync();
            accountRefreshTimer.Start();
            Closed += (_, _) =>
            {
                accountRefreshTimer.Stop();
                updates.RestartRequested -= OnUpdateRestartRequested;
            };
            _ = account.RestoreAsync();
            try
            {
                await viewModel.InitializeAsync();
                _ = Dispatcher.UIThread.InvokeAsync(
                    () => DesktopUpdateStartup.OnWindowReadyAsync(StartupArguments, updates), DispatcherPriority.Background);
                _ = updates.ScheduleInitialCheckAsync();
            }
            catch (Exception ex)
            {
                viewModel.Home.BannerErrorMessage = Loc.F("Loc.Shell.InitFailedFormat", ex.Message);
            }
        }
    }

    private async void OnUpdateRestartRequested()
    {
        if (_preparingUpdate || DataContext is not MainWindowViewModel viewModel)
            return;

        _preparingUpdate = true;
        try
        {
            if (!await viewModel.PrepareUpdateRestartAsync())
            {
                viewModel.Settings.Updates.ShowSaveFailed();
                return;
            }

            _restartForUpdate = true;
            Close();
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            viewModel.Settings.Updates.ShowSaveFailed();
        }
        finally
        {
            _restartForUpdate = false;
            _preparingUpdate = false;
        }
    }
}
