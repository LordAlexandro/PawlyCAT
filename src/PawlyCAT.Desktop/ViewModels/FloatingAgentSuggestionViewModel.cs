using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core;
using PawlyCAT.Core.Agent;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.Services;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class SuggestedTermViewModel : ViewModelBase
{
    public string SourceTerm { get; }
    public string TargetTerm { get; }
    public string? Note { get; }
    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    [ObservableProperty] private bool _isAddingToTb;
    [ObservableProperty] private bool _isAddedToTb;

    public string AdoptTbButtonLabel => IsAddedToTb
        ? Loc.T("Loc.FloatingAgent.TermAdded")
        : Loc.T("Loc.FloatingAgent.AddTermBtn");

    public SuggestedTermViewModel(SuggestedTermItem item, bool isAddedToTb = false)
    {
        SourceTerm = item.SourceTerm;
        TargetTerm = item.TargetTerm;
        Note = string.IsNullOrWhiteSpace(item.Note) ? null : item.Note.Trim();
        _isAddedToTb = isAddedToTb;
    }

    partial void OnIsAddedToTbChanged(bool value)
        => OnPropertyChanged(nameof(AdoptTbButtonLabel));
}

public sealed partial class FloatingAgentSuggestionViewModel : ViewModelBase, IDisposable
{
    private sealed class CachedSuggestionEntry
    {
        public required string SourceText { get; init; }
        public required bool HideOfficeTags { get; init; }
        public required SegmentSuggestionResult Result { get; init; }
        public required List<SuggestedTermViewModel> TermViewModels { get; init; }
        public bool Dismissed { get; set; }
        public bool TranslationAdopted { get; set; }
    }

    private readonly ProjectWorkspaceViewModel _workspace;
    private readonly PawlyCATRuntime _runtime;
    private readonly AgentRuntimeService _agentRuntime;
    private readonly Dictionary<string, CachedSuggestionEntry> _cache = new(StringComparer.Ordinal);
    private CancellationTokenSource? _pendingCts;
    private string? _activeSegmentId;
    private bool _disposed;

    public ObservableCollection<SuggestedTermViewModel> Terms { get; } = [];

    [ObservableProperty] private bool _isAutoSuggestEnabled = true;
    [ObservableProperty] private bool _isLoadingSuggestion;
    [ObservableProperty] private bool _isBubbleVisible;
    [ObservableProperty] private bool _hasUnreadSuggestion;
    [ObservableProperty] private string _suggestedTranslation = string.Empty;
    [ObservableProperty] private string? _reasonText;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private bool _isTranslationAdopted;

    public bool HasTerms => Terms.Count > 0;
    public bool HasReason => !string.IsNullOrWhiteSpace(ReasonText);
    public bool HasSuggestion => !string.IsNullOrWhiteSpace(SuggestedTranslation);
    public string DisplaySuggestedTranslation =>
        _workspace.SelectedSegment?.HideOfficeTags == true && OfficeTagMapper.ContainsInlineTags(SuggestedTranslation)
            ? OfficeTagMapper.GetVisibleText(SuggestedTranslation)
            : SuggestedTranslation;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool ShowSuggestionContent => !IsLoadingSuggestion && HasSuggestion;
    public bool ShowErrorContent => !IsLoadingSuggestion && !HasSuggestion && HasError;
    public bool ShowBubbleOverlay => !_workspace.IsAgentChatOpen && (IsLoadingSuggestion || (IsBubbleVisible && (HasSuggestion || HasError)));
    public string AdoptTranslationButtonLabel => IsTranslationAdopted
        ? Loc.T("Loc.FloatingAgent.TranslationAdopted")
        : Loc.T("Loc.FloatingAgent.AdoptTranslationBtn");
    public string AutoSuggestToggleTooltip => IsAutoSuggestEnabled
        ? Loc.T("Loc.FloatingAgent.MuteAutoSuggestTooltip")
        : Loc.T("Loc.FloatingAgent.EnableAutoSuggestTooltip");

    public FloatingAgentSuggestionViewModel(
        ProjectWorkspaceViewModel workspace,
        PawlyCATRuntime runtime,
        AgentRuntimeService agentRuntime)
    {
        _workspace = workspace;
        _runtime = runtime;
        _agentRuntime = agentRuntime;
    }

    partial void OnIsAutoSuggestEnabledChanged(bool value)
        => OnPropertyChanged(nameof(AutoSuggestToggleTooltip));

    partial void OnIsLoadingSuggestionChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowSuggestionContent));
        OnPropertyChanged(nameof(ShowErrorContent));
        OnPropertyChanged(nameof(ShowBubbleOverlay));
        _workspace.NotifyFloatingAgentStateChanged();
    }

    partial void OnIsBubbleVisibleChanged(bool value)
        => OnPropertyChanged(nameof(ShowBubbleOverlay));

    partial void OnSuggestedTranslationChanged(string value)
    {
        OnPropertyChanged(nameof(HasSuggestion));
        OnPropertyChanged(nameof(DisplaySuggestedTranslation));
        OnPropertyChanged(nameof(ShowSuggestionContent));
        OnPropertyChanged(nameof(ShowErrorContent));
        OnPropertyChanged(nameof(ShowBubbleOverlay));
    }

    partial void OnReasonTextChanged(string? value)
        => OnPropertyChanged(nameof(HasReason));

    partial void OnErrorMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowErrorContent));
        OnPropertyChanged(nameof(ShowBubbleOverlay));
    }

    partial void OnIsTranslationAdoptedChanged(bool value)
        => OnPropertyChanged(nameof(AdoptTranslationButtonLabel));

    public void NotifyChatOpenChanged(bool isOpen)
    {
        if (isOpen)
        {
            HasUnreadSuggestion = false;
        }
        else if (HasSuggestion && _activeSegmentId is not null && _cache.TryGetValue(_activeSegmentId, out var entry) && !entry.Dismissed)
        {
            IsBubbleVisible = true;
        }

        OnPropertyChanged(nameof(ShowBubbleOverlay));
    }

    public void RefreshForTagVisibilityChange()
        => OnPropertyChanged(nameof(DisplaySuggestedTranslation));

    public void ClearForDocumentSwitch()
    {
        CancelPending();
        _activeSegmentId = null;
        ResetDisplayedSuggestion();
    }

    public void OnSegmentSelected(SegmentRowViewModel? segment)
    {
        if (_disposed)
            return;

        CancelPending();
        _activeSegmentId = segment?.Id;
        HasUnreadSuggestion = false;

        if (segment is null || string.IsNullOrWhiteSpace(segment.SourceText))
        {
            ResetDisplayedSuggestion();
            return;
        }

        var hideTags = segment.HideOfficeTags;
        var effectiveSource = hideTags ? segment.VisibleSourceText : segment.SourceText;
        if (_cache.TryGetValue(segment.Id, out var existing)
            && existing.HideOfficeTags == hideTags
            && string.Equals(existing.SourceText, effectiveSource, StringComparison.Ordinal))
        {
            ApplyCachedEntry(existing);
            return;
        }

        ResetDisplayedSuggestion();

        // Only auto-suggest when no prior suggestion exists and the segment is unconfirmed & empty.
        if (!IsAutoSuggestEnabled
            || !_agentRuntime.IsLlmConfigured
            || !_agentRuntime.IsConnectionVerified
            || !_agentRuntime.HasAutomaticSuggestionConsent
            || segment.IsConfirmedState
            || !string.IsNullOrWhiteSpace(segment.TargetText))
        {
            return;
        }

        StartSuggestionRequest(segment, debounceMs: 450);
    }

    [RelayCommand]
    private void DismissBubble()
    {
        IsBubbleVisible = false;
        HasUnreadSuggestion = false;
        if (_activeSegmentId is not null && _cache.TryGetValue(_activeSegmentId, out var existing))
        {
            existing.Dismissed = true;
        }
    }

    [RelayCommand]
    private void ToggleAutoSuggest()
    {
        IsAutoSuggestEnabled = !IsAutoSuggestEnabled;
        if (!IsAutoSuggestEnabled)
        {
            CancelPending();
            IsLoadingSuggestion = false;
        }
    }

    [RelayCommand]
    private void RegenerateSuggestion()
    {
        if (_disposed || _workspace.SelectedSegment is not { } segment)
            return;

        if (!_agentRuntime.IsLlmConfigured || !_agentRuntime.IsConnectionVerified)
        {
            AppToastService.Instance.ShowWarning(Loc.T("Loc.FloatingAgent.ModelNotConfigured"));
            return;
        }

        CancelPending();
        _cache.Remove(segment.Id);
        ResetDisplayedSuggestion();
        StartSuggestionRequest(segment, debounceMs: 0);
    }

    [RelayCommand]
    private async Task AdoptTranslationAsync()
    {
        if (_disposed || _workspace.SelectedSegment is not { } row || string.IsNullOrWhiteSpace(SuggestedTranslation))
            return;
        if (row.HasUnresolvedHiddenDraft)
        {
            AppToastService.Instance.ShowWarning(row.HasHiddenMappingConflict
                ? row.HiddenMappingConflictMessage
                : Loc.F("Loc.Workspace.PendingDraftBlocksActionFormat", row.Seq));
            return;
        }

        row.ApplyWholeTranslationText(SuggestedTranslation);

        var caret = row.EditorTargetText.Length;
        row.TargetCaretIndex = caret;
        _workspace.NotifyTargetTextInserted(row, caret);

        if (row.HasHiddenMappingConflict)
        {
            AppToastService.Instance.ShowWarning(row.HiddenMappingConflictMessage);
            return;
        }

        await _workspace.SaveSegmentEditAsync(row);
        IsTranslationAdopted = true;
        if (_cache.TryGetValue(row.Id, out var entry))
        {
            entry.TranslationAdopted = true;
        }
        AppToastService.Instance.ShowSuccess(Loc.F("Loc.FloatingAgent.AdoptedTranslationToastFormat", row.Seq));
    }

    [RelayCommand]
    private async Task AdoptTermToTbAsync(SuggestedTermViewModel? term)
    {
        if (_disposed || term is null || term.IsAddingToTb || term.IsAddedToTb)
            return;

        var targetMount = _workspace.MountedTbLibraries
            .Where(m => m.IsEnabled && m.AutoSync)
            .OrderBy(m => m.Priority)
            .FirstOrDefault()
            ?? _workspace.MountedTbLibraries.Where(m => m.IsEnabled).OrderBy(m => m.Priority).FirstOrDefault();

        if (targetMount is null)
        {
            AppToastService.Instance.ShowWarning(Loc.T("Loc.FloatingAgent.NoMountedTbToast"));
            return;
        }

        term.IsAddingToTb = true;
        try
        {
            var result = await _runtime.Commands.ExecuteAsync<UpsertTbInput, TbEntryDto>(
                TbCommandNames.Upsert,
                new UpsertTbInput(
                    _workspace.SourceLang,
                    _workspace.TargetLang,
                    term.SourceTerm,
                    term.TargetTerm,
                    term.Note,
                    CaseSensitive: false,
                    Domain: null,
                    ProjectId: _workspace.ProjectId,
                    LibraryId: targetMount.LibraryId));

            if (!result.Success || result.Data is null)
            {
                AppToastService.Instance.ShowError(result.Error?.Message ?? Loc.T("Loc.TbPanel.AddFailed"));
                return;
            }

            term.IsAddedToTb = true;
            AppToastService.Instance.ShowSuccess(Loc.F("Loc.FloatingAgent.AddedTermToastFormat", term.SourceTerm, term.TargetTerm));
        }
        finally
        {
            term.IsAddingToTb = false;
        }
    }

    [RelayCommand]
    private async Task InsertTermIntoTargetAsync(SuggestedTermViewModel? term)
    {
        if (_disposed || term is null || _workspace.SelectedSegment is not { } row || row.IsSaving)
            return;

        var cleanTerm = SegmentRowViewModel.NormalizeSingleLine(term.TargetTerm);
        if (string.IsNullOrEmpty(cleanTerm))
            return;

        var currentEditorText = row.EditorTargetText;
        var insertIndex = Math.Clamp(row.TargetCaretIndex ?? currentEditorText.Length, 0, currentEditorText.Length);
        row.EditorTargetText = currentEditorText.Insert(insertIndex, cleanTerm);
        var newCaret = Math.Clamp(insertIndex + cleanTerm.Length, 0, row.EditorTargetText.Length);
        row.TargetCaretIndex = newCaret;
        _workspace.NotifyTargetTextInserted(row, newCaret);

        if (row.HasHiddenMappingConflict)
        {
            AppToastService.Instance.ShowWarning(row.HiddenMappingConflictMessage);
            return;
        }

        await _workspace.SaveSegmentEditAsync(row);
    }

    private void StartSuggestionRequest(SegmentRowViewModel segment, int debounceMs)
    {
        var cts = new CancellationTokenSource();
        _pendingCts = cts;
        var targetSegmentId = segment.Id;
        var hideTags = segment.HideOfficeTags;
        var sourceSnapshot = hideTags ? segment.VisibleSourceText : segment.SourceText;
        var token = cts.Token;

        _ = RunSuggestionAsync(targetSegmentId, sourceSnapshot, hideTags, segment, debounceMs, token);
    }

    private async Task RunSuggestionAsync(
        string segmentId,
        string sourceSnapshot,
        bool hideTags,
        SegmentRowViewModel segment,
        int debounceMs,
        CancellationToken token)
    {
        try
        {
            if (debounceMs > 0)
            {
                await Task.Delay(debounceMs, token);
            }

            if (_disposed || token.IsCancellationRequested || _workspace.SelectedSegment?.Id != segmentId)
                return;

            ErrorMessage = null;
            IsLoadingSuggestion = true;

            var tmHints = _workspace.TmMatches.Matches
                .Take(3)
                .Select(m =>
                {
                    var hintSource = hideTags ? OfficeTagMapper.GetVisibleText(m.Entry.SourceText) : m.Entry.SourceText;
                    var hintTarget = hideTags ? OfficeTagMapper.GetVisibleText(m.Entry.TargetText) : m.Entry.TargetText;
                    return $"{hintSource} -> {hintTarget}";
                })
                .ToArray();

            var existingTerms = segment.TbMatches
                .Select(m => new SegmentSuggestionTermHint(m.Entry.SourceTerm, m.Entry.TargetTerm))
                .ToArray();

            var request = new SegmentSuggestionRequest(
                sourceSnapshot,
                _workspace.SourceLang,
                _workspace.TargetLang,
                tmHints,
                existingTerms,
                PreserveInlineTags: !hideTags && segment.HasInlineTags);

            var outcome = await _agentRuntime.GenerateSegmentSuggestionAsync(request, token);
            if (_disposed || token.IsCancellationRequested)
                return;

            if (outcome.Result is { } result)
            {
                var termViewModels = result.Terms
                    .Select(t => new SuggestedTermViewModel(t))
                    .ToList();

                var entry = new CachedSuggestionEntry
                {
                    SourceText = sourceSnapshot,
                    HideOfficeTags = hideTags,
                    Result = result,
                    TermViewModels = termViewModels,
                    Dismissed = false,
                    TranslationAdopted = false
                };
                _cache[segmentId] = entry;

                if (_workspace.SelectedSegment?.Id == segmentId)
                {
                    ApplyCachedEntry(entry);
                }
            }
            else if (!string.IsNullOrWhiteSpace(outcome.ErrorMessage) && _workspace.SelectedSegment?.Id == segmentId)
            {
                ErrorMessage = outcome.ErrorMessage;
                if (_workspace.IsAgentChatOpen)
                {
                    IsBubbleVisible = false;
                    HasUnreadSuggestion = true;
                }
                else
                {
                    IsBubbleVisible = true;
                    HasUnreadSuggestion = false;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!_disposed && _workspace.SelectedSegment?.Id == segmentId)
            {
                IsLoadingSuggestion = false;
            }
            else if (!_disposed && _pendingCts?.IsCancellationRequested != false)
            {
                IsLoadingSuggestion = false;
            }
        }
    }

    private void ApplyCachedEntry(CachedSuggestionEntry entry)
    {
        ErrorMessage = null;
        SuggestedTranslation = entry.Result.SuggestedTranslation;
        ReasonText = entry.Result.Reason;
        IsTranslationAdopted = entry.TranslationAdopted;

        Terms.Clear();
        foreach (var termVm in entry.TermViewModels)
        {
            Terms.Add(termVm);
        }
        OnPropertyChanged(nameof(HasTerms));

        if (entry.Dismissed)
        {
            IsBubbleVisible = false;
            HasUnreadSuggestion = false;
        }
        else if (_workspace.IsAgentChatOpen)
        {
            IsBubbleVisible = false;
            HasUnreadSuggestion = true;
        }
        else
        {
            IsBubbleVisible = true;
            HasUnreadSuggestion = false;
        }
    }

    private void ResetDisplayedSuggestion()
    {
        ErrorMessage = null;
        SuggestedTranslation = string.Empty;
        ReasonText = null;
        IsTranslationAdopted = false;
        Terms.Clear();
        OnPropertyChanged(nameof(HasTerms));
        IsBubbleVisible = false;
        IsLoadingSuggestion = false;
        HasUnreadSuggestion = false;
    }

    private void CancelPending()
    {
        var old = _pendingCts;
        _pendingCts = null;
        if (old is not null)
        {
            try { old.Cancel(); } catch { }
            old.Dispose();
        }
        IsLoadingSuggestion = false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        CancelPending();
        _cache.Clear();
    }
}
