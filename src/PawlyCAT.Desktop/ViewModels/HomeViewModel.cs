using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core;
using PawlyCAT.Core.Accounts;
using PawlyCAT.Core.Analytics;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Core.TranslationMemory;
using PawlyCAT.Desktop.Controls;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class HomeViewModel : ViewModelBase, IDisposable
{
    private readonly PawlyCATRuntime _runtime;
    private readonly DesktopSettingsService? _settingsService;
    private readonly AccountViewModel? _account;
    private readonly ProjectCloudSyncService? _projectSync;
    private readonly Action<ProjectDto> _onProjectOpened;
    private readonly Func<string, string?>? _checkDeleteProjectBlocked;
    private readonly List<ProjectDto> _allProjects = [];
    private readonly Dictionary<string, (int DocCount, int TotalSegments, int ConfirmedSegments)> _projectStats = new(StringComparer.Ordinal);
    private readonly List<IDisposable> _subscriptions = [];
    private readonly DispatcherTimer _greetingTimer;
    private CancellationTokenSource? _activityRefreshCts;
    private CancellationTokenSource? _greetingFadeCts;
    private int _greetingLanguageIndex;
    private bool _disposed;

    public ObservableCollection<ProjectCardViewModel> FilteredProjects { get; } = [];
    public CreateProjectWizardViewModel CreateWizard { get; }
    public ProjectSettingsViewModel ProjectSettings { get; }

    public IReadOnlyList<LanguageOption> AvailableLanguages => LanguageCatalog.AllLanguages;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _bannerErrorMessage;

    [ObservableProperty]
    private ProjectCardViewModel? _pendingDeleteProject;

    [ObservableProperty]
    private bool _isDeleteDialogOpen;

    [ObservableProperty]
    private bool _isDeleting;

    [ObservableProperty]
    private string? _deleteErrorMessage;

    public bool HasBannerError => !string.IsNullOrWhiteSpace(BannerErrorMessage);
    public bool HasDeleteError => !string.IsNullOrWhiteSpace(DeleteErrorMessage);
    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);
    public bool HasVisibleProjects => FilteredProjects.Count > 0;
    public bool IsEmptyWorkspace => !IsLoading && _allProjects.Count == 0;
    public bool IsEmptySearchResult => !IsLoading && _allProjects.Count > 0 && FilteredProjects.Count == 0;

    public int TotalProjectCount => _allProjects.Count;

    public int DistinctLanguagePairsCount => _allProjects
        .Select(p => $"{LanguageCatalog.NormalizeIso6391(p.SourceLang)}->{LanguageCatalog.NormalizeIso6391(p.TargetLang)}")
        .Distinct(StringComparer.Ordinal)
        .Count();

    [ObservableProperty]
    private ProjectCardViewModel? _latestProject;

    [ObservableProperty]
    private int _tmLibraryCount;

    [ObservableProperty]
    private int _tbLibraryCount;

    [ObservableProperty]
    private long _totalAssetEntryCount;

    private TranslationActivitySummaryDto? _deviceActivitySummary;
    private bool _usesLegacySyncedTotals;

    [ObservableProperty]
    private TranslationActivitySummaryDto _activitySummary = TranslationActivityAggregator.Build([], 53);

    [ObservableProperty]
    private TranslationHeatmapMode _heatmapMode = TranslationHeatmapMode.Daily;

    [ObservableProperty]
    private string? _hoveredActivityDetail;

    [ObservableProperty]
    private int _localeRevision;

    [ObservableProperty]
    private string _currentGreetingPrefix = string.Empty;

    [ObservableProperty]
    private string _currentGreetingLangCode = "ZH";

    [ObservableProperty]
    private double _greetingOpacity = 1.0;

    [ObservableProperty]
    private string _todayDateStamp = string.Empty;

    [ObservableProperty]
    private bool _isCloudProjectSyncing;

    [ObservableProperty]
    private bool _hasCloudProjectSyncError;

    public bool ShowCloudProjectSync => _account is { IsOnline: true } && _projectSync is not null;

    public string CloudProjectSyncStatusText => IsCloudProjectSyncing
        ? Loc.T("Loc.CloudProjects.Syncing")
        : HasCloudProjectSyncError
            ? Loc.T("Loc.CloudProjects.SyncFailed")
            : Loc.T("Loc.CloudProjects.Synced");

    public string DisplayUserName
    {
        get
        {
            var configured = _settingsService?.EffectiveUserName;
            if (!string.IsNullOrWhiteSpace(configured))
                return configured;

            if (!string.IsNullOrWhiteSpace(Environment.UserName))
                return Environment.UserName;

            return Loc.T("Loc.Home.Greeting.DefaultUserName");
        }
    }

    public bool HasLatestProject => LatestProject is not null;

    public bool IsDailyMode => HeatmapMode == TranslationHeatmapMode.Daily;
    public bool IsWeeklyMode => HeatmapMode == TranslationHeatmapMode.Weekly;
    public bool IsCumulativeMode => HeatmapMode == TranslationHeatmapMode.Cumulative;

    public string TotalWordsDisplay => FormatCompactUnits(ActivitySummary.TotalWords);
    public string TotalWordsTooltip => _usesLegacySyncedTotals
        ? Loc.F("Loc.Home.Kpi.SyncedWordsTooltipFormat", ActivitySummary.TotalWords.ToString("N0", CultureInfo.CurrentUICulture))
        : Loc.F("Loc.Home.Kpi.TotalWordsTooltipFormat",
            ActivitySummary.TotalWords.ToString("N0", CultureInfo.CurrentUICulture), ActivitySummary.ActiveDays);
    public string PeakDayWordsDisplay => FormatCompactUnits(ActivitySummary.PeakDayWords);
    public string PeakDayTooltip => ActivitySummary.PeakDayDate is { } peakDate && ActivitySummary.PeakDayWords > 0
        ? Loc.F("Loc.Home.Kpi.PeakDayTooltipFormat",
            ActivitySummary.PeakDayWords.ToString("N0", CultureInfo.CurrentUICulture),
            peakDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
        : Loc.T("Loc.Home.Kpi.PeakDayEmptyTooltip");
    public string TotalAssetsDisplay => FormatCompactUnits(TotalAssetEntryCount);
    public string AssetsBreakdownTooltip => Loc.F(
        "Loc.Home.Kpi.AssetsTooltipFormat",
        TmLibraryCount,
        TbLibraryCount,
        TotalAssetEntryCount.ToString("N0", CultureInfo.CurrentUICulture));
    public string LongestStreakDisplay => Loc.F("Loc.Home.Kpi.DaysFormat", ActivitySummary.LongestStreakDays);
    public string CurrentStreakDisplay => Loc.F("Loc.Home.Kpi.DaysFormat", ActivitySummary.CurrentStreakDays);
    public string ContinueLatestChipText => LatestProject is null
        ? string.Empty
        : Loc.F("Loc.Home.Heatmap.ContinueChipFormat", LatestProject.Name);
    public string ActivityFooterText => !string.IsNullOrWhiteSpace(HoveredActivityDetail)
        ? HoveredActivityDetail!
        : Loc.F(_usesLegacySyncedTotals ? "Loc.Home.Heatmap.DeviceSummaryFormat" : "Loc.Home.Heatmap.IdleSummaryFormat",
            ActivitySummary.ActiveDays,
            ActivitySummary.WindowWords.ToString("N0", CultureInfo.CurrentUICulture));

    public string LanguagePairsCountText => Loc.F("Loc.Home.LanguagePairsCountFormat", DistinctLanguagePairsCount);
    public string LatestActiveText => LatestProject is null ? string.Empty : Loc.F("Loc.Home.LatestActiveFormat", LatestProject.Name);
    public string TmLibrariesCountText => Loc.F("Loc.Home.TmLibrariesCountFormat", TmLibraryCount);
    public string TbLibrariesCountText => Loc.F("Loc.Home.TbLibrariesCountFormat", TbLibraryCount);
    public string DeleteDialogBody => PendingDeleteProject is null
        ? string.Empty
        : Loc.F("Loc.Home.DeleteDialogBodyFormat", PendingDeleteProject.Name, PendingDeleteProject.LanguagePairText);

    public string ProjectCountSummary
    {
        get
        {
            if (_allProjects.Count == 0)
            {
                return Loc.T("Loc.Home.CountSummaryEmpty");
            }

            if (HasSearchText)
            {
                return Loc.F("Loc.Home.CountSummaryFilteredFormat", FilteredProjects.Count, _allProjects.Count);
            }

            return Loc.F("Loc.Home.CountSummaryTotalFormat", _allProjects.Count);
        }
    }

    public HomeViewModel(
        PawlyCATRuntime runtime,
        Action<ProjectDto> onProjectOpened,
        Func<string, string?>? checkDeleteProjectBlocked = null,
        DesktopSettingsService? settingsService = null,
        AccountViewModel? account = null,
        ProjectCloudSyncService? projectSync = null)
    {
        _runtime = runtime;
        _settingsService = settingsService ?? DesktopSettingsService.Shared;
        _account = account;
        _projectSync = projectSync;
        _onProjectOpened = onProjectOpened;
        _checkDeleteProjectBlocked = checkDeleteProjectBlocked;
        CreateWizard = new CreateProjectWizardViewModel(runtime, OnProjectCreatedFromWizardAsync, _settingsService);
        ProjectSettings = new ProjectSettingsViewModel(runtime, settings => UpsertProject(settings.Project));

        _greetingLanguageIndex = ResolveLanguageIndex(LocalizationService.Instance.CurrentLanguage);
        RefreshGreetingText();
        _greetingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
        _greetingTimer.Tick += OnGreetingTimerTick;
        _greetingTimer.Start();

        if (_settingsService is not null)
        {
            _settingsService.EffectiveUserNameChanged += OnEffectiveUserNameChanged;
        }

        if (_account is not null)
        {
            _account.PropertyChanged += OnAccountPropertyChanged;
            _account.WorkloadChanged += OnAccountWorkloadChanged;
        }

        if (_projectSync is not null)
        {
            _projectSync.SyncStateChanged += OnProjectSyncStateChanged;
        }

        _subscriptions.Add(_runtime.Events.Subscribe<ProjectCreatedEvent>(evt =>
            RunOnUiThread(() =>
            {
                UpsertProject(evt.Project);
                _ = RefreshProjectStatsAsync(evt.Project.Id);
            })));
        _subscriptions.Add(_runtime.Events.Subscribe<ProjectOpenedEvent>(evt =>
            RunOnUiThread(() => UpsertProject(evt.Project))));
        _subscriptions.Add(_runtime.Events.Subscribe<ProjectSettingsUpdatedEvent>(evt =>
            RunOnUiThread(() => UpsertProject(evt.Settings.Project))));
        _subscriptions.Add(_runtime.Events.Subscribe<ProjectDeletedEvent>(evt =>
            RunOnUiThread(() => RemoveProject(evt.ProjectId))));
        _subscriptions.Add(_runtime.Events.Subscribe<DocumentImportedEvent>(evt =>
            RunOnUiThread(() => _ = RefreshProjectStatsAsync(evt.Document.ProjectId))));
        _subscriptions.Add(_runtime.Events.Subscribe<DocumentDeletedEvent>(evt =>
            RunOnUiThread(() =>
            {
                _ = RefreshProjectStatsAsync(evt.ProjectId);
                ScheduleActivityRefresh();
            })));
        _subscriptions.Add(_runtime.Events.Subscribe<SegmentUpdatedEvent>(evt =>
            RunOnUiThread(() =>
            {
                _ = RefreshProjectStatsAsync(evt.Segment.ProjectId);
                ScheduleActivityRefresh();
            })));
        _subscriptions.Add(_runtime.Events.Subscribe<TmLibraryUpsertedEvent>(_ =>
            RunOnUiThread(ScheduleAssetMetricsRefresh)));
        _subscriptions.Add(_runtime.Events.Subscribe<TmLibraryDeletedEvent>(_ =>
            RunOnUiThread(ScheduleAssetMetricsRefresh)));
        _subscriptions.Add(_runtime.Events.Subscribe<TbLibraryUpsertedEvent>(_ =>
            RunOnUiThread(ScheduleAssetMetricsRefresh)));
        _subscriptions.Add(_runtime.Events.Subscribe<TbLibraryDeletedEvent>(_ =>
            RunOnUiThread(ScheduleAssetMetricsRefresh)));
        _subscriptions.Add(_runtime.Events.Subscribe<TmEntryUpsertedEvent>(_ =>
            RunOnUiThread(ScheduleAssetMetricsRefresh)));
        _subscriptions.Add(_runtime.Events.Subscribe<TmEntryDeletedEvent>(_ =>
            RunOnUiThread(ScheduleAssetMetricsRefresh)));
        _subscriptions.Add(_runtime.Events.Subscribe<TbEntryUpsertedEvent>(_ =>
            RunOnUiThread(ScheduleAssetMetricsRefresh)));
        _subscriptions.Add(_runtime.Events.Subscribe<TbEntryDeletedEvent>(_ =>
            RunOnUiThread(ScheduleAssetMetricsRefresh)));

        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, string e)
    {
        RunOnUiThread(() =>
        {
            LocaleRevision++;
            _greetingLanguageIndex = ResolveLanguageIndex(LocalizationService.Instance.CurrentLanguage);
            _greetingFadeCts?.Cancel();
            _greetingFadeCts?.Dispose();
            _greetingFadeCts = null;
            GreetingOpacity = 1.0;
            RefreshGreetingText();
            OnPropertyChanged(nameof(DisplayUserName));
            OnPropertyChanged(nameof(LanguagePairsCountText));
            OnPropertyChanged(nameof(LatestActiveText));
            OnPropertyChanged(nameof(ContinueLatestChipText));
            OnPropertyChanged(nameof(TmLibrariesCountText));
            OnPropertyChanged(nameof(TbLibrariesCountText));
            NotifyActivityProperties();
            OnPropertyChanged(nameof(AssetsBreakdownTooltip));
            OnPropertyChanged(nameof(DeleteDialogBody));
            OnPropertyChanged(nameof(ProjectCountSummary));
            OnPropertyChanged(nameof(CloudProjectSyncStatusText));
            LatestProject?.RefreshLocalization();
            foreach (var card in FilteredProjects)
                card.RefreshLocalization();
            CreateWizard.RefreshLocalization();
            ProjectSettings.RefreshLocalization();
        });
    }

    partial void OnSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchText));
        ApplyFilter();
    }

    partial void OnBannerErrorMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(HasBannerError));
        if (!string.IsNullOrWhiteSpace(value))
        {
            PawlyCAT.Desktop.Services.AppToastService.Instance.ShowError(value);
            BannerErrorMessage = null;
        }
    }

    partial void OnDeleteErrorMessageChanged(string? value)
        => OnPropertyChanged(nameof(HasDeleteError));

    partial void OnIsLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsEmptyWorkspace));
        OnPropertyChanged(nameof(IsEmptySearchResult));
    }

    partial void OnLatestProjectChanged(ProjectCardViewModel? value)
    {
        OnPropertyChanged(nameof(HasLatestProject));
        OnPropertyChanged(nameof(LatestActiveText));
        OnPropertyChanged(nameof(ContinueLatestChipText));
    }

    partial void OnTmLibraryCountChanged(int value)
    {
        OnPropertyChanged(nameof(TmLibrariesCountText));
        OnPropertyChanged(nameof(AssetsBreakdownTooltip));
    }

    partial void OnTbLibraryCountChanged(int value)
    {
        OnPropertyChanged(nameof(TbLibrariesCountText));
        OnPropertyChanged(nameof(AssetsBreakdownTooltip));
    }

    partial void OnTotalAssetEntryCountChanged(long value)
    {
        OnPropertyChanged(nameof(TotalAssetsDisplay));
        OnPropertyChanged(nameof(AssetsBreakdownTooltip));
    }

    private void OnAccountWorkloadChanged(object? sender, EventArgs e) =>
        RunOnUiThread(ApplyEffectiveActivity);

    private void ApplyEffectiveActivity()
    {
        if (_disposed || _deviceActivitySummary is not { } device)
            return;

        var summary = device;
        var usesLegacySyncedTotals = false;
        try
        {
            if (_account?.GetEffectiveWorkload(device) is { } effective)
            {
                summary = CloudWorkloadActivity.Render(effective, device);
                usesLegacySyncedTotals = effective.Days is null;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or System.Text.Json.JsonException or OverflowException)
        {
            // Keep the device statistics available if the restored copy cannot be read.
        }

        var legacyStatusChanged = _usesLegacySyncedTotals != usesLegacySyncedTotals;
        _usesLegacySyncedTotals = usesLegacySyncedTotals;
        if (!Equals(ActivitySummary, summary))
        {
            ActivitySummary = summary;
            HoveredActivityDetail = null;
        }
        else if (legacyStatusChanged)
        {
            NotifyActivityProperties();
        }
    }

    partial void OnActivitySummaryChanged(TranslationActivitySummaryDto value)
        => NotifyActivityProperties();

    partial void OnHeatmapModeChanged(TranslationHeatmapMode value)
    {
        OnPropertyChanged(nameof(IsDailyMode));
        OnPropertyChanged(nameof(IsWeeklyMode));
        OnPropertyChanged(nameof(IsCumulativeMode));
    }

    partial void OnHoveredActivityDetailChanged(string? value)
        => OnPropertyChanged(nameof(ActivityFooterText));

    partial void OnIsCloudProjectSyncingChanged(bool value)
        => OnPropertyChanged(nameof(CloudProjectSyncStatusText));

    partial void OnHasCloudProjectSyncErrorChanged(bool value)
        => OnPropertyChanged(nameof(CloudProjectSyncStatusText));

    [RelayCommand]
    private async Task SyncCloudProjectsAsync()
    {
        if (_projectSync is null || !ShowCloudProjectSync || IsCloudProjectSyncing || _disposed)
            return;

        try
        {
            await _projectSync.SyncNowAsync();
        }
        catch (Exception)
        {
            // SyncStateChanged reports sync failure cleanly to the indicator.
        }
    }

    private void OnAccountPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AccountViewModel.IsOnline) or nameof(AccountViewModel.HasProfile))
        {
            RunOnUiThread(() =>
            {
                if (!ShowCloudProjectSync)
                {
                    IsCloudProjectSyncing = false;
                    HasCloudProjectSyncError = false;
                }
                OnPropertyChanged(nameof(ShowCloudProjectSync));
                OnPropertyChanged(nameof(CloudProjectSyncStatusText));
            });
        }
    }

    private void OnProjectSyncStateChanged(object? sender, ProjectSyncStateChangedEventArgs e)
    {
        RunOnUiThread(() =>
        {
            IsCloudProjectSyncing = e.IsSyncing;
            HasCloudProjectSyncError = !string.IsNullOrEmpty(e.LastError);
            OnPropertyChanged(nameof(CloudProjectSyncStatusText));
        });
    }

    [RelayCommand]
    private void SetDailyMode() => HeatmapMode = TranslationHeatmapMode.Daily;

    [RelayCommand]
    private void SetWeeklyMode() => HeatmapMode = TranslationHeatmapMode.Weekly;

    [RelayCommand]
    private void SetCumulativeMode() => HeatmapMode = TranslationHeatmapMode.Cumulative;

    partial void OnPendingDeleteProjectChanged(ProjectCardViewModel? value)
        => OnPropertyChanged(nameof(DeleteDialogBody));

    [RelayCommand]
    private Task OpenLatestProjectAsync()
        => OpenProjectAsync(LatestProject);

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsLoading)
        {
            return;
        }

        IsLoading = true;
        BannerErrorMessage = null;

        try
        {
            var result = await _runtime.Commands.ExecuteAsync<ListProjectsInput, IReadOnlyList<ProjectDto>>(
                ProjectCommandNames.List,
                new ListProjectsInput());

            if (!result.Success)
            {
                BannerErrorMessage = result.Error?.Message ?? Loc.T("Loc.Home.LoadFailed");
                return;
            }

            _allProjects.Clear();
            if (result.Data is not null)
            {
                _allProjects.AddRange(result.Data);
            }

            ApplyFilter();
            _ = RefreshAllProjectStatsAsync();
            _ = RefreshAssetMetricsAsync();
            _ = RefreshActivityAsync();
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ScheduleAssetMetricsRefresh()
    {
        if (!_disposed)
        {
            _ = RefreshAssetMetricsAsync();
        }
    }

    private async Task RefreshAssetMetricsAsync()
    {
        if (_disposed)
        {
            return;
        }

        var tmTask = _runtime.Commands.ExecuteAsync<ListTmLibrariesInput, IReadOnlyList<TmLibraryDto>>(
            TmCommandNames.LibraryList,
            new ListTmLibrariesInput());
        var tbTask = _runtime.Commands.ExecuteAsync<ListTbLibrariesInput, IReadOnlyList<TbLibraryDto>>(
            TbCommandNames.LibraryList,
            new ListTbLibrariesInput());

        await Task.WhenAll(tmTask, tbTask);
        if (_disposed)
        {
            return;
        }

        var tmLibs = (await tmTask).Data ?? [];
        var tbLibs = (await tbTask).Data ?? [];

        RunOnUiThread(() =>
        {
            TmLibraryCount = tmLibs.Count;
            TbLibraryCount = tbLibs.Count;
            TotalAssetEntryCount = tmLibs.Sum(l => l.EntryCount) + tbLibs.Sum(l => l.EntryCount);
        });
    }

    private void ScheduleActivityRefresh()
    {
        if (_disposed)
            return;

        _activityRefreshCts?.Cancel();
        _activityRefreshCts?.Dispose();
        var cts = new CancellationTokenSource();
        _activityRefreshCts = cts;
        _ = DebouncedRefreshActivityAsync(cts.Token);
    }

    private async Task DebouncedRefreshActivityAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(250, token);
            if (!token.IsCancellationRequested && !_disposed)
            {
                await RefreshActivityAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RefreshActivityAsync()
    {
        if (_disposed)
            return;

        try
        {
            var summary = await _runtime.GetTranslationActivityAsync(53);
            if (!_disposed)
            {
                RunOnUiThread(() =>
                {
                    _deviceActivitySummary = summary;
                    ApplyEffectiveActivity();
                });
            }
        }
        catch
        {
        }
    }

    private void NotifyActivityProperties()
    {
        OnPropertyChanged(nameof(TotalWordsDisplay));
        OnPropertyChanged(nameof(TotalWordsTooltip));
        OnPropertyChanged(nameof(PeakDayWordsDisplay));
        OnPropertyChanged(nameof(PeakDayTooltip));
        OnPropertyChanged(nameof(LongestStreakDisplay));
        OnPropertyChanged(nameof(CurrentStreakDisplay));
        OnPropertyChanged(nameof(ActivityFooterText));
    }

    private static string FormatCompactUnits(long count)
    {
        var lang = LocalizationService.Instance.CurrentLanguage;
        if (lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            if (count >= 100_000_000)
                return $"{count / 100_000_000d:0.##}亿";
            if (count >= 10_000)
                return $"{count / 10_000d:0.#}万";
            return count.ToString("N0", CultureInfo.CurrentUICulture);
        }

        if (count >= 1_000_000)
            return $"{count / 1_000_000d:0.##}M";
        if (count >= 1_000)
            return $"{count / 1_000d:0.#}k";
        return count.ToString("N0", CultureInfo.CurrentUICulture);
    }

    private async Task RefreshAllProjectStatsAsync()
    {
        var ids = _allProjects.Select(p => p.Id).ToArray();
        foreach (var id in ids)
        {
            if (_disposed) return;
            await RefreshProjectStatsAsync(id);
        }
    }

    private async Task RefreshProjectStatsAsync(string projectId)
    {
        if (_disposed || string.IsNullOrWhiteSpace(projectId))
        {
            return;
        }

        var result = await _runtime.Commands.ExecuteAsync<ListDocumentsInput, IReadOnlyList<DocumentDto>>(
            DocumentCommandNames.List,
            new ListDocumentsInput(projectId));

        if (_disposed || !result.Success || result.Data is null)
        {
            return;
        }

        var docCount = result.Data.Count;
        var totalSegments = result.Data.Sum(d => d.SegmentCount);
        var confirmedSegments = result.Data.Sum(d => d.ConfirmedCount);

        RunOnUiThread(() =>
        {
            _projectStats[projectId] = (docCount, totalSegments, confirmedSegments);
            foreach (var card in FilteredProjects)
            {
                if (card.Id == projectId)
                {
                    card.UpdateStats(docCount, totalSegments, confirmedSegments);
                }
            }

            if (LatestProject?.Id == projectId)
            {
                LatestProject.UpdateStats(docCount, totalSegments, confirmedSegments);
            }
        });
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchText = string.Empty;
    }

    [RelayCommand]
    private void DismissBannerError()
    {
        BannerErrorMessage = null;
    }

    [RelayCommand]
    private Task OpenCreateDialogAsync() => CreateWizard.OpenAsync();

    [RelayCommand]
    private Task OpenProjectSettingsAsync(ProjectCardViewModel? card)
        => card is null ? Task.CompletedTask : ProjectSettings.OpenAsync(card.Id);

    private async Task OnProjectCreatedFromWizardAsync(ProjectDto createdProject, bool openWorkspaceAfterCreate)
    {
        UpsertProject(createdProject);
        _ = RefreshProjectStatsAsync(createdProject.Id);

        if (openWorkspaceAfterCreate)
        {
            await OpenProjectByIdAsync(createdProject.Id);
        }
    }

    [RelayCommand]
    private Task OpenProjectAsync(ProjectCardViewModel? card)
        => card is null ? Task.CompletedTask : OpenProjectByIdAsync(card.Id);

    private async Task OpenProjectByIdAsync(string projectId)
    {
        BannerErrorMessage = null;
        var result = await _runtime.Commands.ExecuteAsync<OpenProjectInput, ProjectDto>(
            ProjectCommandNames.Open,
            new OpenProjectInput(projectId));

        if (!result.Success || result.Data is null)
        {
            BannerErrorMessage = result.Error?.Message ?? Loc.T("Loc.Home.OpenFailed");
            return;
        }

        UpsertProject(result.Data);
        _onProjectOpened(result.Data);
    }

    [RelayCommand]
    private void RequestDeleteProject(ProjectCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        var blockMessage = _checkDeleteProjectBlocked?.Invoke(card.Id);
        if (!string.IsNullOrWhiteSpace(blockMessage))
        {
            BannerErrorMessage = blockMessage;
            return;
        }

        PendingDeleteProject = card;
        DeleteErrorMessage = null;
        IsDeleteDialogOpen = true;
    }

    [RelayCommand]
    private void CancelDelete()
    {
        if (IsDeleting)
        {
            return;
        }

        IsDeleteDialogOpen = false;
        PendingDeleteProject = null;
        DeleteErrorMessage = null;
    }

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        if (IsDeleting || PendingDeleteProject is null)
        {
            return;
        }

        var blockMessage = _checkDeleteProjectBlocked?.Invoke(PendingDeleteProject.Id);
        if (!string.IsNullOrWhiteSpace(blockMessage))
        {
            DeleteErrorMessage = blockMessage;
            return;
        }

        IsDeleting = true;
        DeleteErrorMessage = null;

        try
        {
            var targetId = PendingDeleteProject.Id;
            var result = await _runtime.Commands.ExecuteAsync<DeleteProjectInput, DeleteProjectResult>(
                ProjectCommandNames.Delete,
                new DeleteProjectInput(targetId));

            if (!result.Success)
            {
                DeleteErrorMessage = result.Error?.Message ?? Loc.T("Loc.Home.DeleteFailed");
                return;
            }

            RemoveProject(targetId);
            IsDeleteDialogOpen = false;
            PendingDeleteProject = null;
        }
        finally
        {
            IsDeleting = false;
        }
    }

    private void UpsertProject(ProjectDto project)
    {
        var existingIndex = _allProjects.FindIndex(item => item.Id == project.Id);
        if (existingIndex >= 0)
        {
            _allProjects[existingIndex] = project;
        }
        else
        {
            _allProjects.Add(project);
        }

        _allProjects.Sort(CompareProjects);
        ApplyFilter();
    }

    private void RemoveProject(string projectId)
    {
        var removedCount = _allProjects.RemoveAll(item => item.Id == projectId);
        if (removedCount > 0)
        {
            ApplyFilter();
        }
    }

    private void ApplyFilter()
    {
        var query = SearchText.Trim();
        IEnumerable<ProjectDto> matches = _allProjects;

        if (!string.IsNullOrEmpty(query))
        {
            matches = _allProjects.Where(project =>
                project.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || project.SourceLang.Contains(query, StringComparison.OrdinalIgnoreCase)
                || project.TargetLang.Contains(query, StringComparison.OrdinalIgnoreCase)
                || LanguageCatalog.Resolve(project.SourceLang).DisplayText.Contains(query, StringComparison.OrdinalIgnoreCase)
                || LanguageCatalog.Resolve(project.TargetLang).DisplayText.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (project.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        FilteredProjects.Clear();
        foreach (var project in matches)
        {
            _projectStats.TryGetValue(project.Id, out var stats);
            FilteredProjects.Add(new ProjectCardViewModel(
                project,
                OpenProjectCommand,
                OpenProjectSettingsCommand,
                RequestDeleteProjectCommand,
                stats.DocCount,
                stats.TotalSegments,
                stats.ConfirmedSegments));
        }

        if (_allProjects.Count > 0)
        {
            _projectStats.TryGetValue(_allProjects[0].Id, out var latestStats);
            LatestProject = new ProjectCardViewModel(
                _allProjects[0],
                OpenProjectCommand,
                OpenProjectSettingsCommand,
                RequestDeleteProjectCommand,
                latestStats.DocCount,
                latestStats.TotalSegments,
                latestStats.ConfirmedSegments);
        }
        else
        {
            LatestProject = null;
        }

        OnPropertyChanged(nameof(HasVisibleProjects));
        OnPropertyChanged(nameof(IsEmptyWorkspace));
        OnPropertyChanged(nameof(IsEmptySearchResult));
        OnPropertyChanged(nameof(TotalProjectCount));
        OnPropertyChanged(nameof(DistinctLanguagePairsCount));
        OnPropertyChanged(nameof(LanguagePairsCountText));
        OnPropertyChanged(nameof(ProjectCountSummary));
    }

    private static int CompareProjects(ProjectDto left, ProjectDto right)
    {
        var leftActivity = GetLatestActivity(left);
        var rightActivity = GetLatestActivity(right);
        var activityComparison = rightActivity.CompareTo(leftActivity);
        if (activityComparison != 0)
        {
            return activityComparison;
        }

        var updatedComparison = right.UpdatedAt.CompareTo(left.UpdatedAt);
        if (updatedComparison != 0)
        {
            return updatedComparison;
        }

        var leftOpened = left.LastOpenedAt ?? left.UpdatedAt;
        var rightOpened = right.LastOpenedAt ?? right.UpdatedAt;
        var openedComparison = rightOpened.CompareTo(leftOpened);
        if (openedComparison != 0)
        {
            return openedComparison;
        }

        return string.Compare(left.Id, right.Id, StringComparison.Ordinal);
    }

    private static DateTimeOffset GetLatestActivity(ProjectDto project)
    {
        if (!project.LastOpenedAt.HasValue)
        {
            return project.UpdatedAt;
        }

        return project.LastOpenedAt.Value > project.UpdatedAt
            ? project.LastOpenedAt.Value
            : project.UpdatedAt;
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

    private void OnEffectiveUserNameChanged(object? sender, EventArgs e)
    {
        RunOnUiThread(() => OnPropertyChanged(nameof(DisplayUserName)));
    }

    private async void OnGreetingTimerTick(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        _greetingFadeCts?.Cancel();
        _greetingFadeCts?.Dispose();
        var cts = new CancellationTokenSource();
        _greetingFadeCts = cts;
        var token = cts.Token;

        try
        {
            GreetingOpacity = 0.0;
            await Task.Delay(420, token);
            if (_disposed || token.IsCancellationRequested)
                return;

            _greetingLanguageIndex = (_greetingLanguageIndex + 1) % GreetingLanguages.Length;
            RefreshGreetingText();
            GreetingOpacity = 1.0;
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (!_disposed)
                GreetingOpacity = 1.0;
        }
    }

    private void RefreshGreetingText()
    {
        var now = DateTime.Now;
        var (code, prefix) = GetGreetingFor(now, _greetingLanguageIndex);
        CurrentGreetingLangCode = code;
        CurrentGreetingPrefix = prefix;
        TodayDateStamp = $"{now:yyyy-MM-dd} · {now.ToString("ddd", CultureInfo.InvariantCulture).ToUpperInvariant()}";
    }

    private readonly record struct GreetingEntry(
        string Code,
        string Morning,
        string Noon,
        string Afternoon,
        string Evening);

    private static readonly GreetingEntry[] GreetingLanguages =
    [
        new("ZH", "早上好，", "中午好，", "下午好，", "晚上好，"),
        new("EN", "Good morning,", "Good midday,", "Good afternoon,", "Good evening,"),
        new("FR", "Bonjour,", "Bon midi,", "Bon après-midi,", "Bonsoir,"),
        new("DE", "Guten Morgen,", "Guten Mittag,", "Guten Nachmittag,", "Guten Abend,"),
        new("IT", "Buongiorno,", "Buon mezzogiorno,", "Buon pomeriggio,", "Buonasera,"),
        new("KO", "좋은 아침이에요,", "즐거운 점심이에요,", "좋은 오후예요,", "좋은 저녁이에요,"),
        new("JA", "おはようございます、", "こんにちは、", "よい午後を、", "こんばんは、"),
        new("RU", "Доброе утро,", "Добрый день,", "Добрый день,", "Добрый вечер,"),
        new("UK", "Доброго ранку,", "Добрий день,", "Доброго дня,", "Добрий вечір,"),
        new("ES", "Buenos días,", "Buen mediodía,", "Buenas tardes,", "Buenas noches,"),
        new("PT", "Bom dia,", "Bom meio-dia,", "Boa tarde,", "Boa noite,"),
        new("YUE", "早晨，", "午安，", "晏晝好，", "晚上好，"),
        new("AR", "صباح الخير،", "نهارك سعيد،", "مساء الخير،", "مساء الخير،")
    ];

    private static (string Code, string Prefix) GetGreetingFor(DateTime localNow, int langIndex)
    {
        var minutes = localNow.Hour * 60 + localNow.Minute;
        var entry = GreetingLanguages[Math.Abs(langIndex) % GreetingLanguages.Length];
        var prefix = minutes switch
        {
            >= 300 and <= 689 => entry.Morning,   // 05:00 - 11:29
            >= 690 and <= 809 => entry.Noon,      // 11:30 - 13:29
            >= 810 and <= 1079 => entry.Afternoon,// 13:30 - 17:59
            _ => entry.Evening                    // 18:00 - 04:59
        };
        return (entry.Code, prefix);
    }

    private static int ResolveLanguageIndex(string? lang)
    {
        if (string.Equals(lang, LocalizationService.EnUs, StringComparison.OrdinalIgnoreCase))
            return 1;
        if (string.Equals(lang, LocalizationService.EsEs, StringComparison.OrdinalIgnoreCase))
            return 9;
        return 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _greetingTimer.Stop();
        _greetingTimer.Tick -= OnGreetingTimerTick;
        _greetingFadeCts?.Cancel();
        _greetingFadeCts?.Dispose();
        _greetingFadeCts = null;
        _activityRefreshCts?.Cancel();
        _activityRefreshCts?.Dispose();
        _activityRefreshCts = null;
        if (_settingsService is not null)
        {
            _settingsService.EffectiveUserNameChanged -= OnEffectiveUserNameChanged;
        }
        if (_account is not null)
        {
            _account.PropertyChanged -= OnAccountPropertyChanged;
            _account.WorkloadChanged -= OnAccountWorkloadChanged;
        }
        if (_projectSync is not null)
        {
            _projectSync.SyncStateChanged -= OnProjectSyncStateChanged;
        }
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }
        _subscriptions.Clear();
    }
}
