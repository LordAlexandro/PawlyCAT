using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Controls;
using Dock.Model.Core;
using PawlyCAT.Core;
using PawlyCAT.Core.Accounts;
using PawlyCAT.Core.Agent;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public enum SegmentStatusFilter
{
    All,
    Unconfirmed,
    Confirmed
}

public sealed partial class ProjectWorkspaceViewModel : ViewModelBase, IDisposable
{
    private const string ExportPreflightCommandName = "document.export_preflight";

    private readonly PawlyCATRuntime _runtime;
    private readonly DesktopSettingsService? _settingsService;
    private readonly AccountViewModel? _account;
    private readonly CloudDocumentService? _cloudDocuments;
    private readonly Action _onBackToHome;
    private readonly Action? _onOpenAgentSettings;
    private readonly List<SegmentRowViewModel> _allSegments = [];
    private readonly List<IDisposable> _subscriptions = [];
    private readonly HashSet<string> _inFlightTbKeys = [];
    private readonly Dictionary<string, bool> _workspaceFormatTagOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _cloudPasswords = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _cloudSaveGate = new(1, 1);
    private FormatPreferencesData _formatPreferences;
    private CancellationTokenSource? _autoSaveCts;
    private SegmentRowViewModel? _selectedSourceRow;
    private DocumentItemViewModel? _activeDocumentWithSegments;
    private string? _lastAccountId;
    private string? _activeCloudRevision;
    private List<CloudSegmentRecord>? _activeCloudRecords;
    private bool _revertingDocumentSelection;
    private string? _pendingExportDocumentId;
    private string? _pendingExportOutputPath;
    private DocumentItemViewModel? _pendingExportCloudDocument;
    private string? _pendingExportCloudPassword;
    private bool _disposed;
    private bool _initialized;

    public ProjectDto Project { get; private set; }
    public string DatabasePath { get; }
    public WorkspaceDockFactory DockFactory { get; }
    public IReadOnlyList<WorkspaceToolVisibilityViewModel> WorkspaceTools => DockFactory.WorkspaceTools;
    public TmMatchesToolViewModel TmMatches { get; }
    public TbMatchesToolViewModel TbMatches { get; }
    public SegmentFindReplaceViewModel FindReplace { get; }
    public AgentSlotToolViewModel WorkspaceAgent { get; }
    public FloatingAgentSuggestionViewModel AgentSuggestion { get; }
    public ProjectSettingsViewModel ProjectSettings { get; }
    public IReadOnlyList<ProjectTmMountDto> MountedTmLibraries { get; private set; } = [];
    public IReadOnlyList<ProjectTbMountDto> MountedTbLibraries { get; private set; } = [];
    public bool HasEnabledTmMount => MountedTmLibraries.Any(m => m.IsEnabled);
    public bool HasEnabledTbMount => MountedTbLibraries.Any(m => m.IsEnabled);
    public int TbHighlightRevision { get; private set; }
    public string? SelectedSourceText { get; private set; }

    public ObservableCollection<DocumentItemViewModel> Documents { get; } = [];
    public ObservableCollection<SegmentRowViewModel> FilteredSegments { get; } = [];

    public event Action<SegmentRowViewModel>? FocusSegmentRequested;
    public event Action<SegmentRowViewModel>? FocusInputRequested;
    public event Action<SegmentRowViewModel?>? SelectedSegmentChanged;
    public event Action<SegmentRowViewModel, int>? TargetTextInserted;
    public event Action? TbHighlightInvalidated;

    [ObservableProperty]
    private IRootDock _dockLayout;

    [ObservableProperty]
    private bool _isStandaloneWindow;

    [ObservableProperty]
    private bool _isAgentChatOpen;

    public bool IsFloatingAgentWorking =>
        WorkspaceAgent.IsStreaming || WorkspaceAgent.IsStateRunning || AgentSuggestion.IsLoadingSuggestion;

    public bool IsFloatingAgentUnavailable =>
        !WorkspaceAgent.IsAgentVerifiedReady || WorkspaceAgent.IsStateError || WorkspaceAgent.IsStateStopped;

    public bool CanOpenAgentSettings => _onOpenAgentSettings is not null;

    [ObservableProperty]
    private DocumentItemViewModel? _selectedDocument;

    [ObservableProperty]
    private SegmentRowViewModel? _selectedSegment;

    [ObservableProperty]
    private SegmentStatusFilter _statusFilter = SegmentStatusFilter.All;

    [ObservableProperty]
    private bool _isLoadingDocuments;

    [ObservableProperty]
    private bool _isLoadingSegments;

    [ObservableProperty]
    private bool _isBusyFileOperation;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private DocumentItemViewModel? _pendingDeleteDocument;

    [ObservableProperty]
    private bool _isDeleteDocumentDialogOpen;

    [ObservableProperty]
    private bool _isDeletingDocument;

    [ObservableProperty]
    private string? _deleteDocumentErrorMessage;

    public string ProjectName => Project.Name;
    public string ProjectId => Project.Id;
    public string SourceLang => Project.SourceLang;
    public string TargetLang => Project.TargetLang;
    public LanguageOption SourceLanguageOption => LanguageCatalog.Resolve(Project.SourceLang);
    public LanguageOption TargetLanguageOption => LanguageCatalog.Resolve(Project.TargetLang);
    public string LanguagePairText => LanguageCatalog.FormatPairText(Project.SourceLang, Project.TargetLang);
    public string? Description => string.IsNullOrWhiteSpace(Project.Description) ? null : Project.Description.Trim();
    public bool HasDescription => Description is not null;
    public string DescriptionOrPlaceholder => Description ?? Loc.T("Loc.Workspace.NoDescription");
    public string CreatedAtDisplay => FormatTimestamp(Project.CreatedAt);
    public string UpdatedAtDisplay => FormatTimestamp(Project.UpdatedAt);
    public string LastOpenedAtDisplay => Project.LastOpenedAt.HasValue
        ? FormatTimestamp(Project.LastOpenedAt.Value)
        : Loc.T("Loc.Workspace.JustNow");

    public string DeleteDocumentDialogBody => PendingDeleteDocument is null
        ? string.Empty
        : PendingDeleteDocument.IsCloud
            ? Loc.F("Loc.CloudDocs.DeleteCloudDocBodyFormat", PendingDeleteDocument.Name)
            : Loc.F("Loc.Workspace.DeleteDocBodyFormat", PendingDeleteDocument.Name);

    public bool HasDocuments => Documents.Count > 0;
    public bool HasSelectedDocument => SelectedDocument is not null;
    public bool ShowEmptyDocumentsState => !IsLoadingDocuments && Documents.Count == 0;
    public bool ShowNoDocumentSelectedState => !HasSelectedDocument;
    public bool HasVisibleSegments => HasSelectedDocument && !IsLoadingSegments && FilteredSegments.Count > 0;
    public bool ShowEmptyFilterSegmentsState => HasSelectedDocument && !IsLoadingSegments && _allSegments.Count > 0 && FilteredSegments.Count == 0;
    public bool ShowEmptyDocumentSegmentsState => HasSelectedDocument && !IsLoadingSegments && _allSegments.Count == 0;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasDeleteDocumentError => !string.IsNullOrWhiteSpace(DeleteDocumentErrorMessage);

    public bool IsFilterAll => StatusFilter == SegmentStatusFilter.All;
    public bool IsFilterUnconfirmed => StatusFilter == SegmentStatusFilter.Unconfirmed;
    public bool IsFilterConfirmed => StatusFilter == SegmentStatusFilter.Confirmed;

    public string CurrentDocumentTitle => SelectedDocument?.Name ?? Loc.T("Loc.Workspace.NoDocumentSelected");
    public string CurrentDocumentFormatBadge => SelectedDocument?.FormatBadge ?? string.Empty;
    public string CurrentDocumentMeta => SelectedDocument is null
        ? Loc.T("Loc.Workspace.SelectDocPrompt")
        : Loc.F(
            "Loc.Workspace.DocMetaConfirmedFormat",
            $"{SelectedDocument.FormatBadge}{(SelectedDocument.IsTxt ? $" · {SelectedDocument.LineEndingBadge}" : string.Empty)}",
            CurrentDocumentConfirmedCount,
            CurrentDocumentSegmentCount);

    public int CurrentDocumentSegmentCount => _allSegments.Count;
    public int CurrentDocumentConfirmedCount => _allSegments.Count(s => s.IsConfirmed);
    public double CurrentDocumentProgressPercent => CurrentDocumentSegmentCount == 0
        ? 0
        : Math.Round((double)CurrentDocumentConfirmedCount / CurrentDocumentSegmentCount * 100.0, 1);

    [ObservableProperty]
    private bool _isExportPreflightDialogOpen;

    [ObservableProperty]
    private bool _isExportPreflightBlocked;

    [ObservableProperty]
    private int _exportPreflightFormatLossCount;

    [ObservableProperty]
    private int _exportPreflightProtectedRiskCount;

    public bool CanConfirmExportWithFormatLoss => !IsExportPreflightBlocked && ExportPreflightFormatLossCount > 0;

    public string ExportPreflightTitle => IsExportPreflightBlocked
        ? Loc.T("Loc.Workspace.ExportPreflight.BlockedTitle")
        : Loc.T("Loc.Workspace.ExportPreflight.FormatLossTitle");

    public string ExportPreflightBody => IsExportPreflightBlocked
        ? Loc.F("Loc.Workspace.ExportPreflight.BlockedBodyFormat", ExportPreflightProtectedRiskCount, ExportPreflightFormatLossCount)
        : Loc.F("Loc.Workspace.ExportPreflight.FormatLossBodyFormat", ExportPreflightFormatLossCount);

    public string ExportPreflightHint => IsExportPreflightBlocked
        ? Loc.T("Loc.Workspace.ExportPreflight.BlockedHint")
        : Loc.T("Loc.Workspace.ExportPreflight.FormatLossHint");

    public bool IsCurrentDocumentOffice => SelectedDocument is { SupportsInlineTags: true };
    public bool IsCurrentDocumentTxt => SelectedDocument is { IsTxt: true };
    public bool IsCurrentDocumentCloud => SelectedDocument is { IsCloud: true };
    public bool IsCurrentDocumentEncrypted => SelectedDocument is { IsCloud: true, IsEncrypted: true };

    public bool AreFormatTagsVisible
    {
        get
        {
            if (SelectedDocument is not { SupportsInlineTags: true } doc)
                return false;

            return AreFormatTagsVisibleForFormat(doc.Format);
        }
    }

    public bool AreFormatTagsVisibleForFormat(string? format)
    {
        var normalized = DocumentCodecRegistry.NormalizeFormat(format);
        if (normalized is null || !DocumentCodecRegistry.SupportsInlineTags(normalized))
            return false;

        if (_workspaceFormatTagOverrides.TryGetValue(normalized, out var overrideValue))
            return overrideValue;

        return _formatPreferences.GetShowFormatTags(normalized);
    }

    public AgentOfficeTagVisibility BuildAgentOfficeTagVisibility() =>
        _formatPreferences.BuildAgentTagVisibility(AreFormatTagsVisibleForFormat);

    public bool HasWorkspaceTagVisibilityOverride =>
        SelectedDocument is { SupportsInlineTags: true } doc &&
        DocumentCodecRegistry.NormalizeFormat(doc.Format) is { } fmt &&
        _workspaceFormatTagOverrides.ContainsKey(fmt);

    public string FormatTagToggleLabel => AreFormatTagsVisible
        ? Loc.T("Loc.Editor.FormatTagsShownBtn")
        : Loc.T("Loc.Editor.FormatTagsHiddenBtn");

    public string FormatTagToggleTooltip => AreFormatTagsVisible
        ? Loc.T("Loc.Editor.FormatTagsHideTooltip")
        : Loc.T("Loc.Editor.FormatTagsShowTooltip");

    public bool UseTxtMonospaceFont => IsCurrentDocumentTxt && _formatPreferences.Txt.UseMonospaceFont;
    public bool ShowTxtWhitespaceMarkers => IsCurrentDocumentTxt && _formatPreferences.Txt.ShowWhitespaceMarkers;
    public bool TrimTxtTrailingWhitespaceOnSave => IsCurrentDocumentTxt && _formatPreferences.Txt.TrimTrailingWhitespaceOnSave;

    public string SegmentFilterSummary => SelectedDocument is null
        ? string.Empty
        : StatusFilter == SegmentStatusFilter.All
            ? Loc.F("Loc.Workspace.FilterSummaryAllFormat", FilteredSegments.Count)
            : Loc.F("Loc.Workspace.FilterSummaryFilteredFormat", FilteredSegments.Count, _allSegments.Count);

    public ProjectWorkspaceViewModel(
        ProjectDto project,
        PawlyCATRuntime runtime,
        Action onBackToHome,
        DesktopSettingsService? settingsService = null,
        Action? onOpenAgentSettings = null,
        AccountViewModel? account = null,
        CloudDocumentService? cloudDocuments = null)
    {
        Project = project;
        _runtime = runtime;
        _settingsService = settingsService ?? DesktopSettingsService.Shared;
        _account = account;
        _cloudDocuments = cloudDocuments;
        _lastAccountId = ActiveAccountId;
        _formatPreferences = _settingsService?.GetFormatPreferencesSnapshot() ?? new FormatPreferencesData();
        DatabasePath = runtime.DatabasePath;
        _onBackToHome = onBackToHome;
        _onOpenAgentSettings = onOpenAgentSettings;

        TmMatches = new TmMatchesToolViewModel(this, runtime);
        TbMatches = new TbMatchesToolViewModel(this, runtime);
        FindReplace = new SegmentFindReplaceViewModel(this, runtime);
        WorkspaceAgent = new AgentSlotToolViewModel(this);
        AgentSuggestion = new FloatingAgentSuggestionViewModel(this, runtime, WorkspaceAgent.RuntimeService);
        WorkspaceAgent.PropertyChanged += OnWorkspaceAgentPropertyChanged;
        ProjectSettings = new ProjectSettingsViewModel(runtime, ApplySettingsUpdated);
        DockFactory = new WorkspaceDockFactory(this);
        var layout = DockFactory.CreateLayout();
        DockFactory.InitLayout(layout);
        _dockLayout = layout;

        _subscriptions.Add(_runtime.Events.Subscribe<DocumentImportedEvent>(evt =>
            RunOnUiThread(() => HandleDocumentImported(evt))));
        _subscriptions.Add(_runtime.Events.Subscribe<DocumentDeletedEvent>(evt =>
            RunOnUiThread(() => HandleDocumentDeleted(evt))));
        _subscriptions.Add(_runtime.Events.Subscribe<SegmentUpdatedEvent>(evt =>
            RunOnUiThread(() => HandleSegmentUpdated(evt))));
        _subscriptions.Add(_runtime.Events.Subscribe<ProjectSettingsUpdatedEvent>(evt =>
            RunOnUiThread(() => HandleProjectSettingsUpdated(evt.Settings))));
        _subscriptions.Add(_runtime.Events.Subscribe<TbEntryUpsertedEvent>(_ =>
            RunOnUiThread(InvalidateTbHighlights)));
        _subscriptions.Add(_runtime.Events.Subscribe<TbEntryDeletedEvent>(_ =>
            RunOnUiThread(InvalidateTbHighlights)));

        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        if (_settingsService is not null)
            _settingsService.FormatPreferencesChanged += OnFormatPreferencesChanged;
        if (_account is not null)
            _account.PropertyChanged += OnAccountStatePropertyChanged;
    }

    private void OnLanguageChanged(object? sender, string e)
    {
        RunOnUiThread(() =>
        {
            WorkspaceDockFactory.RefreshDockableTitles(DockLayout);
            foreach (var tool in WorkspaceTools)
                tool.RefreshTitle();
            OnPropertyChanged(nameof(LanguagePairText));
            OnPropertyChanged(nameof(DescriptionOrPlaceholder));
            OnPropertyChanged(nameof(LastOpenedAtDisplay));
            OnPropertyChanged(nameof(CurrentDocumentTitle));
            OnPropertyChanged(nameof(DeleteDocumentDialogBody));
            OnPropertyChanged(nameof(ExportPreflightTitle));
            OnPropertyChanged(nameof(ExportPreflightBody));
            OnPropertyChanged(nameof(ExportPreflightHint));
            NotifyFormatPreferenceProperties();
            NotifySegmentStateProperties();

            foreach (var doc in Documents)
                doc.RefreshLocalization();
            foreach (var seg in _allSegments)
                seg.RefreshLocalization();
            ProjectSettings.RefreshLocalization();
        });
    }

    public async Task EnsureInitializedAsync()
    {
        if (_initialized || _disposed)
        {
            return;
        }

        _initialized = true;
        await LoadProjectSettingsAsync();
        await RefreshDocumentsAsync();
    }

    [RelayCommand]
    public Task OpenProjectSettingsAsync()
        => ProjectSettings.OpenAsync(ProjectId);

    private async Task LoadProjectSettingsAsync()
    {
        if (_disposed)
        {
            return;
        }

        var result = await _runtime.Commands.ExecuteAsync<GetProjectSettingsInput, ProjectSettingsDto>(
            ProjectCommandNames.GetSettings,
            new GetProjectSettingsInput(ProjectId));

        if (result.Success && result.Data is not null && !_disposed)
        {
            ApplySettingsUpdated(result.Data, triggerSearchRefresh: false);
        }
    }

    private void HandleProjectSettingsUpdated(ProjectSettingsDto settings)
    {
        if (settings.Project.Id != ProjectId || _disposed)
        {
            return;
        }

        ApplySettingsUpdated(settings, triggerSearchRefresh: true);
    }

    private void ApplySettingsUpdated(ProjectSettingsDto settings)
        => ApplySettingsUpdated(settings, triggerSearchRefresh: true);

    private void ApplySettingsUpdated(ProjectSettingsDto settings, bool triggerSearchRefresh)
    {
        Project = settings.Project;
        MountedTmLibraries = settings.TmMounts;
        MountedTbLibraries = settings.TbMounts;

        OnPropertyChanged(nameof(Project));
        OnPropertyChanged(nameof(ProjectName));
        OnPropertyChanged(nameof(SourceLanguageOption));
        OnPropertyChanged(nameof(TargetLanguageOption));
        OnPropertyChanged(nameof(LanguagePairText));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(HasDescription));
        OnPropertyChanged(nameof(DescriptionOrPlaceholder));
        OnPropertyChanged(nameof(UpdatedAtDisplay));
        OnPropertyChanged(nameof(MountedTmLibraries));
        OnPropertyChanged(nameof(MountedTbLibraries));
        OnPropertyChanged(nameof(HasEnabledTmMount));
        OnPropertyChanged(nameof(HasEnabledTbMount));

        TmMatches.RefreshMountState(triggerSearchRefresh);
        TbMatches.RefreshMountState(triggerSearchRefresh);

        if (triggerSearchRefresh)
        {
            InvalidateTbHighlights();
        }
    }

    partial void OnSelectedDocumentChanged(DocumentItemViewModel? value)
    {
        if (_revertingDocumentSelection)
            return;

        if (_activeDocumentWithSegments is not null
            && !ReferenceEquals(value, _activeDocumentWithSegments)
            && HasAnyUnresolvedHiddenDraft)
        {
            _revertingDocumentSelection = true;
            try
            {
                SelectedDocument = _activeDocumentWithSegments;
            }
            finally
            {
                _revertingDocumentSelection = false;
            }

            foreach (var doc in Documents)
                doc.IsSelected = ReferenceEquals(doc, _activeDocumentWithSegments);

            TryBlockActionForPendingHiddenDraft();
            return;
        }

        foreach (var doc in Documents)
        {
            doc.IsSelected = ReferenceEquals(doc, value);
        }

        _activeDocumentWithSegments = value;
        FindReplace.OnDocumentChanged();
        AgentSuggestion.ClearForDocumentSwitch();
        OnPropertyChanged(nameof(HasSelectedDocument));
        OnPropertyChanged(nameof(ShowNoDocumentSelectedState));
        OnPropertyChanged(nameof(CurrentDocumentTitle));
        OnPropertyChanged(nameof(CurrentDocumentFormatBadge));
        OnPropertyChanged(nameof(CurrentDocumentMeta));
        OnPropertyChanged(nameof(IsCurrentDocumentCloud));
        OnPropertyChanged(nameof(IsCurrentDocumentEncrypted));
        OnPropertyChanged(nameof(SegmentFilterSummary));
        NotifyFormatPreferenceProperties();
        NotifySegmentStateProperties();

        if (value is not null)
        {
            _ = LoadSegmentsAsync(value);
        }
        else
        {
            _activeCloudRevision = null;
            _activeCloudRecords = null;
            _allSegments.Clear();
            FilteredSegments.Clear();
            SelectedSegment = null;
            NotifySegmentStateProperties();
        }
    }

    private static IDockable? FindDockableById(IDockable root, string id)
    {
        if (root.Id == id)
        {
            return root;
        }

        if (root is IDock dock && dock.VisibleDockables is not null)
        {
            foreach (var child in dock.VisibleDockables)
            {
                var found = FindDockableById(child, id);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    public void NotifyStatus(string message)
        => StatusMessage = message;

    partial void OnStatusFilterChanged(SegmentStatusFilter value)
    {
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterUnconfirmed));
        OnPropertyChanged(nameof(IsFilterConfirmed));
        ApplySegmentFilter();
    }

    partial void OnIsLoadingDocumentsChanged(bool value)
        => OnPropertyChanged(nameof(ShowEmptyDocumentsState));

    partial void OnIsLoadingSegmentsChanged(bool value)
        => NotifySegmentStateProperties();

    partial void OnErrorMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(HasError));
        if (!string.IsNullOrWhiteSpace(value))
        {
            PawlyCAT.Desktop.Services.AppToastService.Instance.ShowError(value);
            ErrorMessage = null;
        }
    }

    partial void OnStatusMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(HasStatusMessage));
        if (!string.IsNullOrWhiteSpace(value))
        {
            PawlyCAT.Desktop.Services.AppToastService.Instance.ShowSuccess(value);
            StatusMessage = null;
        }
    }

    partial void OnDeleteDocumentErrorMessageChanged(string? value)
        => OnPropertyChanged(nameof(HasDeleteDocumentError));

    partial void OnPendingDeleteDocumentChanged(DocumentItemViewModel? value)
        => OnPropertyChanged(nameof(DeleteDocumentDialogBody));

    partial void OnIsAgentChatOpenChanged(bool value)
        => AgentSuggestion.NotifyChatOpenChanged(value);

    public void NotifyFloatingAgentStateChanged()
    {
        OnPropertyChanged(nameof(IsFloatingAgentWorking));
        OnPropertyChanged(nameof(IsFloatingAgentUnavailable));
    }

    private void OnWorkspaceAgentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AgentSlotToolViewModel.HasPendingWriteApproval)
            && WorkspaceAgent.HasPendingWriteApproval)
        {
            IsAgentChatOpen = true;
        }

        if (e.PropertyName is nameof(AgentSlotToolViewModel.IsStreaming)
            or nameof(AgentSlotToolViewModel.IsStateRunning)
            or nameof(AgentSlotToolViewModel.IsStateError)
            or nameof(AgentSlotToolViewModel.IsStateStopped)
            or nameof(AgentSlotToolViewModel.IsStateReady)
            or nameof(AgentSlotToolViewModel.IsAgentVerifiedReady)
            or nameof(AgentSlotToolViewModel.RuntimeState))
        {
            NotifyFloatingAgentStateChanged();
        }
    }

    public void OpenAgentSettings()
    {
        IsAgentChatOpen = false;
        _onOpenAgentSettings?.Invoke();
    }

    [RelayCommand]
    public void ToggleAgentChat()
        => IsAgentChatOpen = !IsAgentChatOpen;

    [RelayCommand]
    public void CloseAgentChat()
        => IsAgentChatOpen = false;

    [RelayCommand]
    private void BackToHome() => _onBackToHome();

    [RelayCommand]
    private void DismissError() => ErrorMessage = null;

    [RelayCommand]
    private void DismissStatus() => StatusMessage = null;

    [RelayCommand]
    private void ResetLayout()
    {
        CloseFloatingWindows(DockLayout);
        var newLayout = DockFactory.CreateLayout();
        DockFactory.InitLayout(newLayout);
        DockLayout = newLayout;
        OnPropertyChanged(nameof(WorkspaceTools));
        StatusMessage = Loc.T("Loc.Workspace.LayoutResetSuccess");
    }

    private static IStorageProvider? GetActiveStorageProvider()
        => DesktopStorageHelper.GetActiveStorageProvider();

    private void CloseFloatingWindows(IRootDock? root)
    {
        if (root?.Windows is null || root.Windows.Count == 0)
        {
            return;
        }

        foreach (var window in root.Windows.ToList())
        {
            DockFactory.CloseWindow(window);
        }
    }

    private void RunOnUiThread(Action action)
    {
        if (_disposed)
        {
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }

    private static string FormatTimestamp(DateTimeOffset timestamp)
        => timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        if (_settingsService is not null)
            _settingsService.FormatPreferencesChanged -= OnFormatPreferencesChanged;
        if (_account is not null)
            _account.PropertyChanged -= OnAccountStatePropertyChanged;
        _cloudPasswords.Clear();
        _activeCloudRevision = null;
        _activeCloudRecords = null;
        CancelAutoSave();
        CloseFloatingWindows(DockLayout);
        WorkspaceAgent.PropertyChanged -= OnWorkspaceAgentPropertyChanged;
        FindReplace.Dispose();
        AgentSuggestion.Dispose();
        WorkspaceAgent.Dispose();
        TmMatches.Dispose();
        TbMatches.Dispose();
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }
        _subscriptions.Clear();
    }
}
