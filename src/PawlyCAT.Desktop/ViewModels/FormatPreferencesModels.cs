using PawlyCAT.Core.Agent;
using PawlyCAT.Core.Documents;

namespace PawlyCAT.Desktop.ViewModels;

public enum DocumentFormatKind
{
    Txt = 0,
    Docx = 1,
    Xlsx = 2,
    Pptx = 3,
    Markdown = 4,
    Html = 5,
    Csv = 6,
    Rtf = 7,
    Json = 8,
    Yaml = 9,
    Po = 10,
    Xml = 11,
    KeyValue = 12,
    Srt = 13,
    Vtt = 14,
    Ass = 15,
    Xliff = 16,
    Odf = 17,
    Epub = 18,
    Idml = 19
}

public sealed class TxtFormatPreferences
{
    public bool UseMonospaceFont { get; set; }
    public bool ShowWhitespaceMarkers { get; set; }
    public bool TrimTrailingWhitespaceOnSave { get; set; }

    public TxtFormatPreferences Clone() => new()
    {
        UseMonospaceFont = UseMonospaceFont,
        ShowWhitespaceMarkers = ShowWhitespaceMarkers,
        TrimTrailingWhitespaceOnSave = TrimTrailingWhitespaceOnSave
    };

    public bool ValueEquals(TxtFormatPreferences? other) =>
        other is not null &&
        UseMonospaceFont == other.UseMonospaceFont &&
        ShowWhitespaceMarkers == other.ShowWhitespaceMarkers &&
        TrimTrailingWhitespaceOnSave == other.TrimTrailingWhitespaceOnSave;
}

public sealed class DocxFormatPreferences
{
    public bool ShowFormatTags { get; set; }
    public bool IncludeHeadersFooters { get; set; } = true;
    public bool IncludeNotesComments { get; set; } = true;

    public DocxFormatPreferences Clone() => new()
    {
        ShowFormatTags = ShowFormatTags,
        IncludeHeadersFooters = IncludeHeadersFooters,
        IncludeNotesComments = IncludeNotesComments
    };

    public bool ValueEquals(DocxFormatPreferences? other) =>
        other is not null &&
        ShowFormatTags == other.ShowFormatTags &&
        IncludeHeadersFooters == other.IncludeHeadersFooters &&
        IncludeNotesComments == other.IncludeNotesComments;
}

public sealed class XlsxFormatPreferences
{
    public bool ShowFormatTags { get; set; }
    public bool IncludeHiddenSheets { get; set; } = true;

    public XlsxFormatPreferences Clone() => new()
    {
        ShowFormatTags = ShowFormatTags,
        IncludeHiddenSheets = IncludeHiddenSheets
    };

    public bool ValueEquals(XlsxFormatPreferences? other) =>
        other is not null &&
        ShowFormatTags == other.ShowFormatTags &&
        IncludeHiddenSheets == other.IncludeHiddenSheets;
}

public sealed class PptxFormatPreferences
{
    public bool ShowFormatTags { get; set; }

    public PptxFormatPreferences Clone() => new()
    {
        ShowFormatTags = ShowFormatTags
    };

    public bool ValueEquals(PptxFormatPreferences? other) =>
        other is not null &&
        ShowFormatTags == other.ShowFormatTags;
}

public sealed class MarkdownFormatPreferences
{
    public bool ShowFormatTags { get; set; }
    public bool ExtractFrontmatter { get; set; }
    public bool PreserveInlineTags { get; set; } = true;

    public MarkdownFormatPreferences Clone() => new()
    {
        ShowFormatTags = ShowFormatTags,
        ExtractFrontmatter = ExtractFrontmatter,
        PreserveInlineTags = PreserveInlineTags
    };

    public bool ValueEquals(MarkdownFormatPreferences? other) =>
        other is not null &&
        ShowFormatTags == other.ShowFormatTags &&
        ExtractFrontmatter == other.ExtractFrontmatter &&
        PreserveInlineTags == other.PreserveInlineTags;
}

public sealed class HtmlFormatPreferences
{
    public bool ShowFormatTags { get; set; }
    public bool ExtractTranslatableAttributes { get; set; } = true;

    public HtmlFormatPreferences Clone() => new()
    {
        ShowFormatTags = ShowFormatTags,
        ExtractTranslatableAttributes = ExtractTranslatableAttributes
    };

    public bool ValueEquals(HtmlFormatPreferences? other) =>
        other is not null &&
        ShowFormatTags == other.ShowFormatTags &&
        ExtractTranslatableAttributes == other.ExtractTranslatableAttributes;
}

public sealed class CsvFormatPreferences
{
    public bool HasHeaderRow { get; set; } = true;

    public CsvFormatPreferences Clone() => new()
    {
        HasHeaderRow = HasHeaderRow
    };

    public bool ValueEquals(CsvFormatPreferences? other) =>
        other is not null &&
        HasHeaderRow == other.HasHeaderRow;
}

public sealed class TaggedFormatPreferences
{
    public bool ShowFormatTags { get; set; }

    public TaggedFormatPreferences Clone() => new()
    {
        ShowFormatTags = ShowFormatTags
    };

    public bool ValueEquals(TaggedFormatPreferences? other) =>
        other is not null &&
        ShowFormatTags == other.ShowFormatTags;
}

public sealed class LocalizationFormatPreferences
{
    public bool ShowFormatTags { get; set; }
    public bool ProtectPlaceholders { get; set; } = true;

    public LocalizationFormatPreferences Clone() => new()
    {
        ShowFormatTags = ShowFormatTags,
        ProtectPlaceholders = ProtectPlaceholders
    };

    public bool ValueEquals(LocalizationFormatPreferences? other) =>
        other is not null &&
        ShowFormatTags == other.ShowFormatTags &&
        ProtectPlaceholders == other.ProtectPlaceholders;
}

public sealed class BilingualLocalizationFormatPreferences
{
    public bool ShowFormatTags { get; set; }
    public bool ProtectPlaceholders { get; set; } = true;
    public bool ImportExistingTranslations { get; set; } = true;

    public BilingualLocalizationFormatPreferences Clone() => new()
    {
        ShowFormatTags = ShowFormatTags,
        ProtectPlaceholders = ProtectPlaceholders,
        ImportExistingTranslations = ImportExistingTranslations
    };

    public bool ValueEquals(BilingualLocalizationFormatPreferences? other) =>
        other is not null &&
        ShowFormatTags == other.ShowFormatTags &&
        ProtectPlaceholders == other.ProtectPlaceholders &&
        ImportExistingTranslations == other.ImportExistingTranslations;
}

public sealed class FormatPreferencesData
{
    private static readonly string[] AdditionalTaggedFormats =
    [
        "rtf", "json", "yaml", "po", "xml", "kv",
        "srt", "vtt", "ass", "xliff", "odt", "ods", "odp", "epub", "idml"
    ];

    public TxtFormatPreferences Txt { get; set; } = new();
    public DocxFormatPreferences Docx { get; set; } = new();
    public XlsxFormatPreferences Xlsx { get; set; } = new();
    public PptxFormatPreferences Pptx { get; set; } = new();
    public MarkdownFormatPreferences Markdown { get; set; } = new();
    public HtmlFormatPreferences Html { get; set; } = new();
    public CsvFormatPreferences Csv { get; set; } = new();
    public TaggedFormatPreferences Rtf { get; set; } = new();
    public LocalizationFormatPreferences Json { get; set; } = new();
    public LocalizationFormatPreferences Yaml { get; set; } = new();
    public BilingualLocalizationFormatPreferences Po { get; set; } = new();
    public LocalizationFormatPreferences Xml { get; set; } = new();
    public LocalizationFormatPreferences KeyValue { get; set; } = new();
    public TaggedFormatPreferences Srt { get; set; } = new();
    public TaggedFormatPreferences Vtt { get; set; } = new();
    public TaggedFormatPreferences Ass { get; set; } = new();
    public BilingualLocalizationFormatPreferences Xliff { get; set; } = new();
    public TaggedFormatPreferences Odf { get; set; } = new();
    public TaggedFormatPreferences Epub { get; set; } = new();
    public TaggedFormatPreferences Idml { get; set; } = new();

    public FormatPreferencesData Clone() => new()
    {
        Txt = (Txt ?? new TxtFormatPreferences()).Clone(),
        Docx = (Docx ?? new DocxFormatPreferences()).Clone(),
        Xlsx = (Xlsx ?? new XlsxFormatPreferences()).Clone(),
        Pptx = (Pptx ?? new PptxFormatPreferences()).Clone(),
        Markdown = (Markdown ?? new MarkdownFormatPreferences()).Clone(),
        Html = (Html ?? new HtmlFormatPreferences()).Clone(),
        Csv = (Csv ?? new CsvFormatPreferences()).Clone(),
        Rtf = (Rtf ?? new TaggedFormatPreferences()).Clone(),
        Json = (Json ?? new LocalizationFormatPreferences()).Clone(),
        Yaml = (Yaml ?? new LocalizationFormatPreferences()).Clone(),
        Po = (Po ?? new BilingualLocalizationFormatPreferences()).Clone(),
        Xml = (Xml ?? new LocalizationFormatPreferences()).Clone(),
        KeyValue = (KeyValue ?? new LocalizationFormatPreferences()).Clone(),
        Srt = (Srt ?? new TaggedFormatPreferences()).Clone(),
        Vtt = (Vtt ?? new TaggedFormatPreferences()).Clone(),
        Ass = (Ass ?? new TaggedFormatPreferences()).Clone(),
        Xliff = (Xliff ?? new BilingualLocalizationFormatPreferences()).Clone(),
        Odf = (Odf ?? new TaggedFormatPreferences()).Clone(),
        Epub = (Epub ?? new TaggedFormatPreferences()).Clone(),
        Idml = (Idml ?? new TaggedFormatPreferences()).Clone()
    };

    public static FormatPreferencesData Normalize(FormatPreferencesData? source) =>
        source is null ? new FormatPreferencesData() : source.Clone();

    public bool ValueEquals(FormatPreferencesData? other) =>
        other is not null &&
        (Txt ?? new()).ValueEquals(other.Txt ?? new()) &&
        (Docx ?? new()).ValueEquals(other.Docx ?? new()) &&
        (Xlsx ?? new()).ValueEquals(other.Xlsx ?? new()) &&
        (Pptx ?? new()).ValueEquals(other.Pptx ?? new()) &&
        (Markdown ?? new()).ValueEquals(other.Markdown ?? new()) &&
        (Html ?? new()).ValueEquals(other.Html ?? new()) &&
        (Csv ?? new()).ValueEquals(other.Csv ?? new()) &&
        (Rtf ?? new()).ValueEquals(other.Rtf ?? new()) &&
        (Json ?? new()).ValueEquals(other.Json ?? new()) &&
        (Yaml ?? new()).ValueEquals(other.Yaml ?? new()) &&
        (Po ?? new()).ValueEquals(other.Po ?? new()) &&
        (Xml ?? new()).ValueEquals(other.Xml ?? new()) &&
        (KeyValue ?? new()).ValueEquals(other.KeyValue ?? new()) &&
        (Srt ?? new()).ValueEquals(other.Srt ?? new()) &&
        (Vtt ?? new()).ValueEquals(other.Vtt ?? new()) &&
        (Ass ?? new()).ValueEquals(other.Ass ?? new()) &&
        (Xliff ?? new()).ValueEquals(other.Xliff ?? new()) &&
        (Odf ?? new()).ValueEquals(other.Odf ?? new()) &&
        (Epub ?? new()).ValueEquals(other.Epub ?? new()) &&
        (Idml ?? new()).ValueEquals(other.Idml ?? new());

    public bool GetShowFormatTags(string? format) =>
        DocumentCodecRegistry.NormalizeFormat(format) switch
        {
            "docx" => (Docx ?? new()).ShowFormatTags,
            "xlsx" => (Xlsx ?? new()).ShowFormatTags,
            "pptx" => (Pptx ?? new()).ShowFormatTags,
            "md" => (Markdown ?? new()).ShowFormatTags,
            "html" => (Html ?? new()).ShowFormatTags,
            "rtf" => (Rtf ?? new()).ShowFormatTags,
            "json" => (Json ?? new()).ShowFormatTags,
            "yaml" => (Yaml ?? new()).ShowFormatTags,
            "po" => (Po ?? new()).ShowFormatTags,
            "xml" => (Xml ?? new()).ShowFormatTags,
            "kv" => (KeyValue ?? new()).ShowFormatTags,
            "srt" => (Srt ?? new()).ShowFormatTags,
            "vtt" => (Vtt ?? new()).ShowFormatTags,
            "ass" => (Ass ?? new()).ShowFormatTags,
            "xliff" => (Xliff ?? new()).ShowFormatTags,
            "odt" or "ods" or "odp" => (Odf ?? new()).ShowFormatTags,
            "epub" => (Epub ?? new()).ShowFormatTags,
            "idml" => (Idml ?? new()).ShowFormatTags,
            _ => false
        };

    public AgentOfficeTagVisibility BuildAgentTagVisibility(Func<string, bool>? isVisibleOverride = null)
    {
        bool IsVisible(string canonical) =>
            isVisibleOverride is not null ? isVisibleOverride(canonical) : GetShowFormatTags(canonical);

        var hiddenMap = new Dictionary<string, bool>(AdditionalTaggedFormats.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var fmt in AdditionalTaggedFormats)
        {
            hiddenMap[fmt] = !IsVisible(fmt);
        }

        return new AgentOfficeTagVisibility(
            HideDocxTags: !IsVisible("docx"),
            HideXlsxTags: !IsVisible("xlsx"),
            HidePptxTags: !IsVisible("pptx"),
            HideMarkdownTags: !IsVisible("md"),
            HideHtmlTags: !IsVisible("html"),
            HiddenFormats: hiddenMap,
            DefaultHideOtherTaggedFormats: true);
    }

    public OfficeImportOptions BuildOfficeImportOptions() => new(
        IncludeHeadersFooters: (Docx ?? new()).IncludeHeadersFooters,
        IncludeNotesComments: (Docx ?? new()).IncludeNotesComments,
        IncludeHiddenSheets: (Xlsx ?? new()).IncludeHiddenSheets);

    public MarkdownImportOptions BuildMarkdownImportOptions() => new(
        ExtractFrontmatter: (Markdown ?? new()).ExtractFrontmatter,
        PreserveInlineTags: (Markdown ?? new()).PreserveInlineTags);

    public HtmlImportOptions BuildHtmlImportOptions() => new(
        ExtractTranslatableAttributes: (Html ?? new()).ExtractTranslatableAttributes);

    public CsvImportOptions BuildCsvImportOptions() => new(
        HasHeaderRow: (Csv ?? new()).HasHeaderRow);

    public LocalizationImportOptions BuildLocalizationImportOptions(string? filePathOrFormat)
    {
        var extOrFormat = string.IsNullOrWhiteSpace(filePathOrFormat)
            ? null
            : Path.GetExtension(filePathOrFormat);
        var normalized = DocumentCodecRegistry.NormalizeFormat(string.IsNullOrEmpty(extOrFormat) ? filePathOrFormat : extOrFormat);

        return normalized switch
        {
            "json" => new((Json ?? new()).ProtectPlaceholders, ImportExistingTranslations: true),
            "yaml" => new((Yaml ?? new()).ProtectPlaceholders, ImportExistingTranslations: true),
            "po" => new((Po ?? new()).ProtectPlaceholders, (Po ?? new()).ImportExistingTranslations),
            "xml" => new((Xml ?? new()).ProtectPlaceholders, ImportExistingTranslations: true),
            "kv" => new((KeyValue ?? new()).ProtectPlaceholders, ImportExistingTranslations: true),
            "xliff" => new((Xliff ?? new()).ProtectPlaceholders, (Xliff ?? new()).ImportExistingTranslations),
            _ => new(ProtectPlaceholders: true, ImportExistingTranslations: true)
        };
    }

    public static string ToFormatKey(DocumentFormatKind kind) => kind switch
    {
        DocumentFormatKind.Txt => "txt",
        DocumentFormatKind.Docx => "docx",
        DocumentFormatKind.Xlsx => "xlsx",
        DocumentFormatKind.Pptx => "pptx",
        DocumentFormatKind.Markdown => "md",
        DocumentFormatKind.Html => "html",
        DocumentFormatKind.Csv => "csv",
        DocumentFormatKind.Rtf => "rtf",
        DocumentFormatKind.Json => "json",
        DocumentFormatKind.Yaml => "yaml",
        DocumentFormatKind.Po => "po",
        DocumentFormatKind.Xml => "xml",
        DocumentFormatKind.KeyValue => "kv",
        DocumentFormatKind.Srt => "srt",
        DocumentFormatKind.Vtt => "vtt",
        DocumentFormatKind.Ass => "ass",
        DocumentFormatKind.Xliff => "xliff",
        DocumentFormatKind.Odf => "odf",
        DocumentFormatKind.Epub => "epub",
        DocumentFormatKind.Idml => "idml",
        _ => "txt"
    };

    public static bool IsOfficeFormat(string? format) =>
        DocumentCodecRegistry.SupportsInlineTags(format);
}
