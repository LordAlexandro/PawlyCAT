using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core;
using PawlyCAT.Core.Accounts;
using PawlyCAT.Core.Projects;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.Services;
using PawlyCAT.Desktop.Skins;
using PawlyCAT.Desktop.Views;

namespace PawlyCAT.Desktop.ViewModels;

public enum AppThemePreference
{
    System,
    Light,
    Dark
}

public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private readonly PawlyCATRuntime _runtime;
    private readonly DesktopSettingsService _settingsService;
    private readonly ProjectCloudSyncService _projectSync;
    private readonly CloudDocumentService _cloudDocuments;
    private readonly IDisposable _projectDeletedSubscription;
    private readonly List<string> _tabActivationHistory = [];
    private readonly Dictionary<string, WorkspaceWindow> _standaloneWindows = [];
    private bool _migratingWindows;
    private bool _hasCompletedInitialAgentSetup;
    private bool _disposed;

    public HomeViewModel Home { get; }
    public TmManagerViewModel TmManager { get; }
    public TbManagerViewModel TbManager { get; }
    public AgentSettingsViewModel AgentSettings { get; }
    public GlobalAgentChatViewModel GlobalAgentChat { get; }
    public SettingsViewModel Settings { get; }
    public IReadOnlyList<SidebarNavItemViewModel> SidebarItems { get; }
    public ObservableCollection<OpenProjectTabViewModel> OpenProjectTabs { get; } = [];
    public string DatabasePath => _runtime.DatabasePath;
    public string TmDatabasePath => _runtime.TmDatabasePath;
    public string TbDatabasePath => _runtime.TbDatabasePath;
    public string AppVersionText => "v2.0 · Slice 5";
    public string CoreStatusTooltip => Loc.F("Loc.Shell.CoreStatusTooltipFormat", DatabasePath, TmDatabasePath, TbDatabasePath);

    [ObservableProperty] private ViewModelBase _currentViewModel;
    [ObservableProperty] private ProjectWorkspaceViewModel? _activeWorkspace;
    [ObservableProperty] private SidebarNavSection? _selectedSection = SidebarNavSection.Projects;
    [ObservableProperty] private bool _isSidebarExpanded = true;
    [ObservableProperty] private AppThemePreference _themePreference = AppThemePreference.System;
    [ObservableProperty] private string _globalSearchText = string.Empty;
    private bool _syncingGlobalSearch;

    public double SidebarWidth => IsSidebarExpanded ? 228 : 60;
    public string GlobalSearchWatermark => SelectedSection switch
    {
        SidebarNavSection.TranslationMemory => Loc.T(TmManager.IsInLibraryListView ? "Loc.Shell.SearchPlaceholder.TmLibraries" : "Loc.Shell.SearchPlaceholder.TmEntries"),
        SidebarNavSection.TermBase => Loc.T(TbManager.IsInLibraryListView ? "Loc.Shell.SearchPlaceholder.TbLibraries" : "Loc.Shell.SearchPlaceholder.TbEntries"),
        _ when IsInWorkspace => Loc.T("Loc.Shell.SearchPlaceholder.Workspace"),
        _ => Loc.T("Loc.Shell.SearchPlaceholder.Default")
    };
    public bool HasOpenProjectTabs => OpenProjectTabs.Count > 0;
    public int OpenProjectTabsCount => OpenProjectTabs.Count;
    public bool ShowOpenProjectsSection => IsSidebarExpanded || HasOpenProjectTabs;
    public bool IsInWorkspace => ActiveWorkspace is not null && ReferenceEquals(CurrentViewModel, ActiveWorkspace);
    public bool HasActiveWorkspace => ActiveWorkspace is not null;
    public bool ShowReturnToWorkspaceChip => Settings.IsEmbeddedMode && ActiveWorkspace is not null && !ReferenceEquals(CurrentViewModel, ActiveWorkspace);
    public string ReturnToWorkspaceLabel => ActiveWorkspace is null ? string.Empty : Loc.F("Loc.Shell.ReturnToWorkspaceFormat", ActiveWorkspace.ProjectName);

    public string CurrentSectionTitle => SelectedSection switch
    {
        SidebarNavSection.Projects => Loc.T("Loc.Shell.SectionTitle.Projects"),
        SidebarNavSection.TranslationMemory => Loc.T("Loc.Shell.SectionTitle.TranslationMemory"),
        SidebarNavSection.TermBase => Loc.T("Loc.Shell.SectionTitle.TermBase"),
        SidebarNavSection.Agent => Loc.T("Loc.Shell.SectionTitle.Agent"),
        SidebarNavSection.Settings => Loc.T("Loc.Shell.SectionTitle.Settings"),
        null when ActiveWorkspace is not null => Loc.T("Loc.Shell.SectionTitle.Workspace"),
        _ => "PawlyCAT"
    };

    public string ThemeLabel => ThemePreference switch
    {
        AppThemePreference.Light => Loc.T("Loc.Shell.Theme.Light"),
        AppThemePreference.Dark => Loc.T("Loc.Shell.Theme.Dark"),
        _ => Loc.T("Loc.Shell.Theme.System")
    };

    public string ThemeTooltip => Loc.F("Loc.Shell.ThemeTooltipFormat", ThemeLabel);
    public bool IsPiMinimalExpandedBrandVisible => IsSidebarExpanded;

    public MainWindowViewModel(PawlyCATRuntime runtime, DesktopSettingsService? settingsService = null)
    {
        _runtime = runtime;
        _settingsService = settingsService ?? new DesktopSettingsService(runtime.DatabasePath);
        var dataDirectory = Path.GetDirectoryName(runtime.DatabasePath)!;
        var accountService = DesktopAccountSessionStore.CreateService(dataDirectory);
        _projectSync = new ProjectCloudSyncService(runtime, accountService);
        _cloudDocuments = new CloudDocumentService(runtime, accountService);
        var accountViewModel = new AccountViewModel(accountService, _settingsService, runtime, _cloudDocuments);
        Home = new HomeViewModel(runtime, OpenWorkspace, CheckProjectDeleteBlocked, _settingsService, accountViewModel, _projectSync);
        TmManager = new TmManagerViewModel(runtime);
        TbManager = new TbManagerViewModel(runtime);
        AgentSettings = new AgentSettingsViewModel(
            _settingsService,
            returnToChat: ReturnToGlobalAgentChat,
            closeModal: CloseAgentModelConfigModal);
        if (AgentSettings.IsConnectionVerified)
        {
            _hasCompletedInitialAgentSetup = true;
            AgentSettings.IsModalMode = true;
        }
        GlobalAgentChat = new GlobalAgentChatViewModel(
            _settingsService,
            modelConfig: AgentSettings);
        Settings = new SettingsViewModel(_settingsService, OnEditorWindowModeChanged,
            accountViewModel,
            new UpdateViewModel(DesktopUpdateStartup.CreateService(dataDirectory), _settingsService));
        Settings.Account.PropertyChanged += OnAccountSyncStatePropertyChanged;
        Settings.Updates.NetworkModeChanged += Settings.Account.ApplyNetworkMode;
        UpdateProjectCloudSyncState();
        _currentViewModel = Home;

        SidebarItems =
        [
            new SidebarNavItemViewModel(SidebarNavSection.Projects, "Loc.Nav.Projects", "Loc.Nav.ProjectsDesc", "M10 4H4c-1.1 0-1.99.9-1.99 2L2 18c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V8c0-1.1-.9-2-2-2h-8l-2-2z", null, NavigateCommand),
            new SidebarNavItemViewModel(SidebarNavSection.TranslationMemory, "Loc.Nav.TranslationMemory", "Loc.Nav.TranslationMemoryDesc", "M12 2C6.48 2 2 4.01 2 6.5v11C2 19.99 6.48 22 12 22s10-2.01 10-4.5v-11C22 4.01 17.52 2 12 2zm0 2c4.42 0 8 1.34 8 2.5S16.42 9 12 9 4 7.66 4 6.5 7.58 4 12 4zm0 16c-4.42 0-8-1.34-8-2.5v-2.23c1.81 1.07 4.71 1.73 8 1.73s6.19-.66 8-1.73v2.23c0 1.16-3.58 2.5-8 2.5zm0-5c-4.42 0-8-1.34-8-2.5v-2.23c1.81 1.07-3.58 2.5-8 2.5zm0 0c-4.42 0-8-1.34-8-2.5v-2.23c1.81 1.07 4.71 1.73 8 1.73s6.19-.66 8-1.73v2.23c0 1.16-3.58 2.5-8 2.5z", null, NavigateCommand),
            new SidebarNavItemViewModel(SidebarNavSection.TermBase, "Loc.Nav.TermBase", "Loc.Nav.TermBaseDesc", "M18 2H6c-1.1 0-2 .9-2 2v16c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V4c0-1.1-.9-2-2-2zM6 4h5v8l-2.5-1.5L6 12V4z", null, NavigateCommand),
            new SidebarNavItemViewModel(SidebarNavSection.Agent, "Loc.Nav.Agent", "Loc.Nav.AgentDesc", "M12 2l2.1 5.4L19.5 9.5l-5.4 2.1L12 17l-2.1-5.4L4.5 9.5l5.4-2.1L12 2zm6.5 13l1.05 2.7 2.7 1.05-2.7 1.05L18.5 22.5l-1.05-2.7-2.7-1.05 2.7-1.05L18.5 15z", null, NavigateCommand),
            new SidebarNavItemViewModel(SidebarNavSection.Settings, "Loc.Nav.Settings", "Loc.Nav.SettingsDesc", "M19.14 12.94c.04-.31.06-.63.06-.94 0-.31-.02-.63-.06-.94l2.03-1.58a.49.49 0 0 0 .12-.61l-1.92-3.32a.49.49 0 0 0-.59-.22l-2.39.96c-.5-.38-1.03-.7-1.62-.94l-.36-2.54a.484.484 0 0 0-.48-.41h-3.84c-.24 0-.43.17-.47.41l-.36 2.54c-.59.24-1.13.57-1.62.94l-2.39-.96c-.22-.08-.47 0-.59.22L2.74 8.87c-.12.21-.08.47.12.61l2.03 1.58c-.04.31-.06.63-.06.94s.02.63.06.94l-2.03 1.58a.49.49 0 0 0-.12.61l1.92 3.32c.12.22.37.29.59.22l2.39-.96c.5.38 1.03.7 1.62.94l.36 2.54c.05.24.24.41.48.41h3.84c.24 0 .44-.17.47-.41l.36-2.54c.59-.24 1.13-.56 1.62-.94l2.39.96c.22.08.47 0 .59-.22l1.92-3.32c.12-.22.07-.47-.12-.61l-2.01-1.58zM12 15.6A3.6 3.6 0 1 1 12 8.4a3.6 3.6 0 0 1 0 7.2z", null, NavigateCommand)
        ];

        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;

        _projectDeletedSubscription = _runtime.Events.Subscribe<ProjectDeletedEvent>(evt => RunOnUiThread(() =>
        {
            var deletedTab = OpenProjectTabs.FirstOrDefault(t => t.ProjectId == evt.ProjectId);
            if (deletedTab is not null) RemoveProjectTabInternal(deletedTab);
        }));

        Home.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(HomeViewModel.SearchText) && ReferenceEquals(CurrentViewModel, Home))
                SyncGlobalSearchFromActiveView();
        };
        TmManager.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(TmManagerViewModel.LibraryQuery) or nameof(TmManagerViewModel.Query) or nameof(TmManagerViewModel.ActiveLibrary)
                && ReferenceEquals(CurrentViewModel, TmManager))
            {
                OnPropertyChanged(nameof(GlobalSearchWatermark));
                SyncGlobalSearchFromActiveView();
            }
        };
        TbManager.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(TbManagerViewModel.LibraryQuery) or nameof(TbManagerViewModel.Query) or nameof(TbManagerViewModel.ActiveLibrary)
                && ReferenceEquals(CurrentViewModel, TbManager))
            {
                OnPropertyChanged(nameof(GlobalSearchWatermark));
                SyncGlobalSearchFromActiveView();
            }
        };

        AgentSettings.PropertyChanged += OnAgentSettingsPropertyChanged;

        UpdateSidebarSelectionState();
    }

    partial void OnGlobalSearchTextChanged(string value)
    {
        if (_syncingGlobalSearch) return;
        _syncingGlobalSearch = true;
        try
        {
            if (ReferenceEquals(CurrentViewModel, TmManager))
            {
                if (TmManager.IsInLibraryListView) TmManager.LibraryQuery = value;
                else TmManager.Query = value;
            }
            else if (ReferenceEquals(CurrentViewModel, TbManager))
            {
                if (TbManager.IsInLibraryListView) TbManager.LibraryQuery = value;
                else TbManager.Query = value;
            }
            else
            {
                Home.SearchText = value;
            }
        }
        finally
        {
            _syncingGlobalSearch = false;
        }
    }

    private void SyncGlobalSearchFromActiveView()
    {
        if (_syncingGlobalSearch) return;
        _syncingGlobalSearch = true;
        try
        {
            GlobalSearchText = CurrentViewModel switch
            {
                _ when ReferenceEquals(CurrentViewModel, TmManager) => TmManager.IsInLibraryListView ? TmManager.LibraryQuery : TmManager.Query,
                _ when ReferenceEquals(CurrentViewModel, TbManager) => TbManager.IsInLibraryListView ? TbManager.LibraryQuery : TbManager.Query,
                _ when ReferenceEquals(CurrentViewModel, Home) => Home.SearchText,
                _ => string.Empty
            };
        }
        finally
        {
            _syncingGlobalSearch = false;
        }
    }

    partial void OnCurrentViewModelChanged(ViewModelBase value)
    {
        if (!ReferenceEquals(value, Settings))
            Settings.Account.LeaveAccountPanel();

        OnPropertyChanged(nameof(IsInWorkspace));
        OnPropertyChanged(nameof(ShowReturnToWorkspaceChip));
        OnPropertyChanged(nameof(GlobalSearchWatermark));
        SyncGlobalSearchFromActiveView();
    }
    partial void OnActiveWorkspaceChanged(ProjectWorkspaceViewModel? value) { OnPropertyChanged(nameof(IsInWorkspace)); OnPropertyChanged(nameof(HasActiveWorkspace)); OnPropertyChanged(nameof(ShowReturnToWorkspaceChip)); OnPropertyChanged(nameof(ReturnToWorkspaceLabel)); OnPropertyChanged(nameof(CurrentSectionTitle)); }
    partial void OnSelectedSectionChanged(SidebarNavSection? value) { OnPropertyChanged(nameof(CurrentSectionTitle)); UpdateSidebarSelectionState(); }
    partial void OnIsSidebarExpandedChanged(bool value) { OnPropertyChanged(nameof(SidebarWidth)); OnPropertyChanged(nameof(IsPiMinimalExpandedBrandVisible)); OnPropertyChanged(nameof(ShowOpenProjectsSection)); foreach (var item in SidebarItems) item.IsExpanded = value; foreach (var tab in OpenProjectTabs) tab.IsExpanded = value; }
    partial void OnThemePreferenceChanged(AppThemePreference value)
    {
        OnPropertyChanged(nameof(ThemeLabel));
        OnPropertyChanged(nameof(ThemeTooltip));
        if (Application.Current is null) return;
        Application.Current.RequestedThemeVariant = value switch { AppThemePreference.Light => ThemeVariant.Light, AppThemePreference.Dark => ThemeVariant.Dark, _ => ThemeVariant.Default };
    }

    private void OnLanguageChanged(object? sender, string languageCode)
    {
        RunOnUiThread(() =>
        {
            OnPropertyChanged(nameof(GlobalSearchWatermark));
            OnPropertyChanged(nameof(CurrentSectionTitle));
            OnPropertyChanged(nameof(ThemeLabel));
            OnPropertyChanged(nameof(ThemeTooltip));
            OnPropertyChanged(nameof(ReturnToWorkspaceLabel));
            OnPropertyChanged(nameof(CoreStatusTooltip));

            foreach (var item in SidebarItems)
                item.RefreshLocalization();
            foreach (var tab in OpenProjectTabs)
                tab.RefreshLocalization();
        });
    }

    public async Task InitializeAsync() { await Home.RefreshAsync(); await TmManager.InitializeAsync(); await TbManager.InitializeAsync(); }

    [RelayCommand] private void ToggleSidebar() => IsSidebarExpanded = !IsSidebarExpanded;
    [RelayCommand] private void Navigate(SidebarNavItemViewModel? item) { if (item is not null) SelectSection(item.Section); }
    [RelayCommand]
    private void OpenAccount()
    {
        Settings.SelectedCategory = 0;
        SelectSection(SidebarNavSection.Settings);
    }

    [RelayCommand] private void SelectProjectTab(OpenProjectTabViewModel? tab) { if (tab is not null) ActivateProjectTab(tab); }
    [RelayCommand] private void CloseProjectTab(OpenProjectTabViewModel? tab)
    {
        if (tab is null)
            return;

        if (tab.Workspace.TryBlockActionForPendingHiddenDraft())
        {
            ActivateProjectTab(tab);
            return;
        }

        RemoveProjectTabInternal(tab);
    }
    [RelayCommand] private void GoToProjects() => SelectSection(SidebarNavSection.Projects);
    [RelayCommand] private void ReturnToActiveWorkspace() { var tab = ActiveWorkspace is null ? null : OpenProjectTabs.FirstOrDefault(t => t.ProjectId == ActiveWorkspace.ProjectId); if (tab is not null) ActivateProjectTab(tab); }
    [RelayCommand] private void BackToHome() => SelectSection(SidebarNavSection.Projects);
    [RelayCommand] private void CycleTheme() => ThemePreference = ThemePreference switch { AppThemePreference.System => AppThemePreference.Light, AppThemePreference.Light => AppThemePreference.Dark, _ => AppThemePreference.System };

    private void SelectSection(SidebarNavSection section)
    {
        if (section != SidebarNavSection.Agent && GlobalAgentChat.IsModelConfigOpen)
            GlobalAgentChat.CloseModelConfig();

        SelectedSection = section; UpdateProjectTabSelectionState(null);
        CurrentViewModel = section switch
        {
            SidebarNavSection.Projects => Home,
            SidebarNavSection.TranslationMemory => TmManager,
            SidebarNavSection.TermBase => TbManager,
            SidebarNavSection.Agent => ResolveAgentSectionViewModel(),
            SidebarNavSection.Settings => Settings,
            _ => Home
        };
        if (section == SidebarNavSection.TranslationMemory) _ = TmManager.InitializeAsync();
        else if (section == SidebarNavSection.TermBase) _ = TbManager.InitializeAsync();
        else if (section == SidebarNavSection.Settings && Settings.SelectedCategory == 0)
            _ = Settings.Account.RefreshProfileIfDueAsync();
    }

    private ViewModelBase ResolveAgentSectionViewModel()
    {
        if (_hasCompletedInitialAgentSetup || AgentSettings.IsConnectionVerified)
        {
            _hasCompletedInitialAgentSetup = true;
            AgentSettings.IsModalMode = true;
            return GlobalAgentChat;
        }

        AgentSettings.IsModalMode = false;
        return AgentSettings;
    }

    private void CloseAgentModelConfigModal()
    {
        GlobalAgentChat.CloseModelConfig();
    }

    private void OpenAgentSettingsFromWorkspace()
    {
        SelectSection(SidebarNavSection.Agent);
        if (ReferenceEquals(CurrentViewModel, GlobalAgentChat) && !GlobalAgentChat.IsModelConfigOpen)
        {
            GlobalAgentChat.OpenModelConfigCommand.Execute(null);
        }

        if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime { MainWindow: { } mainWindow })
        {
            mainWindow.Activate();
        }
    }

    private void ReturnToGlobalAgentChat()
    {
        if (GlobalAgentChat.IsModelConfigOpen)
        {
            GlobalAgentChat.CloseModelConfig();
            return;
        }

        if (!AgentSettings.IsConnectionVerified && !_hasCompletedInitialAgentSetup)
            return;

        _hasCompletedInitialAgentSetup = true;
        AgentSettings.IsModalMode = true;
        SelectedSection = SidebarNavSection.Agent;
        UpdateProjectTabSelectionState(null);
        CurrentViewModel = GlobalAgentChat;
    }

    private void OnAgentSettingsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AgentSettingsViewModel.IsConnectionVerified))
            return;

        RunOnUiThread(() =>
        {
            if (AgentSettings.IsConnectionVerified)
            {
                _hasCompletedInitialAgentSetup = true;
                if (SelectedSection == SidebarNavSection.Agent && ReferenceEquals(CurrentViewModel, AgentSettings))
                {
                    AgentSettings.IsModalMode = true;
                    CurrentViewModel = GlobalAgentChat;
                }
            }
            // Do not navigate away from GlobalAgentChat when IsConnectionVerified turns false;
            // the user stays on GlobalAgentChat (either editing in the modal or with Send disabled until re-verified).
        });
    }

    private void OpenWorkspace(ProjectDto project)
    {
        var existingTab = OpenProjectTabs.FirstOrDefault(t => t.ProjectId == project.Id);
        if (existingTab is not null)
        {
            ActivateProjectTab(existingTab);
            _ = existingTab.Workspace.EnsureInitializedAsync();
            return;
        }
        var workspace = new ProjectWorkspaceViewModel(
            project,
            _runtime,
            BackToHome,
            _settingsService,
            onOpenAgentSettings: OpenAgentSettingsFromWorkspace,
            account: Settings.Account,
            cloudDocuments: _cloudDocuments)
        {
            IsStandaloneWindow = Settings.IsStandaloneMode
        };
        var tab = new OpenProjectTabViewModel(workspace, SelectProjectTabCommand, CloseProjectTabCommand, IsSidebarExpanded);
        OpenProjectTabs.Add(tab); NotifyOpenTabsMetadataChanged(); ActivateProjectTab(tab); _ = workspace.EnsureInitializedAsync();
    }

    private void ActivateProjectTab(OpenProjectTabViewModel tab)
    {
        _tabActivationHistory.RemoveAll(id => id == tab.ProjectId);
        _tabActivationHistory.Add(tab.ProjectId);
        ActiveWorkspace = tab.Workspace;
        tab.Workspace.IsStandaloneWindow = Settings.IsStandaloneMode;

        if (Settings.IsStandaloneMode)
        {
            UpdateProjectTabSelectionState(tab);
            ShowOrFocusStandaloneWindow(tab);
            return;
        }

        if (GlobalAgentChat.IsModelConfigOpen)
            GlobalAgentChat.CloseModelConfig();

        SelectedSection = null;
        UpdateProjectTabSelectionState(tab);
        CurrentViewModel = tab.Workspace;
    }

    private void RemoveProjectTabInternal(OpenProjectTabViewModel tab)
    {
        var displaying = ReferenceEquals(CurrentViewModel, tab.Workspace);
        OpenProjectTabs.Remove(tab);
        _tabActivationHistory.RemoveAll(id => id == tab.ProjectId);
        NotifyOpenTabsMetadataChanged();
        CloseStandaloneWindow(tab.ProjectId);

        var fallback = ResolvePreviousOpenTab();
        if (displaying)
        {
            if (fallback is not null && Settings.IsEmbeddedMode) ActivateProjectTab(fallback);
            else { ActiveWorkspace = fallback?.Workspace; SelectSection(SidebarNavSection.Projects); }
        }
        else if (ReferenceEquals(ActiveWorkspace, tab.Workspace))
        {
            ActiveWorkspace = fallback?.Workspace;
        }

        tab.Workspace.Dispose();
    }

    public bool TryBlockClosingForPendingHiddenDraft()
    {
        foreach (var tab in OpenProjectTabs)
        {
            if (tab.Workspace.TryBlockActionForPendingHiddenDraft())
            {
                ActivateProjectTab(tab);
                return true;
            }
        }

        return false;
    }

    internal async Task<bool> PrepareUpdateRestartAsync()
    {
        if (TryBlockClosingForPendingHiddenDraft())
            return false;

        foreach (var tab in OpenProjectTabs.ToArray())
        {
            if (!await tab.Workspace.FlushEditsForUpdateAsync())
            {
                if (OpenProjectTabs.Contains(tab))
                    ActivateProjectTab(tab);
                return false;
            }
        }

        return !TryBlockClosingForPendingHiddenDraft();
    }

    private string? CheckProjectDeleteBlocked(string projectId)
    {
        var openTab = OpenProjectTabs.FirstOrDefault(t => t.ProjectId == projectId);
        if (openTab is null)
            return null;

        if (!openTab.Workspace.TryBlockActionForPendingHiddenDraft())
            return null;

        ActivateProjectTab(openTab);
        return openTab.Workspace.ErrorMessage;
    }

    private void ShowOrFocusStandaloneWindow(OpenProjectTabViewModel tab)
    {
        if (_standaloneWindows.TryGetValue(tab.ProjectId, out var existing))
        {
            if (existing.WindowState == Avalonia.Controls.WindowState.Minimized)
                existing.WindowState = Avalonia.Controls.WindowState.Normal;
            existing.Show();
            existing.Activate();
            return;
        }

        var window = new WorkspaceWindow
        {
            DataContext = tab.Workspace
        };
        window.Closing += (_, e) =>
        {
            if (_migratingWindows || _disposed)
                return;

            if (tab.Workspace.TryBlockActionForPendingHiddenDraft())
            {
                e.Cancel = true;
            }
        };
        window.Closed += (_, _) =>
        {
            _standaloneWindows.Remove(tab.ProjectId);
            if (_migratingWindows || _disposed)
                return;

            var stillOpen = OpenProjectTabs.FirstOrDefault(t => t.ProjectId == tab.ProjectId);
            if (stillOpen is not null)
                RemoveProjectTabInternal(stillOpen);
        };
        _standaloneWindows[tab.ProjectId] = window;
        window.Show();
        window.Activate();
    }

    private void CloseStandaloneWindow(string projectId)
    {
        if (!_standaloneWindows.TryGetValue(projectId, out var window))
            return;

        _migratingWindows = true;
        try
        {
            window.Close();
        }
        finally
        {
            _migratingWindows = false;
            _standaloneWindows.Remove(projectId);
        }
    }

    private void OnEditorWindowModeChanged(EditorWindowMode mode)
    {
        OnPropertyChanged(nameof(ShowReturnToWorkspaceChip));

        if (mode == EditorWindowMode.StandaloneWindow)
        {
            foreach (var tab in OpenProjectTabs.ToList())
            {
                tab.Workspace.IsStandaloneWindow = true;
                ShowOrFocusStandaloneWindow(tab);
            }
        }
        else
        {
            _migratingWindows = true;
            try
            {
                foreach (var window in _standaloneWindows.Values.ToList())
                    window.Close();
                _standaloneWindows.Clear();
            }
            finally
            {
                _migratingWindows = false;
            }

            foreach (var tab in OpenProjectTabs)
                tab.Workspace.IsStandaloneWindow = false;
        }
    }
    private OpenProjectTabViewModel? ResolvePreviousOpenTab() { for (var i = _tabActivationHistory.Count - 1; i >= 0; i--) { var tab = OpenProjectTabs.FirstOrDefault(t => t.ProjectId == _tabActivationHistory[i]); if (tab is not null) return tab; } return OpenProjectTabs.LastOrDefault(); }
    private void NotifyOpenTabsMetadataChanged() { OnPropertyChanged(nameof(HasOpenProjectTabs)); OnPropertyChanged(nameof(OpenProjectTabsCount)); OnPropertyChanged(nameof(ShowOpenProjectsSection)); }
    private void UpdateSidebarSelectionState() { foreach (var item in SidebarItems) item.IsSelected = SelectedSection.HasValue && item.Section == SelectedSection.Value; }
    private void UpdateProjectTabSelectionState(OpenProjectTabViewModel? selectedTab) { foreach (var tab in OpenProjectTabs) tab.IsSelected = selectedTab is not null && ReferenceEquals(tab, selectedTab); }
    private void RunOnUiThread(Action action) { if (_disposed) return; if (Dispatcher.UIThread.CheckAccess()) action(); else Dispatcher.UIThread.Post(action); }

    private void OnAccountSyncStatePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AccountViewModel.IsOnline) or nameof(AccountViewModel.ProfileId))
            UpdateProjectCloudSyncState();
    }

    private void UpdateProjectCloudSyncState()
    {
        if (_disposed)
            return;

        if (Settings.Account.IsOnline && Settings.Account.ProfileId is { Length: > 0 } accountId)
            _projectSync.Start(accountId);
        else
            _projectSync.Stop();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Settings.Account.PropertyChanged -= OnAccountSyncStatePropertyChanged;
        Settings.Updates.NetworkModeChanged -= Settings.Account.ApplyNetworkMode;
        _projectSync.Dispose();
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        _projectDeletedSubscription.Dispose();
        _migratingWindows = true;
        foreach (var window in _standaloneWindows.Values.ToList())
            window.Close();
        _standaloneWindows.Clear();
        TmManager.Dispose();
        TbManager.Dispose();
        AgentSettings.PropertyChanged -= OnAgentSettingsPropertyChanged;
        GlobalAgentChat.Dispose();
        AgentSettings.Dispose();
        Settings.Dispose();
        foreach (var tab in OpenProjectTabs.ToList()) tab.Workspace.Dispose();
        OpenProjectTabs.Clear();
        Home.Dispose();
    }
}
