using System.Windows.Input;
using Avalonia.Media;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed class ModuleCapabilityItem : ViewModelBase
{
    public string TitleKey { get; }
    public string DetailKey { get; }

    public string Title => Loc.T(TitleKey);
    public string Detail => Loc.T(DetailKey);

    public ModuleCapabilityItem(string titleKey, string detailKey)
    {
        TitleKey = titleKey;
        DetailKey = detailKey;
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Detail));
    }
}

public sealed class ModulePlaceholderViewModel : ViewModelBase
{
    private readonly string _titleKey;
    private readonly string _subtitleKey;
    private readonly string _sliceBadgeKey;
    private readonly string _blueprintSummaryKey;
    private readonly string _primaryActionLabelKey;
    private readonly string? _secondaryActionLabelKey;

    public SidebarNavSection Section { get; }
    public string Title => Loc.T(_titleKey);
    public string Subtitle => Loc.T(_subtitleKey);
    public string SliceBadge => Loc.T(_sliceBadgeKey);
    public string BlueprintSummary => Loc.T(_blueprintSummaryKey);
    public Geometry IconGeometry { get; }
    public IReadOnlyList<ModuleCapabilityItem> PlannedCapabilities { get; }
    public string PrimaryActionLabel => Loc.T(_primaryActionLabelKey);
    public ICommand PrimaryActionCommand { get; }
    public string? SecondaryActionLabel => _secondaryActionLabelKey is null ? null : Loc.T(_secondaryActionLabelKey);
    public ICommand? SecondaryActionCommand { get; }

    public bool HasSecondaryAction => !string.IsNullOrWhiteSpace(SecondaryActionLabel) && SecondaryActionCommand is not null;

    public ModulePlaceholderViewModel(
        SidebarNavSection section,
        string titleKey,
        string subtitleKey,
        string sliceBadgeKey,
        string blueprintSummaryKey,
        string iconPathData,
        IReadOnlyList<ModuleCapabilityItem> plannedCapabilities,
        string primaryActionLabelKey,
        ICommand primaryActionCommand,
        string? secondaryActionLabelKey = null,
        ICommand? secondaryActionCommand = null)
    {
        Section = section;
        _titleKey = titleKey;
        _subtitleKey = subtitleKey;
        _sliceBadgeKey = sliceBadgeKey;
        _blueprintSummaryKey = blueprintSummaryKey;
        IconGeometry = Geometry.Parse(iconPathData);
        PlannedCapabilities = plannedCapabilities;
        _primaryActionLabelKey = primaryActionLabelKey;
        PrimaryActionCommand = primaryActionCommand;
        _secondaryActionLabelKey = secondaryActionLabelKey;
        SecondaryActionCommand = secondaryActionCommand;
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(SliceBadge));
        OnPropertyChanged(nameof(BlueprintSummary));
        OnPropertyChanged(nameof(PrimaryActionLabel));
        OnPropertyChanged(nameof(SecondaryActionLabel));
        foreach (var cap in PlannedCapabilities)
            cap.RefreshLocalization();
    }
}
