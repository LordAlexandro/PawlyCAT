using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core;
using PawlyCAT.Core.Segments;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.Services;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class SegmentFindReplaceViewModel : ViewModelBase, IDisposable
{
    private readonly ProjectWorkspaceViewModel _workspace;
    private readonly PawlyCATRuntime _runtime;
    private string? _lastUndoDocumentId;
    private bool _disposed;

    public event Action? FocusSearchInputRequested;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private bool _isReplaceExpanded;
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _replacementText = string.Empty;
    [ObservableProperty] private SegmentSearchField _selectedField = SegmentSearchField.Both;
    [ObservableProperty] private bool _matchCase;
    [ObservableProperty] private IReadOnlyList<SegmentSearchHit> _hits = [];
    [ObservableProperty] private int _currentHitIndex = -1;
    [ObservableProperty] private string? _previewSummaryText;
    [ObservableProperty] private string? _lastUndoId;
    [ObservableProperty] private bool _isBusy;

    public bool HasHits => Hits.Count > 0;
    public bool HasPreviewSummary => !string.IsNullOrWhiteSpace(PreviewSummaryText);
    public bool HasUndoableReplace => !string.IsNullOrWhiteSpace(LastUndoId) && !string.IsNullOrWhiteSpace(_lastUndoDocumentId);
    public bool IsFieldBoth => SelectedField == SegmentSearchField.Both;
    public bool IsFieldSource => SelectedField == SegmentSearchField.Source;
    public bool IsFieldTarget => SelectedField == SegmentSearchField.Target;
    public bool IsCloudDocument => _workspace.IsCurrentDocumentCloud;
    public bool CanReplace => !IsBusy && !string.IsNullOrEmpty(SearchText) && _workspace.HasSelectedDocument && !_workspace.IsCurrentDocumentCloud;

    public string HitCounterText => Hits.Count > 0 && CurrentHitIndex >= 0 && CurrentHitIndex < Hits.Count
        ? $"{CurrentHitIndex + 1} / {Hits.Count}"
        : "0 / 0";

    public SegmentFindReplaceViewModel(ProjectWorkspaceViewModel workspace, PawlyCATRuntime runtime)
    {
        _workspace = workspace;
        _runtime = runtime;
    }

    partial void OnIsOpenChanged(bool value)
    {
        if (value)
        {
            RefreshSearch(preserveCurrentSegment: true);
        }
        else
        {
            PreviewSummaryText = null;
        }
    }

    partial void OnIsReplaceExpandedChanged(bool value)
    {
        if (value && SelectedField == SegmentSearchField.Source)
        {
            SelectedField = SegmentSearchField.Target;
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(CanReplace));
        PreviewSummaryText = null;
        if (IsOpen)
        {
            RefreshSearch(preserveCurrentSegment: true);
        }
    }

    partial void OnSelectedFieldChanged(SegmentSearchField value)
    {
        OnPropertyChanged(nameof(IsFieldBoth));
        OnPropertyChanged(nameof(IsFieldSource));
        OnPropertyChanged(nameof(IsFieldTarget));
        if (IsOpen)
        {
            RefreshSearch(preserveCurrentSegment: true);
        }
    }

    partial void OnMatchCaseChanged(bool value)
    {
        if (IsOpen)
        {
            RefreshSearch(preserveCurrentSegment: true);
        }
    }

    partial void OnHitsChanged(IReadOnlyList<SegmentSearchHit> value)
    {
        OnPropertyChanged(nameof(HasHits));
        OnPropertyChanged(nameof(HitCounterText));
    }

    partial void OnCurrentHitIndexChanged(int value)
        => OnPropertyChanged(nameof(HitCounterText));

    partial void OnPreviewSummaryTextChanged(string? value)
        => OnPropertyChanged(nameof(HasPreviewSummary));

    partial void OnLastUndoIdChanged(string? value)
        => OnPropertyChanged(nameof(HasUndoableReplace));

    partial void OnIsBusyChanged(bool value)
        => OnPropertyChanged(nameof(CanReplace));

    public void OnDocumentChanged()
    {
        DiscardUndoReceipt();
        PreviewSummaryText = null;
        OnPropertyChanged(nameof(IsCloudDocument));
        OnPropertyChanged(nameof(CanReplace));
        if (IsOpen)
        {
            RefreshSearch(preserveCurrentSegment: false);
        }
        else
        {
            Hits = [];
            CurrentHitIndex = -1;
        }
    }

    public void RefreshSearch(bool preserveCurrentSegment)
    {
        if (_disposed)
            return;

        if (string.IsNullOrEmpty(SearchText) || !_workspace.HasSelectedDocument)
        {
            Hits = [];
            CurrentHitIndex = -1;
            return;
        }

        var snapshots = _workspace.GetAllSegmentSnapshots();
        if (snapshots.Count == 0)
        {
            Hits = [];
            CurrentHitIndex = -1;
            return;
        }

        var statusFilter = _workspace.StatusFilter switch
        {
            SegmentStatusFilter.Unconfirmed => SegmentSearchStatusFilter.Unconfirmed,
            SegmentStatusFilter.Confirmed => SegmentSearchStatusFilter.Confirmed,
            _ => SegmentSearchStatusFilter.All
        };

        var options = new SegmentSearchOptions(SearchText, SelectedField, MatchCase, statusFilter);
        var found = SegmentSearch.Find(snapshots, options);
        Hits = found;

        if (found.Count == 0)
        {
            CurrentHitIndex = -1;
            return;
        }

        if (preserveCurrentSegment && _workspace.SelectedSegment is { } currentSeg)
        {
            for (var i = 0; i < found.Count; i++)
            {
                if (string.Equals(found[i].SegmentId, currentSeg.Id, StringComparison.Ordinal))
                {
                    CurrentHitIndex = i;
                    return;
                }
            }
        }

        CurrentHitIndex = 0;
    }

    [RelayCommand]
    public void OpenFind()
    {
        IsOpen = true;
        FocusSearchInputRequested?.Invoke();
    }

    [RelayCommand]
    public void OpenReplace()
    {
        IsOpen = true;
        IsReplaceExpanded = true;
        FocusSearchInputRequested?.Invoke();
    }

    [RelayCommand]
    private void ToggleOpen()
    {
        if (IsOpen)
        {
            Close();
        }
        else
        {
            OpenFind();
        }
    }

    [RelayCommand]
    private void ToggleReplaceExpanded()
        => IsReplaceExpanded = !IsReplaceExpanded;

    [RelayCommand]
    public void Close()
        => IsOpen = false;

    [RelayCommand]
    private void SetField(string? fieldName)
    {
        if (Enum.TryParse<SegmentSearchField>(fieldName, ignoreCase: true, out var parsed))
        {
            SelectedField = parsed;
        }
    }

    [RelayCommand]
    private void ToggleMatchCase()
        => MatchCase = !MatchCase;

    [RelayCommand]
    public void FindNext()
    {
        if (Hits.Count == 0)
        {
            RefreshSearch(preserveCurrentSegment: false);
            if (Hits.Count == 0)
                return;
        }

        CurrentHitIndex = (CurrentHitIndex + 1 + Hits.Count) % Hits.Count;
        FocusCurrentHit();
    }

    [RelayCommand]
    public void FindPrevious()
    {
        if (Hits.Count == 0)
        {
            RefreshSearch(preserveCurrentSegment: false);
            if (Hits.Count == 0)
                return;
        }

        CurrentHitIndex = CurrentHitIndex <= 0 ? Hits.Count - 1 : CurrentHitIndex - 1;
        FocusCurrentHit();
    }

    [RelayCommand]
    private async Task ReplaceCurrentAsync()
    {
        if (IsBusy || _disposed || string.IsNullOrEmpty(SearchText))
            return;
        if (_workspace.SelectedDocument is not { } doc)
            return;
        if (doc.IsCloud)
        {
            PreviewSummaryText = Loc.T("Loc.CloudDocs.ReplaceUnavailable");
            return;
        }
        if (_workspace.TryBlockActionForPendingHiddenDraft())
            return;

        if (_workspace.SelectedSegment is { } activeRow && activeRow.NeedsTargetTextPersistence)
        {
            await _workspace.SaveSegmentEditAsync(activeRow);
        }

        var targetHit = (CurrentHitIndex >= 0 && CurrentHitIndex < Hits.Count && Hits[CurrentHitIndex].Field == SegmentSearchField.Target)
            ? Hits[CurrentHitIndex]
            : Hits.FirstOrDefault(h => h.Field == SegmentSearchField.Target && string.Equals(h.SegmentId, _workspace.SelectedSegment?.Id, StringComparison.Ordinal))
              ?? Hits.FirstOrDefault(h => h.Field == SegmentSearchField.Target);

        if (targetHit is null)
        {
            PreviewSummaryText = Loc.T("Loc.FindReplace.NoTargetMatch");
            return;
        }

        await ExecuteReplaceAsync(doc.Id, targetHit.SegmentId);
    }

    [RelayCommand]
    private async Task ReplaceAllAsync()
    {
        if (IsBusy || _disposed || string.IsNullOrEmpty(SearchText))
            return;
        if (_workspace.SelectedDocument is not { } doc)
            return;
        if (doc.IsCloud)
        {
            PreviewSummaryText = Loc.T("Loc.CloudDocs.ReplaceUnavailable");
            return;
        }
        if (_workspace.TryBlockActionForPendingHiddenDraft())
            return;

        if (_workspace.SelectedSegment is { } activeRow && activeRow.NeedsTargetTextPersistence)
        {
            await _workspace.SaveSegmentEditAsync(activeRow);
        }

        await ExecuteReplaceAsync(doc.Id, singleSegmentId: null);
    }

    [RelayCommand]
    private async Task UndoLastReplaceAsync()
    {
        if (IsBusy || _disposed || string.IsNullOrWhiteSpace(LastUndoId) || string.IsNullOrWhiteSpace(_lastUndoDocumentId))
            return;

        IsBusy = true;
        try
        {
            var undoId = LastUndoId;
            var docId = _lastUndoDocumentId;
            var result = await _runtime.Commands.ExecuteAsync<SegmentReplaceUndoInput, SegmentReplaceUndoResult>(
                SegmentCommandNames.ReplaceUndo,
                new SegmentReplaceUndoInput(docId, undoId));

            if (!result.Success || result.Data is null)
            {
                AppToastService.Instance.ShowError(result.Error?.Message ?? Loc.T("Loc.FindReplace.UndoFailed"));
                return;
            }

            LastUndoId = null;
            _lastUndoDocumentId = null;
            _workspace.ApplySegmentBatchUpdates(result.Data.Segments);
            RefreshSearch(preserveCurrentSegment: true);
            var msg = Loc.F("Loc.FindReplace.UndoneCountFormat", result.Data.Segments.Count);
            PreviewSummaryText = msg;
            AppToastService.Instance.ShowSuccess(msg);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteReplaceAsync(string documentId, string? singleSegmentId)
    {
        IsBusy = true;
        string? unusedPreviewId = null;
        try
        {
            var statusFilter = _workspace.StatusFilter switch
            {
                SegmentStatusFilter.Unconfirmed => SegmentSearchStatusFilter.Unconfirmed,
                SegmentStatusFilter.Confirmed => SegmentSearchStatusFilter.Confirmed,
                _ => SegmentSearchStatusFilter.All
            };

            var previewResult = await _runtime.Commands.ExecuteAsync<SegmentReplacePreviewInput, SegmentReplacePreviewResult>(
                SegmentCommandNames.ReplacePreview,
                new SegmentReplacePreviewInput(
                    documentId,
                    SearchText,
                    ReplacementText ?? string.Empty,
                    MatchCase,
                    statusFilter));

            if (!previewResult.Success || previewResult.Data is null)
            {
                AppToastService.Instance.ShowError(previewResult.Error?.Message ?? Loc.T("Loc.FindReplace.ReplaceFailed"));
                return;
            }

            var preview = previewResult.Data;
            unusedPreviewId = preview.PreviewId;

            var candidateRows = singleSegmentId is not null
                ? preview.Rows.Where(r => string.Equals(r.SegmentId, singleSegmentId, StringComparison.Ordinal)).ToArray()
                : preview.Rows.ToArray();

            if (candidateRows.Length == 0)
            {
                PreviewSummaryText = Loc.T("Loc.FindReplace.NoTargetMatch");
                return;
            }

            var applicableIds = candidateRows
                .Where(r => string.IsNullOrWhiteSpace(r.ValidationCode))
                .Select(r => r.SegmentId)
                .ToArray();
            var skippedCount = candidateRows.Length - applicableIds.Length;

            if (applicableIds.Length == 0)
            {
                PreviewSummaryText = Loc.F("Loc.FindReplace.AllSkippedProtectedFormat", skippedCount);
                AppToastService.Instance.ShowWarning(PreviewSummaryText);
                return;
            }

            var applyResult = await _runtime.Commands.ExecuteAsync<SegmentReplaceApplyInput, SegmentReplaceApplyResult>(
                SegmentCommandNames.ReplaceApply,
                new SegmentReplaceApplyInput(documentId, preview.PreviewId, applicableIds));

            if (!applyResult.Success || applyResult.Data is null)
            {
                AppToastService.Instance.ShowError(applyResult.Error?.Message ?? Loc.T("Loc.FindReplace.ReplaceFailed"));
                return;
            }

            unusedPreviewId = null;
            DiscardUndoReceipt();
            LastUndoId = applyResult.Data.UndoId;
            _lastUndoDocumentId = documentId;

            _workspace.ApplySegmentBatchUpdates(applyResult.Data.Segments);
            RefreshSearch(preserveCurrentSegment: true);

            PreviewSummaryText = skippedCount > 0
                ? Loc.F("Loc.FindReplace.ReplacedWithSkippedFormat", applyResult.Data.Segments.Count, skippedCount)
                : Loc.F("Loc.FindReplace.ReplacedCountFormat", applyResult.Data.Segments.Count);
            AppToastService.Instance.ShowSuccess(PreviewSummaryText);

            if (singleSegmentId is not null && Hits.Count > 0)
            {
                FocusCurrentHit();
            }
        }
        finally
        {
            if (unusedPreviewId is not null)
            {
                _runtime.Events.Publish(new SegmentReplaceDiscardedEvent(documentId, PreviewId: unusedPreviewId));
            }
            IsBusy = false;
        }
    }

    private void FocusCurrentHit()
    {
        if (CurrentHitIndex < 0 || CurrentHitIndex >= Hits.Count)
            return;

        var hit = Hits[CurrentHitIndex];
        _workspace.SelectAndFocusSegmentById(hit.SegmentId);
    }

    private void DiscardUndoReceipt()
    {
        if (!string.IsNullOrWhiteSpace(LastUndoId) && !string.IsNullOrWhiteSpace(_lastUndoDocumentId))
        {
            _runtime.Events.Publish(new SegmentReplaceDiscardedEvent(_lastUndoDocumentId, UndoId: LastUndoId));
        }

        LastUndoId = null;
        _lastUndoDocumentId = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        DiscardUndoReceipt();
    }
}
