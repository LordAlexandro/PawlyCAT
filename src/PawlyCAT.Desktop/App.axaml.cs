using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using PawlyCAT.Core;
using PawlyCAT.Core.Ipc;
using PawlyCAT.Core.Storage;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.Skins;
using PawlyCAT.Desktop.Services;
using PawlyCAT.Desktop.ViewModels;
using PawlyCAT.Desktop.Views;

namespace PawlyCAT.Desktop;

public partial class App : Application
{
    private PawlyCATRuntime? _runtime;
    private AgentRuntimeService? _agentRuntimeService;
    private AgentIpcServer? _agentIpcServer;
    private MainWindowViewModel? _mainViewModel;
    private MainWindow? _mainWindow;
    private IClassicDesktopStyleApplicationLifetime? _desktopLifetime;
    private WorkspaceWindow? _watchedApprovalStandaloneWindow;
    private IDisposable? _dataLease;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        SkinIcons.PopulateIcons(Resources);
    }

    internal static string ResolveDatabasePath()
    {
        var dataDirectory = Environment.GetEnvironmentVariable("PAWLYCAT_DATA_DIRECTORY");
        if (string.IsNullOrWhiteSpace(dataDirectory) && DesktopAccountSessionStore.LocalVerificationInstance is { } instance)
            dataDirectory = Path.Combine(Path.GetDirectoryName(PawlyCATRuntime.DefaultDatabasePath)!, "cloud-verification", instance);
        return string.IsNullOrWhiteSpace(dataDirectory)
            ? PawlyCATRuntime.DefaultDatabasePath
            : Path.GetFullPath(Path.Combine(dataDirectory, "pawlycat.db"));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktopLifetime = desktop;
            var databasePath = ResolveDatabasePath();
            var restore = new DesktopDataBackup(Path.GetDirectoryName(databasePath)!);
            bool restoreRolledBack;
            try
            {
                restoreRolledBack = restore.ApplyStartupRestore();
                _dataLease = DataMaintenanceLease.Acquire(databasePath);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or
                System.Text.Json.JsonException or Microsoft.Data.Sqlite.SqliteException)
            {
                LocalizationService.Instance.Initialize(databasePath, LocalizationService.NormalizeLanguageCode(
                    System.Globalization.CultureInfo.CurrentUICulture.Name));
                desktop.MainWindow = new Window
                {
                    Title = "PawlyCAT",
                    Width = 500,
                    Height = 175,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    Content = new TextBlock
                    {
                        Margin = new Thickness(22),
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                        Text = Loc.T("Loc.Data.StartupBlocked")
                    }
                };
                base.OnFrameworkInitializationCompleted();
                return;
            }
            _runtime = new PawlyCATRuntime(databasePath);
            var settingsService = new DesktopSettingsService(_runtime.DatabasePath);
            _agentRuntimeService = new AgentRuntimeService(_runtime, settingsService);
            _agentIpcServer = AgentIpcServer.Start(_runtime, _agentRuntimeService.RequestWriteApprovalAsync);
            _agentRuntimeService.PendingWriteApprovalChanged += OnPendingWriteApprovalChanged;

            LocalizationService.Instance.Initialize(_runtime.DatabasePath, settingsService.UiLanguage);

            _mainViewModel = new MainWindowViewModel(_runtime, settingsService);
            _mainViewModel.OpenProjectTabs.CollectionChanged += OnOpenProjectTabsChanged;

            _mainWindow = new MainWindow
            {
                DataContext = _mainViewModel,
                StartupArguments = desktop.Args ?? []
            };
            _mainWindow.Closed += OnMainWindowClosed;
            if (restoreRolledBack)
            {
                _mainWindow.Opened += async (sender, _) => await DesktopPrivacyDialog.ShowAsync((Window)sender!,
                    Loc.T("Loc.Data.Title"), Loc.T("Loc.Data.RestoreRolledBack"), Loc.T("Loc.Data.Okay"));
            }
            desktop.MainWindow = _mainWindow;

            desktop.ShutdownRequested += OnDesktopShutdownRequested;
            desktop.Exit += OnDesktopExit;
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void OnOpenProjectTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var agentRuntime = _agentRuntimeService;
        if (agentRuntime is null)
            return;

        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            agentRuntime.DenyPendingWriteApproval(AgentWriteApprovalOutcome.DeniedWindowClosed);
            return;
        }

        if (e.OldItems is null)
            return;

        foreach (var item in e.OldItems)
        {
            if (item is OpenProjectTabViewModel closedTab)
                agentRuntime.NotifyWorkspaceClosed(closedTab.Workspace);
        }
    }

    private void OnPendingWriteApprovalChanged(object? sender, AgentWriteApprovalRequest? request)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (request is null)
            {
                DetachApprovalStandaloneWindowWatch();
                return;
            }

            var agentRuntime = _agentRuntimeService;
            var mainViewModel = _mainViewModel;
            if (agentRuntime is null || mainViewModel is null)
                return;

            // Only act if this exact approval request is still pending.
            if (!agentRuntime.TryGetPendingApprovalOwnerWorkspace(request.RequestId, out var ownerWorkspace))
                return;

            // Global PawlyAgent / global IPC approval: switch main window to GlobalAgentChat and activate.
            if (ownerWorkspace is null)
            {
                DetachApprovalStandaloneWindowWatch();
                if (!agentRuntime.HasLiveGlobalApprovalHost())
                {
                    agentRuntime.DenyPendingWriteApproval(AgentWriteApprovalOutcome.DeniedNoActiveHost);
                    return;
                }

                if (mainViewModel.SelectedSection != SidebarNavSection.Agent ||
                    !ReferenceEquals(mainViewModel.CurrentViewModel, mainViewModel.GlobalAgentChat))
                {
                    if (mainViewModel.NavigateCommand.CanExecute(SidebarNavSection.Agent))
                        mainViewModel.NavigateCommand.Execute(SidebarNavSection.Agent);
                }

                _mainWindow?.Activate();
                return;
            }

            // Workspace approval: strictly route ONLY to the prompt-initiating workspace.
            var targetTab = mainViewModel.OpenProjectTabs.FirstOrDefault(t =>
                ReferenceEquals(t.Workspace, ownerWorkspace) &&
                agentRuntime.HasLiveApprovalHostForWorkspace(t.Workspace));

            if (targetTab is null)
            {
                DetachApprovalStandaloneWindowWatch();
                agentRuntime.DenyPendingWriteApproval(AgentWriteApprovalOutcome.DeniedWindowClosed);
                return;
            }

            if (targetTab.Workspace.IsStandaloneWindow)
            {
                var standaloneWindow = _desktopLifetime?.Windows
                    .OfType<WorkspaceWindow>()
                    .FirstOrDefault(w => ReferenceEquals(w.DataContext, targetTab.Workspace));
                if (standaloneWindow is null)
                {
                    DetachApprovalStandaloneWindowWatch();
                    agentRuntime.DenyPendingWriteApproval(AgentWriteApprovalOutcome.DeniedWindowClosed);
                    return;
                }

                DetachApprovalStandaloneWindowWatch();
                _watchedApprovalStandaloneWindow = standaloneWindow;
                standaloneWindow.Closed += OnWatchedApprovalStandaloneWindowClosed;
                standaloneWindow.Activate();
                return;
            }

            DetachApprovalStandaloneWindowWatch();
            if (!ReferenceEquals(mainViewModel.CurrentViewModel, targetTab.Workspace) &&
                mainViewModel.SelectProjectTabCommand.CanExecute(targetTab))
            {
                mainViewModel.SelectProjectTabCommand.Execute(targetTab);
            }

            _mainWindow?.Activate();
        });
    }

    private void OnWatchedApprovalStandaloneWindowClosed(object? sender, EventArgs e)
    {
        DetachApprovalStandaloneWindowWatch();
        _agentRuntimeService?.DenyPendingWriteApproval(AgentWriteApprovalOutcome.DeniedWindowClosed);
    }

    private void DetachApprovalStandaloneWindowWatch()
    {
        var window = _watchedApprovalStandaloneWindow;
        if (window is null)
            return;

        window.Closed -= OnWatchedApprovalStandaloneWindowClosed;
        _watchedApprovalStandaloneWindow = null;
    }

    private void OnMainWindowClosed(object? sender, EventArgs e)
    {
        _agentRuntimeService?.DenyPendingWriteApproval(AgentWriteApprovalOutcome.DeniedWindowClosed);
    }

    private void OnDesktopShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        _agentRuntimeService?.DenyPendingWriteApproval(AgentWriteApprovalOutcome.DeniedWindowClosed);
    }

    private void OnDesktopExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        DetachApprovalStandaloneWindowWatch();
        _desktopLifetime = null;

        if (sender is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownRequested -= OnDesktopShutdownRequested;
            desktop.Exit -= OnDesktopExit;
        }

        if (_mainWindow is not null)
        {
            _mainWindow.Closed -= OnMainWindowClosed;
            _mainWindow = null;
        }

        if (_mainViewModel is not null)
        {
            _mainViewModel.OpenProjectTabs.CollectionChanged -= OnOpenProjectTabsChanged;
        }

        if (_agentRuntimeService is not null)
        {
            _agentRuntimeService.PendingWriteApprovalChanged -= OnPendingWriteApprovalChanged;
            _agentRuntimeService.DenyPendingWriteApproval(AgentWriteApprovalOutcome.DeniedWindowClosed);
            _agentRuntimeService.Dispose();
            _agentRuntimeService = null;
        }

        if (_agentIpcServer is not null)
        {
            var server = _agentIpcServer;
            _agentIpcServer = null;
            try
            {
                server.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
            }
            catch
            {
                // Ignore IPC server shutdown errors during desktop exit.
            }
        }

        _mainViewModel?.Dispose();
        _mainViewModel = null;
        _runtime = null;
        _dataLease?.Dispose();
        _dataLease = null;
    }
}
