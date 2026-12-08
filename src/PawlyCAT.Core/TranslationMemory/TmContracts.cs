namespace PawlyCAT.Core.TranslationMemory;

public static class TmCommandNames
{
    public const string Search = "tm.search";
    public const string List = "tm.list";
    public const string Upsert = "tm.upsert";
    public const string Delete = "tm.delete";
    public const string LibraryList = "tm.library.list";
    public const string LibraryCreate = "tm.library.create";
    public const string LibraryUpdate = "tm.library.update";
    public const string LibraryDelete = "tm.library.delete";
    public const string LibraryExport = "tm.library.export";
    public const string LibraryImport = "tm.library.import";
}

public sealed record TmEntryDto(
    string Id, string SourceLang, string TargetLang, string SourceText, string SourceNormalized,
    string TargetText, string Origin, string? ProjectId, long UsageCount, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    string LibraryId = "default-tm", string? LibraryName = null);

public sealed record TmMatchDto(TmEntryDto Entry, int MatchPercent);
public sealed record SearchTmInput(string SourceText, string SourceLang, string TargetLang, int MinMatchPercent = 50, int MaxResults = 10, string? ProjectId = null, IReadOnlyList<string>? LibraryIds = null);
public sealed record ListTmInput(string? SourceLang = null, string? TargetLang = null, string? Query = null, int Limit = 100, string? LibraryId = null);
public sealed record UpsertTmInput(string SourceLang, string TargetLang, string SourceText, string TargetText, string? Origin = null, string? ProjectId = null, string? LibraryId = null);

public sealed record TmLibraryDto(string Id, string Name, string? SourceLang, string? TargetLang, string? Description, long EntryCount, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
public sealed record ListTmLibrariesInput(string? Query = null);
public sealed record CreateTmLibraryInput(string Name, string? SourceLang = null, string? TargetLang = null, string? Description = null);
public sealed record UpdateTmLibraryInput(string Id, string Name, string? SourceLang = null, string? TargetLang = null, string? Description = null);
public sealed record DeleteTmLibraryInput(string Id);
public sealed record DeleteTmLibraryResult(string Id);
public sealed record ExportTmLibraryInput(string LibraryId, string OutputPath);
public sealed record ExportTmLibraryResult(string LibraryId, string OutputPath, int EntryCount);
public sealed record ImportTmLibraryInput(string FilePath, string? NameOverride = null);
public sealed record ImportTmLibraryResult(TmLibraryDto Library, int ImportedCount);
public sealed record TmLibraryUpsertedEvent(TmLibraryDto Library);
public sealed record TmLibraryDeletedEvent(string Id);
public sealed record DeleteTmInput(string Id);
public sealed record DeleteTmResult(string Id);
public sealed record TmEntryUpsertedEvent(TmEntryDto Entry);
public sealed record TmEntryDeletedEvent(string Id);
