namespace PawlyCAT.Core.Documents;

public sealed record DocumentDto(
    string Id, string ProjectId, string Name, string Format, string? SourcePath, string LineEnding,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int SegmentCount, int ConfirmedCount);

public sealed record OfficeImportOptions(bool IncludeHeadersFooters = true, bool IncludeNotesComments = true, bool IncludeHiddenSheets = true);
public sealed record MarkdownImportOptions(bool ExtractFrontmatter = false, bool PreserveInlineTags = true);
public sealed record HtmlImportOptions(bool ExtractTranslatableAttributes = true);
public sealed record CsvImportOptions(bool HasHeaderRow = true, string? SourceColumn = null, string? TargetColumn = null);
public sealed record LocalizationImportOptions(bool ProtectPlaceholders = true, bool ImportExistingTranslations = true);
public sealed record ImportDocumentInput(
    string ProjectId,
    string FilePath,
    OfficeImportOptions? OfficeOptions = null,
    MarkdownImportOptions? MarkdownOptions = null,
    HtmlImportOptions? HtmlOptions = null,
    CsvImportOptions? CsvOptions = null,
    LocalizationImportOptions? LocalizationOptions = null);
public sealed record ExportDocumentInput(string DocumentId, string OutputPath, bool AllowFormatLoss = false);
public sealed record ExportDocumentPreflightInput(string DocumentId);
public sealed record ExportDocumentPreflightResult(int FormatLossCount, int ProtectedContentRiskCount);
public sealed record ImportTxtDocumentInput(string ProjectId, string FilePath);
public sealed record ImportDocumentResult(DocumentDto Document, int SegmentCount);
public sealed record ListDocumentsInput(string ProjectId);
public sealed record DeleteDocumentInput(string DocumentId)
{
    internal DateTimeOffset? ExpectedUpdatedAt { get; init; }
}
public sealed record DeleteDocumentResult(string DocumentId);
public sealed record ExportTxtDocumentInput(string DocumentId, string OutputPath);
public sealed record ExportDocumentResult(string DocumentId, string OutputPath, int ExportedSegmentCount);

public sealed record DocumentImportedEvent(DocumentDto Document, int SegmentCount);
public sealed record DocumentDeletedEvent(string DocumentId, string ProjectId);
