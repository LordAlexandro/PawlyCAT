using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

internal static class FormatPreferenceCatalog
{
    public sealed record Metadata(string LocPrefix, string[] Aliases);

    public static Metadata Get(DocumentFormatKind kind) => kind switch
    {
        DocumentFormatKind.Txt => new("Loc.Settings.Formats.Txt", ["txt"]),
        DocumentFormatKind.Docx => new("Loc.Settings.Formats.Docx", ["docx", "word"]),
        DocumentFormatKind.Xlsx => new("Loc.Settings.Formats.Xlsx", ["xlsx", "excel"]),
        DocumentFormatKind.Pptx => new("Loc.Settings.Formats.Pptx", ["pptx", "powerpoint"]),
        DocumentFormatKind.Markdown => new("Loc.Settings.Formats.Markdown", ["md", "markdown"]),
        DocumentFormatKind.Html => new("Loc.Settings.Formats.Html", ["html", "htm", "xhtml"]),
        DocumentFormatKind.Csv => new("Loc.Settings.Formats.Csv", ["csv", "tsv"]),
        DocumentFormatKind.Rtf => new("Loc.Settings.Formats.Rtf", ["rtf"]),
        DocumentFormatKind.Json => new("Loc.Settings.Formats.Json", ["json", "arb"]),
        DocumentFormatKind.Yaml => new("Loc.Settings.Formats.Yaml", ["yaml", "yml"]),
        DocumentFormatKind.Po => new("Loc.Settings.Formats.Po", ["po", "pot", "gettext"]),
        DocumentFormatKind.Xml => new("Loc.Settings.Formats.Xml", ["xml", "resx", "android", "strings.xml"]),
        DocumentFormatKind.KeyValue => new("Loc.Settings.Formats.KeyValue", ["kv", "properties", "ini", "strings"]),
        DocumentFormatKind.Srt => new("Loc.Settings.Formats.Srt", ["srt"]),
        DocumentFormatKind.Vtt => new("Loc.Settings.Formats.Vtt", ["vtt", "webvtt"]),
        DocumentFormatKind.Ass => new("Loc.Settings.Formats.Ass", ["ass", "ssa"]),
        DocumentFormatKind.Xliff => new("Loc.Settings.Formats.Xliff", ["xliff", "xlf"]),
        DocumentFormatKind.Odf => new("Loc.Settings.Formats.Odf", ["odf", "odt", "ods", "odp"]),
        DocumentFormatKind.Epub => new("Loc.Settings.Formats.Epub", ["epub"]),
        DocumentFormatKind.Idml => new("Loc.Settings.Formats.Idml", ["idml", "indesign"]),
        _ => new("Loc.Settings.Formats.Txt", ["txt"])
    };
}

public sealed partial class FormatPreferenceListItemViewModel : ViewModelBase
{
    private readonly string[] _aliases;

    public DocumentFormatKind Kind { get; }
    public string FormatKey { get; }
    public string BadgeText { get; }
    public ICommand OpenCommand { get; }

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    public FormatPreferenceListItemViewModel(
        DocumentFormatKind kind,
        ICommand openCommand)
    {
        Kind = kind;
        FormatKey = FormatPreferencesData.ToFormatKey(kind);
        BadgeText = FormatKey.ToUpperInvariant();
        _aliases = FormatPreferenceCatalog.Get(kind).Aliases;
        OpenCommand = openCommand;
    }

    public void Refresh(FormatPreferencesData snapshot)
    {
        var meta = FormatPreferenceCatalog.Get(Kind);
        Title = Loc.T($"{meta.LocPrefix}.Title");
        Description = Loc.T($"{meta.LocPrefix}.Desc");

        SummaryText = Kind switch
        {
            DocumentFormatKind.Txt => BuildTxtSummary(snapshot.Txt),
            DocumentFormatKind.Docx => BuildDocxSummary(snapshot.Docx),
            DocumentFormatKind.Xlsx => BuildXlsxSummary(snapshot.Xlsx),
            DocumentFormatKind.Pptx => BuildTaggedSummary(snapshot.Pptx.ShowFormatTags),
            DocumentFormatKind.Markdown => BuildMarkdownSummary(snapshot.Markdown),
            DocumentFormatKind.Html => BuildHtmlSummary(snapshot.Html),
            DocumentFormatKind.Csv => snapshot.Csv.HasHeaderRow
                ? Loc.T("Loc.Settings.Formats.Csv.SummaryHeaderOn")
                : Loc.T("Loc.Settings.Formats.Csv.SummaryHeaderOff"),
            DocumentFormatKind.Json => BuildLocalizationSummary(snapshot.Json),
            DocumentFormatKind.Yaml => BuildLocalizationSummary(snapshot.Yaml),
            DocumentFormatKind.Xml => BuildLocalizationSummary(snapshot.Xml),
            DocumentFormatKind.KeyValue => BuildLocalizationSummary(snapshot.KeyValue),
            DocumentFormatKind.Po => BuildBilingualLocalizationSummary(snapshot.Po),
            DocumentFormatKind.Xliff => BuildBilingualLocalizationSummary(snapshot.Xliff),
            DocumentFormatKind.Rtf => BuildTaggedSummary(snapshot.Rtf.ShowFormatTags),
            DocumentFormatKind.Srt => BuildTaggedSummary(snapshot.Srt.ShowFormatTags),
            DocumentFormatKind.Vtt => BuildTaggedSummary(snapshot.Vtt.ShowFormatTags),
            DocumentFormatKind.Ass => BuildTaggedSummary(snapshot.Ass.ShowFormatTags),
            DocumentFormatKind.Odf => BuildTaggedSummary(snapshot.Odf.ShowFormatTags),
            DocumentFormatKind.Epub => BuildTaggedSummary(snapshot.Epub.ShowFormatTags),
            DocumentFormatKind.Idml => BuildTaggedSummary(snapshot.Idml.ShowFormatTags),
            _ => string.Empty
        };
    }

    public bool MatchesQuery(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        var trimmed = query.Trim();
        return BadgeText.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || FormatKey.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || _aliases.Any(alias => alias.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            || Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || Description.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || SummaryText.Contains(trimmed, StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildTaggedSummary(bool showTags) =>
        showTags
            ? Loc.T("Loc.Settings.Formats.Common.SummaryTagsShown")
            : Loc.T("Loc.Settings.Formats.Common.SummaryTagsHidden");

    private static string BuildTxtSummary(TxtFormatPreferences prefs)
    {
        var parts = new List<string>(3);
        if (prefs.UseMonospaceFont)
            parts.Add(Loc.T("Loc.Settings.Formats.Txt.SummaryMonospace"));
        if (prefs.ShowWhitespaceMarkers)
            parts.Add(Loc.T("Loc.Settings.Formats.Txt.SummaryWhitespace"));
        if (prefs.TrimTrailingWhitespaceOnSave)
            parts.Add(Loc.T("Loc.Settings.Formats.Txt.SummaryTrimTrailing"));

        return parts.Count == 0
            ? Loc.T("Loc.Settings.Formats.Txt.SummaryDefault")
            : string.Join(" · ", parts);
    }

    private static string BuildDocxSummary(DocxFormatPreferences prefs) =>
        string.Join(" · ",
            BuildTaggedSummary(prefs.ShowFormatTags),
            prefs.IncludeHeadersFooters
                ? Loc.T("Loc.Settings.Formats.Docx.SummaryHeadersOn")
                : Loc.T("Loc.Settings.Formats.Docx.SummaryHeadersOff"),
            prefs.IncludeNotesComments
                ? Loc.T("Loc.Settings.Formats.Docx.SummaryNotesOn")
                : Loc.T("Loc.Settings.Formats.Docx.SummaryNotesOff"));

    private static string BuildXlsxSummary(XlsxFormatPreferences prefs) =>
        string.Join(" · ",
            BuildTaggedSummary(prefs.ShowFormatTags),
            prefs.IncludeHiddenSheets
                ? Loc.T("Loc.Settings.Formats.Xlsx.SummaryHiddenSheetsOn")
                : Loc.T("Loc.Settings.Formats.Xlsx.SummaryHiddenSheetsOff"));

    private static string BuildMarkdownSummary(MarkdownFormatPreferences prefs) =>
        string.Join(" · ",
            BuildTaggedSummary(prefs.ShowFormatTags),
            prefs.PreserveInlineTags
                ? Loc.T("Loc.Settings.Formats.Markdown.SummaryInlineTagsOn")
                : Loc.T("Loc.Settings.Formats.Markdown.SummaryInlineTagsOff"),
            prefs.ExtractFrontmatter
                ? Loc.T("Loc.Settings.Formats.Markdown.SummaryFrontmatterOn")
                : Loc.T("Loc.Settings.Formats.Markdown.SummaryFrontmatterOff"));

    private static string BuildHtmlSummary(HtmlFormatPreferences prefs) =>
        string.Join(" · ",
            BuildTaggedSummary(prefs.ShowFormatTags),
            prefs.ExtractTranslatableAttributes
                ? Loc.T("Loc.Settings.Formats.Html.SummaryAttributesOn")
                : Loc.T("Loc.Settings.Formats.Html.SummaryAttributesOff"));

    private static string BuildLocalizationSummary(LocalizationFormatPreferences prefs) =>
        string.Join(" · ",
            BuildTaggedSummary(prefs.ShowFormatTags),
            prefs.ProtectPlaceholders
                ? Loc.T("Loc.Settings.Formats.Common.SummaryPlaceholdersOn")
                : Loc.T("Loc.Settings.Formats.Common.SummaryPlaceholdersOff"));

    private static string BuildBilingualLocalizationSummary(BilingualLocalizationFormatPreferences prefs) =>
        string.Join(" · ",
            BuildTaggedSummary(prefs.ShowFormatTags),
            prefs.ProtectPlaceholders
                ? Loc.T("Loc.Settings.Formats.Common.SummaryPlaceholdersOn")
                : Loc.T("Loc.Settings.Formats.Common.SummaryPlaceholdersOff"),
            prefs.ImportExistingTranslations
                ? Loc.T("Loc.Settings.Formats.Common.SummaryImportExistingOn")
                : Loc.T("Loc.Settings.Formats.Common.SummaryImportExistingOff"));
}

public sealed partial class FormatPreferenceModalViewModel : ViewModelBase
{
    private readonly Func<FormatPreferencesData> _getCurrentSnapshot;
    private readonly Action<FormatPreferencesData> _savePreferences;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTxt))]
    [NotifyPropertyChangedFor(nameof(IsDocx))]
    [NotifyPropertyChangedFor(nameof(IsXlsx))]
    [NotifyPropertyChangedFor(nameof(IsPptx))]
    [NotifyPropertyChangedFor(nameof(IsMarkdown))]
    [NotifyPropertyChangedFor(nameof(IsHtml))]
    [NotifyPropertyChangedFor(nameof(IsCsv))]
    [NotifyPropertyChangedFor(nameof(IsGenericConfigurable))]
    [NotifyPropertyChangedFor(nameof(ShowGenericTagsOption))]
    [NotifyPropertyChangedFor(nameof(ShowGenericPlaceholdersOption))]
    [NotifyPropertyChangedFor(nameof(ShowGenericImportExistingOption))]
    [NotifyPropertyChangedFor(nameof(ShowGenericImportScopeHint))]
    [NotifyPropertyChangedFor(nameof(ShowGenericWorkspaceToggleHint))]
    [NotifyPropertyChangedFor(nameof(FormatBadgeText))]
    [NotifyPropertyChangedFor(nameof(ModalTitle))]
    [NotifyPropertyChangedFor(nameof(ModalSubtitle))]
    private DocumentFormatKind _activeFormat = DocumentFormatKind.Txt;

    [ObservableProperty]
    private bool _isOpen;

    // TXT draft fields
    [ObservableProperty] private bool _draftTxtUseMonospaceFont;
    [ObservableProperty] private bool _draftTxtShowWhitespaceMarkers;
    [ObservableProperty] private bool _draftTxtTrimTrailingWhitespaceOnSave;

    // DOCX draft fields
    [ObservableProperty] private bool _draftDocxShowFormatTags;
    [ObservableProperty] private bool _draftDocxIncludeHeadersFooters = true;
    [ObservableProperty] private bool _draftDocxIncludeNotesComments = true;

    // XLSX draft fields
    [ObservableProperty] private bool _draftXlsxShowFormatTags;
    [ObservableProperty] private bool _draftXlsxIncludeHiddenSheets = true;

    // PPTX draft fields
    [ObservableProperty] private bool _draftPptxShowFormatTags;

    // Markdown draft fields
    [ObservableProperty] private bool _draftMarkdownShowFormatTags;
    [ObservableProperty] private bool _draftMarkdownExtractFrontmatter;
    [ObservableProperty] private bool _draftMarkdownPreserveInlineTags = true;

    // HTML draft fields
    [ObservableProperty] private bool _draftHtmlShowFormatTags;
    [ObservableProperty] private bool _draftHtmlExtractTranslatableAttributes = true;

    // Shared / generic draft fields for CSV, RTF, JSON, YAML, PO, XML, KV, Subtitles, XLIFF, ODF, EPUB, IDML
    [ObservableProperty] private bool _draftCsvHasHeaderRow = true;
    [ObservableProperty] private bool _draftGenericShowFormatTags;
    [ObservableProperty] private bool _draftGenericProtectPlaceholders = true;
    [ObservableProperty] private bool _draftGenericImportExistingTranslations = true;

    public bool IsTxt => ActiveFormat == DocumentFormatKind.Txt;
    public bool IsDocx => ActiveFormat == DocumentFormatKind.Docx;
    public bool IsXlsx => ActiveFormat == DocumentFormatKind.Xlsx;
    public bool IsPptx => ActiveFormat == DocumentFormatKind.Pptx;
    public bool IsMarkdown => ActiveFormat == DocumentFormatKind.Markdown;
    public bool IsHtml => ActiveFormat == DocumentFormatKind.Html;
    public bool IsCsv => ActiveFormat == DocumentFormatKind.Csv;

    public bool IsGenericConfigurable => ActiveFormat is not (
        DocumentFormatKind.Txt or
        DocumentFormatKind.Docx or
        DocumentFormatKind.Xlsx or
        DocumentFormatKind.Pptx or
        DocumentFormatKind.Markdown or
        DocumentFormatKind.Html);

    public bool ShowGenericTagsOption => ActiveFormat is
        DocumentFormatKind.Rtf or
        DocumentFormatKind.Json or
        DocumentFormatKind.Yaml or
        DocumentFormatKind.Po or
        DocumentFormatKind.Xml or
        DocumentFormatKind.KeyValue or
        DocumentFormatKind.Srt or
        DocumentFormatKind.Vtt or
        DocumentFormatKind.Ass or
        DocumentFormatKind.Xliff or
        DocumentFormatKind.Odf or
        DocumentFormatKind.Epub or
        DocumentFormatKind.Idml;

    public bool ShowGenericPlaceholdersOption => ActiveFormat is
        DocumentFormatKind.Json or
        DocumentFormatKind.Yaml or
        DocumentFormatKind.Po or
        DocumentFormatKind.Xml or
        DocumentFormatKind.KeyValue or
        DocumentFormatKind.Xliff;

    public bool ShowGenericImportExistingOption => ActiveFormat is
        DocumentFormatKind.Po or
        DocumentFormatKind.Xliff;

    public bool ShowGenericImportScopeHint =>
        IsCsv || ShowGenericPlaceholdersOption || ShowGenericImportExistingOption;

    public bool ShowGenericWorkspaceToggleHint =>
        ShowGenericTagsOption && !ShowGenericImportScopeHint;

    public string FormatBadgeText => FormatPreferencesData.ToFormatKey(ActiveFormat).ToUpperInvariant();

    public string ModalTitle => Loc.T($"{FormatPreferenceCatalog.Get(ActiveFormat).LocPrefix}.ModalTitle");

    public string ModalSubtitle => Loc.T($"{FormatPreferenceCatalog.Get(ActiveFormat).LocPrefix}.Desc");

    public FormatPreferenceModalViewModel(
        Func<FormatPreferencesData> getCurrentSnapshot,
        Action<FormatPreferencesData> savePreferences)
    {
        _getCurrentSnapshot = getCurrentSnapshot;
        _savePreferences = savePreferences;
    }

    public void OpenForFormat(DocumentFormatKind kind)
    {
        var snapshot = _getCurrentSnapshot();
        ActiveFormat = kind;

        DraftTxtUseMonospaceFont = snapshot.Txt.UseMonospaceFont;
        DraftTxtShowWhitespaceMarkers = snapshot.Txt.ShowWhitespaceMarkers;
        DraftTxtTrimTrailingWhitespaceOnSave = snapshot.Txt.TrimTrailingWhitespaceOnSave;

        DraftDocxShowFormatTags = snapshot.Docx.ShowFormatTags;
        DraftDocxIncludeHeadersFooters = snapshot.Docx.IncludeHeadersFooters;
        DraftDocxIncludeNotesComments = snapshot.Docx.IncludeNotesComments;

        DraftXlsxShowFormatTags = snapshot.Xlsx.ShowFormatTags;
        DraftXlsxIncludeHiddenSheets = snapshot.Xlsx.IncludeHiddenSheets;

        DraftPptxShowFormatTags = snapshot.Pptx.ShowFormatTags;

        DraftMarkdownShowFormatTags = snapshot.Markdown.ShowFormatTags;
        DraftMarkdownExtractFrontmatter = snapshot.Markdown.ExtractFrontmatter;
        DraftMarkdownPreserveInlineTags = snapshot.Markdown.PreserveInlineTags;

        DraftHtmlShowFormatTags = snapshot.Html.ShowFormatTags;
        DraftHtmlExtractTranslatableAttributes = snapshot.Html.ExtractTranslatableAttributes;

        DraftCsvHasHeaderRow = snapshot.Csv.HasHeaderRow;
        DraftGenericShowFormatTags = snapshot.GetShowFormatTags(FormatPreferencesData.ToFormatKey(kind) switch
        {
            "odf" => "odt",
            var key => key
        });

        DraftGenericProtectPlaceholders = kind switch
        {
            DocumentFormatKind.Json => snapshot.Json.ProtectPlaceholders,
            DocumentFormatKind.Yaml => snapshot.Yaml.ProtectPlaceholders,
            DocumentFormatKind.Po => snapshot.Po.ProtectPlaceholders,
            DocumentFormatKind.Xml => snapshot.Xml.ProtectPlaceholders,
            DocumentFormatKind.KeyValue => snapshot.KeyValue.ProtectPlaceholders,
            DocumentFormatKind.Xliff => snapshot.Xliff.ProtectPlaceholders,
            _ => true
        };

        DraftGenericImportExistingTranslations = kind switch
        {
            DocumentFormatKind.Po => snapshot.Po.ImportExistingTranslations,
            DocumentFormatKind.Xliff => snapshot.Xliff.ImportExistingTranslations,
            _ => true
        };

        IsOpen = true;
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(ModalTitle));
        OnPropertyChanged(nameof(ModalSubtitle));
    }

    [RelayCommand]
    public void Cancel()
    {
        IsOpen = false;
    }

    [RelayCommand]
    public void Save()
    {
        var next = _getCurrentSnapshot();
        switch (ActiveFormat)
        {
            case DocumentFormatKind.Txt:
                next.Txt.UseMonospaceFont = DraftTxtUseMonospaceFont;
                next.Txt.ShowWhitespaceMarkers = DraftTxtShowWhitespaceMarkers;
                next.Txt.TrimTrailingWhitespaceOnSave = DraftTxtTrimTrailingWhitespaceOnSave;
                break;

            case DocumentFormatKind.Docx:
                next.Docx.ShowFormatTags = DraftDocxShowFormatTags;
                next.Docx.IncludeHeadersFooters = DraftDocxIncludeHeadersFooters;
                next.Docx.IncludeNotesComments = DraftDocxIncludeNotesComments;
                break;

            case DocumentFormatKind.Xlsx:
                next.Xlsx.ShowFormatTags = DraftXlsxShowFormatTags;
                next.Xlsx.IncludeHiddenSheets = DraftXlsxIncludeHiddenSheets;
                break;

            case DocumentFormatKind.Pptx:
                next.Pptx.ShowFormatTags = DraftPptxShowFormatTags;
                break;

            case DocumentFormatKind.Markdown:
                next.Markdown.ShowFormatTags = DraftMarkdownShowFormatTags;
                next.Markdown.ExtractFrontmatter = DraftMarkdownExtractFrontmatter;
                next.Markdown.PreserveInlineTags = DraftMarkdownPreserveInlineTags;
                break;

            case DocumentFormatKind.Html:
                next.Html.ShowFormatTags = DraftHtmlShowFormatTags;
                next.Html.ExtractTranslatableAttributes = DraftHtmlExtractTranslatableAttributes;
                break;

            case DocumentFormatKind.Csv:
                next.Csv.HasHeaderRow = DraftCsvHasHeaderRow;
                break;

            case DocumentFormatKind.Rtf:
                next.Rtf.ShowFormatTags = DraftGenericShowFormatTags;
                break;

            case DocumentFormatKind.Json:
                next.Json.ShowFormatTags = DraftGenericShowFormatTags;
                next.Json.ProtectPlaceholders = DraftGenericProtectPlaceholders;
                break;

            case DocumentFormatKind.Yaml:
                next.Yaml.ShowFormatTags = DraftGenericShowFormatTags;
                next.Yaml.ProtectPlaceholders = DraftGenericProtectPlaceholders;
                break;

            case DocumentFormatKind.Po:
                next.Po.ShowFormatTags = DraftGenericShowFormatTags;
                next.Po.ProtectPlaceholders = DraftGenericProtectPlaceholders;
                next.Po.ImportExistingTranslations = DraftGenericImportExistingTranslations;
                break;

            case DocumentFormatKind.Xml:
                next.Xml.ShowFormatTags = DraftGenericShowFormatTags;
                next.Xml.ProtectPlaceholders = DraftGenericProtectPlaceholders;
                break;

            case DocumentFormatKind.KeyValue:
                next.KeyValue.ShowFormatTags = DraftGenericShowFormatTags;
                next.KeyValue.ProtectPlaceholders = DraftGenericProtectPlaceholders;
                break;

            case DocumentFormatKind.Srt:
                next.Srt.ShowFormatTags = DraftGenericShowFormatTags;
                break;

            case DocumentFormatKind.Vtt:
                next.Vtt.ShowFormatTags = DraftGenericShowFormatTags;
                break;

            case DocumentFormatKind.Ass:
                next.Ass.ShowFormatTags = DraftGenericShowFormatTags;
                break;

            case DocumentFormatKind.Xliff:
                next.Xliff.ShowFormatTags = DraftGenericShowFormatTags;
                next.Xliff.ProtectPlaceholders = DraftGenericProtectPlaceholders;
                next.Xliff.ImportExistingTranslations = DraftGenericImportExistingTranslations;
                break;

            case DocumentFormatKind.Odf:
                next.Odf.ShowFormatTags = DraftGenericShowFormatTags;
                break;

            case DocumentFormatKind.Epub:
                next.Epub.ShowFormatTags = DraftGenericShowFormatTags;
                break;

            case DocumentFormatKind.Idml:
                next.Idml.ShowFormatTags = DraftGenericShowFormatTags;
                break;
        }

        _savePreferences(next);
        IsOpen = false;
    }
}
