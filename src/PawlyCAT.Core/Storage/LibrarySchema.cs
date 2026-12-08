using Microsoft.Data.Sqlite;

namespace PawlyCAT.Core.Storage;

internal static class LibrarySchema
{
    // kind/schema are internal constants, never user supplied SQL identifiers.
    internal static void Migrate(SqliteConnection connection, SqliteTransaction transaction, string kind, string schema)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            CREATE TABLE IF NOT EXISTS {schema}.{kind}_libraries (
                id TEXT PRIMARY KEY, name TEXT NOT NULL, source_lang TEXT, target_lang TEXT, description TEXT,
                created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
            """;
        command.ExecuteNonQuery();
        command.CommandText = $"PRAGMA {schema}.table_info({kind}_entries);";
        var hasLibrary = false;
        using (var reader = command.ExecuteReader())
            while (reader.Read()) hasLibrary |= reader.GetString(1) == "library_id";
        if (!hasLibrary)
        {
            command.CommandText = $"ALTER TABLE {schema}.{kind}_entries ADD COLUMN library_id TEXT NOT NULL DEFAULT 'default-{kind}';";
            command.ExecuteNonQuery();
        }
        command.CommandText = $"PRAGMA {schema}.index_info(ux_{kind}_entries_pair_source);";
        var indexColumns = new List<string>();
        using (var reader = command.ExecuteReader())
            while (reader.Read()) indexColumns.Add(reader.GetString(2));
        if (!indexColumns.SequenceEqual(new[] { "library_id", "source_lang", "target_lang", "source_normalized" }))
        {
            command.CommandText = $"""
                DROP INDEX IF EXISTS {schema}.ux_{kind}_entries_pair_source;
                CREATE UNIQUE INDEX {schema}.ux_{kind}_entries_pair_source
                    ON {kind}_entries(library_id, source_lang, target_lang, source_normalized);
                """;
            command.ExecuteNonQuery();
        }
        EnsureDefault(connection, transaction, kind, schema, onlyWhenEmpty: true);
        command.CommandText = $"""
            CREATE TRIGGER IF NOT EXISTS {schema}.{kind}_library_delete_entries
                AFTER DELETE ON {kind}_libraries BEGIN
                    DELETE FROM {kind}_entries WHERE library_id = OLD.id;
                END;
            """;
        command.ExecuteNonQuery();
    }

    internal static void EnsureDefault(SqliteConnection connection, SqliteTransaction transaction,
        string kind, string schema, bool onlyWhenEmpty = false)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT OR IGNORE INTO {schema}.{kind}_libraries (id, name, created_at, updated_at)
            SELECT 'default-{kind}', $name, $now, $now
            {(onlyWhenEmpty ? $"WHERE NOT EXISTS (SELECT 1 FROM {schema}.{kind}_libraries)" : "")};
            """;
        command.Parameters.AddWithValue("$name", kind == "tm" ? "默认记忆库" : "默认术语库");
        command.Parameters.AddWithValue("$now", PawlyCATDatabase.Timestamp());
        command.ExecuteNonQuery();
    }

    internal static bool TableExists(SqliteConnection connection, SqliteTransaction transaction, string table)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }
}
