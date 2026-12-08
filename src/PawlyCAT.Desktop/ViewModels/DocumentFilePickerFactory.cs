using Avalonia.Platform.Storage;
using PawlyCAT.Core.Documents;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public static class DocumentFilePickerFactory
{
    public static IReadOnlyList<FilePickerFileType> BuildImportFileTypeFilters()
    {
        var filters = new List<FilePickerFileType>
        {
            new(Loc.T("Loc.Workspace.AllSupportedDocsFilter"))
            {
                Patterns = DocumentCodecRegistry.SupportedExtensions.Select(ext => $"*.{ext}").ToArray()
            },
            new($"{Loc.T("Loc.Workspace.FileType.OfficeGroup")} (*.docx, *.xlsx, *.pptx, *.odt, *.ods, *.odp)")
            {
                Patterns = ["*.docx", "*.xlsx", "*.pptx", "*.odt", "*.ods", "*.odp"]
            },
            new($"{Loc.T("Loc.Workspace.FileType.DocsWebGroup")} (*.txt, *.md, *.markdown, *.html, *.htm, *.xhtml, *.rtf, *.epub, *.idml)")
            {
                Patterns = ["*.txt", "*.md", "*.markdown", "*.html", "*.htm", "*.xhtml", "*.rtf", "*.epub", "*.idml"]
            },
            new($"{Loc.T("Loc.Workspace.FileType.LocalizationGroup")} (*.json, *.arb, *.yaml, *.yml, *.po, *.pot, *.xml, *.resx, *.properties, *.ini, *.strings, *.xlf, *.xliff, *.csv, *.tsv)")
            {
                Patterns = ["*.json", "*.arb", "*.yaml", "*.yml", "*.po", "*.pot", "*.xml", "*.resx", "*.properties", "*.ini", "*.strings", "*.xlf", "*.xliff", "*.csv", "*.tsv"]
            },
            new($"{Loc.T("Loc.Workspace.FileType.SubtitlesGroup")} (*.srt, *.vtt, *.ass, *.ssa)")
            {
                Patterns = ["*.srt", "*.vtt", "*.ass", "*.ssa"]
            }
        };
        return filters;
    }

    public static FilePickerFileType CreateDocumentFileType(string extension)
    {
        var normalized = DocumentCodecRegistry.NormalizeFormat(extension) ?? extension.ToLowerInvariant();
        var formatInfo = DocumentCodecRegistry.SupportedFormats
            .FirstOrDefault(f => string.Equals(f.CanonicalFormat, normalized, StringComparison.OrdinalIgnoreCase));
        var patterns = formatInfo?.Extensions.Select(ext => $"*.{ext}").ToArray() ?? [$"*.{normalized}"];
        var label = normalized switch
        {
            "docx" => Loc.T("Loc.Workspace.FileType.Word"),
            "xlsx" => Loc.T("Loc.Workspace.FileType.Excel"),
            "pptx" => Loc.T("Loc.Workspace.FileType.Pptx"),
            "md" => Loc.T("Loc.Workspace.FileType.Markdown"),
            "html" => Loc.T("Loc.Workspace.FileType.Html"),
            "csv" => Loc.T("Loc.Workspace.FileType.Csv"),
            "rtf" => Loc.T("Loc.Workspace.FileType.Rtf"),
            "json" => Loc.T("Loc.Workspace.FileType.Json"),
            "yaml" => Loc.T("Loc.Workspace.FileType.Yaml"),
            "po" => Loc.T("Loc.Workspace.FileType.Po"),
            "xml" => Loc.T("Loc.Workspace.FileType.Xml"),
            "kv" => Loc.T("Loc.Workspace.FileType.KeyValue"),
            "srt" => Loc.T("Loc.Workspace.FileType.Srt"),
            "vtt" => Loc.T("Loc.Workspace.FileType.Vtt"),
            "ass" => Loc.T("Loc.Workspace.FileType.Ass"),
            "xliff" => Loc.T("Loc.Workspace.FileType.Xliff"),
            "odt" => Loc.T("Loc.Workspace.FileType.Odt"),
            "ods" => Loc.T("Loc.Workspace.FileType.Ods"),
            "odp" => Loc.T("Loc.Workspace.FileType.Odp"),
            "epub" => Loc.T("Loc.Workspace.FileType.Epub"),
            "idml" => Loc.T("Loc.Workspace.FileType.Idml"),
            _ => Loc.T("Loc.Workspace.FileType.Text")
        };
        return new FilePickerFileType($"{label} ({string.Join(", ", patterns)})")
        {
            Patterns = patterns
        };
    }
}
