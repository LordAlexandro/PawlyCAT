using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed record TbTargetLibraryOption(string Id, string DisplayName, bool IsMountedAutoSync)
{
    public override string ToString() => DisplayName;
}

public sealed partial class TbMatchesToolViewModel : ViewModelBase, IDisposable
{
    private readonly PawlyCATRuntime _runtime;
    private readonly ProjectWorkspaceViewModel _workspace;
    private readonly List<IDisposable> _subscriptions = [];
    private CancellationTokenSource? _searchCancellation;
    private long _searchSequence;
    private bool _disposed;

    public ObservableCollection<TbMatchViewModel> Matches { get; } = [];
    public ObservableCollection<TbTargetLibraryOption> TargetLibraries { get; } = [];

    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private SegmentRowViewModel? _currentSegment;
    [ObservableProperty] private TbTargetLibraryOption? _selectedTargetLibrary;
    [ObservableProperty] private bool _hasAutoSyncTbMount;

    public IReadOnlyList<LanguageOption> AvailableLanguages => LanguageCatalog.AllLanguages;

    // 折叠/展开「+ 添加术语」表单
    [ObservableProperty] private bool _isAddFormExpanded;
    [ObservableProperty] private bool _isAddingTerm;
    [ObservableProperty] private string? _addErrorMessage;
    [ObservableProperty] private LanguageOption _addSelectedSourceLanguage = LanguageCatalog.DefaultSourceLanguage;
    [ObservableProperty] private LanguageOption _addSelectedTargetLanguage = LanguageCatalog.DefaultTargetLanguage;
    [ObservableProperty] private string _addSourceTerm = string.Empty;
    [ObservableProperty] private string _addTargetTerm = string.Empty;
    [ObservableProperty] private string _addDomain = string.Empty;
    [ObservableProperty] private string _addNote = string.Empty;
    [ObservableProperty] private bool _addCaseSensitive;

    public bool HasMatches => Matches.Count > 0;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasAddError => !string.IsNullOrWhiteSpace(AddErrorMessage);
    public bool HasTargetLibraries => TargetLibraries.Count > 0;
    public bool ShowTargetLibraryHint => !HasAutoSyncTbMount;
    public bool HasEnabledTbMount => _workspace.HasEnabledTbMount;
    public bool ShowNoMountedTbHint => !_workspace.HasEnabledTbMount;
    public bool ShowEmptyState => HasEnabledTbMount && !IsSearching && !HasMatches && !HasError && CurrentSegment is not null;
    public bool ShowNoSegmentState => HasEnabledTbMount && CurrentSegment is null && !IsSearching;
    public string CurrentSourceText => CurrentSegment?.VisibleSourceText ?? string.Empty;

    public void RefreshDisplayText() => OnPropertyChanged(nameof(CurrentSourceText));
    public string MatchSummary => !HasEnabledTbMount
        ? Loc.T("Loc.TbPanel.NoMountedTitle")
        : CurrentSegment is null
            ? Loc.T("Loc.TbPanel.SummarySelectSegment")
            : IsSearching
                ? Loc.T("Loc.TbPanel.Searching")
                : Loc.F("Loc.TbPanel.SummaryFormat", Matches.Count, Matches.Sum(m => m.HitCount));

    public TbMatchesToolViewModel(ProjectWorkspaceViewModel workspace, PawlyCATRuntime runtime)
    {
        _workspace = workspace;
        _runtime = runtime;
        _addSelectedSourceLanguage = LanguageCatalog.Resolve(workspace.SourceLang);
        _addSelectedTargetLanguage = LanguageCatalog.Resolve(workspace.TargetLang);
        _workspace.SelectedSegmentChanged += OnWorkspaceSelectedSegmentChanged;
        _subscriptions.Add(_runtime.Events.Subscribe<TbEntryUpsertedEvent>(_ => RunOnUiThread(RefreshCurrentSearch)));
        _subscriptions.Add(_runtime.Events.Subscribe<TbEntryDeletedEvent>(_ => RunOnUiThread(RefreshCurrentSearch)));
        _subscriptions.Add(_runtime.Events.Subscribe<TbLibraryUpsertedEvent>(_ => RunOnUiThread(HandleLibraryChanged)));
        _subscriptions.Add(_runtime.Events.Subscribe<TbLibraryDeletedEvent>(_ => RunOnUiThread(HandleLibraryChanged)));
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, string e)
    {
        RunOnUiThread(() =>
        {
            OnPropertyChanged(nameof(MatchSummary));
            foreach (var match in Matches)
                match.RefreshLocalization();
            _ = RefreshTargetLibrariesAsync();
        });
    }

    private void OnWorkspaceSelectedSegmentChanged(SegmentRowViewModel? segment)
    {
        RunOnUiThread(() =>
        {
            CurrentSegment = segment;
            _ = SearchCurrentSegmentAsync(segment);
        });
    }

    partial void OnCurrentSegmentChanged(SegmentRowViewModel? value)
    {
        OnPropertyChanged(nameof(CurrentSourceText));
        OnPropertyChanged(nameof(MatchSummary));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(ShowNoSegmentState));
    }

    partial void OnIsSearchingChanged(bool value)
    {
        OnPropertyChanged(nameof(MatchSummary));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(ShowNoSegmentState));
    }

    partial void OnErrorMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowEmptyState));
        if (!string.IsNullOrWhiteSpace(value))
            PawlyCAT.Desktop.Services.AppToastService.Instance.ShowError(value);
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

    partial void OnAddErrorMessageChanged(string? value)
        => OnPropertyChanged(nameof(HasAddError));

    partial void OnHasAutoSyncTbMountChanged(bool value)
        => OnPropertyChanged(nameof(ShowTargetLibraryHint));

    [RelayCommand]
    private void DismissError() => ErrorMessage = null;

    [RelayCommand]
    private void DismissStatus() => StatusMessage = null;

    [RelayCommand]
    private Task OpenProjectSettingsAsync() => _workspace.OpenProjectSettingsAsync();

    public void RefreshMountState(bool triggerSearch)
    {
        OnPropertyChanged(nameof(HasEnabledTbMount));
        OnPropertyChanged(nameof(ShowNoMountedTbHint));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(ShowNoSegmentState));
        OnPropertyChanged(nameof(MatchSummary));

        _ = RefreshTargetLibrariesAsync();

        if (triggerSearch && CurrentSegment is not null)
        {
            _ = SearchCurrentSegmentAsync(CurrentSegment);
        }
    }

    public async Task RefreshTargetLibrariesAsync()
    {
        if (_disposed)
        {
            return;
        }

        var previousId = SelectedTargetLibrary?.Id;
        var autoSyncMounts = _workspace.MountedTbLibraries
            .Where(m => m.IsEnabled && m.AutoSync)
            .OrderBy(m => m.Priority)
            .ToList();

        var options = new List<TbTargetLibraryOption>();
        if (autoSyncMounts.Count > 0)
        {
            HasAutoSyncTbMount = true;
            foreach (var mount in autoSyncMounts)
            {
                options.Add(new TbTargetLibraryOption(mount.LibraryId, Loc.F("Loc.TbPanel.MountedWritableFormat", mount.LibraryName), true));
            }
        }
        else
        {
            HasAutoSyncTbMount = false;
            var result = await _runtime.Commands.ExecuteAsync<ListTbLibrariesInput, IReadOnlyList<TbLibraryDto>>(
                TbCommandNames.LibraryList,
                new ListTbLibrariesInput());
            if (result.Success && result.Data is not null)
            {
                foreach (var lib in result.Data)
                {
                    options.Add(new TbTargetLibraryOption(lib.Id, lib.Name, false));
                }
            }
        }

        if (_disposed)
        {
            return;
        }

        TargetLibraries.Clear();
        foreach (var option in options)
        {
            TargetLibraries.Add(option);
        }

        SelectedTargetLibrary = (previousId is not null
            ? TargetLibraries.FirstOrDefault(o => o.Id == previousId)
            : null) ?? TargetLibraries.FirstOrDefault();

        OnPropertyChanged(nameof(HasTargetLibraries));
    }

    [RelayCommand]
    private async Task ToggleAddFormAsync()
    {
        if (IsAddFormExpanded)
        {
            IsAddFormExpanded = false;
            AddErrorMessage = null;
            return;
        }

        await RefreshTargetLibrariesAsync();
        AddSelectedSourceLanguage = LanguageCatalog.Resolve(_workspace.SourceLang);
        AddSelectedTargetLanguage = LanguageCatalog.Resolve(_workspace.TargetLang);
        AddSourceTerm = !string.IsNullOrWhiteSpace(_workspace.SelectedSourceText)
            ? _workspace.SelectedSourceText.Trim()
            : string.Empty;
        AddTargetTerm = string.Empty;
        AddDomain = string.Empty;
        AddNote = string.Empty;
        AddCaseSensitive = false;
        AddErrorMessage = null;
        IsAddFormExpanded = true;
    }

    [RelayCommand]
    private void CancelAddForm()
    {
        if (!IsAddingTerm)
        {
            IsAddFormExpanded = false;
            AddErrorMessage = null;
        }
    }

    [RelayCommand]
    private async Task SubmitAddTermAsync()
    {
        if (IsAddingTerm || _disposed)
        {
            return;
        }

        var sourceLang = AddSelectedSourceLanguage.Code ?? string.Empty;
        var targetLang = AddSelectedTargetLanguage.Code ?? string.Empty;
        var sourceTerm = AddSourceTerm.Trim();
        var targetTerm = AddTargetTerm.Trim();

        if (string.IsNullOrWhiteSpace(sourceLang) || string.IsNullOrWhiteSpace(targetLang))
        {
            AddErrorMessage = Loc.T("Loc.TbPanel.ErrorSelectLanguages");
            return;
        }

        if (string.IsNullOrWhiteSpace(sourceTerm))
        {
            AddErrorMessage = Loc.T("Loc.TbPanel.ErrorSourceRequired");
            return;
        }

        if (string.IsNullOrWhiteSpace(targetTerm))
        {
            AddErrorMessage = Loc.T("Loc.TbPanel.ErrorTargetRequired");
            return;
        }

        if (SelectedTargetLibrary is null)
        {
            AddErrorMessage = Loc.T("Loc.TbPanel.ErrorTargetLibraryRequired");
            return;
        }

        IsAddingTerm = true;
        AddErrorMessage = null;
        StatusMessage = null;

        try
        {
            var result = await _runtime.Commands.ExecuteAsync<UpsertTbInput, TbEntryDto>(
                TbCommandNames.Upsert,
                new UpsertTbInput(
                    sourceLang,
                    targetLang,
                    sourceTerm,
                    targetTerm,
                    NullIfWhiteSpace(AddNote),
                    AddCaseSensitive,
                    NullIfWhiteSpace(AddDomain),
                    null,
                    SelectedTargetLibrary.Id));

            if (!result.Success || result.Data is null)
            {
                AddErrorMessage = result.Error?.Message ?? Loc.T("Loc.TbPanel.AddFailed");
                return;
            }

            IsAddFormExpanded = false;
            AddSourceTerm = string.Empty;
            AddTargetTerm = string.Empty;
            AddDomain = string.Empty;
            AddNote = string.Empty;
            StatusMessage = Loc.F("Loc.TbPanel.SavedStatusFormat", result.Data.SourceTerm, result.Data.TargetTerm);
            RefreshCurrentSearch();
        }
        finally
        {
            IsAddingTerm = false;
        }
    }

    [RelayCommand]
    private async Task InsertTermAsync(TbMatchViewModel? match)
    {
        if (match is null || CurrentSegment is null || CurrentSegment.IsSaving || _disposed)
        {
            return;
        }

        var term = SegmentRowViewModel.NormalizeSingleLine(match.Entry.TargetTerm);
        if (string.IsNullOrEmpty(term))
        {
            return;
        }

        var currentEditorText = CurrentSegment.EditorTargetText;
        var insertIndex = Math.Clamp(CurrentSegment.TargetCaretIndex ?? currentEditorText.Length, 0, currentEditorText.Length);
        CurrentSegment.EditorTargetText = currentEditorText.Insert(insertIndex, term);
        var newCaret = Math.Clamp(insertIndex + term.Length, 0, CurrentSegment.EditorTargetText.Length);
        CurrentSegment.TargetCaretIndex = newCaret;
        _workspace.NotifyTargetTextInserted(CurrentSegment, newCaret);

        if (CurrentSegment.HasHiddenMappingConflict)
        {
            ErrorMessage = CurrentSegment.HiddenMappingConflictMessage;
            StatusMessage = null;
            return;
        }

        ErrorMessage = null;
        await _workspace.SaveSegmentEditAsync(CurrentSegment);
        if (!CurrentSegment.NeedsPersistence && !CurrentSegment.HasHiddenMappingConflict)
        {
            StatusMessage = Loc.F("Loc.TbPanel.InsertedStatusFormat", match.TargetTerm);
        }
    }

    public Task ApplyInsertShortcutAsync(int index)
    {
        if (index is < 1 or > 5 || index > Matches.Count)
        {
            return Task.CompletedTask;
        }

        return InsertTermAsync(Matches[index - 1]);
    }

    private async Task SaveInlineEditAsync(TbMatchViewModel item)
    {
        if (item.IsSavingEdit || _disposed)
        {
            return;
        }

        var sourceTerm = item.EditSourceTerm.Trim();
        var targetTerm = item.EditTargetTerm.Trim();
        if (string.IsNullOrWhiteSpace(sourceTerm))
        {
            item.InlineErrorMessage = Loc.T("Loc.TbPanel.InlineErrorSourceEmpty");
            return;
        }

        if (string.IsNullOrWhiteSpace(targetTerm))
        {
            item.InlineErrorMessage = Loc.T("Loc.TbPanel.InlineErrorTargetEmpty");
            return;
        }

        item.IsSavingEdit = true;
        item.InlineErrorMessage = null;
        StatusMessage = null;

        try
        {
            var result = await _runtime.Commands.ExecuteAsync<UpsertTbInput, TbEntryDto>(
                TbCommandNames.Upsert,
                new UpsertTbInput(
                    item.Entry.SourceLang,
                    item.Entry.TargetLang,
                    sourceTerm,
                    targetTerm,
                    NullIfWhiteSpace(item.EditNote),
                    item.EditCaseSensitive,
                    NullIfWhiteSpace(item.EditDomain),
                    item.Entry.ProjectId,
                    item.Entry.LibraryId));

            if (!result.Success || result.Data is null)
            {
                item.InlineErrorMessage = result.Error?.Message ?? Loc.T("Loc.TbPanel.SaveFailed");
                return;
            }

            item.IsEditing = false;
            StatusMessage = Loc.F("Loc.TbPanel.UpdatedStatusFormat", result.Data.SourceTerm, result.Data.TargetTerm);
            RefreshCurrentSearch();
        }
        finally
        {
            item.IsSavingEdit = false;
        }
    }

    private async Task DeleteMatchEntryAsync(TbMatchViewModel item)
    {
        if (item.IsDeleting || _disposed)
        {
            return;
        }

        item.IsDeleting = true;
        item.InlineErrorMessage = null;
        StatusMessage = null;

        try
        {
            var result = await _runtime.Commands.ExecuteAsync<DeleteTbInput, DeleteTbResult>(
                TbCommandNames.Delete,
                new DeleteTbInput(item.Id));

            if (!result.Success)
            {
                item.InlineErrorMessage = result.Error?.Message ?? Loc.T("Loc.TbPanel.DeleteFailed");
                return;
            }

            StatusMessage = Loc.F("Loc.TbPanel.DeletedStatusFormat", item.SourceTerm);
            RefreshCurrentSearch();
        }
        finally
        {
            item.IsDeleting = false;
        }
    }

    public async Task SearchCurrentSegmentAsync(SegmentRowViewModel? segment)
    {
        var sequence = Interlocked.Increment(ref _searchSequence);
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _searchCancellation = new CancellationTokenSource();
        var cancellationToken = _searchCancellation.Token;

        Matches.Clear();
        ErrorMessage = null;
        CurrentSegment = segment;
        OnPropertyChanged(nameof(HasMatches));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(MatchSummary));

        if (segment is null || string.IsNullOrWhiteSpace(segment.SourceText) || !HasEnabledTbMount || _disposed)
        {
            IsSearching = false;
            return;
        }

        IsSearching = true;
        try
        {
            await Task.Delay(80, cancellationToken);
            var revision = _workspace.TbHighlightRevision;
            var result = await _runtime.Commands.ExecuteAsync<MatchTbInput, IReadOnlyList<TbMatchDto>>(
                TbCommandNames.Match,
                new MatchTbInput(segment.SourceText, _workspace.SourceLang, _workspace.TargetLang, 50, _workspace.Project.Id));

            if (sequence != _searchSequence || cancellationToken.IsCancellationRequested || _disposed)
            {
                return;
            }

            if (!result.Success || result.Data is null)
            {
                ErrorMessage = result.Error?.Message ?? Loc.T("Loc.TbPanel.MatchFailed");
                return;
            }

            segment.UpdateTbMatches(result.Data, revision);

            foreach (var match in result.Data)
            {
                Matches.Add(new TbMatchViewModel(
                    match,
                    InsertTermCommand,
                    SaveInlineEditAsync,
                    DeleteMatchEntryAsync));
            }

            OnPropertyChanged(nameof(HasMatches));
            OnPropertyChanged(nameof(ShowEmptyState));
            OnPropertyChanged(nameof(MatchSummary));
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (sequence == _searchSequence)
            {
                IsSearching = false;
            }
        }
    }

    private void RefreshCurrentSearch()
    {
        if (_disposed || CurrentSegment is null)
        {
            return;
        }

        _ = SearchCurrentSegmentAsync(CurrentSegment);
    }

    private void HandleLibraryChanged()
    {
        if (!_disposed)
        {
            _ = RefreshTargetLibrariesAsync();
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

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _workspace.SelectedSegmentChanged -= OnWorkspaceSelectedSegmentChanged;
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }
        _subscriptions.Clear();
    }
}
