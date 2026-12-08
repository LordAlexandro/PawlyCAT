using Microsoft.Data.Sqlite;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Storage;

namespace PawlyCAT.Core.TermBase;

public sealed class TbStore
{
    private const string Columns = "id, source_lang, target_lang, source_term, source_normalized, target_term, note, case_sensitive, domain, project_id, created_at, updated_at, library_id";
    private readonly TbDatabase _database;
    private readonly PawlyCATDatabase? _projects;
    public string DatabasePath => _database.FilePath;
    internal TbStore(TbStore store, PawlyCATDatabase projects)
    {
        _database = store._database;
        _projects = projects;
    }

    public TbStore(string databasePath) => _database = new TbDatabase(databasePath);

    public async Task<TbEntryDto> UpsertAsync(UpsertTbInput input, CancellationToken token = default)
    {
        using var connection = await _database.OpenAsync(token).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        if (input.LibraryId is null) LibrarySchema.EnsureDefault(connection, transaction, "tb", "main");
        var libraryId = input.LibraryId ?? "default-tb";
        var libraryName = await LibraryStore.EnsureLibrary(connection, transaction, "tb_libraries", libraryId, token).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            UPDATE tb_libraries SET updated_at = $now WHERE id = $library;
            INSERT INTO tb_entries ({Columns})
            VALUES ($id, $sourceLang, $targetLang, $source, $normalized, $target, $note, $caseSensitive, $domain, $project, $now, $now, $library)
            ON CONFLICT(library_id, source_lang, target_lang, source_normalized) DO UPDATE SET
                source_term = excluded.source_term, target_term = excluded.target_term,
                note = excluded.note, case_sensitive = excluded.case_sensitive,
                domain = excluded.domain, project_id = excluded.project_id, updated_at = excluded.updated_at
            RETURNING {Columns};
            """;
        command.Parameters.AddWithValue("$library", libraryId);
        command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
        command.Parameters.AddWithValue("$sourceLang", Language(input.SourceLang));
        command.Parameters.AddWithValue("$targetLang", Language(input.TargetLang));
        command.Parameters.AddWithValue("$source", input.SourceTerm.Trim());
        command.Parameters.AddWithValue("$normalized", TbMatcher.Normalize(input.SourceTerm));
        command.Parameters.AddWithValue("$target", input.TargetTerm);
        command.Parameters.AddWithValue("$note", (object?)input.Note ?? DBNull.Value);
        command.Parameters.AddWithValue("$caseSensitive", input.CaseSensitive ? 1 : 0);
        command.Parameters.AddWithValue("$domain", Optional(input.Domain));
        command.Parameters.AddWithValue("$project", Optional(input.ProjectId));
        command.Parameters.AddWithValue("$now", PawlyCATDatabase.Timestamp());
        TbEntryDto entry;
        using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
        {
            await reader.ReadAsync(token).ConfigureAwait(false);
            entry = Read(reader) with { LibraryName = libraryName };
        }
        token.ThrowIfCancellationRequested();
        transaction.Commit();
        return entry;
    }

    public async Task<IReadOnlyList<TbEntryDto>> ListAsync(ListTbInput input, CancellationToken token = default)
    {
        using var connection = await _database.OpenAsync(token).ConfigureAwait(false);
        using var command = PairQuery(connection, input.SourceLang, input.TargetLang);
        LibraryScope.Apply(command, "tb", null, input.LibraryId is null ? null : [input.LibraryId]);
        command.CommandText += " ORDER BY updated_at DESC, id ASC;";
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var entries = new List<TbEntryDto>();
        var query = input.Query?.Trim();
        while (entries.Count < input.Limit && await reader.ReadAsync(token).ConfigureAwait(false))
        {
            var entry = Read(reader);
            if (string.IsNullOrEmpty(query) || entry.SourceTerm.Contains(query, StringComparison.OrdinalIgnoreCase)
                || entry.TargetTerm.Contains(query, StringComparison.OrdinalIgnoreCase))
                entries.Add(entry);
        }
        return entries;
    }

    public async Task<IReadOnlyList<TbMatchDto>> MatchAsync(MatchTbInput input, CancellationToken token = default)
    {
        using var connection = _projects is null
            ? await _database.OpenAsync(token).ConfigureAwait(false)
            : await _projects.OpenAsync(token).ConfigureAwait(false);
        using var command = PairQuery(connection, input.SourceLang, input.TargetLang, _projects is null ? "main" : "tb");
        LibraryScope.Apply(command, "tb", input.ProjectId, input.LibraryIds, _projects is not null);
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var entries = new List<TbEntryDto>();
        while (await reader.ReadAsync(token).ConfigureAwait(false)) entries.Add(Read(reader));
        return TbMatcher.Match(input.SourceText, entries, input.MaxResults, token);
    }

    public async Task DeleteAsync(string id, CancellationToken token = default)
    {
        using var connection = await _database.OpenAsync(token).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM tb_entries WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 0)
            throw new CommandException("tb_entry_not_found", $"TB entry '{id}' was not found.");
    }

    private static SqliteCommand PairQuery(SqliteConnection connection, string? source, string? target, string schema = "main")
    {
        var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns}, (SELECT name FROM {schema}.tb_libraries l WHERE l.id = tb_entries.library_id) FROM {schema}.tb_entries WHERE 1 = 1";
        // Omit absent predicates so the pair index can serve exact-pair matching.
        if (source is not null)
        {
            command.CommandText += " AND source_lang = $source";
            command.Parameters.AddWithValue("$source", Language(source));
        }
        if (target is not null)
        {
            command.CommandText += " AND target_lang = $target";
            command.Parameters.AddWithValue("$target", Language(target));
        }
        return command;
    }

    private static string Language(string value) => value.Trim().ToLowerInvariant();
    private static object Optional(string? value) => string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();
    private static TbEntryDto Read(SqliteDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
        reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetBoolean(7),
        reader.IsDBNull(8) ? null : reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetString(9),
        PawlyCATDatabase.ParseTimestamp(reader.GetString(10)), PawlyCATDatabase.ParseTimestamp(reader.GetString(11)),
        reader.GetString(12), reader.FieldCount > 13 && !reader.IsDBNull(13) ? reader.GetString(13) : null);
}
