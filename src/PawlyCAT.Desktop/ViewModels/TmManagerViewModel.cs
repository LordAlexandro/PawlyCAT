using System.Collections.ObjectModel;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core;
using PawlyCAT.Core.TranslationMemory;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class TmManagerViewModel : ViewModelBase, IDisposable
{
    private readonly PawlyCATRuntime _runtime;
    private readonly List<IDisposable> _subscriptions = [];
    private bool _disposed;

    public ObservableCollection<TmLibraryViewModel> Libraries { get; } = [];
    public ObservableCollection<TmLibraryViewModel> FilteredLibraries { get; } = [];
    public ObservableCollection<TmEntryViewModel> Entries { get; } = [];
    public string TmDatabasePath => _runtime.TmDatabasePath;

    public IReadOnlyList<LanguageOption> AvailableLanguages => LanguageCatalog.AllLanguages;
    public IReadOnlyList<LanguageOption> FilterLanguages => LanguageCatalog.FilterLanguages;
    public IReadOnlyList<LanguageOption> OptionalLanguages => LanguageCatalog.OptionalLanguages;

    [ObservableProperty] private TmLibraryViewModel? _activeLibrary;
    [ObservableProperty] private string _libraryQuery = string.Empty;
    [ObservableProperty] private bool _isLoadingLibraries;

    [ObservableProperty] private string _query = string.Empty;
    [ObservableProperty] private LanguageOption _selectedFilterSourceLanguage = LanguageCatalog.AnyFilterOption;
    [ObservableProperty] private LanguageOption _selectedFilterTargetLanguage = LanguageCatalog.AnyFilterOption;
    [ObservableProperty] private int _limit = 100;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private string? _statusMessage;

    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private TmEntryViewModel? _editingEntry;
    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private string? _editorErrorMessage;
    [ObservableProperty] private TmEntryViewModel? _pendingDeleteEntry;
    [ObservableProperty] private bool _isDeleteDialogOpen;
    [ObservableProperty] private bool _isDeleting;

    [ObservableProperty] private LanguageOption _editorSelectedSourceLanguage = LanguageCatalog.DefaultSourceLanguage;
    [ObservableProperty] private LanguageOption _editorSelectedTargetLanguage = LanguageCatalog.DefaultTargetLanguage;
    [ObservableProperty] private string _editorSourceText = string.Empty;
    [ObservableProperty] private string _editorTargetText = string.Empty;
    [ObservableProperty] private string _editorOrigin = "manual";

    [ObservableProperty] private bool _isLibraryEditorOpen;
    [ObservableProperty] private TmLibraryViewModel? _editingLibrary;
    [ObservableProperty] private bool _isSavingLibrary;
    [ObservableProperty] private string? _libraryEditorErrorMessage;
    [ObservableProperty] private string _libraryEditorName = string.Empty;
    [ObservableProperty] private LanguageOption _libraryEditorSelectedSourceLanguage = LanguageCatalog.UnspecifiedLibraryOption;
    [ObservableProperty] private LanguageOption _libraryEditorSelectedTargetLanguage = LanguageCatalog.UnspecifiedLibraryOption;
    [ObservableProperty] private string _libraryEditorDescription = string.Empty;

    [ObservableProperty] private TmLibraryViewModel? _pendingDeleteLibrary;
    [ObservableProperty] private bool _isLibraryDeleteDialogOpen;
    [ObservableProperty] private bool _isDeletingLibrary;
    [ObservableProperty] private bool _isBusyPackageTransfer;

    public bool IsInLibraryListView => ActiveLibrary is null;
    public bool IsInLibraryDetailView => ActiveLibrary is not null;
    public bool HasLibraries => Libraries.Count > 0;
    public bool HasFilteredLibraries => FilteredLibraries.Count > 0;
    public bool HasLibraryQuery => !string.IsNullOrWhiteSpace(LibraryQuery);
    public bool ShowEmptyLibrariesState => !IsLoadingLibraries && Libraries.Count == 0;
    public bool ShowEmptyLibrarySearchState => !IsLoadingLibraries && Libraries.Count > 0 && FilteredLibraries.Count == 0;
    public string LibraryCountSummary => IsLoadingLibraries
        ? Loc.T("Loc.TmManager.LoadingLibraries")
        : HasLibraryQuery
            ? Loc.F("Loc.TmManager.LibraryCountMatchedFormat", FilteredLibraries.Count, Libraries.Count)
            : Loc.F("Loc.TmManager.LibraryCountTotalFormat", Libraries.Count);

    public int EntryCount => Entries.Count;
    public bool HasEntries => Entries.Count > 0;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasEditorError => !string.IsNullOrWhiteSpace(EditorErrorMessage);
    public bool HasLibraryEditorError => !string.IsNullOrWhiteSpace(LibraryEditorErrorMessage);
    public string EntryCountText => IsLoading ? Loc.T("Loc.TmManager.LoadingEntries") : Loc.F("Loc.TmManager.EntryCountSummaryFormat", Entries.Count);
    public string EditorTitle => Loc.T(EditingEntry is null ? "Loc.TmManager.CreateEntryTitle" : "Loc.TmManager.EditEntryTitle");
    public string LibraryEditorTitle => Loc.T(EditingLibrary is null ? "Loc.TmManager.CreateLibraryTitle" : "Loc.TmManager.EditLibraryTitle");
    public string ActiveLibraryDisplayName => ActiveLibrary?.Name ?? string.Empty;
    public string DeleteLibraryConfirmText => PendingDeleteLibrary is null
        ? string.Empty
        : Loc.F("Loc.TmManager.DeleteLibraryConfirmFormat", PendingDeleteLibrary.Name);

    public TmManagerViewModel(PawlyCATRuntime runtime)
    {
        _runtime = runtime;
        _subscriptions.Add(_runtime.Events.Subscribe<TmEntryUpsertedEvent>(evt => RunOnUiThread(() =>
        {
            HandleUpserted(evt.Entry);
            _ = RefreshLibrariesAsync();
        })));
        _subscriptions.Add(_runtime.Events.Subscribe<TmEntryDeletedEvent>(evt => RunOnUiThread(() =>
        {
            HandleDeleted(evt.Id);
            _ = RefreshLibrariesAsync();
        })));
        _subscriptions.Add(_runtime.Events.Subscribe<TmLibraryUpsertedEvent>(evt => RunOnUiThread(() => HandleLibraryUpserted(evt.Library))));
        _subscriptions.Add(_runtime.Events.Subscribe<TmLibraryDeletedEvent>(evt => RunOnUiThread(() => HandleLibraryDeleted(evt.Id))));
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, string e)
    {
        RunOnUiThread(() =>
        {
            OnPropertyChanged(nameof(LibraryCountSummary));
            OnPropertyChanged(nameof(EntryCountText));
            OnPropertyChanged(nameof(EditorTitle));
            OnPropertyChanged(nameof(LibraryEditorTitle));
            OnPropertyChanged(nameof(DeleteLibraryConfirmText));
            foreach (var lib in Libraries)
                lib.RefreshLocalization();
            foreach (var entry in Entries)
                entry.RefreshLocalization();
        });
    }

    public async Task InitializeAsync()
    {
        if (Libraries.Count == 0)
        {
            await RefreshLibrariesAsync();
        }
    }

    partial void OnActiveLibraryChanged(TmLibraryViewModel? value)
    {
        OnPropertyChanged(nameof(IsInLibraryListView));
        OnPropertyChanged(nameof(IsInLibraryDetailView));
        OnPropertyChanged(nameof(ActiveLibraryDisplayName));
    }

    partial void OnLibraryQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasLibraryQuery));
        ApplyLibraryFilter();
    }

    partial void OnIsLoadingLibrariesChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowEmptyLibrariesState));
        OnPropertyChanged(nameof(ShowEmptyLibrarySearchState));
        OnPropertyChanged(nameof(LibraryCountSummary));
    }

    partial void OnQueryChanged(string value) => ScheduleRefreshEntries();
    partial void OnSelectedFilterSourceLanguageChanged(LanguageOption value) => ScheduleRefreshEntries();
    partial void OnSelectedFilterTargetLanguageChanged(LanguageOption value) => ScheduleRefreshEntries();
    partial void OnLimitChanged(int value) => ScheduleRefreshEntries();

    partial void OnIsLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(EntryCountText));
        OnPropertyChanged(nameof(EntryCount));
    }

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
    partial void OnEditorErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasEditorError));
    partial void OnLibraryEditorErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasLibraryEditorError));
    partial void OnEditingEntryChanged(TmEntryViewModel? value) => OnPropertyChanged(nameof(EditorTitle));
    partial void OnEditingLibraryChanged(TmLibraryViewModel? value) => OnPropertyChanged(nameof(LibraryEditorTitle));
    partial void OnPendingDeleteLibraryChanged(TmLibraryViewModel? value) => OnPropertyChanged(nameof(DeleteLibraryConfirmText));

    private void ScheduleRefreshEntries()
    {
        if (_disposed || IsLoading || ActiveLibrary is null) return;
        _ = RefreshAsync();
    }

    [RelayCommand]
    private void ClearLibraryFilter() => LibraryQuery = string.Empty;

    [RelayCommand]
    private async Task EnterLibraryAsync(TmLibraryViewModel? library)
    {
        if (library is null || _disposed) return;

        ErrorMessage = null;
        StatusMessage = null;
        Entries.Clear();
        NotifyEntriesChanged();

        Query = string.Empty;
        SelectedFilterSourceLanguage = LanguageCatalog.AnyFilterOption;
        SelectedFilterTargetLanguage = LanguageCatalog.AnyFilterOption;
        ActiveLibrary = library;

        await RefreshAsync();
    }

    [RelayCommand]
    private void BackToLibraries()
    {
        ErrorMessage = null;
        StatusMessage = null;
        ActiveLibrary = null;
        Entries.Clear();
        NotifyEntriesChanged();
        _ = RefreshLibrariesAsync();
    }

    [RelayCommand]
    public async Task RefreshLibrariesAsync()
    {
        if (_disposed || IsLoadingLibraries) return;

        IsLoadingLibraries = true;
        try
        {
            var result = await _runtime.Commands.ExecuteAsync<ListTmLibrariesInput, IReadOnlyList<TmLibraryDto>>(
                TmCommandNames.LibraryList, new ListTmLibrariesInput());

            if (!result.Success || result.Data is null || _disposed)
            {
                if (!result.Success) ErrorMessage = result.Error?.Message ?? Loc.T("Loc.TmManager.LoadLibrariesFailed");
                return;
            }

            var activeId = ActiveLibrary?.Id;
            Libraries.Clear();
            TmLibraryViewModel? matchedActive = null;
            foreach (var dto in result.Data)
            {
                var vm = new TmLibraryViewModel(dto);
                Libraries.Add(vm);
                if (activeId is not null && dto.Id == activeId) matchedActive = vm;
            }

            if (activeId is not null)
            {
                ActiveLibrary = matchedActive;
                if (matchedActive is null)
                {
                    Entries.Clear();
                    NotifyEntriesChanged();
                }
            }

            ApplyLibraryFilter();
        }
        finally
        {
            IsLoadingLibraries = false;
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_disposed || IsLoading || ActiveLibrary is null) return;

        var targetLibraryId = ActiveLibrary.Id;
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            var result = await _runtime.Commands.ExecuteAsync<ListTmInput, IReadOnlyList<TmEntryDto>>(
                TmCommandNames.List,
                new ListTmInput(
                    SelectedFilterSourceLanguage.Code,
                    SelectedFilterTargetLanguage.Code,
                    NullIfWhiteSpace(Query),
                    Math.Clamp(Limit, 1, 10000),
                    targetLibraryId));

            if (ActiveLibrary?.Id != targetLibraryId || _disposed) return;

            if (!result.Success || result.Data is null)
            {
                ErrorMessage = result.Error?.Message ?? Loc.T("Loc.TmManager.LoadEntriesFailed");
                return;
            }

            Entries.Clear();
            foreach (var dto in result.Data) Entries.Add(new TmEntryViewModel(dto));
            NotifyEntriesChanged();
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void ClearFilters()
    {
        Query = string.Empty;
        SelectedFilterSourceLanguage = LanguageCatalog.AnyFilterOption;
        SelectedFilterTargetLanguage = LanguageCatalog.AnyFilterOption;
    }

    [RelayCommand] private void DismissError() => ErrorMessage = null;
    [RelayCommand] private void DismissStatus() => StatusMessage = null;

    [RelayCommand]
    private void OpenCreateLibraryEditor()
    {
        EditingLibrary = null;
        LibraryEditorName = string.Empty;
        LibraryEditorSelectedSourceLanguage = LanguageCatalog.UnspecifiedLibraryOption;
        LibraryEditorSelectedTargetLanguage = LanguageCatalog.UnspecifiedLibraryOption;
        LibraryEditorDescription = string.Empty;
        LibraryEditorErrorMessage = null;
        IsLibraryEditorOpen = true;
    }

    [RelayCommand]
    private void OpenEditLibraryEditor(TmLibraryViewModel? library)
    {
        var target = library ?? ActiveLibrary;
        if (target is null) return;

        EditingLibrary = target;
        LibraryEditorName = target.Name;
        LibraryEditorSelectedSourceLanguage = LanguageCatalog.ResolveOptional(target.SourceLang);
        LibraryEditorSelectedTargetLanguage = LanguageCatalog.ResolveOptional(target.TargetLang);
        LibraryEditorDescription = target.Description ?? string.Empty;
        LibraryEditorErrorMessage = null;
        IsLibraryEditorOpen = true;
    }

    [RelayCommand]
    private void CloseLibraryEditor()
    {
        if (!IsSavingLibrary)
        {
            IsLibraryEditorOpen = false;
            LibraryEditorErrorMessage = null;
        }
    }

    [RelayCommand]
    private async Task SaveLibraryEditorAsync()
    {
        if (IsSavingLibrary) return;
        var name = LibraryEditorName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            LibraryEditorErrorMessage = Loc.T("Loc.TmManager.ErrorLibraryNameRequired");
            return;
        }

        IsSavingLibrary = true;
        LibraryEditorErrorMessage = null;
        try
        {
            var src = LibraryEditorSelectedSourceLanguage.Code;
            var tgt = LibraryEditorSelectedTargetLanguage.Code;
            var desc = NullIfWhiteSpace(LibraryEditorDescription);

            if (EditingLibrary is null)
            {
                var result = await _runtime.Commands.ExecuteAsync<CreateTmLibraryInput, TmLibraryDto>(
                    TmCommandNames.LibraryCreate, new CreateTmLibraryInput(name, src, tgt, desc));
                if (!result.Success || result.Data is null)
                {
                    LibraryEditorErrorMessage = result.Error?.Message ?? Loc.T("Loc.TmManager.CreateLibraryFailed");
                    return;
                }
                HandleLibraryUpserted(result.Data);
                IsLibraryEditorOpen = false;
                StatusMessage = Loc.F("Loc.TmManager.CreateLibrarySuccessFormat", result.Data.Name);
            }
            else
            {
                var result = await _runtime.Commands.ExecuteAsync<UpdateTmLibraryInput, TmLibraryDto>(
                    TmCommandNames.LibraryUpdate, new UpdateTmLibraryInput(EditingLibrary.Id, name, src, tgt, desc));
                if (!result.Success || result.Data is null)
                {
                    LibraryEditorErrorMessage = result.Error?.Message ?? Loc.T("Loc.TmManager.UpdateLibraryFailed");
                    return;
                }
                HandleLibraryUpserted(result.Data);
                IsLibraryEditorOpen = false;
                StatusMessage = Loc.F("Loc.TmManager.UpdateLibrarySuccessFormat", result.Data.Name);
                if (ActiveLibrary is not null) await RefreshAsync();
            }
        }
        finally
        {
            IsSavingLibrary = false;
        }
    }

    [RelayCommand]
    private void RequestDeleteLibrary(TmLibraryViewModel? library)
    {
        var target = library ?? ActiveLibrary;
        if (target is null) return;
        PendingDeleteLibrary = target;
        IsLibraryDeleteDialogOpen = true;
    }

    [RelayCommand]
    private void CancelDeleteLibrary()
    {
        if (!IsDeletingLibrary)
        {
            IsLibraryDeleteDialogOpen = false;
            PendingDeleteLibrary = null;
        }
    }

    [RelayCommand]
    private async Task ConfirmDeleteLibraryAsync()
    {
        if (IsDeletingLibrary || PendingDeleteLibrary is null) return;
        IsDeletingLibrary = true;
        ErrorMessage = null;
        try
        {
            var target = PendingDeleteLibrary;
            var result = await _runtime.Commands.ExecuteAsync<DeleteTmLibraryInput, DeleteTmLibraryResult>(
                TmCommandNames.LibraryDelete, new DeleteTmLibraryInput(target.Id));
            if (!result.Success)
            {
                ErrorMessage = result.Error?.Message ?? Loc.T("Loc.TmManager.DeleteLibraryFailed");
                IsLibraryDeleteDialogOpen = false;
                PendingDeleteLibrary = null;
                return;
            }
            HandleLibraryDeleted(target.Id);
            IsLibraryDeleteDialogOpen = false;
            PendingDeleteLibrary = null;
            StatusMessage = Loc.F("Loc.TmManager.DeleteLibrarySuccessFormat", target.Name);
        }
        finally
        {
            IsDeletingLibrary = false;
        }
    }

    [RelayCommand]
    private async Task ExportLibraryAsync(TmLibraryViewModel? library)
    {
        var target = library ?? ActiveLibrary;
        if (target is null || IsBusyPackageTransfer || _disposed) return;

        var storageProvider = DesktopStorageHelper.GetActiveStorageProvider();
        if (storageProvider is null) { ErrorMessage = Loc.T("Loc.Common.CannotOpenSaveFileDialog"); return; }

        var savedFile = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.F("Loc.TmManager.ExportDialogTitleFormat", target.Name),
            SuggestedFileName = $"{SanitizeFileName(target.Name)}.pawlytm.json",
            DefaultExtension = "json",
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                new FilePickerFileType(Loc.T("Loc.TmManager.PackageFileFilter")) { Patterns = ["*.pawlytm.json"] },
                new FilePickerFileType(Loc.T("Loc.Common.JsonFileFilter")) { Patterns = ["*.json"] }
            ]
        });

        var outputPath = savedFile?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(outputPath)) return;

        IsBusyPackageTransfer = true;
        ErrorMessage = null;
        StatusMessage = null;
        try
        {
            var result = await _runtime.Commands.ExecuteAsync<ExportTmLibraryInput, ExportTmLibraryResult>(
                TmCommandNames.LibraryExport, new ExportTmLibraryInput(target.Id, outputPath));
            if (!result.Success || result.Data is null)
            {
                ErrorMessage = result.Error?.Message ?? Loc.T("Loc.TmManager.ExportLibraryFailed");
                return;
            }
            StatusMessage = Loc.F("Loc.TmManager.ExportLibrarySuccessFormat", target.Name, result.Data.OutputPath, result.Data.EntryCount);
        }
        finally
        {
            IsBusyPackageTransfer = false;
        }
    }

    [RelayCommand]
    private async Task ImportLibraryAsync()
    {
        if (IsBusyPackageTransfer || _disposed) return;

        var storageProvider = DesktopStorageHelper.GetActiveStorageProvider();
        if (storageProvider is null) { ErrorMessage = Loc.T("Loc.Common.CannotOpenOpenFileDialog"); return; }

        var pickedFiles = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("Loc.TmManager.ImportDialogTitle"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Loc.T("Loc.TmManager.ImportFileFilter")) { Patterns = ["*.pawlytm.json", "*.json"] }]
        });

        var inputPath = pickedFiles.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(inputPath)) return;

        IsBusyPackageTransfer = true;
        ErrorMessage = null;
        StatusMessage = null;
        try
        {
            var result = await _runtime.Commands.ExecuteAsync<ImportTmLibraryInput, ImportTmLibraryResult>(
                TmCommandNames.LibraryImport, new ImportTmLibraryInput(inputPath));
            if (!result.Success || result.Data is null)
            {
                ErrorMessage = result.Error?.Message ?? Loc.T("Loc.TmManager.ImportLibraryFailed");
                return;
            }
            HandleLibraryUpserted(result.Data.Library);
            StatusMessage = Loc.F("Loc.TmManager.ImportLibrarySuccessFormat", result.Data.Library.Name, result.Data.ImportedCount);
        }
        finally
        {
            IsBusyPackageTransfer = false;
        }
    }

    [RelayCommand]
    private void OpenCreateEditor()
    {
        if (ActiveLibrary is null) return;
        EditingEntry = null;
        EditorSelectedSourceLanguage = !string.IsNullOrWhiteSpace(SelectedFilterSourceLanguage.Code)
            ? SelectedFilterSourceLanguage
            : !string.IsNullOrWhiteSpace(ActiveLibrary.SourceLang)
                ? LanguageCatalog.Resolve(ActiveLibrary.SourceLang)
                : LanguageCatalog.DefaultSourceLanguage;
        EditorSelectedTargetLanguage = !string.IsNullOrWhiteSpace(SelectedFilterTargetLanguage.Code)
            ? SelectedFilterTargetLanguage
            : !string.IsNullOrWhiteSpace(ActiveLibrary.TargetLang)
                ? LanguageCatalog.Resolve(ActiveLibrary.TargetLang)
                : LanguageCatalog.DefaultTargetLanguage;
        EditorSourceText = string.Empty;
        EditorTargetText = string.Empty;
        EditorOrigin = "manual";
        EditorErrorMessage = null;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void OpenEditEditor(TmEntryViewModel? entry)
    {
        if (entry is null) return;
        EditingEntry = entry;
        EditorSelectedSourceLanguage = LanguageCatalog.Resolve(entry.SourceLang);
        EditorSelectedTargetLanguage = LanguageCatalog.Resolve(entry.TargetLang);
        EditorSourceText = entry.SourceText;
        EditorTargetText = entry.TargetText;
        EditorOrigin = entry.Origin;
        EditorErrorMessage = null;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void CloseEditor()
    {
        if (!IsSaving) { IsEditorOpen = false; EditorErrorMessage = null; }
    }

    [RelayCommand]
    private async Task SaveEditorAsync()
    {
        if (IsSaving || ActiveLibrary is null) return;
        var sourceLang = EditorSelectedSourceLanguage.Code ?? string.Empty;
        var targetLang = EditorSelectedTargetLanguage.Code ?? string.Empty;
        if (string.IsNullOrWhiteSpace(sourceLang) || string.IsNullOrWhiteSpace(targetLang)) { EditorErrorMessage = Loc.T("Loc.TmManager.ErrorEntryLanguagesRequired"); return; }
        if (string.IsNullOrWhiteSpace(EditorSourceText)) { EditorErrorMessage = Loc.T("Loc.TmManager.ErrorEntrySourceRequired"); return; }
        if (string.IsNullOrWhiteSpace(EditorTargetText)) { EditorErrorMessage = Loc.T("Loc.TmManager.ErrorEntryTargetRequired"); return; }

        IsSaving = true;
        EditorErrorMessage = null;
        try
        {
            var libraryId = EditingEntry?.LibraryId ?? ActiveLibrary.Id;
            var result = await _runtime.Commands.ExecuteAsync<UpsertTmInput, TmEntryDto>(
                TmCommandNames.Upsert,
                new UpsertTmInput(sourceLang, targetLang, EditorSourceText, EditorTargetText,
                    string.IsNullOrWhiteSpace(EditorOrigin) ? "manual" : EditorOrigin.Trim(),
                    EditingEntry?.ProjectId, libraryId));
            if (!result.Success || result.Data is null) { EditorErrorMessage = result.Error?.Message ?? Loc.T("Loc.TmManager.SaveEntryFailed"); return; }
            HandleUpserted(result.Data);
            await RefreshLibrariesAsync();
            IsEditorOpen = false;
            StatusMessage = Loc.T("Loc.TmManager.SaveEntrySuccess");
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void RequestDelete(TmEntryViewModel? entry)
    {
        if (entry is null) return;
        PendingDeleteEntry = entry;
        IsDeleteDialogOpen = true;
    }

    [RelayCommand]
    private void CancelDelete()
    {
        if (!IsDeleting) { IsDeleteDialogOpen = false; PendingDeleteEntry = null; }
    }

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        if (IsDeleting || PendingDeleteEntry is null) return;
        IsDeleting = true;
        try
        {
            var entry = PendingDeleteEntry;
            var result = await _runtime.Commands.ExecuteAsync<DeleteTmInput, DeleteTmResult>(
                TmCommandNames.Delete, new DeleteTmInput(entry.Id));
            if (!result.Success) { ErrorMessage = result.Error?.Message ?? Loc.T("Loc.TmManager.DeleteEntryFailed"); return; }
            HandleDeleted(entry.Id);
            await RefreshLibrariesAsync();
            IsDeleteDialogOpen = false;
            PendingDeleteEntry = null;
            StatusMessage = Loc.T("Loc.TmManager.DeleteEntrySuccess");
        }
        finally
        {
            IsDeleting = false;
        }
    }

    private void ApplyLibraryFilter()
    {
        var query = LibraryQuery.Trim();
        IEnumerable<TmLibraryViewModel> matches = Libraries;
        if (!string.IsNullOrEmpty(query))
        {
            matches = Libraries.Where(lib =>
                lib.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (lib.SourceLang?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || (lib.TargetLang?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || lib.LanguagePairText.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (lib.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        FilteredLibraries.Clear();
        foreach (var lib in matches) FilteredLibraries.Add(lib);

        OnPropertyChanged(nameof(HasLibraries));
        OnPropertyChanged(nameof(HasFilteredLibraries));
        OnPropertyChanged(nameof(ShowEmptyLibrariesState));
        OnPropertyChanged(nameof(ShowEmptyLibrarySearchState));
        OnPropertyChanged(nameof(LibraryCountSummary));
    }

    private void HandleLibraryUpserted(TmLibraryDto dto)
    {
        var existing = Libraries.FirstOrDefault(l => l.Id == dto.Id);
        if (existing is not null) existing.UpdateFrom(dto);
        else Libraries.Add(new TmLibraryViewModel(dto));

        if (ActiveLibrary is not null && ActiveLibrary.Id == dto.Id)
        {
            ActiveLibrary.UpdateFrom(dto);
            OnPropertyChanged(nameof(ActiveLibraryDisplayName));
        }

        ApplyLibraryFilter();
    }

    private void HandleLibraryDeleted(string id)
    {
        var existing = Libraries.FirstOrDefault(l => l.Id == id);
        if (existing is not null) Libraries.Remove(existing);

        if (ActiveLibrary is not null && ActiveLibrary.Id == id)
        {
            ActiveLibrary = null;
            Entries.Clear();
            NotifyEntriesChanged();
        }

        ApplyLibraryFilter();
    }

    private void HandleUpserted(TmEntryDto dto)
    {
        if (ActiveLibrary is null) return;
        var existing = Entries.FirstOrDefault(e => e.Id == dto.Id);
        if (existing is not null)
        {
            if (MatchesFilters(dto)) existing.UpdateFrom(dto);
            else Entries.Remove(existing);
        }
        else if (MatchesFilters(dto))
        {
            Entries.Insert(0, new TmEntryViewModel(dto));
        }
        NotifyEntriesChanged();
    }

    private void HandleDeleted(string id)
    {
        if (ActiveLibrary is null) return;
        var existing = Entries.FirstOrDefault(e => e.Id == id);
        if (existing is not null) { Entries.Remove(existing); NotifyEntriesChanged(); }
    }

    private bool MatchesFilters(TmEntryDto dto)
    {
        if (ActiveLibrary is null || !string.Equals(dto.LibraryId, ActiveLibrary.Id, StringComparison.Ordinal)) return false;
        var source = SelectedFilterSourceLanguage.Code;
        var target = SelectedFilterTargetLanguage.Code;
        var query = Query.Trim();
        return (string.IsNullOrEmpty(source) || string.Equals(dto.SourceLang, source, StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrEmpty(target) || string.Equals(dto.TargetLang, target, StringComparison.OrdinalIgnoreCase))
            && (query.Length == 0 || dto.SourceText.Contains(query, StringComparison.OrdinalIgnoreCase)
                || dto.TargetText.Contains(query, StringComparison.OrdinalIgnoreCase)
                || TmMatcher.PlainText(dto.SourceText).Contains(query, StringComparison.OrdinalIgnoreCase)
                || TmMatcher.PlainText(dto.TargetText).Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private void NotifyEntriesChanged()
    {
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(EntryCount));
        OnPropertyChanged(nameof(EntryCountText));
    }

    private void RunOnUiThread(Action action)
    {
        if (_disposed) return;
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Trim().Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "tm-library" : cleaned;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        foreach (var subscription in _subscriptions) subscription.Dispose();
        _subscriptions.Clear();
    }
}
