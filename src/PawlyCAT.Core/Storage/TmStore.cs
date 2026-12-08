using Microsoft.Data.Sqlite;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.TranslationMemory;

namespace PawlyCAT.Core.Storage;

internal sealed class TmStore(PawlyCATDatabase database)
{
    private const string Columns = "id, source_lang, target_lang, source_text, source_normalized, target_text, origin, project_id, usage_count, created_at, updated_at, library_id";
    internal static string Language(string value) => value.Trim().ToLowerInvariant();

    public async Task<TmEntryDto> UpsertAsync(UpsertTmInput input, CancellationToken token)
    {
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        var entry = await UpsertAsync(connection, transaction, input, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        transaction.Commit();
        return entry;
    }

    internal static async Task<TmEntryDto> UpsertAsync(SqliteConnection connection, SqliteTransaction? transaction,
        UpsertTmInput input, CancellationToken token)
    {
        if (input.LibraryId is null && transaction is not null)
            LibrarySchema.EnsureDefault(connection, transaction, "tm", "tm");
        var libraryId = input.LibraryId ?? "default-tm";
        var libraryName = await LibraryStore.EnsureLibrary(connection, transaction, "tm.tm_libraries", libraryId, token).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            UPDATE tm.tm_libraries SET updated_at = $now WHERE id = $library;
            INSERT INTO tm.tm_entries ({Columns})
            VALUES ($id, $sourceLang, $targetLang, $source, $normalized, $target, $origin, $project, 1, $now, $now, $library)
            ON CONFLICT(library_id, source_lang, target_lang, source_normalized) DO UPDATE SET
                source_text = excluded.source_text, target_text = excluded.target_text,
                origin = excluded.origin, project_id = excluded.project_id,
                usage_count = tm_entries.usage_count + 1, updated_at = excluded.updated_at
            RETURNING {Columns};
            """;
        command.Parameters.AddWithValue("$library", libraryId);
        command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
        command.Parameters.AddWithValue("$sourceLang", Language(input.SourceLang));
        command.Parameters.AddWithValue("$targetLang", Language(input.TargetLang));
        command.Parameters.AddWithValue("$source", input.SourceText);
        command.Parameters.AddWithValue("$normalized", TmMatcher.Normalize(input.SourceText));
        command.Parameters.AddWithValue("$target", input.TargetText);
        command.Parameters.AddWithValue("$origin", string.IsNullOrWhiteSpace(input.Origin) ? "manual" : input.Origin.Trim());
        command.Parameters.AddWithValue("$project", string.IsNullOrWhiteSpace(input.ProjectId) ? DBNull.Value : input.ProjectId.Trim());
        command.Parameters.AddWithValue("$now", PawlyCATDatabase.Timestamp());
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        await reader.ReadAsync(token).ConfigureAwait(false);
        return Read(reader) with { LibraryName = libraryName };
    }

    public async Task<IReadOnlyList<TmEntryDto>> ListAsync(ListTmInput input, CancellationToken token)
    {
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var command = PairQuery(connection, input.SourceLang, input.TargetLang);
        LibraryScope.Apply(command, "tm", null, input.LibraryId is null ? null : [input.LibraryId]);
        command.CommandText += " ORDER BY updated_at DESC, usage_count DESC, id ASC;";
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var entries = new List<TmEntryDto>();
        var query = input.Query?.Trim();
        while (entries.Count < input.Limit && await reader.ReadAsync(token).ConfigureAwait(false))
        {
            var entry = Read(reader);
            if (string.IsNullOrEmpty(query) || entry.SourceText.Contains(query, StringComparison.OrdinalIgnoreCase)
                || entry.TargetText.Contains(query, StringComparison.OrdinalIgnoreCase)
                || TmMatcher.PlainText(entry.SourceText).Contains(query, StringComparison.OrdinalIgnoreCase)
                || TmMatcher.PlainText(entry.TargetText).Contains(query, StringComparison.OrdinalIgnoreCase))
                entries.Add(entry);
        }
        return entries;
    }

    public async Task<IReadOnlyList<TmMatchDto>> SearchAsync(SearchTmInput input, CancellationToken token)
    {
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        var priorities = await LibraryScope.Priorities(connection, "tm", input.LibraryIds is null ? input.ProjectId : null, token).ConfigureAwait(false);
        using var command = PairQuery(connection, input.SourceLang, input.TargetLang);
        LibraryScope.Apply(command, "tm", input.ProjectId, input.LibraryIds);
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var matches = new List<TmMatchDto>();
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            var entry = Read(reader);
            var score = TmMatcher.MatchPercent(input.SourceText, entry.SourceText, token);
            if (score >= input.MinMatchPercent) matches.Add(new(entry, score));
        }
        return matches.OrderByDescending(match => match.MatchPercent)
            .ThenByDescending(match => string.Equals(match.Entry.SourceText, input.SourceText, StringComparison.Ordinal))
            .ThenBy(match => priorities.GetValueOrDefault(match.Entry.LibraryId))
            .ThenByDescending(match => match.Entry.UsageCount)
            .ThenByDescending(match => match.Entry.UpdatedAt).ThenBy(match => match.Entry.Id, StringComparer.Ordinal)
            .Take(input.MaxResults).ToArray();
    }

    public async Task DeleteAsync(string id, CancellationToken token)
    {
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM tm.tm_entries WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 0)
            throw new CommandException("tm_entry_not_found", $"TM entry '{id}' was not found.");
    }

    private static SqliteCommand PairQuery(SqliteConnection connection, string? source, string? target)
    {
        var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns}, (SELECT name FROM tm.tm_libraries l WHERE l.id = tm_entries.library_id) FROM tm.tm_entries WHERE ($source IS NULL OR source_lang = $source) AND ($target IS NULL OR target_lang = $target)";
        command.Parameters.AddWithValue("$source", source is null ? DBNull.Value : Language(source));
        command.Parameters.AddWithValue("$target", target is null ? DBNull.Value : Language(target));
        return command;
    }

    private static TmEntryDto Read(SqliteDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
        reader.GetString(5), reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7), reader.GetInt64(8),
        PawlyCATDatabase.ParseTimestamp(reader.GetString(9)), PawlyCATDatabase.ParseTimestamp(reader.GetString(10)),
        reader.GetString(11), reader.FieldCount > 12 && !reader.IsDBNull(12) ? reader.GetString(12) : null);
}
