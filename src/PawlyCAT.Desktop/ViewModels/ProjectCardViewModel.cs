using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using PawlyCAT.Core.Projects;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class ProjectCardViewModel : ViewModelBase
{
    public ProjectDto Project { get; }
    public ICommand OpenCommand { get; }
    public ICommand SettingsCommand { get; }
    public ICommand RequestDeleteCommand { get; }

    [ObservableProperty] private int _documentCount;
    [ObservableProperty] private int _totalSegments;
    [ObservableProperty] private int _confirmedSegments;

    public ProjectCardViewModel(
        ProjectDto project,
        ICommand openCommand,
        ICommand settingsCommand,
        ICommand requestDeleteCommand,
        int documentCount = 0,
        int totalSegments = 0,
        int confirmedSegments = 0)
    {
        Project = project;
        OpenCommand = openCommand;
        SettingsCommand = settingsCommand;
        RequestDeleteCommand = requestDeleteCommand;
        _documentCount = documentCount;
        _totalSegments = totalSegments;
        _confirmedSegments = confirmedSegments;
    }

    public string Id => Project.Id;
    public string Name => Project.Name;
    public string SourceLang => Project.SourceLang;
    public string TargetLang => Project.TargetLang;
    public LanguageOption SourceLanguageOption => LanguageCatalog.Resolve(Project.SourceLang);
    public LanguageOption TargetLanguageOption => LanguageCatalog.Resolve(Project.TargetLang);
    public string LanguagePairText => LanguageCatalog.FormatPairText(Project.SourceLang, Project.TargetLang);
    public string? Description => string.IsNullOrWhiteSpace(Project.Description) ? null : Project.Description.Trim();
    public bool HasDescription => Description is not null;
    public string DescriptionOrPlaceholder => Description ?? Loc.T("Loc.Home.CardNoDescription");

    public string ShortLangBadge
    {
        get
        {
            var code = LanguageCatalog.NormalizeIso6391(Project.SourceLang);
            if (string.IsNullOrEmpty(code)) return "CAT";
            return code.Length > 4 ? code[..4].ToUpperInvariant() : code.ToUpperInvariant();
        }
    }

    public string Initial
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Project.Name))
            {
                return "P";
            }

            var firstRune = Project.Name.Trim()[0];
            return char.ToUpper(firstRune, CultureInfo.CurrentCulture).ToString();
        }
    }

    public double ProgressPercent => TotalSegments <= 0
        ? 0
        : Math.Clamp(Math.Round((double)ConfirmedSegments / TotalSegments * 100.0, 0), 0, 100);

    public string ProgressText => $"{ProgressPercent:0}%";
    public bool IsCompleted => TotalSegments > 0 && ConfirmedSegments >= TotalSegments;
    public bool IsInProgress => TotalSegments > 0 && ConfirmedSegments > 0 && ConfirmedSegments < TotalSegments;
    public bool IsPending => !IsCompleted && !IsInProgress;

    public string StatusLabel => TotalSegments == 0
        ? Loc.T("Loc.Home.StatusPendingImport")
        : IsCompleted
            ? Loc.T("Loc.Home.StatusCompleted")
            : IsInProgress
                ? Loc.T("Loc.Home.StatusInProgress")
                : Loc.T("Loc.Home.StatusPending");

    public string MetadataLine => DocumentCount == 0
        ? Loc.F("Loc.Home.MetadataNoDocsFormat", ActivitySummary)
        : Loc.F("Loc.Home.MetadataFormat", DocumentCount, TotalSegments, ActivitySummary);

    public string UpdatedAtDisplay => FormatTimestamp(Project.UpdatedAt);

    public string LastOpenedDisplay => Project.LastOpenedAt.HasValue
        ? FormatTimestamp(Project.LastOpenedAt.Value)
        : Loc.T("Loc.Home.NeverOpened");

    public string ActivitySummary => Project.LastOpenedAt.HasValue
        ? Loc.F("Loc.Home.LastOpenedFormat", FormatTimestamp(Project.LastOpenedAt.Value))
        : Loc.F("Loc.Common.UpdatedAtFormat", FormatTimestamp(Project.UpdatedAt));

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(LanguagePairText));
        OnPropertyChanged(nameof(DescriptionOrPlaceholder));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(MetadataLine));
        OnPropertyChanged(nameof(LastOpenedDisplay));
        OnPropertyChanged(nameof(ActivitySummary));
    }

    partial void OnDocumentCountChanged(int value) => OnPropertyChanged(nameof(MetadataLine));
    partial void OnTotalSegmentsChanged(int value) => NotifyProgressChanged();
    partial void OnConfirmedSegmentsChanged(int value) => NotifyProgressChanged();

    public void UpdateStats(int documentCount, int totalSegments, int confirmedSegments)
    {
        DocumentCount = documentCount;
        TotalSegments = totalSegments;
        ConfirmedSegments = confirmedSegments;
    }

    private void NotifyProgressChanged()
    {
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(IsCompleted));
        OnPropertyChanged(nameof(IsInProgress));
        OnPropertyChanged(nameof(IsPending));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(MetadataLine));
    }

    private static string FormatTimestamp(DateTimeOffset timestamp)
        => timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
