using System.Windows.Input;
using PawlyCAT.Core.TranslationMemory;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed class TmMatchViewModel : ViewModelBase
{
    private readonly string _currentSourceText;
    private bool _hideOfficeTags;

    public TmMatchDto Match { get; }
    public ICommand ApplyCommand { get; }

    public TmEntryDto Entry => Match.Entry;
    public int MatchPercent => Match.MatchPercent;
    public string MatchPercentText => $"{MatchPercent}%";
    public string DisplaySourceText => GetDisplayText(Entry.SourceText);
    public string DisplayTargetText => GetDisplayText(Entry.TargetText);
    public string CurrentSourceText => GetDisplayText(_currentSourceText);
    public string MatchClass => MatchPercent switch
    {
        100 => "exact",
        >= 99 => "near-exact",
        _ => "fuzzy"
    };
    public bool IsExact => MatchPercent == 100;
    public bool IsNearExact => MatchPercent >= 99 && MatchPercent < 100;
    public bool IsFuzzy => MatchPercent < 99;

    public string UsageCountDisplay => Loc.F("Loc.TmPanel.UsageCountFormat", Entry.UsageCount);
    public string LibraryNameDisplay => string.IsNullOrWhiteSpace(Entry.LibraryName) ? Entry.LibraryId : Entry.LibraryName;
    public string MetadataDisplay
    {
        get
        {
            var scope = Loc.T(string.IsNullOrWhiteSpace(Entry.ProjectId)
                ? "Loc.TmPanel.ScopeGlobal"
                : "Loc.TmPanel.ScopeProject");
            return string.IsNullOrWhiteSpace(Entry.Origin) ? scope : $"{scope} · {Entry.Origin}";
        }
    }

    public void UpdateTagVisibility(bool hideOfficeTags)
    {
        if (_hideOfficeTags == hideOfficeTags)
            return;

        _hideOfficeTags = hideOfficeTags;
        OnPropertyChanged(nameof(DisplaySourceText));
        OnPropertyChanged(nameof(DisplayTargetText));
        OnPropertyChanged(nameof(CurrentSourceText));
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(UsageCountDisplay));
        OnPropertyChanged(nameof(MetadataDisplay));
    }

    public TmMatchViewModel(TmMatchDto match, ICommand applyCommand, string currentSourceText, bool hideOfficeTags)
    {
        Match = match;
        ApplyCommand = applyCommand;
        _currentSourceText = currentSourceText;
        _hideOfficeTags = hideOfficeTags;
    }

    private string GetDisplayText(string text) =>
        _hideOfficeTags && OfficeTagMapper.ContainsInlineTags(text) ? OfficeTagMapper.GetVisibleText(text) : text;
}
