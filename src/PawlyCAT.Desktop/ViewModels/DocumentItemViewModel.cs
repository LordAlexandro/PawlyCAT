using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using PawlyCAT.Core.Documents;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class DocumentItemViewModel : ViewModelBase
{
    public ICommand SelectCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand RequestDeleteCommand { get; }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _format;

    [ObservableProperty]
    private string? _sourcePath;

    [ObservableProperty]
    private string _lineEnding;

    [ObservableProperty]
    private DateTimeOffset _updatedAt;

    [ObservableProperty]
    private int _segmentCount;

    [ObservableProperty]
    private int _confirmedCount;

    [ObservableProperty]
    private bool _isSelected;

    public string Id { get; }
    public string ProjectId { get; }
    public DateTimeOffset CreatedAt { get; }

    public string ProgressText => Loc.F("Loc.Workspace.DocProgressFormat", ConfirmedCount, SegmentCount);

    public double ProgressPercent => SegmentCount == 0
        ? 0
        : Math.Round((double)ConfirmedCount / SegmentCount * 100.0, 1);

    public bool IsCompleted => SegmentCount > 0 && ConfirmedCount >= SegmentCount;

    public string FormatBadge => Format.ToUpperInvariant();
    public bool IsTxt => string.Equals(Format, "txt", StringComparison.OrdinalIgnoreCase);
    public bool SupportsInlineTags => DocumentCodecRegistry.SupportsInlineTags(Format);
    public bool IsTextBased => DocumentCodecRegistry.IsTextBased(Format);

    public string LineEndingBadge => LineEnding == "\r\n" ? "CRLF" : "LF";

    public string UpdatedAtDisplay => UpdatedAt.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);

    public DocumentItemViewModel(
        DocumentDto dto,
        ICommand selectCommand,
        ICommand exportCommand,
        ICommand requestDeleteCommand)
    {
        Id = dto.Id;
        ProjectId = dto.ProjectId;
        CreatedAt = dto.CreatedAt;
        SelectCommand = selectCommand;
        ExportCommand = exportCommand;
        RequestDeleteCommand = requestDeleteCommand;

        _name = dto.Name;
        _format = dto.Format;
        _sourcePath = dto.SourcePath;
        _lineEnding = dto.LineEnding;
        _updatedAt = dto.UpdatedAt;
        _segmentCount = dto.SegmentCount;
        _confirmedCount = dto.ConfirmedCount;
    }

    partial void OnSegmentCountChanged(int value)
    {
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(IsCompleted));
    }

    partial void OnConfirmedCountChanged(int value)
    {
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(IsCompleted));
    }

    partial void OnFormatChanged(string value)
    {
        OnPropertyChanged(nameof(FormatBadge));
        OnPropertyChanged(nameof(IsTxt));
        OnPropertyChanged(nameof(SupportsInlineTags));
        OnPropertyChanged(nameof(IsTextBased));
    }

    partial void OnLineEndingChanged(string value)
        => OnPropertyChanged(nameof(LineEndingBadge));

    partial void OnUpdatedAtChanged(DateTimeOffset value)
        => OnPropertyChanged(nameof(UpdatedAtDisplay));

    public void UpdateFrom(DocumentDto dto)
    {
        Name = dto.Name;
        Format = dto.Format;
        SourcePath = dto.SourcePath;
        LineEnding = dto.LineEnding;
        UpdatedAt = dto.UpdatedAt;
        SegmentCount = dto.SegmentCount;
        ConfirmedCount = dto.ConfirmedCount;
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(ProgressText));
    }
}
