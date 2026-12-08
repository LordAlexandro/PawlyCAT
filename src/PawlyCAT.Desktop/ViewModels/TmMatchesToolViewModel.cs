using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TranslationMemory;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class TmMatchesToolViewModel : ViewModelBase, IDisposable
{
    private readonly PawlyCATRuntime _runtime;
    private readonly ProjectWorkspaceViewModel _workspace;
    private readonly List<IDisposable> _subscriptions = [];
    private CancellationTokenSource? _searchCancellation;
    private long _searchSequence;
    private bool _disposed;

    public ObservableCollection<TmMatchViewModel> Matches { get; } = [];

    [ObservableProperty]
    private bool _isSearching;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private SegmentRowViewModel? _currentSegment;

    public bool HasMatches => Matches.Count > 0;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasEnabledTmMount => _workspace.HasEnabledTmMount;
    public bool ShowNoMountedTmHint => !_workspace.HasEnabledTmMount;
    public bool ShowEmptyState => HasEnabledTmMount && !IsSearching && !HasMatches && !HasError && CurrentSegment is not null;
    public bool ShowNoSegmentState => HasEnabledTmMount && CurrentSegment is null && !IsSearching;
    private bool HideMatchTags => CurrentSegment?.HasInlineTags != true ||
        (_workspace.IsCurrentDocumentOffice && !_workspace.AreFormatTagsVisible);

    public string CurrentSourceText => CurrentSegment is { } segment
        ? HideMatchTags && segment.HasInlineTags ? OfficeTagMapper.GetVisibleText(segment.SourceText) : segment.SourceText
        : string.Empty;

    public void RefreshDisplayText()
    {
        OnPropertyChanged(nameof(CurrentSourceText));
        var hideTags = HideMatchTags;
        foreach (var match in Matches)
            match.UpdateTagVisibility(hideTags);
    }
    public string MatchSummary => !HasEnabledTmMount
        ? Loc.T("Loc.TmPanel.NoMountedTitle")
        : CurrentSegment is null
            ? Loc.T("Loc.TmPanel.SummarySelectSegment")
            : IsSearching ? Loc.T("Loc.TmPanel.Searching") : Loc.F("Loc.TmPanel.SummaryFormat", Matches.Count);

    public TmMatchesToolViewModel(ProjectWorkspaceViewModel workspace, PawlyCATRuntime runtime)
    {
        _workspace = workspace;
        _runtime = runtime;
        _workspace.SelectedSegmentChanged += OnWorkspaceSelectedSegmentChanged;
        _subscriptions.Add(_runtime.Events.Subscribe<TmEntryUpsertedEvent>(_ => RunOnUiThread(RefreshCurrentSearch)));
        _subscriptions.Add(_runtime.Events.Subscribe<TmEntryDeletedEvent>(_ => RunOnUiThread(RefreshCurrentSearch)));
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, string e)
    {
        RunOnUiThread(() =>
        {
            OnPropertyChanged(nameof(MatchSummary));
            foreach (var match in Matches)
                match.RefreshLocalization();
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

    [RelayCommand]
    private void DismissError() => ErrorMessage = null;

    [RelayCommand]
    private void DismissStatus() => StatusMessage = null;

    [RelayCommand]
    private Task OpenProjectSettingsAsync() => _workspace.OpenProjectSettingsAsync();

    public void RefreshMountState(bool triggerSearch)
    {
        OnPropertyChanged(nameof(HasEnabledTmMount));
        OnPropertyChanged(nameof(ShowNoMountedTmHint));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(ShowNoSegmentState));
        OnPropertyChanged(nameof(MatchSummary));

        if (triggerSearch && CurrentSegment is not null)
        {
            _ = SearchCurrentSegmentAsync(CurrentSegment);
        }
    }

    [RelayCommand]
    private async Task ApplyMatchAsync(TmMatchViewModel? match)
    {
        if (match is null || CurrentSegment is null || CurrentSegment.IsSaving || _disposed)
        {
            return;
        }

        // Preserve any existing unresolved hidden-tag conflict or pending draft; never overwrite it silently.
        if (CurrentSegment.HasUnresolvedHiddenDraft)
        {
            ErrorMessage = CurrentSegment.HasHiddenMappingConflict
                ? CurrentSegment.HiddenMappingConflictMessage
                : Loc.F("Loc.Workspace.PendingDraftBlocksActionFormat", CurrentSegment.Seq);
            StatusMessage = null;
            return;
        }

        var targetToApply = !CurrentSegment.HasInlineTags && OfficeTagMapper.ContainsInlineTags(match.Entry.TargetText)
            ? OfficeTagMapper.GetVisibleText(match.Entry.TargetText)
            : match.Entry.TargetText;
        CurrentSegment.ApplyWholeTranslationText(targetToApply);

        var newCaret = CurrentSegment.EditorTargetText.Length;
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
            StatusMessage = Loc.F("Loc.TmPanel.AppliedStatusFormat", match.MatchPercent, CurrentSegment.Seq);
        }
    }

    public Task ApplyShortcutAsync(int index)
    {
        if (index is < 1 or > 5 || index > Matches.Count)
        {
            return Task.CompletedTask;
        }

        return ApplyMatchAsync(Matches[index - 1]);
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
        StatusMessage = null;
        CurrentSegment = segment;
        OnPropertyChanged(nameof(HasMatches));
        OnPropertyChanged(nameof(ShowEmptyState));

        var searchSource = segment is null
            ? string.Empty
            : (segment.HideOfficeTags ? segment.VisibleSourceText : segment.SourceText);

        if (segment is null || string.IsNullOrWhiteSpace(segment.SourceText) || string.IsNullOrWhiteSpace(searchSource) || !HasEnabledTmMount || _disposed)
        {
            IsSearching = false;
            return;
        }

        IsSearching = true;
        try
        {
            await Task.Delay(80, cancellationToken);
            var result = await _runtime.Commands.ExecuteAsync<SearchTmInput, IReadOnlyList<TmMatchDto>>(
                TmCommandNames.Search,
                new SearchTmInput(searchSource, _workspace.SourceLang, _workspace.TargetLang, 50, 10, _workspace.Project.Id));

            if (sequence != _searchSequence || cancellationToken.IsCancellationRequested || _disposed)
            {
                return;
            }

            if (!result.Success || result.Data is null)
            {
                ErrorMessage = result.Error?.Message ?? Loc.T("Loc.TmPanel.SearchFailed");
                return;
            }

            var hideTags = HideMatchTags;
            foreach (var match in result.Data)
            {
                Matches.Add(new TmMatchViewModel(match, ApplyMatchCommand, segment.SourceText, hideTags));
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
