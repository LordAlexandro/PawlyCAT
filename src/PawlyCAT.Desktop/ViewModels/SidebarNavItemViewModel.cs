using System.Windows.Input;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.Skins;

namespace PawlyCAT.Desktop.ViewModels;

public enum SidebarNavSection
{
    Projects,
    TranslationMemory,
    TermBase,
    Agent,
    Settings
}

public sealed partial class SidebarNavItemViewModel : ViewModelBase
{
    private readonly string _titleKey;
    private readonly string _descriptionKey;

    public SidebarNavSection Section { get; }
    public string Title => Loc.T(_titleKey);
    public string Description => Loc.T(_descriptionKey);
    public Geometry IconGeometry => SkinIcons.GetSidebarGeometry(Section);
    public string? SliceBadge { get; }
    public ICommand SelectCommand { get; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isExpanded = true;

    [ObservableProperty]
    private string? _dynamicStatusText;

    public bool HasSliceBadge => !string.IsNullOrWhiteSpace(SliceBadge);
    public bool ShowBadgeWhenExpanded => IsExpanded && HasSliceBadge;
    public bool ShowDynamicStatusWhenExpanded => IsExpanded && !string.IsNullOrWhiteSpace(DynamicStatusText);

    public string TooltipText => HasSliceBadge
        ? $"{Title} ({SliceBadge}) — {Description}"
        : $"{Title} — {Description}";

    public SidebarNavItemViewModel(
        SidebarNavSection section,
        string titleKey,
        string descriptionKey,
        string iconPathData,
        string? sliceBadge,
        ICommand selectCommand)
    {
        Section = section;
        _titleKey = titleKey;
        _descriptionKey = descriptionKey;
        _ = iconPathData;
        SliceBadge = sliceBadge;
        SelectCommand = selectCommand;
    }

    public void RefreshSkin()
    {
        OnPropertyChanged(nameof(IconGeometry));
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(TooltipText));
    }

    partial void OnIsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowBadgeWhenExpanded));
        OnPropertyChanged(nameof(ShowDynamicStatusWhenExpanded));
    }

    partial void OnDynamicStatusTextChanged(string? value)
    {
        OnPropertyChanged(nameof(ShowDynamicStatusWhenExpanded));
    }
}
