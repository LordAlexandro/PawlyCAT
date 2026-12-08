using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core;
using PawlyCAT.Core.Agent;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.PreTranslation;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Core.TranslationMemory;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.Services;

namespace PawlyCAT.Desktop.ViewModels;

public sealed class StagedImportFileViewModel : ViewModelBase
{
    public string FilePath { get; }
    public string FileName { get; }
    public string Extension { get; }
    public long FileSizeBytes { get; }
    public string FileSizeText { get; }
    public string? CanonicalFormat { get; }
    public bool IsSupported => CanonicalFormat is not null;
    public string FormatBadge { get; }

    public string StatusText => IsSupported
        ? Loc.T("Loc.CreateWizard.FileSupported")
        : Loc.T("Loc.CreateWizard.FileUnsupported");

    public StagedImportFileViewModel(string normalizedFullPath, long fileSizeBytes)
    {
        FilePath = normalizedFullPath;
        FileName = Path.GetFileName(normalizedFullPath);
        Extension = Path.GetExtension(normalizedFullPath);
        FileSizeBytes = Math.Max(0, fileSizeBytes);
        FileSizeText = FormatFileSize(FileSizeBytes);
        CanonicalFormat = DocumentCodecRegistry.NormalizeFormat(Extension);
        FormatBadge = CanonicalFormat is not null
            ? CanonicalFormat.ToUpperInvariant()
            : string.IsNullOrWhiteSpace(Extension)
                ? "?"
                : Extension.TrimStart('.').ToUpperInvariant();
    }

    public void RefreshLocalization() => OnPropertyChanged(nameof(StatusText));

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return $"{(bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture)} KB";
        return $"{(bytes / (1024.0 * 1024.0)).ToString("0.##", CultureInfo.InvariantCulture)} MB";
    }
}

public sealed partial class WizardTmMountRowViewModel : ViewModelBase
{
    public string LibraryId { get; }
    public string Name { get; }
    public string? SourceLang { get; }
    public string? TargetLang { get; }
    public long EntryCount { get; }

    public LanguageOption SourceLanguageOption => LanguageCatalog.ResolveOptional(SourceLang);
    public LanguageOption TargetLanguageOption => LanguageCatalog.ResolveOptional(TargetLang);
    public string EntryCountText => Loc.F("Loc.Common.EntryCountFormat", EntryCount);

    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private bool _syncOnConfirm = true;
    [ObservableProperty] private int _priority;
    [ObservableProperty] private string _rankBadgeText = "#1";
    [ObservableProperty] private bool _canMoveUp;
    [ObservableProperty] private bool _canMoveDown;

    public WizardTmMountRowViewModel(TmLibraryDto library, int priority = 0)
    {
        LibraryId = library.Id;
        Name = library.Name;
        SourceLang = library.SourceLang;
        TargetLang = library.TargetLang;
        EntryCount = library.EntryCount;
        _priority = priority;
    }

    public void UpdatePosition(int index, int count, int rankOffset)
    {
        Priority = index;
        RankBadgeText = $"#{index + 1 + rankOffset}";
        CanMoveUp = index > 0;
        CanMoveDown = index < count - 1;
    }

    public void RefreshLocalization() => OnPropertyChanged(nameof(EntryCountText));
}

public sealed partial class WizardTbMountRowViewModel : ViewModelBase
{
    public string LibraryId { get; }
    public string Name { get; }
    public string? SourceLang { get; }
    public string? TargetLang { get; }
    public long EntryCount { get; }

    public LanguageOption SourceLanguageOption => LanguageCatalog.ResolveOptional(SourceLang);
    public LanguageOption TargetLanguageOption => LanguageCatalog.ResolveOptional(TargetLang);
    public string EntryCountText => Loc.F("Loc.Common.EntryCountFormat", EntryCount);

    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private bool _autoSync = true;
    [ObservableProperty] private int _priority;
    [ObservableProperty] private string _rankBadgeText = "#1";
    [ObservableProperty] private bool _canMoveUp;
    [ObservableProperty] private bool _canMoveDown;

    public WizardTbMountRowViewModel(TbLibraryDto library, int priority = 0)
    {
        LibraryId = library.Id;
        Name = library.Name;
        SourceLang = library.SourceLang;
        TargetLang = library.TargetLang;
        EntryCount = library.EntryCount;
        _priority = priority;
    }

    public void UpdatePosition(int index, int count, int rankOffset)
    {
        Priority = index;
        RankBadgeText = $"#{index + 1 + rankOffset}";
        CanMoveUp = index > 0;
        CanMoveDown = index < count - 1;
    }

    public void RefreshLocalization() => OnPropertyChanged(nameof(EntryCountText));
}

public sealed partial class LibraryPickerItemViewModel : ViewModelBase
{
    public string LibraryId { get; }
    public string Name { get; }
    public string? SourceLang { get; }
    public string? TargetLang { get; }
    public long EntryCount { get; }
    public bool IsLanguageMatch { get; }
    public bool IsAlreadyAdded { get; }
    public bool CanSelect => !IsAlreadyAdded;

    public LanguageOption SourceLanguageOption => LanguageCatalog.ResolveOptional(SourceLang);
    public LanguageOption TargetLanguageOption => LanguageCatalog.ResolveOptional(TargetLang);
    public string EntryCountText => Loc.F("Loc.Common.EntryCountFormat", EntryCount);

    [ObservableProperty]
    private bool _isSelected;

    public LibraryPickerItemViewModel(
        string libraryId,
        string name,
        string? sourceLang,
        string? targetLang,
        long entryCount,
        bool isLanguageMatch,
        bool isAlreadyAdded)
    {
        LibraryId = libraryId;
        Name = name;
        SourceLang = sourceLang;
        TargetLang = targetLang;
        EntryCount = entryCount;
        IsLanguageMatch = isLanguageMatch;
        IsAlreadyAdded = isAlreadyAdded;
    }

    public void RefreshLocalization() => OnPropertyChanged(nameof(EntryCountText));
}

public sealed partial class CreateProjectWizardViewModel : ViewModelBase
{
    private readonly PawlyCATRuntime _runtime;
    private readonly Func<ProjectDto, bool, Task> _onProjectCreatedAsync;
    private readonly DesktopSettingsService? _settingsService;

    private readonly List<TmLibraryDto> _allTmLibraries = [];
    private readonly List<TbLibraryDto> _allTbLibraries = [];
    private readonly List<LibraryPickerItemViewModel> _allPickerItems = [];

    private string? _autoFilledProjectName;
    private bool _dedicatedTmNameManuallyEdited;
    private bool _dedicatedTbNameManuallyEdited;
    private bool _updatingDedicatedNamesInternally;
    private bool _updatingOpenWorkspaceInternally;
    private CancellationTokenSource? _preTranslateCts;

    public ObservableCollection<StagedImportFileViewModel> StagedFiles { get; } = [];
    public ObservableCollection<WizardTmMountRowViewModel> SelectedTmMounts { get; } = [];
    public ObservableCollection<WizardTbMountRowViewModel> SelectedTbMounts { get; } = [];
    public ObservableCollection<LibraryPickerItemViewModel> FilteredPickerItems { get; } = [];

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private int _currentStep = 1;
    [ObservableProperty] private int _assetSubStep = 1;
    [ObservableProperty] private string _projectName = string.Empty;
    [ObservableProperty] private LanguageOption _selectedSourceLanguage = LanguageCatalog.DefaultSourceLanguage;
    [ObservableProperty] private LanguageOption _selectedTargetLanguage = LanguageCatalog.DefaultTargetLanguage;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private bool _isDragOver;
    [ObservableProperty] private bool _isLoadingLibraries;

    [ObservableProperty] private bool _createDedicatedTm;
    [ObservableProperty] private string _dedicatedTmName = string.Empty;
    [ObservableProperty] private bool _createDedicatedTb;
    [ObservableProperty] private string _dedicatedTbName = string.Empty;

    // Shared '+' Library Picker Sub-Modal
    [ObservableProperty] private bool _isLibraryPickerOpen;
    [ObservableProperty] private bool _isTmPickerMode = true;
    [ObservableProperty] private string _libraryPickerSearchText = string.Empty;

    // Step 3: 2-Row Sequential Pre-Translation Pipeline (01 TM -> 02 AI)
    [ObservableProperty] private bool _enableTmPreFill;
    [ObservableProperty] private bool _enableAiPreTranslate;
    [ObservableProperty] private int _tmMinMatchPercent = 85;
    [ObservableProperty] private bool _confirmExactTmMatches;
    [ObservableProperty] private bool _skipExistingTranslations = true;
    [ObservableProperty] private bool _useMountedTbTermsForAi = true;

    [ObservableProperty] private bool _openWorkspaceAfterCreate = true;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private bool _isCreating;
    [ObservableProperty] private bool _isPreTranslating;
    [ObservableProperty] private string? _creatingProgressText;
    [ObservableProperty] private double _creatingProgressPercent;
    [ObservableProperty] private bool _isCreatingIndeterminate = true;

    // Step visibility
    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public bool IsStep2Tm => CurrentStep == 2 && AssetSubStep == 1;
    public bool IsStep2Tb => CurrentStep == 2 && AssetSubStep == 2;
    public bool IsStep3 => CurrentStep == 3;
    public bool IsStep1Completed => CurrentStep > 1;
    public bool IsStep2Completed => CurrentStep > 2;

    public string SubStepTmTabText => Loc.F("Loc.CreateWizard.SubStepTmCountFormat", MountedTmCount);
    public string SubStepTbTabText => Loc.F("Loc.CreateWizard.SubStepTbCountFormat", MountedTbCount);

    public int RemainingAvailableTmCount => _allTmLibraries.Count(l => SelectedTmMounts.All(m => m.LibraryId != l.Id));
    public int RemainingAvailableTbCount => _allTbLibraries.Count(l => SelectedTbMounts.All(m => m.LibraryId != l.Id));
    public string AddExistingTmButtonText => RemainingAvailableTmCount > 0
        ? Loc.F("Loc.CreateWizard.AddExistingTmCountFormat", RemainingAvailableTmCount)
        : Loc.T("Loc.CreateWizard.AddExistingTmBtn");
    public string AddExistingTbButtonText => RemainingAvailableTbCount > 0
        ? Loc.F("Loc.CreateWizard.AddExistingTbCountFormat", RemainingAvailableTbCount)
        : Loc.T("Loc.CreateWizard.AddExistingTbBtn");

    public bool IsTbPickerMode => !IsTmPickerMode;
    public string LibraryPickerTitle => IsTmPickerMode
        ? Loc.T("Loc.CreateWizard.PickerTitleTm")
        : Loc.T("Loc.CreateWizard.PickerTitleTb");
    public bool HasFilteredPickerItems => FilteredPickerItems.Count > 0;
    public int PendingPickerSelectedCount => _allPickerItems.Count(i => i.IsSelected && !i.IsAlreadyAdded);
    public bool HasMultipleSelectablePickerItems => FilteredPickerItems.Count(i => !i.IsAlreadyAdded) > 1;
    public bool HasAnyPickerSelection => PendingPickerSelectedCount > 0;
    public bool CanConfirmLibraryPicker => PendingPickerSelectedCount > 0;
    public string ConfirmPickerButtonText => PendingPickerSelectedCount > 0
        ? Loc.F("Loc.CreateWizard.PickerConfirmCountFormat", PendingPickerSelectedCount)
        : Loc.T("Loc.CreateWizard.PickerConfirm");

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasCreatingProgress => !string.IsNullOrWhiteSpace(CreatingProgressText);
    public bool HasStagedFiles => StagedFiles.Count > 0;
    public int SupportedStagedCount => StagedFiles.Count(f => f.IsSupported);
    public bool HasSupportedStagedFiles => SupportedStagedCount > 0;
    public bool ShowNoDocsPreTranslateNotice => !HasSupportedStagedFiles;
    public int UnsupportedStagedCount => StagedFiles.Count(f => !f.IsSupported);
    public bool HasUnsupportedStagedFiles => UnsupportedStagedCount > 0;
    public bool HasSelectedTmMounts => SelectedTmMounts.Count > 0;
    public bool HasSelectedTbMounts => SelectedTbMounts.Count > 0;

    public int MountedTmCount => SelectedTmMounts.Count + (CreateDedicatedTm ? 1 : 0);
    public int MountedTbCount => SelectedTbMounts.Count + (CreateDedicatedTb ? 1 : 0);

    // Step 3: Sequential Pipeline (01 TM -> 02 AI) guards & dynamic hints
    public bool CanEnableTmPreFill => HasSupportedStagedFiles && MountedTmCount > 0;
    public bool CanEnableAiPreTranslate => HasSupportedStagedFiles && IsAiModelConfigured;
    public bool HasAnyPreTranslateEnabled => EnableTmPreFill || EnableAiPreTranslate;

    public string TmPreFillStatusBadge => !HasSupportedStagedFiles
        ? Loc.T("Loc.CreateWizard.StatusNoDocs")
        : MountedTmCount == 0
            ? Loc.T("Loc.CreateWizard.StatusNoTm")
            : EnableTmPreFill
                ? $"≥ {TmMinMatchPercent}%"
                : Loc.T("Loc.CreateWizard.StatusOptional");

    public string AiPreFillStatusBadge => AiModelSummaryText;

    public string AiPreTranslateScopeHint => EnableTmPreFill
        ? Loc.T("Loc.CreateWizard.AiFallbackScopeHint")
        : Loc.T("Loc.CreateWizard.AiAllScopeHint");

    public bool CanUseMountedTbTermsForAi => MountedTbCount > 0;

    public bool IsTmThreshold75 => TmMinMatchPercent == 75;
    public bool IsTmThreshold85 => TmMinMatchPercent == 85;
    public bool IsTmThreshold95 => TmMinMatchPercent == 95;
    public bool IsTmThreshold100 => TmMinMatchPercent == 100;

    public bool IsAiModelConfigured
    {
        get
        {
            var settings = _settingsService ?? DesktopSettingsService.Shared;
            return settings is not null &&
                   !string.IsNullOrWhiteSpace(settings.AgentBaseUrl) &&
                   !string.IsNullOrWhiteSpace(settings.AgentModel);
        }
    }

    public string AiModelSummaryText
    {
        get
        {
            var settings = _settingsService ?? DesktopSettingsService.Shared;
            if (settings is not null &&
                !string.IsNullOrWhiteSpace(settings.AgentBaseUrl) &&
                !string.IsNullOrWhiteSpace(settings.AgentModel))
            {
                return Loc.F("Loc.CreateWizard.AiModelConfiguredFormat", settings.AgentModel);
            }

            return Loc.T("Loc.CreateWizard.AiModelNotConfigured");
        }
    }

    public string StagedFilesSummaryText => HasUnsupportedStagedFiles
        ? Loc.F("Loc.CreateWizard.StagedSummaryWithUnsupportedFormat", StagedFiles.Count, SupportedStagedCount, UnsupportedStagedCount)
        : Loc.F("Loc.CreateWizard.StagedSummaryFormat", SupportedStagedCount);

    public string PreflightFilesText => SupportedStagedCount == 0
        ? Loc.T("Loc.CreateWizard.PreflightNoFiles")
        : Loc.F("Loc.CreateWizard.PreflightFilesFormat", SupportedStagedCount);

    public string PreflightTmText => CreateDedicatedTm
        ? Loc.F("Loc.CreateWizard.PreflightTmWithDedicatedFormat", MountedTmCount)
        : Loc.F("Loc.CreateWizard.PreflightTmCountFormat", MountedTmCount);

    public string PreflightTbText => CreateDedicatedTb
        ? Loc.F("Loc.CreateWizard.PreflightTbWithDedicatedFormat", MountedTbCount)
        : Loc.F("Loc.CreateWizard.PreflightTbCountFormat", MountedTbCount);

    public string PreflightPreTranslateText
    {
        get
        {
            if (EnableTmPreFill && EnableAiPreTranslate)
                return Loc.F("Loc.CreateWizard.PreflightPreTranslateCascadeFormat", TmMinMatchPercent);
            if (EnableTmPreFill)
                return Loc.F("Loc.CreateWizard.PreflightPreTranslateTmOnlyFormat", TmMinMatchPercent);
            if (EnableAiPreTranslate)
                return Loc.T("Loc.CreateWizard.PreflightPreTranslateAiOnly");
            return Loc.T("Loc.CreateWizard.PreflightPreTranslateNone");
        }
    }

    public string NextButtonText => CurrentStep switch
    {
        1 => Loc.T("Loc.CreateWizard.NextToTmBtn"),
        2 when AssetSubStep == 1 => Loc.T("Loc.CreateWizard.NextToTbBtn"),
        _ => Loc.T("Loc.CreateWizard.NextToPreTranslateBtn")
    };

    public string SubmitButtonText
    {
        get
        {
            if (IsCreating)
                return IsPreTranslating
                    ? Loc.T("Loc.CreateWizard.PreTranslatingButton")
                    : Loc.T("Loc.CreateWizard.CreatingButton");
            if (SupportedStagedCount > 0 && HasAnyPreTranslateEnabled)
                return OpenWorkspaceAfterCreate
                    ? Loc.F("Loc.CreateWizard.SubmitPreTranslateAndOpenFormat", SupportedStagedCount)
                    : Loc.F("Loc.CreateWizard.SubmitPreTranslateFormat", SupportedStagedCount);
            if (SupportedStagedCount > 0)
                return OpenWorkspaceAfterCreate
                    ? Loc.F("Loc.CreateWizard.SubmitImportAndOpenFormat", SupportedStagedCount)
                    : Loc.F("Loc.CreateWizard.SubmitImportFormat", SupportedStagedCount);
            return OpenWorkspaceAfterCreate
                ? Loc.T("Loc.CreateWizard.SubmitCreateAndOpen")
                : Loc.T("Loc.CreateWizard.SubmitCreateOnly");
        }
    }

    public CreateProjectWizardViewModel(
        PawlyCATRuntime runtime,
        Func<ProjectDto, bool, Task> onProjectCreatedAsync,
        DesktopSettingsService? settingsService = null)
    {
        _runtime = runtime;
        _onProjectCreatedAsync = onProjectCreatedAsync;
        _settingsService = settingsService ?? DesktopSettingsService.Shared;
    }

    public async Task OpenAsync()
    {
        var settings = _settingsService ?? DesktopSettingsService.Shared;
        var (lastSource, lastTarget) = settings?.GetLastProjectLanguages()
            ?? (LanguageCatalog.DefaultSourceLanguage, LanguageCatalog.DefaultTargetLanguage);

        CurrentStep = 1;
        AssetSubStep = 1;
        ProjectName = string.Empty;
        _autoFilledProjectName = null;
        SelectedSourceLanguage = lastSource;
        SelectedTargetLanguage = lastTarget;
        Description = string.Empty;
        IsDragOver = false;
        CreateDedicatedTm = false;
        CreateDedicatedTb = false;
        _dedicatedTmNameManuallyEdited = false;
        _dedicatedTbNameManuallyEdited = false;
        SetDedicatedNamesInternal(string.Empty, string.Empty);

        IsLibraryPickerOpen = false;
        LibraryPickerSearchText = string.Empty;
        ClearPickerItems();

        EnableTmPreFill = false;
        EnableAiPreTranslate = false;
        TmMinMatchPercent = 85;
        ConfirmExactTmMatches = false;
        SkipExistingTranslations = true;
        UseMountedTbTermsForAi = true;

        _updatingOpenWorkspaceInternally = true;
        OpenWorkspaceAfterCreate = settings?.OpenWorkspaceAfterCreate ?? true;
        _updatingOpenWorkspaceInternally = false;

        StagedFiles.Clear();
        NotifyStagedFilesChanged();

        _allTmLibraries.Clear();
        _allTbLibraries.Clear();
        SelectedTmMounts.Clear();
        SelectedTbMounts.Clear();
        ReindexTmRows();
        ReindexTbRows();

        ErrorMessage = null;
        CreatingProgressText = null;
        CreatingProgressPercent = 0;
        IsCreatingIndeterminate = true;
        IsPreTranslating = false;
        NotifyPreTranslateAvailability();
        NotifyPreflightChanged();

        IsOpen = true;
        IsLoadingLibraries = true;

        try
        {
            var tmTask = _runtime.Commands.ExecuteAsync<ListTmLibrariesInput, IReadOnlyList<TmLibraryDto>>(
                TmCommandNames.LibraryList,
                new ListTmLibrariesInput());
            var tbTask = _runtime.Commands.ExecuteAsync<ListTbLibrariesInput, IReadOnlyList<TbLibraryDto>>(
                TbCommandNames.LibraryList,
                new ListTbLibrariesInput());

            await Task.WhenAll(tmTask, tbTask);

            var tmResult = await tmTask;
            if (tmResult.Success && tmResult.Data is not null)
            {
                _allTmLibraries.AddRange(tmResult.Data);
                var defaultTm = _allTmLibraries.FirstOrDefault(l =>
                    string.Equals(l.Id, "default-tm", StringComparison.Ordinal));
                if (defaultTm is not null)
                    SelectedTmMounts.Add(new WizardTmMountRowViewModel(defaultTm, 0));
            }

            var tbResult = await tbTask;
            if (tbResult.Success && tbResult.Data is not null)
            {
                _allTbLibraries.AddRange(tbResult.Data);
                var defaultTb = _allTbLibraries.FirstOrDefault(l =>
                    string.Equals(l.Id, "default-tb", StringComparison.Ordinal));
                if (defaultTb is not null)
                    SelectedTbMounts.Add(new WizardTbMountRowViewModel(defaultTb, 0));
            }

            ReindexTmRows();
            ReindexTbRows();
            ClampPreTranslateOptions();
            NotifyPreTranslateAvailability();
            NotifyPreflightChanged();
        }
        finally
        {
            IsLoadingLibraries = false;
        }
    }

    public void AddPaths(IEnumerable<string> paths)
    {
        if (IsCreating)
            return;

        var existingPaths = new HashSet<string>(
            StagedFiles.Select(f => f.FilePath),
            StringComparer.OrdinalIgnoreCase);

        var addedAny = false;
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            IEnumerable<string> expanded;
            if (Directory.Exists(raw))
            {
                try
                {
                    expanded = Directory.EnumerateFiles(raw, "*", SearchOption.TopDirectoryOnly).ToList();
                }
                catch
                {
                    continue;
                }
            }
            else
            {
                expanded = [raw];
            }

            foreach (var candidate in expanded)
            {
                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(candidate);
                }
                catch
                {
                    continue;
                }

                if (!File.Exists(fullPath) || !existingPaths.Add(fullPath))
                    continue;

                long size = 0;
                try
                {
                    size = new FileInfo(fullPath).Length;
                }
                catch
                {
                    // Ignore inaccessible size metadata.
                }

                var item = new StagedImportFileViewModel(fullPath, size);
                StagedFiles.Add(item);
                addedAny = true;

                if (item.IsSupported)
                    TryAutoFillProjectName(item.FilePath);
            }
        }

        if (addedAny)
        {
            ErrorMessage = null;
            NotifyStagedFilesChanged();
        }
    }

    public void RefreshLocalization()
    {
        foreach (var file in StagedFiles)
            file.RefreshLocalization();
        foreach (var mount in SelectedTmMounts)
            mount.RefreshLocalization();
        foreach (var mount in SelectedTbMounts)
            mount.RefreshLocalization();
        foreach (var item in _allPickerItems)
            item.RefreshLocalization();

        OnPropertyChanged(nameof(LibraryPickerTitle));
        OnPropertyChanged(nameof(ConfirmPickerButtonText));
        OnPropertyChanged(nameof(NextButtonText));
        OnPropertyChanged(nameof(SubStepTmTabText));
        OnPropertyChanged(nameof(SubStepTbTabText));
        OnPropertyChanged(nameof(AddExistingTmButtonText));
        OnPropertyChanged(nameof(AddExistingTbButtonText));
        NotifyPreTranslateAvailability();
        NotifyStagedFilesChanged();
        NotifyPreflightChanged();
    }

    [RelayCommand]
    private async Task PickFilesAsync()
    {
        if (IsCreating)
            return;

        var storageProvider = DesktopStorageHelper.GetActiveStorageProvider();
        if (storageProvider is null)
        {
            ErrorMessage = Loc.T("Loc.Common.CannotOpenOpenFileDialog");
            return;
        }

        var picked = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("Loc.CreateWizard.PickFilesDialogTitle"),
            AllowMultiple = true,
            FileTypeFilter = DocumentFilePickerFactory.BuildImportFileTypeFilters()
        });

        var localPaths = picked
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .ToList();

        if (localPaths.Count > 0)
            AddPaths(localPaths);
    }

    [RelayCommand]
    private void RemoveStagedFile(StagedImportFileViewModel? file)
    {
        if (file is null || IsCreating)
            return;

        if (StagedFiles.Remove(file))
            NotifyStagedFilesChanged();
    }

    [RelayCommand]
    private void RemoveUnsupportedFiles()
    {
        if (IsCreating)
            return;

        var removed = false;
        for (var i = StagedFiles.Count - 1; i >= 0; i--)
        {
            if (!StagedFiles[i].IsSupported)
            {
                StagedFiles.RemoveAt(i);
                removed = true;
            }
        }

        if (removed)
            NotifyStagedFilesChanged();
    }

    [RelayCommand]
    private void ClearStagedFiles()
    {
        if (IsCreating || StagedFiles.Count == 0)
            return;

        StagedFiles.Clear();
        NotifyStagedFilesChanged();
    }

    [RelayCommand]
    private void SwapLanguages()
    {
        if (IsCreating)
            return;

        (SelectedSourceLanguage, SelectedTargetLanguage) = (SelectedTargetLanguage, SelectedSourceLanguage);
    }

    // Stepper navigation
    [RelayCommand]
    private void GoNext()
    {
        if (IsCreating)
            return;

        if (CurrentStep == 1)
        {
            if (!ValidateStep1(out var name, out _, out _))
                return;

            ErrorMessage = null;
            SyncDefaultDedicatedNames(name);
            CurrentStep = 2;
            AssetSubStep = 1;
            NotifyPreflightChanged();
            return;
        }

        if (CurrentStep == 2 && AssetSubStep == 1)
        {
            if (CreateDedicatedTm && string.IsNullOrWhiteSpace(DedicatedTmName))
            {
                ErrorMessage = Loc.T("Loc.CreateWizard.ErrorDedicatedTmNameRequired");
                return;
            }

            ErrorMessage = null;
            AssetSubStep = 2;
            NotifyPreflightChanged();
            return;
        }

        if (CurrentStep == 2 && AssetSubStep == 2)
        {
            if (CreateDedicatedTb && string.IsNullOrWhiteSpace(DedicatedTbName))
            {
                ErrorMessage = Loc.T("Loc.CreateWizard.ErrorDedicatedTbNameRequired");
                return;
            }

            ErrorMessage = null;
            CurrentStep = 3;
            ClampPreTranslateOptions();
            NotifyPreTranslateAvailability();
            NotifyPreflightChanged();
        }
    }

    [RelayCommand]
    private void GoBack()
    {
        if (IsCreating)
            return;

        ErrorMessage = null;
        if (CurrentStep == 3)
        {
            CurrentStep = 2;
            AssetSubStep = 2;
        }
        else if (CurrentStep == 2 && AssetSubStep == 2)
        {
            AssetSubStep = 1;
        }
        else if (CurrentStep == 2 && AssetSubStep == 1)
        {
            CurrentStep = 1;
        }
    }

    [RelayCommand]
    private void SelectStep1()
    {
        if (IsCreating)
            return;

        ErrorMessage = null;
        CurrentStep = 1;
    }

    [RelayCommand]
    private void SelectStep2()
    {
        if (IsCreating)
            return;

        if (CurrentStep == 1 && !ValidateStep1(out _, out _, out _))
            return;

        ErrorMessage = null;
        SyncDefaultDedicatedNames(ProjectName.Trim());
        CurrentStep = 2;
        NotifyPreflightChanged();
    }

    [RelayCommand]
    private void SelectStep2Tm()
    {
        if (IsCreating)
            return;

        if (CurrentStep == 1 && !ValidateStep1(out _, out _, out _))
            return;

        ErrorMessage = null;
        SyncDefaultDedicatedNames(ProjectName.Trim());
        CurrentStep = 2;
        AssetSubStep = 1;
        NotifyPreflightChanged();
    }

    [RelayCommand]
    private void SelectStep2Tb()
    {
        if (IsCreating)
            return;

        if (CurrentStep == 1 && !ValidateStep1(out _, out _, out _))
            return;

        if (CreateDedicatedTm && string.IsNullOrWhiteSpace(DedicatedTmName))
        {
            ErrorMessage = Loc.T("Loc.CreateWizard.ErrorDedicatedTmNameRequired");
            CurrentStep = 2;
            AssetSubStep = 1;
            return;
        }

        ErrorMessage = null;
        SyncDefaultDedicatedNames(ProjectName.Trim());
        CurrentStep = 2;
        AssetSubStep = 2;
        NotifyPreflightChanged();
    }

    [RelayCommand]
    private void SelectStep3()
    {
        if (IsCreating)
            return;

        if (!ValidateStep1(out var name, out _, out _))
        {
            CurrentStep = 1;
            return;
        }

        SyncDefaultDedicatedNames(name);
        if (CreateDedicatedTm && string.IsNullOrWhiteSpace(DedicatedTmName))
        {
            ErrorMessage = Loc.T("Loc.CreateWizard.ErrorDedicatedTmNameRequired");
            CurrentStep = 2;
            AssetSubStep = 1;
            return;
        }

        if (CreateDedicatedTb && string.IsNullOrWhiteSpace(DedicatedTbName))
        {
            ErrorMessage = Loc.T("Loc.CreateWizard.ErrorDedicatedTbNameRequired");
            CurrentStep = 2;
            AssetSubStep = 2;
            return;
        }

        ErrorMessage = null;
        CurrentStep = 3;
        ClampPreTranslateOptions();
        NotifyPreTranslateAvailability();
        NotifyPreflightChanged();
    }

    // Step 2: Up/Down Reorder + Remove + Shared '+' Picker
    [RelayCommand]
    private void MoveTmMountUp(WizardTmMountRowViewModel? item)
    {
        if (item is null || IsCreating)
            return;

        var idx = SelectedTmMounts.IndexOf(item);
        if (idx > 0)
        {
            SelectedTmMounts.Move(idx, idx - 1);
            ReindexTmRows();
        }
    }

    [RelayCommand]
    private void MoveTmMountDown(WizardTmMountRowViewModel? item)
    {
        if (item is null || IsCreating)
            return;

        var idx = SelectedTmMounts.IndexOf(item);
        if (idx >= 0 && idx < SelectedTmMounts.Count - 1)
        {
            SelectedTmMounts.Move(idx, idx + 1);
            ReindexTmRows();
        }
    }

    [RelayCommand]
    private void RemoveTmMount(WizardTmMountRowViewModel? item)
    {
        if (item is null || IsCreating)
            return;

        if (SelectedTmMounts.Remove(item))
        {
            ReindexTmRows();
            ClampPreTranslateOptions();
            NotifyPreTranslateAvailability();
            NotifyPreflightChanged();
        }
    }

    [RelayCommand]
    private void MoveTbMountUp(WizardTbMountRowViewModel? item)
    {
        if (item is null || IsCreating)
            return;

        var idx = SelectedTbMounts.IndexOf(item);
        if (idx > 0)
        {
            SelectedTbMounts.Move(idx, idx - 1);
            ReindexTbRows();
        }
    }

    [RelayCommand]
    private void MoveTbMountDown(WizardTbMountRowViewModel? item)
    {
        if (item is null || IsCreating)
            return;

        var idx = SelectedTbMounts.IndexOf(item);
        if (idx >= 0 && idx < SelectedTbMounts.Count - 1)
        {
            SelectedTbMounts.Move(idx, idx + 1);
            ReindexTbRows();
        }
    }

    [RelayCommand]
    private void RemoveTbMount(WizardTbMountRowViewModel? item)
    {
        if (item is null || IsCreating)
            return;

        if (SelectedTbMounts.Remove(item))
        {
            ReindexTbRows();
            NotifyPreTranslateAvailability();
            NotifyPreflightChanged();
        }
    }

    [RelayCommand]
    private void OpenTmPicker()
    {
        if (IsCreating)
            return;

        IsTmPickerMode = true;
        LibraryPickerSearchText = string.Empty;
        PopulatePickerItems(isTm: true);
        IsLibraryPickerOpen = true;
    }

    [RelayCommand]
    private void OpenTbPicker()
    {
        if (IsCreating)
            return;

        IsTmPickerMode = false;
        LibraryPickerSearchText = string.Empty;
        PopulatePickerItems(isTm: false);
        IsLibraryPickerOpen = true;
    }

    [RelayCommand]
    private void CloseLibraryPicker()
    {
        IsLibraryPickerOpen = false;
        LibraryPickerSearchText = string.Empty;
    }

    [RelayCommand]
    private void SelectAllSelectablePickerItems()
    {
        foreach (var item in FilteredPickerItems)
        {
            if (item.CanSelect)
                item.IsSelected = true;
        }
    }

    [RelayCommand]
    private void ClearPickerSelection()
    {
        foreach (var item in _allPickerItems)
            item.IsSelected = false;
    }

    [RelayCommand]
    private void ConfirmLibraryPicker()
    {
        var selectedIds = _allPickerItems
            .Where(i => i.IsSelected && !i.IsAlreadyAdded)
            .Select(i => i.LibraryId)
            .ToHashSet(StringComparer.Ordinal);

        if (selectedIds.Count > 0)
        {
            if (IsTmPickerMode)
            {
                var existing = SelectedTmMounts.Select(m => m.LibraryId).ToHashSet(StringComparer.Ordinal);
                foreach (var lib in _allTmLibraries)
                {
                    if (selectedIds.Contains(lib.Id) && existing.Add(lib.Id))
                        SelectedTmMounts.Add(new WizardTmMountRowViewModel(lib, SelectedTmMounts.Count));
                }
                ReindexTmRows();
            }
            else
            {
                var existing = SelectedTbMounts.Select(m => m.LibraryId).ToHashSet(StringComparer.Ordinal);
                foreach (var lib in _allTbLibraries)
                {
                    if (selectedIds.Contains(lib.Id) && existing.Add(lib.Id))
                        SelectedTbMounts.Add(new WizardTbMountRowViewModel(lib, SelectedTbMounts.Count));
                }
                ReindexTbRows();
            }

            ClampPreTranslateOptions();
            NotifyPreTranslateAvailability();
            NotifyPreflightChanged();
        }

        IsLibraryPickerOpen = false;
        LibraryPickerSearchText = string.Empty;
    }

    // Step 3: Threshold & Pre-Translation Cancellation
    [RelayCommand]
    private void SetTmMinMatchPercent(string? value)
    {
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            TmMinMatchPercent = Math.Clamp(parsed, 50, 100);
    }

    [RelayCommand]
    private void CancelPreTranslation()
    {
        try
        {
            _preTranslateCts?.Cancel();
        }
        catch
        {
            // Ignore cancellation race.
        }
    }

    [RelayCommand]
    private void Close()
    {
        if (IsCreating)
            return;

        IsLibraryPickerOpen = false;
        IsOpen = false;
        ErrorMessage = null;
        CreatingProgressText = null;
        IsDragOver = false;
    }

    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (IsCreating)
            return;

        if (!ValidateStep1(out var name, out var sourceLang, out var targetLang))
        {
            CurrentStep = 1;
            return;
        }

        var dedicatedTmName = DedicatedTmName.Trim();
        if (CreateDedicatedTm && string.IsNullOrWhiteSpace(dedicatedTmName))
        {
            ErrorMessage = Loc.T("Loc.CreateWizard.ErrorDedicatedTmNameRequired");
            CurrentStep = 2;
            AssetSubStep = 1;
            return;
        }

        var dedicatedTbName = DedicatedTbName.Trim();
        if (CreateDedicatedTb && string.IsNullOrWhiteSpace(dedicatedTbName))
        {
            ErrorMessage = Loc.T("Loc.CreateWizard.ErrorDedicatedTbNameRequired");
            CurrentStep = 2;
            AssetSubStep = 2;
            return;
        }

        ClampPreTranslateOptions();
        var supportedFiles = StagedFiles.Where(f => f.IsSupported).ToList();
        var shouldRunTm = supportedFiles.Count > 0 && EnableTmPreFill && MountedTmCount > 0;
        var shouldRunAi = supportedFiles.Count > 0 && EnableAiPreTranslate;

        if (shouldRunAi && !IsAiModelConfigured)
        {
            ErrorMessage = Loc.T("Loc.CreateWizard.ErrorAiNotConfigured");
            return;
        }

        AgentLlmOptions? llmOptions = null;
        if (shouldRunAi && (_settingsService ?? DesktopSettingsService.Shared) is { } aiSettings)
        {
            llmOptions = new AgentLlmOptions(aiSettings.AgentBaseUrl, aiSettings.AgentApiKey,
                aiSettings.AgentModel, aiSettings.AgentThinkingLevel);
            try
            {
                if (!await DesktopAiContentClient.Shared.ConfirmAsync(llmOptions))
                {
                    ErrorMessage = Loc.T("Loc.Data.AiDeclined");
                    return;
                }
            }
            catch (InvalidOperationException exception)
            {
                ErrorMessage = exception.Message;
                return;
            }
        }

        var description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim();

        IsCreating = true;
        IsPreTranslating = false;
        ErrorMessage = null;
        IsCreatingIndeterminate = true;
        CreatingProgressPercent = 0;
        CreatingProgressText = Loc.T("Loc.CreateWizard.ProgressCreatingProject");

        try
        {
            TmLibraryDto? createdTm = null;
            if (CreateDedicatedTm)
            {
                CreatingProgressText = Loc.F("Loc.CreateWizard.ProgressCreatingTmFormat", dedicatedTmName);
                var tmCreateResult = await _runtime.Commands.ExecuteAsync<CreateTmLibraryInput, TmLibraryDto>(
                    TmCommandNames.LibraryCreate,
                    new CreateTmLibraryInput(dedicatedTmName, sourceLang, targetLang, description));

                if (!tmCreateResult.Success || tmCreateResult.Data is null)
                {
                    ErrorMessage = tmCreateResult.Error?.Message ?? Loc.T("Loc.CreateWizard.ErrorDedicatedTmCreateFailed");
                    return;
                }

                createdTm = tmCreateResult.Data;
            }

            TbLibraryDto? createdTb = null;
            if (CreateDedicatedTb)
            {
                CreatingProgressText = Loc.F("Loc.CreateWizard.ProgressCreatingTbFormat", dedicatedTbName);
                var tbCreateResult = await _runtime.Commands.ExecuteAsync<CreateTbLibraryInput, TbLibraryDto>(
                    TbCommandNames.LibraryCreate,
                    new CreateTbLibraryInput(dedicatedTbName, sourceLang, targetLang, description));

                if (!tbCreateResult.Success || tbCreateResult.Data is null)
                {
                    ErrorMessage = tbCreateResult.Error?.Message ?? Loc.T("Loc.CreateWizard.ErrorDedicatedTbCreateFailed");
                    return;
                }

                createdTb = tbCreateResult.Data;
            }

            var tmMountInputs = new List<ProjectTmMountInput>();
            var tmPriority = 0;
            if (createdTm is not null)
                tmMountInputs.Add(new ProjectTmMountInput(createdTm.Id, true, true, tmPriority++));
            foreach (var mount in SelectedTmMounts)
                tmMountInputs.Add(new ProjectTmMountInput(mount.LibraryId, mount.IsEnabled, mount.SyncOnConfirm, tmPriority++));

            var tbMountInputs = new List<ProjectTbMountInput>();
            var tbPriority = 0;
            if (createdTb is not null)
                tbMountInputs.Add(new ProjectTbMountInput(createdTb.Id, true, true, tbPriority++));
            foreach (var mount in SelectedTbMounts)
                tbMountInputs.Add(new ProjectTbMountInput(mount.LibraryId, mount.IsEnabled, mount.AutoSync, tbPriority++));

            CreatingProgressText = Loc.T("Loc.CreateWizard.ProgressCreatingProject");
            var projectResult = await _runtime.Commands.ExecuteAsync<CreateProjectInput, ProjectDto>(
                ProjectCommandNames.Create,
                new CreateProjectInput(name, sourceLang, targetLang, description, tmMountInputs.ToArray(), tbMountInputs.ToArray()));

            if (!projectResult.Success || projectResult.Data is null)
            {
                ErrorMessage = projectResult.Error?.Message ?? Loc.T("Loc.Home.CreateFailed");
                return;
            }

            var createdProject = projectResult.Data;
            var settings = _settingsService ?? DesktopSettingsService.Shared;
            settings?.RecordProjectLanguagesCreated(sourceLang, targetLang);

            var importedDocIds = new List<string>();
            var failedFiles = new List<string>();
            var hasPreTranslationPhase = supportedFiles.Count > 0 && (shouldRunTm || shouldRunAi);
            var importWeight = hasPreTranslationPhase ? 40.0 : 100.0;

            if (supportedFiles.Count > 0)
            {
                IsCreatingIndeterminate = false;
                var officeOptions = settings?.BuildOfficeImportOptions() ?? new OfficeImportOptions();
                var markdownOptions = settings?.BuildMarkdownImportOptions() ?? new MarkdownImportOptions();
                var htmlOptions = settings?.BuildHtmlImportOptions() ?? new HtmlImportOptions();
                var csvOptions = settings?.BuildCsvImportOptions() ?? new CsvImportOptions();

                for (var i = 0; i < supportedFiles.Count; i++)
                {
                    var file = supportedFiles[i];
                    CreatingProgressText = Loc.F("Loc.CreateWizard.ProgressImportingFileFormat", i + 1, supportedFiles.Count, file.FileName);
                    CreatingProgressPercent = Math.Round((i / (double)supportedFiles.Count) * importWeight, 1);

                    try
                    {
                        var localizationOptions = settings?.BuildLocalizationImportOptions(file.FilePath) ?? new LocalizationImportOptions();
                        var importResult = await _runtime.Commands.ExecuteAsync<ImportDocumentInput, ImportDocumentResult>(
                            DocumentCommandNames.Import,
                            new ImportDocumentInput(
                                createdProject.Id,
                                file.FilePath,
                                officeOptions,
                                markdownOptions,
                                htmlOptions,
                                csvOptions,
                                localizationOptions));

                        if (importResult.Success && importResult.Data is not null)
                            importedDocIds.Add(importResult.Data.Document.Id);
                        else
                            failedFiles.Add(file.FileName);
                    }
                    catch
                    {
                        failedFiles.Add(file.FileName);
                    }

                    CreatingProgressPercent = Math.Round(((i + 1) / (double)supportedFiles.Count) * importWeight, 1);
                }
            }

            PreTranslationResult? preResult = null;
            if (importedDocIds.Count > 0 && (shouldRunTm || shouldRunAi))
            {
                IsPreTranslating = true;
                _preTranslateCts?.Dispose();
                _preTranslateCts = new CancellationTokenSource();

                var preOptions = new PreTranslationOptions(
                    EnableTmPreFill: shouldRunTm,
                    TmMinMatchPercent: Math.Clamp(TmMinMatchPercent, 50, 100),
                    ConfirmExactTmMatches: ConfirmExactTmMatches,
                    EnableAiPreTranslate: shouldRunAi,
                    AiOnlyWhenNoTmMatch: true,
                    UseMountedTbTermsForAi: UseMountedTbTermsForAi && MountedTbCount > 0,
                    SkipExistingTranslations: SkipExistingTranslations,
                    TmFilledStatus: SegmentStatus.Translated,
                    AiFilledStatus: SegmentStatus.Draft,
                    LlmOptions: llmOptions);

                var progress = new Progress<PreTranslationProgress>(p =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (p.TotalSegments > 0)
                        {
                            IsCreatingIndeterminate = false;
                            var frac = Math.Clamp(p.ProcessedSegments / (double)p.TotalSegments, 0.0, 1.0);
                            CreatingProgressPercent = Math.Round(importWeight + frac * (100.0 - importWeight), 1);
                        }
                        else
                        {
                            IsCreatingIndeterminate = true;
                        }

                        CreatingProgressText = p.Stage switch
                        {
                            PreTranslationStage.TmMatching => Loc.F(
                                "Loc.CreateWizard.ProgressTmPreTranslateFormat",
                                p.DocumentName, p.ProcessedSegments, p.TotalSegments, p.TmFilledCount),
                            PreTranslationStage.AiTranslating => Loc.F(
                                "Loc.CreateWizard.ProgressAiPreTranslateFormat",
                                p.DocumentName, p.ProcessedSegments, p.TotalSegments, p.AiFilledCount),
                            _ => Loc.F(
                                "Loc.CreateWizard.ProgressPreTranslateDoneFormat",
                                p.TmFilledCount, p.AiFilledCount)
                        };
                    });
                });

                try
                {
                    var service = new ProjectPreTranslationService(_runtime, DesktopAiContentClient.Shared);
                    preResult = await service.PreTranslateDocumentsAsync(
                        createdProject.Id,
                        importedDocIds,
                        preOptions,
                        progress,
                        _preTranslateCts.Token);
                }
                catch (OperationCanceledException)
                {
                    preResult = new PreTranslationResult(0, 0, 0, 0, 0, true, []);
                }
                catch (Exception ex)
                {
                    preResult = new PreTranslationResult(0, 0, 0, 0, 1, false, [ex.Message]);
                }
                finally
                {
                    IsPreTranslating = false;
                    _preTranslateCts?.Dispose();
                    _preTranslateCts = null;
                }
            }

            CreatingProgressPercent = 100;
            var shouldOpenWorkspace = OpenWorkspaceAfterCreate;
            IsOpen = false;
            CreatingProgressText = null;
            ErrorMessage = null;

            EmitCompletionToast(createdProject.Name, importedDocIds.Count, failedFiles.Count, preResult);
            await _onProjectCreatedAsync(createdProject, shouldOpenWorkspace);
        }
        finally
        {
            IsPreTranslating = false;
            IsCreating = false;
            CreatingProgressText = null;
            CreatingProgressPercent = 0;
            IsCreatingIndeterminate = true;
        }
    }

    private static void EmitCompletionToast(
        string projectName,
        int importedCount,
        int failedImportCount,
        PreTranslationResult? preResult)
    {
        if (preResult is not null)
        {
            var hasIssues = failedImportCount > 0 || preResult.WasCancelled || preResult.FailedCount > 0 || preResult.Errors.Count > 0;
            if (hasIssues)
            {
                AppToastService.Instance.ShowWarning(
                    Loc.F("Loc.CreateWizard.ToastPreTranslatePartialFormat",
                        projectName, importedCount, preResult.TmFilledCount, preResult.AiFilledCount, failedImportCount + preResult.FailedCount));
            }
            else
            {
                AppToastService.Instance.ShowSuccess(
                    Loc.F("Loc.CreateWizard.ToastPreTranslateSuccessFormat",
                        projectName, importedCount, preResult.TmFilledCount, preResult.AiFilledCount));
            }
            return;
        }

        if (failedImportCount > 0)
        {
            AppToastService.Instance.ShowWarning(
                Loc.F("Loc.CreateWizard.ToastPartialImportFormat", projectName, importedCount, failedImportCount));
        }
        else if (importedCount > 0)
        {
            AppToastService.Instance.ShowSuccess(
                Loc.F("Loc.CreateWizard.ToastCreatedWithFilesFormat", projectName, importedCount));
        }
        else
        {
            AppToastService.Instance.ShowSuccess(
                Loc.F("Loc.CreateWizard.ToastCreatedFormat", projectName));
        }
    }

    partial void OnCurrentStepChanged(int value)
    {
        OnPropertyChanged(nameof(IsStep1));
        OnPropertyChanged(nameof(IsStep2));
        OnPropertyChanged(nameof(IsStep2Tm));
        OnPropertyChanged(nameof(IsStep2Tb));
        OnPropertyChanged(nameof(IsStep3));
        OnPropertyChanged(nameof(IsStep1Completed));
        OnPropertyChanged(nameof(IsStep2Completed));
        OnPropertyChanged(nameof(NextButtonText));
    }

    partial void OnAssetSubStepChanged(int value)
    {
        OnPropertyChanged(nameof(IsStep2Tm));
        OnPropertyChanged(nameof(IsStep2Tb));
        OnPropertyChanged(nameof(NextButtonText));
    }

    partial void OnIsTmPickerModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsTbPickerMode));
        OnPropertyChanged(nameof(LibraryPickerTitle));
    }

    partial void OnLibraryPickerSearchTextChanged(string value)
        => ApplyPickerFilter();

    partial void OnEnableTmPreFillChanged(bool value)
    {
        OnPropertyChanged(nameof(HasAnyPreTranslateEnabled));
        OnPropertyChanged(nameof(TmPreFillStatusBadge));
        OnPropertyChanged(nameof(AiPreTranslateScopeHint));
        NotifyPreflightChanged();
    }

    partial void OnEnableAiPreTranslateChanged(bool value)
    {
        OnPropertyChanged(nameof(HasAnyPreTranslateEnabled));
        NotifyPreflightChanged();
    }

    partial void OnTmMinMatchPercentChanged(int value)
    {
        var clamped = Math.Clamp(value, 50, 100);
        if (clamped != value)
        {
            TmMinMatchPercent = clamped;
            return;
        }
        OnPropertyChanged(nameof(IsTmThreshold75));
        OnPropertyChanged(nameof(IsTmThreshold85));
        OnPropertyChanged(nameof(IsTmThreshold95));
        OnPropertyChanged(nameof(IsTmThreshold100));
        OnPropertyChanged(nameof(TmPreFillStatusBadge));
        NotifyPreflightChanged();
    }

    partial void OnErrorMessageChanged(string? value)
        => OnPropertyChanged(nameof(HasError));

    partial void OnCreatingProgressTextChanged(string? value)
        => OnPropertyChanged(nameof(HasCreatingProgress));

    partial void OnIsCreatingChanged(bool value)
        => OnPropertyChanged(nameof(SubmitButtonText));

    partial void OnIsPreTranslatingChanged(bool value)
        => OnPropertyChanged(nameof(SubmitButtonText));

    partial void OnCreateDedicatedTmChanged(bool value)
    {
        if (value && !_dedicatedTmNameManuallyEdited && string.IsNullOrWhiteSpace(DedicatedTmName))
            SyncDefaultDedicatedNames(ProjectName.Trim());
        ReindexTmRows();
        ClampPreTranslateOptions();
        NotifyPreTranslateAvailability();
        NotifyPreflightChanged();
    }

    partial void OnCreateDedicatedTbChanged(bool value)
    {
        if (value && !_dedicatedTbNameManuallyEdited && string.IsNullOrWhiteSpace(DedicatedTbName))
            SyncDefaultDedicatedNames(ProjectName.Trim());
        ReindexTbRows();
        NotifyPreTranslateAvailability();
        NotifyPreflightChanged();
    }

    partial void OnDedicatedTmNameChanged(string value)
    {
        if (!_updatingDedicatedNamesInternally)
            _dedicatedTmNameManuallyEdited = true;
    }

    partial void OnDedicatedTbNameChanged(string value)
    {
        if (!_updatingDedicatedNamesInternally)
            _dedicatedTbNameManuallyEdited = true;
    }

    partial void OnOpenWorkspaceAfterCreateChanged(bool value)
    {
        if (!_updatingOpenWorkspaceInternally)
        {
            var settings = _settingsService ?? DesktopSettingsService.Shared;
            if (settings is not null)
                settings.OpenWorkspaceAfterCreate = value;
        }
        OnPropertyChanged(nameof(SubmitButtonText));
    }

    private void ClampPreTranslateOptions()
    {
        if (!CanEnableTmPreFill && EnableTmPreFill)
            EnableTmPreFill = false;
        if (!CanEnableAiPreTranslate && EnableAiPreTranslate)
            EnableAiPreTranslate = false;
    }

    private void NotifyPreTranslateAvailability()
    {
        OnPropertyChanged(nameof(IsAiModelConfigured));
        OnPropertyChanged(nameof(AiModelSummaryText));
        OnPropertyChanged(nameof(CanEnableTmPreFill));
        OnPropertyChanged(nameof(CanEnableAiPreTranslate));
        OnPropertyChanged(nameof(HasAnyPreTranslateEnabled));
        OnPropertyChanged(nameof(TmPreFillStatusBadge));
        OnPropertyChanged(nameof(AiPreFillStatusBadge));
        OnPropertyChanged(nameof(AiPreTranslateScopeHint));
        OnPropertyChanged(nameof(CanUseMountedTbTermsForAi));
    }

    private bool ValidateStep1(out string name, out string sourceLang, out string targetLang)
    {
        name = ProjectName.Trim();
        sourceLang = SelectedSourceLanguage.Code ?? string.Empty;
        targetLang = SelectedTargetLanguage.Code ?? string.Empty;

        if (string.IsNullOrWhiteSpace(name))
        {
            ErrorMessage = Loc.T("Loc.Home.ErrorNameRequired");
            return false;
        }

        if (string.IsNullOrWhiteSpace(sourceLang))
        {
            ErrorMessage = Loc.T("Loc.Home.ErrorSourceRequired");
            return false;
        }

        if (string.IsNullOrWhiteSpace(targetLang))
        {
            ErrorMessage = Loc.T("Loc.Home.ErrorTargetRequired");
            return false;
        }

        return true;
    }

    private void TryAutoFillProjectName(string filePath)
    {
        var current = ProjectName.Trim();
        if (!string.IsNullOrWhiteSpace(current) &&
            !string.Equals(current, _autoFilledProjectName, StringComparison.Ordinal))
        {
            return;
        }

        var stem = Path.GetFileNameWithoutExtension(filePath)?.Trim();
        if (string.IsNullOrWhiteSpace(stem))
            return;

        _autoFilledProjectName = stem;
        ProjectName = stem;
    }

    private void SyncDefaultDedicatedNames(string projectName)
    {
        var tmDefault = string.IsNullOrWhiteSpace(projectName) ? string.Empty : $"{projectName} · TM";
        var tbDefault = string.IsNullOrWhiteSpace(projectName) ? string.Empty : $"{projectName} · TB";
        SetDedicatedNamesInternal(
            _dedicatedTmNameManuallyEdited ? DedicatedTmName : tmDefault,
            _dedicatedTbNameManuallyEdited ? DedicatedTbName : tbDefault);
    }

    private void SetDedicatedNamesInternal(string tmName, string tbName)
    {
        _updatingDedicatedNamesInternally = true;
        try
        {
            DedicatedTmName = tmName;
            DedicatedTbName = tbName;
        }
        finally
        {
            _updatingDedicatedNamesInternally = false;
        }
    }

    private void PopulatePickerItems(bool isTm)
    {
        ClearPickerItems();

        var normSrc = LanguageCatalog.NormalizeIso6391(SelectedSourceLanguage.Code);
        var normTgt = LanguageCatalog.NormalizeIso6391(SelectedTargetLanguage.Code);

        int Rank(string? libSrc, string? libTgt, out bool isExactMatch)
        {
            var s = LanguageCatalog.NormalizeIso6391(libSrc);
            var t = LanguageCatalog.NormalizeIso6391(libTgt);
            var sEmpty = string.IsNullOrEmpty(s);
            var tEmpty = string.IsNullOrEmpty(t);

            isExactMatch = !sEmpty && !tEmpty &&
                           string.Equals(s, normSrc, StringComparison.OrdinalIgnoreCase) &&
                           string.Equals(t, normTgt, StringComparison.OrdinalIgnoreCase);
            if (isExactMatch)
                return 0;
            if (sEmpty && tEmpty)
                return 1;
            if ((sEmpty && string.Equals(t, normTgt, StringComparison.OrdinalIgnoreCase)) ||
                (tEmpty && string.Equals(s, normSrc, StringComparison.OrdinalIgnoreCase)))
            {
                return 1;
            }
            return 2;
        }

        if (isTm)
        {
            var addedIds = SelectedTmMounts.Select(m => m.LibraryId).ToHashSet(StringComparer.Ordinal);
            var ranked = _allTmLibraries
                .Select(lib =>
                {
                    var rank = Rank(lib.SourceLang, lib.TargetLang, out var exact);
                    return (lib, rank, exact, added: addedIds.Contains(lib.Id));
                })
                .OrderBy(x => x.added)
                .ThenBy(x => x.rank)
                .ThenBy(x => x.lib.Name, StringComparer.OrdinalIgnoreCase);

            foreach (var x in ranked)
            {
                var item = new LibraryPickerItemViewModel(
                    x.lib.Id, x.lib.Name, x.lib.SourceLang, x.lib.TargetLang, x.lib.EntryCount, x.exact, x.added);
                item.PropertyChanged += OnPickerItemPropertyChanged;
                _allPickerItems.Add(item);
            }
        }
        else
        {
            var addedIds = SelectedTbMounts.Select(m => m.LibraryId).ToHashSet(StringComparer.Ordinal);
            var ranked = _allTbLibraries
                .Select(lib =>
                {
                    var rank = Rank(lib.SourceLang, lib.TargetLang, out var exact);
                    return (lib, rank, exact, added: addedIds.Contains(lib.Id));
                })
                .OrderBy(x => x.added)
                .ThenBy(x => x.rank)
                .ThenBy(x => x.lib.Name, StringComparer.OrdinalIgnoreCase);

            foreach (var x in ranked)
            {
                var item = new LibraryPickerItemViewModel(
                    x.lib.Id, x.lib.Name, x.lib.SourceLang, x.lib.TargetLang, x.lib.EntryCount, x.exact, x.added);
                item.PropertyChanged += OnPickerItemPropertyChanged;
                _allPickerItems.Add(item);
            }
        }

        ApplyPickerFilter();
        NotifyPickerSelectionChanged();
    }

    private void ApplyPickerFilter()
    {
        FilteredPickerItems.Clear();
        var query = LibraryPickerSearchText.Trim();
        foreach (var item in _allPickerItems)
        {
            if (string.IsNullOrEmpty(query) ||
                item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (item.SourceLang?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (item.TargetLang?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                FilteredPickerItems.Add(item);
            }
        }

        OnPropertyChanged(nameof(HasFilteredPickerItems));
        OnPropertyChanged(nameof(HasMultipleSelectablePickerItems));
    }

    private void ClearPickerItems()
    {
        foreach (var item in _allPickerItems)
            item.PropertyChanged -= OnPickerItemPropertyChanged;
        _allPickerItems.Clear();
        FilteredPickerItems.Clear();
        OnPropertyChanged(nameof(HasFilteredPickerItems));
        OnPropertyChanged(nameof(HasMultipleSelectablePickerItems));
        NotifyPickerSelectionChanged();
    }

    private void OnPickerItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(LibraryPickerItemViewModel.IsSelected), StringComparison.Ordinal))
            NotifyPickerSelectionChanged();
    }

    private void NotifyPickerSelectionChanged()
    {
        OnPropertyChanged(nameof(PendingPickerSelectedCount));
        OnPropertyChanged(nameof(HasAnyPickerSelection));
        OnPropertyChanged(nameof(CanConfirmLibraryPicker));
        OnPropertyChanged(nameof(ConfirmPickerButtonText));
    }

    private void ReindexTmRows()
    {
        var offset = CreateDedicatedTm ? 1 : 0;
        for (var i = 0; i < SelectedTmMounts.Count; i++)
            SelectedTmMounts[i].UpdatePosition(i, SelectedTmMounts.Count, offset);

        OnPropertyChanged(nameof(HasSelectedTmMounts));
        OnPropertyChanged(nameof(RemainingAvailableTmCount));
        OnPropertyChanged(nameof(AddExistingTmButtonText));
        OnPropertyChanged(nameof(SubStepTmTabText));
    }

    private void ReindexTbRows()
    {
        var offset = CreateDedicatedTb ? 1 : 0;
        for (var i = 0; i < SelectedTbMounts.Count; i++)
            SelectedTbMounts[i].UpdatePosition(i, SelectedTbMounts.Count, offset);

        OnPropertyChanged(nameof(HasSelectedTbMounts));
        OnPropertyChanged(nameof(RemainingAvailableTbCount));
        OnPropertyChanged(nameof(AddExistingTbButtonText));
        OnPropertyChanged(nameof(SubStepTbTabText));
    }

    private void NotifyStagedFilesChanged()
    {
        OnPropertyChanged(nameof(HasStagedFiles));
        OnPropertyChanged(nameof(SupportedStagedCount));
        OnPropertyChanged(nameof(HasSupportedStagedFiles));
        OnPropertyChanged(nameof(ShowNoDocsPreTranslateNotice));
        OnPropertyChanged(nameof(UnsupportedStagedCount));
        OnPropertyChanged(nameof(HasUnsupportedStagedFiles));
        OnPropertyChanged(nameof(StagedFilesSummaryText));
        ClampPreTranslateOptions();
        NotifyPreTranslateAvailability();
        NotifyPreflightChanged();
    }

    private void NotifyPreflightChanged()
    {
        OnPropertyChanged(nameof(MountedTmCount));
        OnPropertyChanged(nameof(MountedTbCount));
        OnPropertyChanged(nameof(SubStepTmTabText));
        OnPropertyChanged(nameof(SubStepTbTabText));
        OnPropertyChanged(nameof(PreflightFilesText));
        OnPropertyChanged(nameof(PreflightTmText));
        OnPropertyChanged(nameof(PreflightTbText));
        OnPropertyChanged(nameof(PreflightPreTranslateText));
        OnPropertyChanged(nameof(SubmitButtonText));
    }
}
