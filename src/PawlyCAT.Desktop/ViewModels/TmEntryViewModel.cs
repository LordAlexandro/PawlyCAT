using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using PawlyCAT.Core.TranslationMemory;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class TmEntryViewModel : ViewModelBase
{
    public string Id { get; }
    public string SourceNormalized { get; }
    public string? ProjectId { get; }
    public DateTimeOffset CreatedAt { get; }

    [ObservableProperty] private string _sourceLang;
    [ObservableProperty] private string _targetLang;
    [ObservableProperty] private string _sourceText;
    [ObservableProperty] private string _targetText;
    [ObservableProperty] private string _origin;
    [ObservableProperty] private long _usageCount;
    [ObservableProperty] private DateTimeOffset _updatedAt;
    [ObservableProperty] private string _libraryId;
    [ObservableProperty] private string? _libraryName;

    public LanguageOption SourceLanguageOption => LanguageCatalog.Resolve(SourceLang);
    public LanguageOption TargetLanguageOption => LanguageCatalog.Resolve(TargetLang);
    public string LanguagePairText => LanguageCatalog.FormatPairText(SourceLang, TargetLang);
    public string UsageCountText => Loc.F("Loc.Language.UsageCountFormat", UsageCount);
    public string UpdatedAtText => UpdatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public string OriginText => string.IsNullOrWhiteSpace(Origin) ? "manual" : Origin;
    public string LibraryNameDisplay => string.IsNullOrWhiteSpace(LibraryName) ? LibraryId : LibraryName;

    public TmEntryViewModel(TmEntryDto dto)
    {
        Id = dto.Id;
        SourceNormalized = dto.SourceNormalized;
        ProjectId = dto.ProjectId;
        CreatedAt = dto.CreatedAt;
        _sourceLang = dto.SourceLang;
        _targetLang = dto.TargetLang;
        _sourceText = dto.SourceText;
        _targetText = dto.TargetText;
        _origin = dto.Origin;
        _usageCount = dto.UsageCount;
        _updatedAt = dto.UpdatedAt;
        _libraryId = dto.LibraryId;
        _libraryName = dto.LibraryName;
    }

    partial void OnSourceLangChanged(string value)
    {
        OnPropertyChanged(nameof(SourceLanguageOption));
        OnPropertyChanged(nameof(LanguagePairText));
    }

    partial void OnTargetLangChanged(string value)
    {
        OnPropertyChanged(nameof(TargetLanguageOption));
        OnPropertyChanged(nameof(LanguagePairText));
    }
    partial void OnUsageCountChanged(long value) => OnPropertyChanged(nameof(UsageCountText));
    partial void OnUpdatedAtChanged(DateTimeOffset value) => OnPropertyChanged(nameof(UpdatedAtText));
    partial void OnOriginChanged(string value) => OnPropertyChanged(nameof(OriginText));
    partial void OnLibraryIdChanged(string value) => OnPropertyChanged(nameof(LibraryNameDisplay));
    partial void OnLibraryNameChanged(string? value) => OnPropertyChanged(nameof(LibraryNameDisplay));

    public TmEntryDto ToDto(string? projectId = null) => new(
        Id, SourceLang.Trim(), TargetLang.Trim(), SourceText, SourceNormalized,
        TargetText, Origin, projectId ?? ProjectId, UsageCount, CreatedAt, UpdatedAt, LibraryId, LibraryName);

    public void UpdateFrom(TmEntryDto dto)
    {
        SourceLang = dto.SourceLang;
        TargetLang = dto.TargetLang;
        SourceText = dto.SourceText;
        TargetText = dto.TargetText;
        Origin = dto.Origin;
        UsageCount = dto.UsageCount;
        UpdatedAt = dto.UpdatedAt;
        LibraryId = dto.LibraryId;
        LibraryName = dto.LibraryName;
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(LanguagePairText));
        OnPropertyChanged(nameof(UsageCountText));
    }
}
