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
using PawlyCAT.Core.Agent;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class ProjectWorkspaceViewModel
{
    partial void OnSelectedSegmentChanged(SegmentRowViewModel? oldValue, SegmentRowViewModel? newValue)
    {
        if (oldValue is not null)
            oldValue.IsSelected = false;
        if (newValue is not null)
            newValue.IsSelected = true;

        if (!ReferenceEquals(_selectedSourceRow, newValue))
        {
            _selectedSourceRow = newValue;
            SelectedSourceText = null;
        }

        SelectedSegmentChanged?.Invoke(newValue);
        AgentSuggestion.OnSegmentSelected(newValue);
    }

    public void UpdateSelectedSourceSelection(SegmentRowViewModel row, string? selectedText)
    {
        if (string.IsNullOrWhiteSpace(selectedText))
        {
            if (ReferenceEquals(_selectedSourceRow, row))
            {
                SelectedSourceText = null;
            }
            return;
        }

        _selectedSourceRow = row;
        SelectedSourceText = selectedText;
        if (!ReferenceEquals(SelectedSegment, row))
        {
            SelectedSegment = row;
        }
    }

    public void NotifyTargetTextInserted(SegmentRowViewModel row, int caretIndex)
        => TargetTextInserted?.Invoke(row, caretIndex);

    public void RequestFocusInputEditor(SegmentRowViewModel? row = null)
    {
        var target = row ?? SelectedSegment;
        if (target is null)
        {
            return;
        }

        if (!ReferenceEquals(SelectedSegment, target))
        {
            SelectedSegment = target;
        }

        if (FindDockableById(DockLayout, "SegmentInputTool") is { } inputDockable
            && inputDockable.Owner is IDock ownerDock
            && !ReferenceEquals(ownerDock.ActiveDockable, inputDockable))
        {
            DockFactory.SetActiveDockable(inputDockable);
        }

        FocusInputRequested?.Invoke(target);
    }

    public void ScheduleAutoSave(SegmentRowViewModel row)
    {
        if (_disposed || !row.NeedsPersistence)
        {
            return;
        }

        CancelAutoSave();
        var cts = new CancellationTokenSource();
        _autoSaveCts = cts;
        _ = RunAutoSaveAfterDelayAsync(row, cts);
    }

    private async Task RunAutoSaveAfterDelayAsync(SegmentRowViewModel row, CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(450, cts.Token);
            if (_disposed || cts.IsCancellationRequested || !ReferenceEquals(_autoSaveCts, cts))
            {
                return;
            }

            if (row.NeedsPersistence && !row.IsSaving)
            {
                await SaveSegmentEditAsync(row);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void CancelAutoSave()
    {
        var previous = _autoSaveCts;
        _autoSaveCts = null;
        if (previous is not null)
        {
            previous.Cancel();
            previous.Dispose();
        }
    }

    internal async Task<bool> FlushEditsForUpdateAsync()
    {
        var rows = _allSegments.Where(row => row.IsSaving || row.NeedsPersistence).ToArray();
        foreach (var row in rows)
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (!_disposed && row.IsSaving && DateTimeOffset.UtcNow < deadline)
                await Task.Delay(50);

            if (_disposed)
                return true;
            if (row.IsSaving || row.HasUnresolvedHiddenDraft)
                return false;

            if (row.NeedsTargetTextPersistence)
                await SaveSegmentEditAsync(row);

            if (row.NeedsPersistence)
                return false;
        }

        return true;
    }

    public async Task EnsureSegmentTbMatchesAsync(SegmentRowViewModel row)
    {
        if (_disposed || row.TbMatchRevision == TbHighlightRevision)
        {
            return;
        }

        var revision = TbHighlightRevision;
        if (string.IsNullOrWhiteSpace(row.SourceText))
        {
            row.UpdateTbMatches([], revision);
            return;
        }

        var key = $"{row.Id}:{revision}";
        if (!_inFlightTbKeys.Add(key))
        {
            return;
        }

        try
        {
            var result = await _runtime.Commands.ExecuteAsync<MatchTbInput, IReadOnlyList<TbMatchDto>>(
                TbCommandNames.Match,
                new MatchTbInput(row.SourceText, SourceLang, TargetLang, 50, ProjectId));

            if (_disposed || revision != TbHighlightRevision || !result.Success || result.Data is null)
            {
                return;
            }

            RunOnUiThread(() =>
            {
                if (!_disposed && revision == TbHighlightRevision)
                {
                    row.UpdateTbMatches(result.Data, revision);
                }
            });
        }
        finally
        {
            _inFlightTbKeys.Remove(key);
        }
    }

    private void InvalidateTbHighlights()
    {
        if (_disposed)
        {
            return;
        }

        TbHighlightRevision++;
        _inFlightTbKeys.Clear();
        foreach (var segment in _allSegments)
        {
            segment.InvalidateTbMatches();
        }
        TbHighlightInvalidated?.Invoke();
    }

    internal IReadOnlyList<SegmentDto> GetAllSegmentSnapshots()
    {
        if (_allSegments.Count == 0)
            return [];

        var list = new List<SegmentDto>(_allSegments.Count);
        foreach (var row in _allSegments)
        {
            list.Add(new SegmentDto(
                row.Id,
                row.DocumentId,
                row.ProjectId,
                row.Seq,
                row.SourceText,
                row.NormalizedTargetText,
                row.Status,
                row.UpdatedAt,
                row.Location,
                row.HasTags));
        }
        return list;
    }

    internal void ApplySegmentBatchUpdates(IReadOnlyList<SegmentDto> updatedSegments)
    {
        if (_disposed || updatedSegments.Count == 0)
            return;

        var docId = updatedSegments[0].DocumentId;
        foreach (var dto in updatedSegments)
        {
            var existing = _allSegments.FirstOrDefault(s => s.Id == dto.Id);
            existing?.ApplyServerUpdate(dto);
        }

        if (StatusFilter != SegmentStatusFilter.All)
        {
            ApplySegmentFilter();
        }
        else
        {
            NotifySegmentStateProperties();
        }

        SyncDocumentProgressFromSegments(docId);
    }

    internal void SelectAndFocusSegmentById(string segmentId)
    {
        var row = FilteredSegments.FirstOrDefault(s => string.Equals(s.Id, segmentId, StringComparison.Ordinal))
                  ?? _allSegments.FirstOrDefault(s => string.Equals(s.Id, segmentId, StringComparison.Ordinal));
        if (row is null)
            return;

        if (!FilteredSegments.Contains(row) && StatusFilter != SegmentStatusFilter.All)
        {
            StatusFilter = SegmentStatusFilter.All;
        }

        SelectedSegment = row;
        FocusSegmentRequested?.Invoke(row);
    }

    [RelayCommand]
    private void SetStatusFilter(string? filterKey)
    {
        StatusFilter = filterKey switch
        {
            "Unconfirmed" => SegmentStatusFilter.Unconfirmed,
            "Confirmed" => SegmentStatusFilter.Confirmed,
            _ => SegmentStatusFilter.All
        };
    }

    [RelayCommand]
    private Task ConfirmSegmentButtonAsync(SegmentRowViewModel? row)
        => row is null ? Task.CompletedTask : ConfirmSegmentAsync(row, advanceToNext: true);

    public async Task SaveSegmentEditAsync(SegmentRowViewModel row)
    {
        CancelAutoSave();
        if (_disposed || row.IsSaving)
        {
            return;
        }

        if (row.HasHiddenMappingConflict)
        {
            ErrorMessage = row.HiddenMappingConflictMessage;
            return;
        }

        if (!row.NeedsTargetTextPersistence)
        {
            return;
        }

        row.IsSaving = true;
        ErrorMessage = null;

        try
        {
            var normalized = TrimTxtTrailingWhitespaceOnSave
                ? OfficeTagMapper.TrimTrailingWhitespace(row.NormalizedTargetText)
                : row.NormalizedTargetText;

            SegmentDto? savedSegment;
            if (SelectedDocument is { IsCloud: true } activeDoc && activeDoc.Id == row.DocumentId)
            {
                savedSegment = await SaveCloudSegmentAsync(activeDoc, row, normalized, confirm: false);
                if (savedSegment is null)
                {
                    return;
                }
            }
            else
            {
                var result = await _runtime.Commands.ExecuteAsync<UpdateSegmentInput, SegmentDto>(
                    SegmentCommandNames.Update,
                    new UpdateSegmentInput(row.Id, normalized));

                if (!result.Success || result.Data is null)
                {
                    ErrorMessage = result.Error?.Message ?? Loc.F("Loc.Workspace.SaveSegmentFailedFormat", row.Seq);
                    return;
                }

                savedSegment = result.Data;
            }

            row.MarkSaved(savedSegment);
            SyncDocumentProgressFromSegments(row.DocumentId);
        }
        finally
        {
            row.IsSaving = false;
        }
    }

    public async Task ConfirmSegmentAsync(SegmentRowViewModel row, bool advanceToNext)
    {
        CancelAutoSave();
        if (_disposed || row.IsSaving)
        {
            return;
        }

        if (row.HasHiddenMappingConflict)
        {
            ErrorMessage = row.HiddenMappingConflictMessage;
            return;
        }

        row.IsSaving = true;
        ErrorMessage = null;

        try
        {
            var normalized = TrimTxtTrailingWhitespaceOnSave
                ? OfficeTagMapper.TrimTrailingWhitespace(row.NormalizedTargetText)
                : row.NormalizedTargetText;

            SegmentDto? confirmedSegment;
            if (SelectedDocument is { IsCloud: true } activeDoc && activeDoc.Id == row.DocumentId)
            {
                confirmedSegment = await SaveCloudSegmentAsync(activeDoc, row, normalized, confirm: true);
                if (confirmedSegment is null)
                {
                    return;
                }
            }
            else
            {
                var result = await _runtime.Commands.ExecuteAsync<ConfirmSegmentInput, SegmentDto>(
                    SegmentCommandNames.Confirm,
                    new ConfirmSegmentInput(row.Id, normalized));

                if (!result.Success || result.Data is null)
                {
                    ErrorMessage = result.Error?.Message ?? Loc.F("Loc.Workspace.ConfirmSegmentFailedFormat", row.Seq);
                    return;
                }

                confirmedSegment = result.Data;
            }

            row.MarkSaved(confirmedSegment);
            SyncDocumentProgressFromSegments(row.DocumentId);

            var nextCandidate = advanceToNext ? FindNextSegmentToFocus(row) : null;

            if (StatusFilter == SegmentStatusFilter.Unconfirmed)
            {
                ApplySegmentFilter();
            }
            else
            {
                NotifySegmentStateProperties();
            }

            if (nextCandidate is not null && FilteredSegments.Contains(nextCandidate))
            {
                SelectedSegment = nextCandidate;
                FocusSegmentRequested?.Invoke(nextCandidate);
                FocusInputRequested?.Invoke(nextCandidate);
            }
        }
        finally
        {
            row.IsSaving = false;
        }
    }

    private async Task LoadSegmentsAsync(DocumentItemViewModel document)
    {
        if (_disposed)
        {
            return;
        }

        if (HasAnyUnresolvedHiddenDraft)
        {
            TryBlockActionForPendingHiddenDraft();
            return;
        }

        var documentId = document.Id;
        IsLoadingSegments = true;
        ErrorMessage = null;

        try
        {
            IReadOnlyList<SegmentDto> loadedSegments;
            if (document.IsCloud)
            {
                var cloudSegments = await LoadCloudSegmentsAsync(document);
                if (cloudSegments is null || SelectedDocument?.Id != documentId || _disposed)
                {
                    return;
                }

                loadedSegments = cloudSegments;
            }
            else
            {
                _activeCloudRevision = null;
                _activeCloudRecords = null;
                var result = await _runtime.Commands.ExecuteAsync<ListSegmentsInput, IReadOnlyList<SegmentDto>>(
                    SegmentCommandNames.List,
                    new ListSegmentsInput(documentId));

                if (SelectedDocument?.Id != documentId || _disposed)
                {
                    return;
                }

                if (!result.Success || result.Data is null)
                {
                    ErrorMessage = result.Error?.Message ?? Loc.T("Loc.Workspace.LoadSegmentsFailed");
                    return;
                }

                loadedSegments = result.Data;
            }

            _allSegments.Clear();
            var hideOfficeTags = IsCurrentDocumentOffice && !AreFormatTagsVisible;
            var showTxtWhitespace = ShowTxtWhitespaceMarkers;
            foreach (var dto in loadedSegments)
            {
                var row = new SegmentRowViewModel(
                    dto,
                    SaveSegmentEditAsync,
                    ConfirmSegmentAsync,
                    ConfirmSegmentButtonCommand);
                row.ApplyFormatDisplayOptions(hideOfficeTags, showTxtWhitespace);
                _allSegments.Add(row);
            }

            ApplySegmentFilter();
            if (SelectedSegment is null && FilteredSegments.Count > 0)
            {
                SelectedSegment = FilteredSegments.FirstOrDefault(s => !s.IsConfirmed) ?? FilteredSegments[0];
            }
            SyncDocumentProgressFromSegments(documentId);
        }
        finally
        {
            IsLoadingSegments = false;
        }
    }

    private void ApplySegmentFilter()
    {
        IEnumerable<SegmentRowViewModel> matches = StatusFilter switch
        {
            SegmentStatusFilter.Unconfirmed => _allSegments.Where(s => !s.IsConfirmed),
            SegmentStatusFilter.Confirmed => _allSegments.Where(s => s.IsConfirmed),
            _ => _allSegments
        };

        var previousSelectedId = SelectedSegment?.Id;
        FilteredSegments.Clear();
        foreach (var row in matches)
        {
            FilteredSegments.Add(row);
        }

        if (previousSelectedId is not null)
        {
            SelectedSegment = FilteredSegments.FirstOrDefault(s => s.Id == previousSelectedId);
        }

        NotifySegmentStateProperties();
        if (FindReplace.IsOpen)
        {
            FindReplace.RefreshSearch(preserveCurrentSegment: true);
        }
    }

    private SegmentRowViewModel? FindNextSegmentToFocus(SegmentRowViewModel current)
    {
        var currentIndex = _allSegments.FindIndex(s => s.Id == current.Id);
        if (currentIndex < 0)
        {
            return null;
        }

        for (var i = currentIndex + 1; i < _allSegments.Count; i++)
        {
            if (!_allSegments[i].IsConfirmed)
            {
                return _allSegments[i];
            }
        }

        if (StatusFilter != SegmentStatusFilter.Unconfirmed && currentIndex + 1 < _allSegments.Count)
        {
            return _allSegments[currentIndex + 1];
        }

        for (var i = 0; i < currentIndex; i++)
        {
            if (!_allSegments[i].IsConfirmed)
            {
                return _allSegments[i];
            }
        }

        return null;
    }

    private void NotifySegmentStateProperties()
    {
        OnPropertyChanged(nameof(HasVisibleSegments));
        OnPropertyChanged(nameof(ShowEmptyFilterSegmentsState));
        OnPropertyChanged(nameof(ShowEmptyDocumentSegmentsState));
        OnPropertyChanged(nameof(CurrentDocumentSegmentCount));
        OnPropertyChanged(nameof(CurrentDocumentConfirmedCount));
        OnPropertyChanged(nameof(CurrentDocumentProgressPercent));
        OnPropertyChanged(nameof(CurrentDocumentMeta));
        OnPropertyChanged(nameof(SegmentFilterSummary));
    }
}
