using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class TbEntryViewModel : ViewModelBase
{
    public string Id { get; }
    public string SourceNormalized { get; }
    public string? ProjectId { get; }
    public DateTimeOffset CreatedAt { get; }

    [ObservableProperty] private string _sourceLang;
    [ObservableProperty] private string _targetLang;
    [ObservableProperty] private string _sourceTerm;
    [ObservableProperty] private string _targetTerm;
    [ObservableProperty] private string? _note;
    [ObservableProperty] private bool _caseSensitive;
    [ObservableProperty] private string? _domain;
    [ObservableProperty] private DateTimeOffset _updatedAt;
    [ObservableProperty] private string _libraryId;
    [ObservableProperty] private string? _libraryName;

    public LanguageOption SourceLanguageOption => LanguageCatalog.Resolve(SourceLang);
    public LanguageOption TargetLanguageOption => LanguageCatalog.Resolve(TargetLang);
    public string LanguagePairText => LanguageCatalog.FormatPairText(SourceLang, TargetLang);
    public bool HasDomain => !string.IsNullOrWhiteSpace(Domain);
    public string DomainText => string.IsNullOrWhiteSpace(Domain) ? Loc.T("Loc.TbManager.GeneralDomain") : Domain.Trim();
    public bool HasNote => !string.IsNullOrWhiteSpace(Note);
    public string NoteText => string.IsNullOrWhiteSpace(Note) ? Loc.T("Loc.TbManager.NoNote") : Note.Trim();
    public string NoteDisplay => Loc.F("Loc.TbPanel.NotePrefixFormat", NoteText);
    public string CaseSensitiveText => CaseSensitive ? Loc.T("Loc.TbPanel.CaseSensitiveBadge") : Loc.T("Loc.TbManager.IgnoreCase");
    public string ProjectScopeText => string.IsNullOrWhiteSpace(ProjectId) ? Loc.T("Loc.TbPanel.ScopeGlobal") : Loc.T("Loc.TbPanel.ScopeProject");
    public string LibraryNameDisplay => string.IsNullOrWhiteSpace(LibraryName) ? LibraryId : LibraryName;
    public string UpdatedAtText => UpdatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public string UpdatedAtDisplay => Loc.F("Loc.Common.UpdatedAtFormat", UpdatedAtText);

    public TbEntryViewModel(TbEntryDto dto)
    {
        Id = dto.Id;
        SourceNormalized = dto.SourceNormalized;
        ProjectId = dto.ProjectId;
        CreatedAt = dto.CreatedAt;
        _sourceLang = dto.SourceLang;
        _targetLang = dto.TargetLang;
        _sourceTerm = dto.SourceTerm;
        _targetTerm = dto.TargetTerm;
        _note = dto.Note;
        _caseSensitive = dto.CaseSensitive;
        _domain = dto.Domain;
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
    partial void OnDomainChanged(string? value)
    {
        OnPropertyChanged(nameof(HasDomain));
        OnPropertyChanged(nameof(DomainText));
    }
    partial void OnNoteChanged(string? value)
    {
        OnPropertyChanged(nameof(HasNote));
        OnPropertyChanged(nameof(NoteText));
        OnPropertyChanged(nameof(NoteDisplay));
    }
    partial void OnCaseSensitiveChanged(bool value) => OnPropertyChanged(nameof(CaseSensitiveText));
    partial void OnUpdatedAtChanged(DateTimeOffset value)
    {
        OnPropertyChanged(nameof(UpdatedAtText));
        OnPropertyChanged(nameof(UpdatedAtDisplay));
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(LanguagePairText));
        OnPropertyChanged(nameof(DomainText));
        OnPropertyChanged(nameof(NoteText));
        OnPropertyChanged(nameof(NoteDisplay));
        OnPropertyChanged(nameof(CaseSensitiveText));
        OnPropertyChanged(nameof(ProjectScopeText));
        OnPropertyChanged(nameof(UpdatedAtDisplay));
    }
    partial void OnLibraryIdChanged(string value) => OnPropertyChanged(nameof(LibraryNameDisplay));
    partial void OnLibraryNameChanged(string? value) => OnPropertyChanged(nameof(LibraryNameDisplay));

    public void UpdateFrom(TbEntryDto dto)
    {
        SourceLang = dto.SourceLang;
        TargetLang = dto.TargetLang;
        SourceTerm = dto.SourceTerm;
        TargetTerm = dto.TargetTerm;
        Note = dto.Note;
        CaseSensitive = dto.CaseSensitive;
        Domain = dto.Domain;
        UpdatedAt = dto.UpdatedAt;
        LibraryId = dto.LibraryId;
        LibraryName = dto.LibraryName;
    }
}
