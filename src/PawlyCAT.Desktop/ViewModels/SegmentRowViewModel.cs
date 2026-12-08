using System.Text.RegularExpressions;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class SegmentRowViewModel : ViewModelBase
{
    [GeneratedRegex("<g id=\"[0-9]+\">|</g>|<x id=\"[0-9]+\"/>", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ProtectedTagRegex();

    [ObservableProperty]
    private string? _location;

    [ObservableProperty]
    private bool _hasTags;

    private bool _hideOfficeTags;
    private bool _showWhitespaceMarkers;
    private string? _pendingHiddenEditText;
    private HiddenEditConflictReason _hiddenMappingConflictReason;

    public IReadOnlyList<string> SourceTags { get; private set; } = [];
    public IReadOnlyList<TbMatchDto> TbMatches { get; private set; } = [];
    public IReadOnlyList<SourceTextRun> HighlightedSourceRuns { get; private set; } = [];
    public int TbMatchRevision { get; private set; } = -1;
    public bool HasLocation => !string.IsNullOrWhiteSpace(Location);
    public bool HideOfficeTags => _hideOfficeTags;
    public bool HasInlineTags => HasTags || SourceTags.Count > 0;
    public bool ShowTagAssistance => HasInlineTags && !_hideOfficeTags;
    public string TagWarningText { get; private set; } = string.Empty;
    public bool HasHiddenMappingConflict => _hideOfficeTags && _hiddenMappingConflictReason != HiddenEditConflictReason.None;
    public string HiddenMappingConflictMessage => GetHiddenConflictMessage(_hiddenMappingConflictReason);
    public bool HasPendingHiddenDraft => !_hideOfficeTags && !string.IsNullOrEmpty(_pendingHiddenEditText);
    public string PendingHiddenDraftText => _pendingHiddenEditText ?? string.Empty;
    public bool HasUnresolvedHiddenDraft => !string.IsNullOrEmpty(_pendingHiddenEditText) || _hiddenMappingConflictReason != HiddenEditConflictReason.None;
    public bool HasTagWarning => _hideOfficeTags ? HasHiddenMappingConflict : TagWarningText.Length > 0;
    public string VisibleSourceText => _hideOfficeTags ? OfficeTagMapper.GetVisibleText(SourceText) : SourceText;

    // Retained per row so recycling the visual container never reuses another row's caret.
    public int? TargetCaretIndex { get; set; }

    partial void OnLocationChanged(string? value) => OnPropertyChanged(nameof(HasLocation));
    partial void OnHasTagsChanged(bool value)
    {
        OnPropertyChanged(nameof(HasInlineTags));
        OnPropertyChanged(nameof(ShowTagAssistance));
    }

    partial void OnSourceTextChanged(string value)
    {
        SourceTags = ProtectedTagRegex().Matches(value).Select(m => m.Value).ToArray();
        TbMatches = [];
        TbMatchRevision = -1;
        HighlightedSourceRuns = TbSpanHelper.BuildVisibleSourceRuns(value, null, _hideOfficeTags, _showWhitespaceMarkers);
        OnPropertyChanged(nameof(SourceTags));
        OnPropertyChanged(nameof(HasInlineTags));
        OnPropertyChanged(nameof(ShowTagAssistance));
        OnPropertyChanged(nameof(VisibleSourceText));
        OnPropertyChanged(nameof(TbMatches));
        OnPropertyChanged(nameof(HighlightedSourceRuns));
        UpdateTagWarning();
    }

    public void UpdateTbMatches(IReadOnlyList<TbMatchDto> matches, int revision)
    {
        TbMatches = matches;
        TbMatchRevision = revision;
        HighlightedSourceRuns = TbSpanHelper.BuildVisibleSourceRuns(SourceText, matches, _hideOfficeTags, _showWhitespaceMarkers);
        OnPropertyChanged(nameof(TbMatches));
        OnPropertyChanged(nameof(HighlightedSourceRuns));
    }

    public void InvalidateTbMatches()
    {
        TbMatchRevision = -1;
    }

    public void ApplyFormatDisplayOptions(bool hideOfficeTags, bool showWhitespaceMarkers)
    {
        var hideChanged = _hideOfficeTags != hideOfficeTags;
        var wsChanged = _showWhitespaceMarkers != showWhitespaceMarkers;
        if (!hideChanged && !wsChanged)
            return;

        _hideOfficeTags = hideOfficeTags;
        _showWhitespaceMarkers = showWhitespaceMarkers;

        if (!_hideOfficeTags && _hiddenMappingConflictReason != HiddenEditConflictReason.None)
        {
            // Keep _pendingHiddenEditText intact so user never loses typed text when switching to Show Tags.
            _hiddenMappingConflictReason = HiddenEditConflictReason.None;
        }
        else if (_hideOfficeTags && !string.IsNullOrEmpty(_pendingHiddenEditText))
        {
            var recheck = OfficeTagMapper.TryMapHiddenEditToTaggedTarget(SourceText, TargetText, _pendingHiddenEditText);
            if (recheck.IsSuccess)
            {
                _pendingHiddenEditText = null;
                _hiddenMappingConflictReason = HiddenEditConflictReason.None;
                TargetText = recheck.MappedTargetText ?? string.Empty;
            }
            else
            {
                _hiddenMappingConflictReason = recheck.ConflictReason;
            }
        }

        HighlightedSourceRuns = TbSpanHelper.BuildVisibleSourceRuns(SourceText, TbMatches, _hideOfficeTags, _showWhitespaceMarkers);
        OnPropertyChanged(nameof(HideOfficeTags));
        OnPropertyChanged(nameof(ShowTagAssistance));
        OnPropertyChanged(nameof(VisibleSourceText));
        OnPropertyChanged(nameof(HighlightedSourceRuns));
        NotifyHiddenEditProperties();
        NotifyTargetAndStateProperties();
        UpdateTagWarning();
    }

    public string EditorTargetText
    {
        get => _hideOfficeTags
            ? (_pendingHiddenEditText ?? OfficeTagMapper.GetVisibleText(TargetText))
            : TargetText;
        set
        {
            var normalized = NormalizeSingleLine(value);
            if (!_hideOfficeTags)
            {
                // Do NOT silently clear _pendingHiddenEditText when editing raw tags;
                // user must explicitly dismiss/revert it so pending draft is never quietly lost.
                if (!string.Equals(TargetText, normalized, StringComparison.Ordinal))
                    TargetText = normalized;
                NotifyHiddenEditProperties();
                return;
            }

            var mapped = OfficeTagMapper.TryMapHiddenEditToTaggedTarget(SourceText, TargetText, normalized);
            if (mapped.IsSuccess)
            {
                _pendingHiddenEditText = null;
                _hiddenMappingConflictReason = HiddenEditConflictReason.None;
                var nextRaw = mapped.MappedTargetText ?? string.Empty;
                if (!string.Equals(TargetText, nextRaw, StringComparison.Ordinal))
                    TargetText = nextRaw;
                HasUnsavedEdits = !string.Equals(NormalizedTargetText, _savedTargetText, StringComparison.Ordinal);
                NotifyHiddenEditProperties();
                NotifyTargetAndStateProperties();
            }
            else
            {
                // Block silent tag dropping and preserve user's typed text safely in pending draft.
                _pendingHiddenEditText = normalized;
                _hiddenMappingConflictReason = mapped.ConflictReason;
                HasUnsavedEdits = true;
                NotifyHiddenEditProperties();
                NotifyTargetAndStateProperties();
                UpdateTagWarning();
            }
        }
    }

    public void ApplyWholeTranslationText(string? text)
    {
        var normalized = NormalizeSingleLine(text);
        if (!_hideOfficeTags)
        {
            if (!string.Equals(TargetText, normalized, StringComparison.Ordinal))
                TargetText = normalized;
            NotifyHiddenEditProperties();
            return;
        }

        if (OfficeInlineTagMapper.TryParseTokens(SourceText, out var sourceTokens)
            && OfficeInlineTagMapper.TryParseTokens(normalized, out var candidateTokens)
            && OfficeInlineTagMapper.HasMatchingSchema(sourceTokens, candidateTokens))
        {
            _pendingHiddenEditText = null;
            _hiddenMappingConflictReason = HiddenEditConflictReason.None;
            if (!string.Equals(TargetText, normalized, StringComparison.Ordinal))
                TargetText = normalized;
            HasUnsavedEdits = !string.Equals(NormalizedTargetText, _savedTargetText, StringComparison.Ordinal);
            NotifyHiddenEditProperties();
            NotifyTargetAndStateProperties();
            return;
        }

        var visibleCandidate = OfficeInlineTagMapper.ContainsInlineTags(normalized)
            ? OfficeInlineTagMapper.GetVisibleText(normalized)
            : normalized;

        var mapped = OfficeInlineTagMapper.TryMapHiddenEditToTaggedTarget(
            SourceText,
            TargetText,
            visibleCandidate,
            allowCrossRunCollapseWhenNoInteriorProtectedX: true);

        if (mapped.IsSuccess)
        {
            _pendingHiddenEditText = null;
            _hiddenMappingConflictReason = HiddenEditConflictReason.None;
            var nextRaw = mapped.MappedTargetText ?? string.Empty;
            if (!string.Equals(TargetText, nextRaw, StringComparison.Ordinal))
                TargetText = nextRaw;
            HasUnsavedEdits = !string.Equals(NormalizedTargetText, _savedTargetText, StringComparison.Ordinal);
            NotifyHiddenEditProperties();
            NotifyTargetAndStateProperties();
        }
        else
        {
            _pendingHiddenEditText = visibleCandidate;
            _hiddenMappingConflictReason = mapped.ConflictReason;
            HasUnsavedEdits = true;
            NotifyHiddenEditProperties();
            NotifyTargetAndStateProperties();
            UpdateTagWarning();
        }
    }

    public void RevertHiddenMappingConflict()
    {
        _pendingHiddenEditText = null;
        _hiddenMappingConflictReason = HiddenEditConflictReason.None;
        HasUnsavedEdits = !string.Equals(NormalizedTargetText, _savedTargetText, StringComparison.Ordinal);
        NotifyHiddenEditProperties();
        NotifyTargetAndStateProperties();
        UpdateTagWarning();
    }

    public void DismissPendingHiddenDraft()
    {
        if (_pendingHiddenEditText is null)
            return;

        _pendingHiddenEditText = null;
        _hiddenMappingConflictReason = HiddenEditConflictReason.None;
        HasUnsavedEdits = !string.Equals(NormalizedTargetText, _savedTargetText, StringComparison.Ordinal);
        NotifyHiddenEditProperties();
        NotifyTargetAndStateProperties();
    }

    private void NotifyHiddenEditProperties()
    {
        OnPropertyChanged(nameof(EditorTargetText));
        OnPropertyChanged(nameof(HasHiddenMappingConflict));
        OnPropertyChanged(nameof(HiddenMappingConflictMessage));
        OnPropertyChanged(nameof(HasPendingHiddenDraft));
        OnPropertyChanged(nameof(PendingHiddenDraftText));
        OnPropertyChanged(nameof(HasUnresolvedHiddenDraft));
        OnPropertyChanged(nameof(NeedsPersistence));
        OnPropertyChanged(nameof(NeedsTargetTextPersistence));
        OnPropertyChanged(nameof(HasTagWarning));
    }

    private static string GetHiddenConflictMessage(HiddenEditConflictReason reason) => reason switch
    {
        HiddenEditConflictReason.EmptyMultiTagSegment => Loc.T("Loc.Editor.HiddenTagConflictEmptyMulti"),
        HiddenEditConflictReason.ProtectedElementBoundary => Loc.T("Loc.Editor.HiddenTagConflictProtected"),
        HiddenEditConflictReason.CrossesTagBoundary => Loc.T("Loc.Editor.HiddenTagConflictBoundary"),
        HiddenEditConflictReason.MalformedExistingTarget => Loc.T("Loc.Editor.HiddenTagConflictMalformed"),
        _ => string.Empty
    };

    private void UpdateTagWarning()
    {
        if (TargetText.Length == 0 || !HasInlineTags)
        {
            TagWarningText = string.Empty;
            OnPropertyChanged(nameof(TagWarningText));
            OnPropertyChanged(nameof(HasTagWarning));
            OnPropertyChanged(nameof(StatusIconTooltip));
            return;
        }

        var targetTags = ProtectedTagRegex().Matches(TargetText).Select(m => m.Value).ToArray();
        var available = targetTags.GroupBy(t => t).ToDictionary(g => g.Key, g => g.Count());
        var missing = new List<string>();
        foreach (var tag in SourceTags)
        {
            if (available.TryGetValue(tag, out var count) && count > 0)
                available[tag] = count - 1;
            else
                missing.Add(tag);
        }

        TagWarningText = missing.Count > 0
            ? Loc.F("Loc.Editor.MissingTagsFormat", string.Join(", ", missing))
            : !SourceTags.SequenceEqual(targetTags)
                ? Loc.T("Loc.Editor.TagOrderWarning")
                : string.Empty;
        OnPropertyChanged(nameof(TagWarningText));
        OnPropertyChanged(nameof(HasTagWarning));
        OnPropertyChanged(nameof(StatusIconTooltip));
    }

    private readonly Func<SegmentRowViewModel, Task> _saveEditAsync;
    private readonly Func<SegmentRowViewModel, bool, Task> _confirmAsync;
    private string _savedTargetText;
    private bool _suppressTargetDirtyTracking;

    public string Id { get; }
    public string DocumentId { get; }
    public string ProjectId { get; }
    public int Seq { get; }
    public ICommand ConfirmButtonCommand { get; }

    [ObservableProperty]
    private string _sourceText;

    [ObservableProperty]
    private string _targetText;

    [ObservableProperty]
    private SegmentStatus _status;

    [ObservableProperty]
    private DateTimeOffset _updatedAt;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isSaving;

    [ObservableProperty]
    private bool _hasUnsavedEdits;

    public string SeqDisplay => $"#{Seq}";

    public string StatusText => Status switch
    {
        SegmentStatus.Confirmed => "Confirmed",
        SegmentStatus.Translated => "Translated",
        _ => "Draft"
    };

    public string StatusDisplayZh => Status switch
    {
        SegmentStatus.Confirmed => Loc.T("Loc.Editor.StatusTranslated").Length > 0 ? Loc.T("Loc.Editor.StatusConfirmed") : "Confirmed",
        SegmentStatus.Translated => Loc.T("Loc.Editor.StatusTranslated"),
        _ => Loc.T("Loc.Editor.StatusDraft")
    };

    public bool IsDraft => Status == SegmentStatus.Draft;
    public bool IsTranslated => Status == SegmentStatus.Translated;
    public bool IsConfirmed => Status == SegmentStatus.Confirmed;

    public bool IsConfirmedState => Status == SegmentStatus.Confirmed;
    public bool IsDraftState => !IsConfirmedState && (Status == SegmentStatus.Translated || HasTargetText || HasUnsavedEdits);
    public bool IsUntranslatedState => !IsConfirmedState && !IsDraftState;
    public bool HasTargetText => !string.IsNullOrEmpty(TargetText) || !string.IsNullOrEmpty(_pendingHiddenEditText);

    public string TargetDisplayText
    {
        get
        {
            if (!HasTargetText)
                return Loc.T("Loc.Editor.Untranslated");

            var text = _pendingHiddenEditText
                ?? (_hideOfficeTags ? OfficeTagMapper.GetVisibleText(TargetText) : TargetText);

            return _showWhitespaceMarkers
                ? OfficeTagMapper.FormatWhitespaceMarkers(text)
                : text;
        }
    }

    public string StatusIconTooltip
    {
        get
        {
            var baseText = IsConfirmedState
                ? Loc.T("Loc.Editor.StatusConfirmed")
                : IsDraftState
                    ? Loc.T("Loc.Editor.StatusDraftUnconfirmed")
                    : Loc.T("Loc.Editor.StatusUntranslated");
            if (HasUnsavedEdits)
            {
                baseText += Loc.T("Loc.Editor.TooltipUnsavedSuffix");
            }
            if (HasLocation)
            {
                baseText += Loc.F("Loc.Editor.TooltipLocationFormat", Location);
            }
            if (HasHiddenMappingConflict)
            {
                baseText += $"\n⚠ {HiddenMappingConflictMessage}";
            }
            else if (HasTagWarning)
            {
                baseText += $"\n⚠ {TagWarningText}";
            }
            return baseText;
        }
    }

    public void RefreshLocalization()
    {
        UpdateTagWarning();
        HighlightedSourceRuns = TbSpanHelper.BuildVisibleSourceRuns(SourceText, TbMatches, _hideOfficeTags, _showWhitespaceMarkers);
        OnPropertyChanged(nameof(HighlightedSourceRuns));
        OnPropertyChanged(nameof(StatusDisplayZh));
        OnPropertyChanged(nameof(TargetDisplayText));
        OnPropertyChanged(nameof(HiddenMappingConflictMessage));
        OnPropertyChanged(nameof(StatusIconTooltip));
    }

    public SegmentRowViewModel(
        SegmentDto dto,
        Func<SegmentRowViewModel, Task> saveEditAsync,
        Func<SegmentRowViewModel, bool, Task> confirmAsync,
        ICommand confirmButtonCommand)
    {
        Id = dto.Id;
        DocumentId = dto.DocumentId;
        ProjectId = dto.ProjectId;
        Seq = dto.Seq;
        _sourceText = dto.SourceText;
        _targetText = dto.TargetText;
        _savedTargetText = dto.TargetText;
        _status = dto.Status;
        _updatedAt = dto.UpdatedAt;
        _location = dto.Location;
        _hasTags = dto.HasTags;
        OnSourceTextChanged(dto.SourceText);

        _saveEditAsync = saveEditAsync;
        _confirmAsync = confirmAsync;
        ConfirmButtonCommand = confirmButtonCommand;
    }

    partial void OnTargetTextChanged(string value)
    {
        UpdateTagWarning();
        if (_suppressTargetDirtyTracking)
        {
            OnPropertyChanged(nameof(EditorTargetText));
            NotifyTargetAndStateProperties();
            return;
        }

        // Never quietly clear _pendingHiddenEditText on raw TargetText changes;
        // only explicit Revert/Dismiss or successful hidden-mode mapping may clear it.
        var normalized = NormalizeSingleLine(value);
        if (!string.Equals(normalized, value, StringComparison.Ordinal))
        {
            _suppressTargetDirtyTracking = true;
            TargetText = normalized;
            _suppressTargetDirtyTracking = false;
            HasUnsavedEdits = HasUnresolvedHiddenDraft || !string.Equals(normalized, _savedTargetText, StringComparison.Ordinal);
            OnPropertyChanged(nameof(EditorTargetText));
            OnPropertyChanged(nameof(NeedsPersistence));
            OnPropertyChanged(nameof(NeedsTargetTextPersistence));
            NotifyTargetAndStateProperties();
            return;
        }

        HasUnsavedEdits = HasUnresolvedHiddenDraft || !string.Equals(value, _savedTargetText, StringComparison.Ordinal);
        OnPropertyChanged(nameof(EditorTargetText));
        OnPropertyChanged(nameof(NeedsPersistence));
        OnPropertyChanged(nameof(NeedsTargetTextPersistence));
        NotifyTargetAndStateProperties();
    }

    partial void OnHasUnsavedEditsChanged(bool value)
        => NotifyTargetAndStateProperties();

    partial void OnStatusChanged(SegmentStatus value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusDisplayZh));
        OnPropertyChanged(nameof(IsDraft));
        OnPropertyChanged(nameof(IsTranslated));
        OnPropertyChanged(nameof(IsConfirmed));
        NotifyTargetAndStateProperties();
    }

    private void NotifyTargetAndStateProperties()
    {
        OnPropertyChanged(nameof(IsConfirmedState));
        OnPropertyChanged(nameof(IsDraftState));
        OnPropertyChanged(nameof(IsUntranslatedState));
        OnPropertyChanged(nameof(HasTargetText));
        OnPropertyChanged(nameof(TargetDisplayText));
        OnPropertyChanged(nameof(StatusIconTooltip));
    }

    public string NormalizedTargetText => NormalizeSingleLine(TargetText);

    public bool NeedsTargetTextPersistence => !string.Equals(NormalizedTargetText, _savedTargetText, StringComparison.Ordinal);

    public bool NeedsPersistence => HasUnresolvedHiddenDraft || NeedsTargetTextPersistence;

    public Task CommitEditAsync() => _saveEditAsync(this);

    public Task ConfirmAndAdvanceAsync() => _confirmAsync(this, true);

    public void ApplyServerUpdate(SegmentDto dto)
    {
        Location = dto.Location;
        HasTags = dto.HasTags;
        SourceText = dto.SourceText;
        Status = dto.Status;
        UpdatedAt = dto.UpdatedAt;

        if ((!HasUnsavedEdits && !HasUnresolvedHiddenDraft) || IsSaving)
        {
            _suppressTargetDirtyTracking = true;
            TargetText = dto.TargetText;
            _savedTargetText = dto.TargetText;
            HasUnsavedEdits = HasUnresolvedHiddenDraft;
            _suppressTargetDirtyTracking = false;
        }
        else
        {
            _savedTargetText = dto.TargetText;
            HasUnsavedEdits = HasUnresolvedHiddenDraft || !string.Equals(NormalizedTargetText, _savedTargetText, StringComparison.Ordinal);
        }
        NotifyHiddenEditProperties();
        UpdateTagWarning();
    }

    public void MarkSaved(SegmentDto dto)
    {
        _suppressTargetDirtyTracking = true;
        Location = dto.Location;
        HasTags = dto.HasTags;
        SourceText = dto.SourceText;
        TargetText = dto.TargetText;
        _savedTargetText = dto.TargetText;
        Status = dto.Status;
        UpdatedAt = dto.UpdatedAt;
        // Preserve any unresolved pending hidden draft until explicitly dismissed/reverted.
        HasUnsavedEdits = HasUnresolvedHiddenDraft;
        _suppressTargetDirtyTracking = false;
        NotifyHiddenEditProperties();
        NotifyTargetAndStateProperties();
        UpdateTagWarning();
    }

    public static string NormalizeSingleLine(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        if (!text.Contains('\r') && !text.Contains('\n'))
        {
            return text;
        }

        return text.Replace("\r\n", " ", StringComparison.Ordinal)
                   .Replace('\r', ' ')
                   .Replace('\n', ' ');
    }
}
