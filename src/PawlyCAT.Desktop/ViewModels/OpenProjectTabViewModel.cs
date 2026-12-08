using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class OpenProjectTabViewModel : ViewModelBase
{
    public ProjectWorkspaceViewModel Workspace { get; }
    public ICommand SelectCommand { get; }
    public ICommand CloseCommand { get; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isExpanded = true;

    public string ProjectId => Workspace.ProjectId;
    public string ProjectName => Workspace.ProjectName;
    public LanguageOption SourceLanguageOption => Workspace.SourceLanguageOption;
    public LanguageOption TargetLanguageOption => Workspace.TargetLanguageOption;
    public string LanguagePairText => Workspace.LanguagePairText;
    public string CompactLanguagePairText => $"{SourceLanguageOption.CompactText} → {TargetLanguageOption.CompactText}";

    public string Initial
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ProjectName))
            {
                return "P";
            }

            var firstRune = ProjectName.Trim()[0];
            return char.ToUpper(firstRune, CultureInfo.CurrentCulture).ToString();
        }
    }

    public string TooltipText => $"{ProjectName}（{LanguagePairText}）";

    public OpenProjectTabViewModel(
        ProjectWorkspaceViewModel workspace,
        ICommand selectCommand,
        ICommand closeCommand,
        bool isExpanded)
    {
        Workspace = workspace;
        SelectCommand = selectCommand;
        CloseCommand = closeCommand;
        _isExpanded = isExpanded;
        Workspace.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ProjectWorkspaceViewModel.ProjectName))
            {
                OnPropertyChanged(nameof(ProjectName));
                OnPropertyChanged(nameof(Initial));
                OnPropertyChanged(nameof(TooltipText));
            }
        };
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(LanguagePairText));
        OnPropertyChanged(nameof(CompactLanguagePairText));
        OnPropertyChanged(nameof(TooltipText));
    }
}
