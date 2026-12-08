using System.Collections.ObjectModel;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class TbManagerViewModel : ViewModelBase, IDisposable
{
    private readonly PawlyCATRuntime _runtime;
    private readonly List<IDisposable> _subscriptions = [];
    private bool _disposed;

    public ObservableCollection<TbLibraryViewModel> Libraries { get; } = [];
    public ObservableCollection<TbLibraryViewModel> FilteredLibraries { get; } = [];
    public ObservableCollection<TbEntryViewModel> Entries { get; } = [];
    public string TbDatabasePath => _runtime.TbDatabasePath;

    public IReadOnlyList<LanguageOption> AvailableLanguages => LanguageCatalog.AllLanguages;
    public IReadOnlyList<LanguageOption> FilterLanguages => LanguageCatalog.TbFilterLanguages;
    public IReadOnlyList<LanguageOption> OptionalLanguages => LanguageCatalog.TbOptionalLanguages;

    [ObservableProperty] private TbLibraryViewModel? _activeLibrary;
    [ObservableProperty] private string _libraryQuery = string.Empty;
    [ObservableProperty] private bool _isLoadingLibraries;

    [ObservableProperty] private string _query = string.Empty;
    [ObservableProperty] private LanguageOption _selectedFilterSourceLanguage = LanguageCatalog.UnspecifiedOption;
    [ObservableProperty] private LanguageOption _selectedFilterTargetLanguage = LanguageCatalog.UnspecifiedOption;
    [ObservableProperty] private int _limit = 200;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private string? _statusMessage;

    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private TbEntryViewModel? _editingEntry;
    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private string? _editorErrorMessage;
    [ObservableProperty] private TbEntryViewModel? _pendingDeleteEntry;
    [ObservableProperty] private bool _isDeleteDialogOpen;
    [ObservableProperty] private bool _isDeleting;

    [ObservableProperty] private LanguageOption _editorSelectedSourceLanguage = LanguageCatalog.DefaultSourceLanguage;
    [ObservableProperty] private LanguageOption _editorSelectedTargetLanguage = LanguageCatalog.DefaultTargetLanguage;
    [ObservableProperty] private string _editorSourceTerm = string.Empty;
    [ObservableProperty] private string _editorTargetTerm = string.Empty;
    [ObservableProperty] private string _editorDomain = string.Empty;
    [ObservableProperty] private string _editorNote = string.Empty;
    [ObservableProperty] private bool _editorCaseSensitive;

    [ObservableProperty] private bool _isLibraryEditorOpen;
    [ObservableProperty] private TbLibraryViewModel? _editingLibrary;
    [ObservableProperty] private bool _isSavingLibrary;
    [ObservableProperty] private string? _libraryEditorErrorMessage;
    [ObservableProperty] private string _libraryEditorName = string.Empty;
    [ObservableProperty] private LanguageOption _libraryEditorSelectedSourceLanguage = LanguageCatalog.UnspecifiedLibraryOption;
    [ObservableProperty] private LanguageOption _libraryEditorSelectedTargetLanguage = LanguageCatalog.UnspecifiedLibraryOption;
    [ObservableProperty] private string _libraryEditorDescription = string.Empty;

    [ObservableProperty] private TbLibraryViewModel? _pendingDeleteLibrary;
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
        ? Loc.T("Loc.TbManager.LoadingLibraries")
        : HasLibraryQuery
            ? Loc.F("Loc.TbManager.LibraryCountMatchedFormat", FilteredLibraries.Count, Libraries.Count)
            : Loc.F("Loc.TbManager.LibraryCountTotalFormat", Libraries.Count);

    public int EntryCount => Entries.Count;
    public bool HasEntries => Entries.Count > 0;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasEditorError => !string.IsNullOrWhiteSpace(EditorErrorMessage);
    public bool HasLibraryEditorError => !string.IsNullOrWhiteSpace(LibraryEditorErrorMessage);
    public string EntryCountText => IsLoading ? Loc.T("Loc.TbManager.LoadingEntries") : Loc.F("Loc.TbManager.EntryCountSummaryFormat", Entries.Count);
    public string EditorTitle => Loc.T(EditingEntry is null ? "Loc.TbManager.CreateEntryTitle" : "Loc.TbManager.EditEntryTitle");
    public string LibraryEditorTitle => Loc.T(EditingLibrary is null ? "Loc.TbManager.CreateLibraryTitle" : "Loc.TbManager.EditLibraryTitle");
    public string ActiveLibraryDisplayName => ActiveLibrary?.Name ?? string.Empty;
    public string DeleteLibraryConfirmText => PendingDeleteLibrary is null
        ? string.Empty
        : Loc.F("Loc.TbManager.DeleteLibraryConfirmFormat", PendingDeleteLibrary.Name);

    public TbManagerViewModel(PawlyCATRuntime runtime)
    {
        _runtime = runtime;
        _subscriptions.Add(_runtime.Events.Subscribe<TbEntryUpsertedEvent>(evt => RunOnUiThread(() =>
        {
            HandleUpserted(evt.Entry);
            _ = RefreshLibrariesAsync();
        })));
        _subscriptions.Add(_runtime.Events.Subscribe<TbEntryDeletedEvent>(evt => RunOnUiThread(() =>
        {
            HandleDeleted(evt.Id);
            _ = RefreshLibrariesAsync();
        })));
        _subscriptions.Add(_runtime.Events.Subscribe<TbLibraryUpsertedEvent>(evt => RunOnUiThread(() => HandleLibraryUpserted(evt.Library))));
        _subscriptions.Add(_runtime.Events.Subscribe<TbLibraryDeletedEvent>(evt => RunOnUiThread(() => HandleLibraryDeleted(evt.Id))));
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

    partial void OnActiveLibraryChanged(TbLibraryViewModel? value)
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
    partial void OnEditingEntryChanged(TbEntryViewModel? value) => OnPropertyChanged(nameof(EditorTitle));
    partial void OnEditingLibraryChanged(TbLibraryViewModel? value) => OnPropertyChanged(nameof(LibraryEditorTitle));
    partial void OnPendingDeleteLibraryChanged(TbLibraryViewModel? value) => OnPropertyChanged(nameof(DeleteLibraryConfirmText));

    private void ScheduleRefreshEntries()
    {
        if (_disposed || IsLoading || ActiveLibrary is null) return;
        _ = RefreshAsync();
    }

    [RelayCommand]
    private void ClearLibraryFilter() => LibraryQuery = string.Empty;

    [RelayCommand]
    private async Task EnterLibraryAsync(TbLibraryViewModel? library)
    {
        if (library is null || _disposed) return;

        ErrorMessage = null;
        StatusMessage = null;
        Entries.Clear();
        NotifyEntriesChanged();

        Query = string.Empty;
        SelectedFilterSourceLanguage = LanguageCatalog.UnspecifiedOption;
        SelectedFilterTargetLanguage = LanguageCatalog.UnspecifiedOption;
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
            var result = await _runtime.Commands.ExecuteAsync<ListTbLibrariesInput, IReadOnlyList<TbLibraryDto>>(
                TbCommandNames.LibraryList, new ListTbLibrariesInput());

            if (!result.Success || result.Data is null || _disposed)
            {
                if (!result.Success) ErrorMessage = result.Error?.Message ?? Loc.T("Loc.TbManager.LoadLibrariesFailed");
                return;
            }

            var activeId = ActiveLibrary?.Id;
            Libraries.Clear();
            TbLibraryViewModel? matchedActive = null;
            foreach (var dto in result.Data)
            {
                var vm = new TbLibraryViewModel(dto);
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
            var result = await _runtime.Commands.ExecuteAsync<ListTbInput, IReadOnlyList<TbEntryDto>>(
                TbCommandNames.List,
                new ListTbInput(
                    SelectedFilterSourceLanguage.Code,
                    SelectedFilterTargetLanguage.Code,
                    NullIfWhiteSpace(Query),
                    Math.Clamp(Limit, 1, 10000),
                    targetLibraryId));

            if (ActiveLibrary?.Id != targetLibraryId || _disposed) return;

            if (!result.Success || result.Data is null)
            {
                ErrorMessage = result.Error?.Message ?? Loc.T("Loc.TbManager.LoadEntriesFailed");
                return;
            }

            Entries.Clear();
            foreach (var dto in result.Data) Entries.Add(new TbEntryViewModel(dto));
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
        SelectedFilterSourceLanguage = LanguageCatalog.UnspecifiedOption;
        SelectedFilterTargetLanguage = LanguageCatalog.UnspecifiedOption;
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
    private void OpenEditLibraryEditor(TbLibraryViewModel? library)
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
            LibraryEditorErrorMessage = Loc.T("Loc.TbManager.ErrorLibraryNameRequired");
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
                var result = await _runtime.Commands.ExecuteAsync<CreateTbLibraryInput, TbLibraryDto>(
                    TbCommandNames.LibraryCreate, new CreateTbLibraryInput(name, src, tgt, desc));
                if (!result.Success || result.Data is null)
                {
                    LibraryEditorErrorMessage = result.Error?.Message ?? Loc.T("Loc.TbManager.CreateLibraryFailed");
                    return;
                }
                HandleLibraryUpserted(result.Data);
                IsLibraryEditorOpen = false;
                StatusMessage = Loc.F("Loc.TbManager.CreateLibrarySuccessFormat", result.Data.Name);
            }
            else
            {
                var result = await _runtime.Commands.ExecuteAsync<UpdateTbLibraryInput, TbLibraryDto>(
                    TbCommandNames.LibraryUpdate, new UpdateTbLibraryInput(EditingLibrary.Id, name, src, tgt, desc));
                if (!result.Success || result.Data is null)
                {
                    LibraryEditorErrorMessage = result.Error?.Message ?? Loc.T("Loc.TbManager.UpdateLibraryFailed");
                    return;
                }
                HandleLibraryUpserted(result.Data);
                IsLibraryEditorOpen = false;
                StatusMessage = Loc.F("Loc.TbManager.UpdateLibrarySuccessFormat", result.Data.Name);
                if (ActiveLibrary is not null) await RefreshAsync();
            }
        }
        finally
        {
            IsSavingLibrary = false;
        }
    }

    [RelayCommand]
    private void RequestDeleteLibrary(TbLibraryViewModel? library)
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
            var result = await _runtime.Commands.ExecuteAsync<DeleteTbLibraryInput, DeleteTbLibraryResult>(
                TbCommandNames.LibraryDelete, new DeleteTbLibraryInput(target.Id));
            if (!result.Success)
            {
                ErrorMessage = result.Error?.Message ?? Loc.T("Loc.TbManager.DeleteLibraryFailed");
                IsLibraryDeleteDialogOpen = false;
                PendingDeleteLibrary = null;
                return;
            }
            HandleLibraryDeleted(target.Id);
            IsLibraryDeleteDialogOpen = false;
            PendingDeleteLibrary = null;
            StatusMessage = Loc.F("Loc.TbManager.DeleteLibrarySuccessFormat", target.Name);
        }
        finally
        {
            IsDeletingLibrary = false;
        }
    }

    [RelayCommand]
    private async Task ExportLibraryAsync(TbLibraryViewModel? library)
    {
        var target = library ?? ActiveLibrary;
        if (target is null || IsBusyPackageTransfer || _disposed) return;

        var storageProvider = DesktopStorageHelper.GetActiveStorageProvider();
        if (storageProvider is null) { ErrorMessage = Loc.T("Loc.Common.CannotOpenSaveFileDialog"); return; }

        var savedFile = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.F("Loc.TbManager.ExportDialogTitleFormat", target.Name),
            SuggestedFileName = $"{SanitizeFileName(target.Name)}.pawlytb.json",
            DefaultExtension = "json",
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                new FilePickerFileType(Loc.T("Loc.TbManager.PackageFileFilter")) { Patterns = ["*.pawlytb.json"] },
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
            var result = await _runtime.Commands.ExecuteAsync<ExportTbLibraryInput, ExportTbLibraryResult>(
                TbCommandNames.LibraryExport, new ExportTbLibraryInput(target.Id, outputPath));
            if (!result.Success || result.Data is null)
            {
                ErrorMessage = result.Error?.Message ?? Loc.T("Loc.TbManager.ExportLibraryFailed");
                return;
            }
            StatusMessage = Loc.F("Loc.TbManager.ExportLibrarySuccessFormat", target.Name, result.Data.OutputPath, result.Data.EntryCount);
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
            Title = Loc.T("Loc.TbManager.ImportDialogTitle"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Loc.T("Loc.TbManager.ImportFileFilter")) { Patterns = ["*.pawlytb.json", "*.json"] }]
        });

        var inputPath = pickedFiles.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(inputPath)) return;

        IsBusyPackageTransfer = true;
        ErrorMessage = null;
        StatusMessage = null;
        try
        {
            var result = await _runtime.Commands.ExecuteAsync<ImportTbLibraryInput, ImportTbLibraryResult>(
                TbCommandNames.LibraryImport, new ImportTbLibraryInput(inputPath));
            if (!result.Success || result.Data is null)
            {
                ErrorMessage = result.Error?.Message ?? Loc.T("Loc.TbManager.ImportLibraryFailed");
                return;
            }
            HandleLibraryUpserted(result.Data.Library);
            StatusMessage = Loc.F("Loc.TbManager.ImportLibrarySuccessFormat", result.Data.Library.Name, result.Data.ImportedCount);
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
        EditorSourceTerm = string.Empty;
        EditorTargetTerm = string.Empty;
        EditorDomain = string.Empty;
        EditorNote = string.Empty;
        EditorCaseSensitive = false;
        EditorErrorMessage = null;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void OpenEditEditor(TbEntryViewModel? entry)
    {
        if (entry is null) return;
        EditingEntry = entry;
        EditorSelectedSourceLanguage = LanguageCatalog.Resolve(entry.SourceLang);
        EditorSelectedTargetLanguage = LanguageCatalog.Resolve(entry.TargetLang);
        EditorSourceTerm = entry.SourceTerm;
        EditorTargetTerm = entry.TargetTerm;
        EditorDomain = entry.Domain ?? string.Empty;
        EditorNote = entry.Note ?? string.Empty;
        EditorCaseSensitive = entry.CaseSensitive;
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
        var sourceTerm = EditorSourceTerm.Trim();
        var targetTerm = EditorTargetTerm.Trim();
        if (string.IsNullOrWhiteSpace(sourceLang) || string.IsNullOrWhiteSpace(targetLang)) { EditorErrorMessage = Loc.T("Loc.TbManager.ErrorEntryLanguagesRequired"); return; }
        if (string.IsNullOrWhiteSpace(sourceTerm)) { EditorErrorMessage = Loc.T("Loc.TbManager.ErrorEntrySourceRequired"); return; }
        if (string.IsNullOrWhiteSpace(targetTerm)) { EditorErrorMessage = Loc.T("Loc.TbManager.ErrorEntryTargetRequired"); return; }

        IsSaving = true;
        EditorErrorMessage = null;
        try
        {
            var libraryId = EditingEntry?.LibraryId ?? ActiveLibrary.Id;
            var result = await _runtime.Commands.ExecuteAsync<UpsertTbInput, TbEntryDto>(
                TbCommandNames.Upsert,
                new UpsertTbInput(sourceLang, targetLang, sourceTerm, targetTerm,
                    NullIfWhiteSpace(EditorNote), EditorCaseSensitive, NullIfWhiteSpace(EditorDomain),
                    EditingEntry?.ProjectId, libraryId));
            if (!result.Success || result.Data is null) { EditorErrorMessage = result.Error?.Message ?? Loc.T("Loc.TbManager.SaveEntryFailed"); return; }
            HandleUpserted(result.Data);
            await RefreshLibrariesAsync();
            IsEditorOpen = false;
            StatusMessage = Loc.F("Loc.TbManager.SaveEntrySuccessFormat", result.Data.SourceTerm, result.Data.TargetTerm);
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void RequestDelete(TbEntryViewModel? entry)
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
            var result = await _runtime.Commands.ExecuteAsync<DeleteTbInput, DeleteTbResult>(
                TbCommandNames.Delete, new DeleteTbInput(entry.Id));
            if (!result.Success) { ErrorMessage = result.Error?.Message ?? Loc.T("Loc.TbManager.DeleteEntryFailed"); return; }
            HandleDeleted(entry.Id);
            await RefreshLibrariesAsync();
            IsDeleteDialogOpen = false;
            PendingDeleteEntry = null;
            StatusMessage = Loc.F("Loc.TbManager.DeleteEntrySuccessFormat", entry.SourceTerm);
        }
        finally
        {
            IsDeleting = false;
        }
    }

    private void ApplyLibraryFilter()
    {
        var query = LibraryQuery.Trim();
        IEnumerable<TbLibraryViewModel> matches = Libraries;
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

    private void HandleLibraryUpserted(TbLibraryDto dto)
    {
        var existing = Libraries.FirstOrDefault(l => l.Id == dto.Id);
        if (existing is not null) existing.UpdateFrom(dto);
        else Libraries.Add(new TbLibraryViewModel(dto));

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

    private void HandleUpserted(TbEntryDto dto)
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
            Entries.Insert(0, new TbEntryViewModel(dto));
        }
        NotifyEntriesChanged();
    }

    private void HandleDeleted(string id)
    {
        if (ActiveLibrary is null) return;
        var existing = Entries.FirstOrDefault(e => e.Id == id);
        if (existing is not null) { Entries.Remove(existing); NotifyEntriesChanged(); }
    }

    private bool MatchesFilters(TbEntryDto dto)
    {
        if (ActiveLibrary is null || !string.Equals(dto.LibraryId, ActiveLibrary.Id, StringComparison.Ordinal)) return false;
        var source = SelectedFilterSourceLanguage.Code;
        var target = SelectedFilterTargetLanguage.Code;
        var query = Query.Trim();
        return (string.IsNullOrEmpty(source) || string.Equals(dto.SourceLang, source, StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrEmpty(target) || string.Equals(dto.TargetLang, target, StringComparison.OrdinalIgnoreCase))
            && (query.Length == 0 || dto.SourceTerm.Contains(query, StringComparison.OrdinalIgnoreCase)
                || dto.TargetTerm.Contains(query, StringComparison.OrdinalIgnoreCase));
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
        return string.IsNullOrWhiteSpace(cleaned) ? "tb-library" : cleaned;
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
