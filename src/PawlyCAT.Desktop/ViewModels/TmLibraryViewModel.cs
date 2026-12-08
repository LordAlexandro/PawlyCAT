using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using PawlyCAT.Core.TranslationMemory;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class TmLibraryViewModel : ViewModelBase
{
    public string Id { get; }
    public DateTimeOffset CreatedAt { get; }

    [ObservableProperty] private string _name;
    [ObservableProperty] private string? _sourceLang;
    [ObservableProperty] private string? _targetLang;
    [ObservableProperty] private string? _description;
    [ObservableProperty] private long _entryCount;
    [ObservableProperty] private DateTimeOffset _updatedAt;
    [ObservableProperty] private bool _isSelected;

    public LanguageOption SourceLanguageOption => LanguageCatalog.ResolveOptional(SourceLang);
    public LanguageOption TargetLanguageOption => LanguageCatalog.ResolveOptional(TargetLang);
    public string LanguagePairText => LanguageCatalog.FormatPairText(SourceLang, TargetLang);
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "M" : char.ToUpper(Name.Trim()[0], CultureInfo.CurrentCulture).ToString();
    public string EntryCountText => Loc.F("Loc.Common.EntryCountFormat", EntryCount);
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public string DescriptionOrPlaceholder => string.IsNullOrWhiteSpace(Description) ? Loc.T("Loc.TmManager.NoDescription") : Description.Trim();
    public string UpdatedAtText => UpdatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public string UpdatedAtDisplay => Loc.F("Loc.Common.UpdatedAtFormat", UpdatedAtText);

    public TmLibraryViewModel(TmLibraryDto dto)
    {
        Id = dto.Id;
        CreatedAt = dto.CreatedAt;
        _name = dto.Name;
        _sourceLang = dto.SourceLang;
        _targetLang = dto.TargetLang;
        _description = dto.Description;
        _entryCount = dto.EntryCount;
        _updatedAt = dto.UpdatedAt;
    }

    partial void OnSourceLangChanged(string? value)
    {
        OnPropertyChanged(nameof(SourceLanguageOption));
        OnPropertyChanged(nameof(LanguagePairText));
    }

    partial void OnTargetLangChanged(string? value)
    {
        OnPropertyChanged(nameof(TargetLanguageOption));
        OnPropertyChanged(nameof(LanguagePairText));
    }
    partial void OnEntryCountChanged(long value) => OnPropertyChanged(nameof(EntryCountText));
    partial void OnDescriptionChanged(string? value)
    {
        OnPropertyChanged(nameof(HasDescription));
        OnPropertyChanged(nameof(DescriptionOrPlaceholder));
    }
    partial void OnUpdatedAtChanged(DateTimeOffset value)
    {
        OnPropertyChanged(nameof(UpdatedAtText));
        OnPropertyChanged(nameof(UpdatedAtDisplay));
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(LanguagePairText));
        OnPropertyChanged(nameof(EntryCountText));
        OnPropertyChanged(nameof(DescriptionOrPlaceholder));
        OnPropertyChanged(nameof(UpdatedAtDisplay));
    }

    public void UpdateFrom(TmLibraryDto dto)
    {
        Name = dto.Name;
        SourceLang = dto.SourceLang;
        TargetLang = dto.TargetLang;
        Description = dto.Description;
        EntryCount = dto.EntryCount;
        UpdatedAt = dto.UpdatedAt;
    }

    public override string ToString() => $"{Name} ({LanguagePairText})";
}
