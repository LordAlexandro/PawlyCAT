namespace PawlyCAT.Core.TermBase;

public static class TbCommandNames
{
    public const string Match = "tb.match";
    public const string List = "tb.list";
    public const string Upsert = "tb.upsert";
    public const string Delete = "tb.delete";
    public const string LibraryList = "tb.library.list";
    public const string LibraryCreate = "tb.library.create";
    public const string LibraryUpdate = "tb.library.update";
    public const string LibraryDelete = "tb.library.delete";
    public const string LibraryExport = "tb.library.export";
    public const string LibraryImport = "tb.library.import";
}

public sealed record TbEntryDto(
    string Id,
    string SourceLang,
    string TargetLang,
    string SourceTerm,
    string SourceNormalized,
    string TargetTerm,
    string? Note,
    bool CaseSensitive,
    string? Domain,
    string? ProjectId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string LibraryId = "default-tb", string? LibraryName = null);

public sealed record TbTermSpanDto(int Start, int Length);
public sealed record TbMatchDto(TbEntryDto Entry, IReadOnlyList<TbTermSpanDto> Spans);
public sealed record MatchTbInput(string SourceText, string SourceLang, string TargetLang, int MaxResults = 50, string? ProjectId = null, IReadOnlyList<string>? LibraryIds = null);
public sealed record ListTbInput(string? SourceLang = null, string? TargetLang = null, string? Query = null, int Limit = 200, string? LibraryId = null);
public sealed record UpsertTbInput(string SourceLang, string TargetLang, string SourceTerm, string TargetTerm, string? Note = null, bool CaseSensitive = false, string? Domain = null, string? ProjectId = null, string? LibraryId = null);

public sealed record TbLibraryDto(string Id, string Name, string? SourceLang, string? TargetLang, string? Description, long EntryCount, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
public sealed record ListTbLibrariesInput(string? Query = null);
public sealed record CreateTbLibraryInput(string Name, string? SourceLang = null, string? TargetLang = null, string? Description = null);
public sealed record UpdateTbLibraryInput(string Id, string Name, string? SourceLang = null, string? TargetLang = null, string? Description = null);
public sealed record DeleteTbLibraryInput(string Id);
public sealed record DeleteTbLibraryResult(string Id);
public sealed record ExportTbLibraryInput(string LibraryId, string OutputPath);
public sealed record ExportTbLibraryResult(string LibraryId, string OutputPath, int EntryCount);
public sealed record ImportTbLibraryInput(string FilePath, string? NameOverride = null);
public sealed record ImportTbLibraryResult(TbLibraryDto Library, int ImportedCount);
public sealed record TbLibraryUpsertedEvent(TbLibraryDto Library);
public sealed record TbLibraryDeletedEvent(string Id);
public sealed record DeleteTbInput(string Id);
public sealed record DeleteTbResult(string Id);
public sealed record TbEntryUpsertedEvent(TbEntryDto Entry);
public sealed record TbEntryDeletedEvent(string Id);
