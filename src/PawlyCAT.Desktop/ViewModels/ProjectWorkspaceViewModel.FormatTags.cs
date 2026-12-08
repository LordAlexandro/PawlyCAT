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
    private void OnFormatPreferencesChanged(object? sender, EventArgs e)
    {
        RunOnUiThread(() =>
        {
            _formatPreferences = _settingsService?.GetFormatPreferencesSnapshot() ?? new FormatPreferencesData();
            NotifyFormatPreferenceProperties();
            ApplyFormatDisplayOptionsToSegments();
        });
    }

    private void NotifyFormatPreferenceProperties()
    {
        OnPropertyChanged(nameof(IsCurrentDocumentOffice));
        OnPropertyChanged(nameof(IsCurrentDocumentTxt));
        OnPropertyChanged(nameof(AreFormatTagsVisible));
        OnPropertyChanged(nameof(HasWorkspaceTagVisibilityOverride));
        OnPropertyChanged(nameof(FormatTagToggleLabel));
        OnPropertyChanged(nameof(FormatTagToggleTooltip));
        OnPropertyChanged(nameof(UseTxtMonospaceFont));
        OnPropertyChanged(nameof(ShowTxtWhitespaceMarkers));
        OnPropertyChanged(nameof(TrimTxtTrailingWhitespaceOnSave));
        TmMatches.RefreshDisplayText();
        TbMatches.RefreshDisplayText();
        AgentSuggestion.RefreshForTagVisibilityChange();
    }

    private void ApplyFormatDisplayOptionsToSegments()
    {
        var hideOfficeTags = IsCurrentDocumentOffice && !AreFormatTagsVisible;
        var showTxtWhitespace = ShowTxtWhitespaceMarkers;
        foreach (var seg in _allSegments)
        {
            seg.ApplyFormatDisplayOptions(hideOfficeTags, showTxtWhitespace);
        }
    }

    public bool HasAnyUnresolvedHiddenDraft => _allSegments.Any(s => s.HasUnresolvedHiddenDraft);

    public SegmentRowViewModel? FirstSegmentWithUnresolvedHiddenDraft =>
        _allSegments.FirstOrDefault(s => s.HasUnresolvedHiddenDraft);

    public bool TryBlockActionForPendingHiddenDraft()
    {
        var blockingRow = FirstSegmentWithUnresolvedHiddenDraft;
        if (blockingRow is null)
            return false;

        if (!ReferenceEquals(SelectedSegment, blockingRow))
            SelectedSegment = blockingRow;

        FocusSegmentRequested?.Invoke(blockingRow);
        FocusInputRequested?.Invoke(blockingRow);
        ErrorMessage = Loc.F("Loc.Workspace.PendingDraftBlocksActionFormat", blockingRow.Seq);
        return true;
    }

    [RelayCommand]
    public void ToggleWorkspaceFormatTags()
    {
        if (SelectedDocument is not { SupportsInlineTags: true } doc
            || DocumentCodecRegistry.NormalizeFormat(doc.Format) is not { } normalized)
            return;

        var nextVisible = !AreFormatTagsVisible;
        var globalDefault = _formatPreferences.GetShowFormatTags(normalized);
        if (nextVisible == globalDefault)
            _workspaceFormatTagOverrides.Remove(normalized);
        else
            _workspaceFormatTagOverrides[normalized] = nextVisible;

        NotifyFormatPreferenceProperties();
        ApplyFormatDisplayOptionsToSegments();
    }

    [RelayCommand]
    public void ShowFormatTagsTemporarily()
    {
        if (SelectedDocument is not { SupportsInlineTags: true } doc
            || DocumentCodecRegistry.NormalizeFormat(doc.Format) is not { } normalized)
            return;

        if (!AreFormatTagsVisible)
        {
            _workspaceFormatTagOverrides[normalized] = true;
            NotifyFormatPreferenceProperties();
            ApplyFormatDisplayOptionsToSegments();
        }
    }

    [RelayCommand]
    public void RevertSelectedHiddenMappingConflict()
    {
        SelectedSegment?.RevertHiddenMappingConflict();
        if (SelectedSegment is not null)
            ErrorMessage = null;
    }

    [RelayCommand]
    public void DismissSelectedPendingHiddenDraft()
    {
        SelectedSegment?.DismissPendingHiddenDraft();
    }
}
