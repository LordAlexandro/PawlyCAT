using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using PawlyCAT.Core.Accounts;
using PawlyCAT.Core.Documents;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class DocumentItemViewModel : ViewModelBase
{
    private bool _isAccountOnline;

    public ICommand SelectCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand RequestDeleteCommand { get; }
    public ICommand? ConvertToCloudCommand { get; }
    public ICommand? ConvertToLocalCommand { get; }
    public ICommand? ManageCloudPasswordCommand { get; }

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

    [ObservableProperty]
    private bool _isCloud;

    [ObservableProperty]
    private bool _isEncrypted;

    public string Id { get; }
    public string ProjectId { get; }
    public DateTimeOffset CreatedAt { get; }
    public CloudDocumentSummary? CloudSummary { get; private set; }
    public string? CloudVersion => CloudSummary?.Version;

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

    public bool ShowLocalBadge => !IsCloud && _isAccountOnline;
    public bool CanConvertToCloud => !IsCloud && _isAccountOnline && ConvertToCloudCommand is not null;
    public bool CanConvertToLocal => IsCloud && _isAccountOnline && ConvertToLocalCommand is not null;
    public bool CanManageCloudPassword => IsCloud && _isAccountOnline && ManageCloudPasswordCommand is not null;
    public bool ShowCloudActionsSeparator => CanConvertToCloud || CanConvertToLocal || CanManageCloudPassword;

    public string CloudBadgeText => Loc.T("Loc.CloudDocs.BadgeCloud");
    public string LocalBadgeText => Loc.T("Loc.CloudDocs.BadgeLocal");
    public string EncryptedBadgeText => Loc.T("Loc.CloudDocs.BadgeLocked");

    public DocumentItemViewModel(
        DocumentDto dto,
        ICommand selectCommand,
        ICommand exportCommand,
        ICommand requestDeleteCommand,
        ICommand? convertToCloudCommand = null,
        ICommand? convertToLocalCommand = null,
        ICommand? manageCloudPasswordCommand = null,
        bool isAccountOnline = false)
    {
        Id = dto.Id;
        ProjectId = dto.ProjectId;
        CreatedAt = dto.CreatedAt;
        SelectCommand = selectCommand;
        ExportCommand = exportCommand;
        RequestDeleteCommand = requestDeleteCommand;
        ConvertToCloudCommand = convertToCloudCommand;
        ConvertToLocalCommand = convertToLocalCommand;
        ManageCloudPasswordCommand = manageCloudPasswordCommand;
        _isAccountOnline = isAccountOnline;

        _name = dto.Name;
        _format = dto.Format;
        _sourcePath = dto.SourcePath;
        _lineEnding = dto.LineEnding;
        _updatedAt = dto.UpdatedAt;
        _segmentCount = dto.SegmentCount;
        _confirmedCount = dto.ConfirmedCount;
        _isCloud = false;
        _isEncrypted = false;
    }

    public DocumentItemViewModel(
        CloudDocumentSummary summary,
        ICommand selectCommand,
        ICommand exportCommand,
        ICommand requestDeleteCommand,
        ICommand? convertToCloudCommand = null,
        ICommand? convertToLocalCommand = null,
        ICommand? manageCloudPasswordCommand = null,
        bool isAccountOnline = true)
    {
        Id = summary.Id;
        ProjectId = summary.ProjectId;
        CreatedAt = summary.CreatedAt;
        SelectCommand = selectCommand;
        ExportCommand = exportCommand;
        RequestDeleteCommand = requestDeleteCommand;
        ConvertToCloudCommand = convertToCloudCommand;
        ConvertToLocalCommand = convertToLocalCommand;
        ManageCloudPasswordCommand = manageCloudPasswordCommand;
        _isAccountOnline = isAccountOnline;
        CloudSummary = summary;

        _name = summary.Name;
        _format = summary.Format;
        _sourcePath = null;
        _lineEnding = summary.LineEnding;
        _updatedAt = summary.UpdatedAt;
        _segmentCount = summary.SegmentCount;
        _confirmedCount = summary.ConfirmedCount;
        _isCloud = true;
        _isEncrypted = summary.IsEncrypted;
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

    partial void OnIsCloudChanged(bool value) => NotifyCloudActionProperties();

    public void SetAccountOnline(bool isOnline)
    {
        if (_isAccountOnline == isOnline)
            return;
        _isAccountOnline = isOnline;
        NotifyCloudActionProperties();
    }

    public void UpdateFrom(DocumentDto dto)
    {
        CloudSummary = null;
        IsCloud = false;
        IsEncrypted = false;
        Name = dto.Name;
        Format = dto.Format;
        SourcePath = dto.SourcePath;
        LineEnding = dto.LineEnding;
        UpdatedAt = dto.UpdatedAt;
        SegmentCount = dto.SegmentCount;
        ConfirmedCount = dto.ConfirmedCount;
        OnPropertyChanged(nameof(CloudVersion));
    }

    public void UpdateFrom(CloudDocumentSummary summary)
    {
        CloudSummary = summary;
        IsCloud = true;
        IsEncrypted = summary.IsEncrypted;
        Name = summary.Name;
        Format = summary.Format;
        SourcePath = null;
        LineEnding = summary.LineEnding;
        UpdatedAt = summary.UpdatedAt;
        SegmentCount = summary.SegmentCount;
        ConfirmedCount = summary.ConfirmedCount;
        OnPropertyChanged(nameof(CloudVersion));
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(CloudBadgeText));
        OnPropertyChanged(nameof(LocalBadgeText));
        OnPropertyChanged(nameof(EncryptedBadgeText));
    }

    private void NotifyCloudActionProperties()
    {
        OnPropertyChanged(nameof(ShowLocalBadge));
        OnPropertyChanged(nameof(CanConvertToCloud));
        OnPropertyChanged(nameof(CanConvertToLocal));
        OnPropertyChanged(nameof(CanManageCloudPassword));
        OnPropertyChanged(nameof(ShowCloudActionsSeparator));
    }
}
