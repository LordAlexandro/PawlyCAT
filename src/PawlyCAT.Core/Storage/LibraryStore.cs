using System.Text.Json;
using Microsoft.Data.Sqlite;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Core.TranslationMemory;

namespace PawlyCAT.Core.Storage;

internal sealed record LibraryInfo(string Id, string Name, string? SourceLang, string? TargetLang,
    string? Description, long EntryCount, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    internal TmLibraryDto Tm() => new(Id, Name, SourceLang, TargetLang, Description, EntryCount, CreatedAt, UpdatedAt);
    internal TbLibraryDto Tb() => new(Id, Name, SourceLang, TargetLang, Description, EntryCount, CreatedAt, UpdatedAt);
}

internal sealed class LibraryStore(PawlyCATDatabase database, string kind)
{
    private string Libraries => $"{kind}.{kind}_libraries";
    private string Entries => $"{kind}.{kind}_entries";
    private static readonly JsonSerializerOptions Json = CommandJson.CreateOptions();
    private sealed record Package(int Version, string Kind, LibraryInfo Library, JsonElement[] Entries);

    internal async Task<IReadOnlyList<LibraryInfo>> ListAsync(string? query, CancellationToken token)
    {
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        return await ReadLibraries(connection, null, null, query, token).ConfigureAwait(false);
    }

    private async Task<List<LibraryInfo>> ReadLibraries(SqliteConnection connection, SqliteTransaction? transaction,
        string? id, string? query, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT l.id, l.name, l.source_lang, l.target_lang, l.description,
                (SELECT COUNT(*) FROM {Entries} e WHERE e.library_id = l.id), l.created_at, l.updated_at
            FROM {Libraries} l WHERE ($id IS NULL OR l.id = $id) ORDER BY l.name, l.id;
            """;
        command.Parameters.AddWithValue("$id", (object?)id ?? DBNull.Value);
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var result = new List<LibraryInfo>();
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            var item = new LibraryInfo(reader.GetString(0), reader.GetString(1), Nullable(reader, 2), Nullable(reader, 3),
                Nullable(reader, 4), reader.GetInt64(5), PawlyCATDatabase.ParseTimestamp(reader.GetString(6)),
                PawlyCATDatabase.ParseTimestamp(reader.GetString(7)));
            if (string.IsNullOrWhiteSpace(query) || item.Name.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)
                || (item.Description?.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) ?? false)) result.Add(item);
        }
        return result;
    }

    internal async Task<LibraryInfo> SaveAsync(string? id, string name, string? source, string? target, string? description, CancellationToken token)
    {
        Require(name, "Name");
        if (id is not null) Require(id, "Id");
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        var create = id is null;
        id ??= Guid.NewGuid().ToString("D");
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = create
            ? $"INSERT INTO {Libraries} (id, name, source_lang, target_lang, description, created_at, updated_at) VALUES ($id, $name, $source, $target, $description, $now, $now);"
            : $"UPDATE {Libraries} SET name = $name, source_lang = $source, target_lang = $target, description = $description, updated_at = $now WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", name.Trim());
        command.Parameters.AddWithValue("$source", Optional(source?.ToLowerInvariant()));
        command.Parameters.AddWithValue("$target", Optional(target?.ToLowerInvariant()));
        command.Parameters.AddWithValue("$description", Optional(description));
        command.Parameters.AddWithValue("$now", PawlyCATDatabase.Timestamp());
        if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 0) throw Missing(id);
        var library = (await ReadLibraries(connection, transaction, id, null, token).ConfigureAwait(false)).Single();
        transaction.Commit();
        return library;
    }

    internal async Task DeleteAsync(string id, CancellationToken token)
    {
        Require(id, "Id");
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // The last package is retained; an additional package permits deleting even the default.
        command.CommandText = $"SELECT COUNT(*) FROM {Libraries} WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        if (Convert.ToInt64(await command.ExecuteScalarAsync(token).ConfigureAwait(false)) == 0) throw Missing(id);
        command.CommandText = $"SELECT COUNT(*) FROM {Libraries};";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(token).ConfigureAwait(false)) == 1)
            throw new CommandException("validation_error", "At least one library must remain.");
        command.CommandText = $"DELETE FROM {Entries} WHERE library_id = $id; DELETE FROM project_{kind}_mounts WHERE library_id = $id; DELETE FROM {Libraries} WHERE id = $id;";
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        transaction.Commit();
    }

    internal async Task<(string Path, int Count)> ExportAsync(string id, string outputPath, CancellationToken token)
    {
        Require(id, "LibraryId");
        var path = PackagePath(outputPath);
        Package package;
        using (var connection = await database.OpenAsync(token).ConfigureAwait(false))
        using (var transaction = connection.BeginTransaction(deferred: true))
        {
            var library = (await ReadLibraries(connection, transaction, id, null, token).ConfigureAwait(false)).SingleOrDefault() ?? throw Missing(id);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"SELECT * FROM {Entries} WHERE library_id = $id ORDER BY id;";
            command.Parameters.AddWithValue("$id", id);
            var entries = new List<JsonElement>();
            using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    var fields = new Dictionary<string, object?>();
                    for (var i = 0; i < reader.FieldCount; i++)
                    {
                        var property = string.Concat(reader.GetName(i).Split('_').Select((part, index) => index == 0 ? part : char.ToUpperInvariant(part[0]) + part[1..]));
                        fields[property] = reader.IsDBNull(i) ? null : property == "caseSensitive" ? reader.GetBoolean(i) : reader.GetValue(i);
                    }
                    entries.Add(JsonSerializer.SerializeToElement(fields, Json));
                }
            }
            package = new(1, kind, library, entries.ToArray());
            transaction.Commit();
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Atomic replacement prevents cancellation from leaving a truncated package.
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(package, Json), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return (path, package.Entries.Length);
    }

    internal async Task<(LibraryInfo Library, int Count)> ImportAsync(string filePath, string? nameOverride, CancellationToken token)
    {
        var path = PackagePath(filePath);
        Package package;
        try
        {
            package = JsonSerializer.Deserialize<Package>(await File.ReadAllTextAsync(path, token).ConfigureAwait(false), Json)
                ?? throw Invalid("The package is empty.");
        }
        catch (JsonException) { throw Invalid("The package is not valid JSON."); }
        if (package.Version != 1 || package.Kind != kind || package.Library is null || package.Entries is null)
            throw Invalid("Unsupported library package kind or version.");
        if (string.IsNullOrWhiteSpace(package.Library.Id) || string.IsNullOrWhiteSpace(package.Library.Name)
            || package.Library.CreatedAt == default || package.Library.UpdatedAt == default)
            throw Invalid("Library identity, name and timestamps are required.");
        var name = nameOverride ?? package.Library.Name;
        Require(name, "Name");
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        var id = package.Library.Id;
        if ((await ReadLibraries(connection, transaction, id, null, token).ConfigureAwait(false)).Count != 0) id = Guid.NewGuid().ToString("D");
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"INSERT INTO {Libraries} (id, name, source_lang, target_lang, description, created_at, updated_at) VALUES ($id, $name, $source, $target, $description, $created, $updated);";
        insert.Parameters.AddWithValue("$id", id);
        insert.Parameters.AddWithValue("$name", name.Trim());
        insert.Parameters.AddWithValue("$source", Optional(package.Library.SourceLang));
        insert.Parameters.AddWithValue("$target", Optional(package.Library.TargetLang));
        insert.Parameters.AddWithValue("$description", Optional(package.Library.Description));
        insert.Parameters.AddWithValue("$created", package.Library.CreatedAt.ToString("O"));
        insert.Parameters.AddWithValue("$updated", package.Library.UpdatedAt.ToString("O"));
        await insert.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        foreach (var entry in package.Entries)
        {
            token.ThrowIfCancellationRequested();
            await ImportEntry(connection, transaction, id, entry, token).ConfigureAwait(false);
        }
        var library = (await ReadLibraries(connection, transaction, id, null, token).ConfigureAwait(false)).Single();
        token.ThrowIfCancellationRequested();
        transaction.Commit();
        return (library, package.Entries.Length);
    }

    private async Task ImportEntry(SqliteConnection connection, SqliteTransaction transaction, string libraryId, JsonElement entry, CancellationToken token)
    {
        if (entry.ValueKind != JsonValueKind.Object) throw Invalid("Each entry must be an object.");
        string? Text(string key, bool required = false)
        {
            var value = entry.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
            if (required && string.IsNullOrWhiteSpace(value)) throw Invalid($"Entry.{key} must not be empty.");
            return value;
        }
        var source = Text(kind == "tm" ? "sourceText" : "sourceTerm", true)!;
        var target = Text(kind == "tm" ? "targetText" : "targetTerm");
        if (kind == "tm" ? string.IsNullOrEmpty(target) : string.IsNullOrWhiteSpace(target))
            throw Invalid("Entry translation must not be empty.");
        var sourceLang = Text("sourceLang", true)!.Trim().ToLowerInvariant();
        var targetLang = Text("targetLang", true)!.Trim().ToLowerInvariant();
        if (!DateTimeOffset.TryParse(Text("createdAt"), out var created) || !DateTimeOffset.TryParse(Text("updatedAt"), out var updated))
            throw Invalid("Entry timestamps are invalid.");
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var columns = kind == "tm" ? "source_text, target_text, origin, usage_count" : "source_term, target_term, note, case_sensitive, domain";
        var parameters = kind == "tm" ? "$source, $target, $origin, $usage" : "$source, $target, $note, $case, $domain";
        command.CommandText = $"INSERT INTO {Entries} (id, library_id, source_lang, target_lang, source_normalized, project_id, created_at, updated_at, {columns}) VALUES ($id, $library, $sl, $tl, $normalized, $project, $created, $updated, {parameters});";
        command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
        command.Parameters.AddWithValue("$library", libraryId);
        command.Parameters.AddWithValue("$sl", sourceLang);
        command.Parameters.AddWithValue("$tl", targetLang);
        command.Parameters.AddWithValue("$normalized", kind == "tm" ? TmMatcher.Normalize(source) : TbMatcher.Normalize(source));
        command.Parameters.AddWithValue("$source", source);
        command.Parameters.AddWithValue("$target", target);
        command.Parameters.AddWithValue("$project", (object?)Text("projectId") ?? DBNull.Value);
        command.Parameters.AddWithValue("$created", created.ToString("O"));
        command.Parameters.AddWithValue("$updated", updated.ToString("O"));
        if (kind == "tm")
        {
            if (!entry.TryGetProperty("usageCount", out var usage) || usage.ValueKind != JsonValueKind.Number
                || !usage.TryGetInt64(out var count) || count < 1)
                throw Invalid("Entry.usageCount must be positive.");
            command.Parameters.AddWithValue("$usage", count);
            command.Parameters.AddWithValue("$origin", Text("origin", true)!);
        }
        else
        {
            if (!entry.TryGetProperty("caseSensitive", out var value)
                || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw Invalid("Entry.caseSensitive must be a boolean.");
            var sensitive = value.GetBoolean();
            command.Parameters.AddWithValue("$note", (object?)Text("note") ?? DBNull.Value);
            command.Parameters.AddWithValue("$case", sensitive ? 1 : 0);
            command.Parameters.AddWithValue("$domain", (object?)Text("domain") ?? DBNull.Value);
        }
        try { await command.ExecuteNonQueryAsync(token).ConfigureAwait(false); }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        { throw Invalid("The package contains conflicting or invalid entries."); }
    }

    private string PackagePath(string value)
    {
        Require(value, "Path");
        string path;
        try { path = Path.GetFullPath(value); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new CommandException("validation_error", "Invalid package path."); }
        if (!path.EndsWith($".pawly{kind}.json", StringComparison.OrdinalIgnoreCase))
            throw new CommandException("validation_error", $"Expected a .pawly{kind}.json file.");
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (new[] { database.FilePath, database.TmFilePath, database.TbFilePath }.Any(file =>
            new[] { file, file + "-wal", file + "-shm", file + "-journal" }.Any(p => string.Equals(p, path, comparison))))
            throw new CommandException("validation_error", "The package path must not overwrite a database.");
        return path;
    }

    internal static async Task<string> EnsureLibrary(SqliteConnection connection, SqliteTransaction? transaction, string table, string id, CancellationToken token)
    {
        Require(id, "LibraryId");
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT name FROM {table} WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteScalarAsync(token).ConfigureAwait(false) as string
            ?? throw new CommandException("not_found", $"Library '{id}' was not found.");
    }

    internal static void Require(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new CommandException("validation_error", $"{field} must not be empty.");
    }
    private static string? Nullable(SqliteDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
    private static object Optional(string? value) => string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();
    private static CommandException Missing(string id) => new("not_found", $"Library '{id}' was not found.");
    private static CommandException Invalid(string message) => new("invalid_package", message);
}
