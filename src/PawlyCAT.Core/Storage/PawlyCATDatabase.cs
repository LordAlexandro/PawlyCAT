using System.Globalization;
using Microsoft.Data.Sqlite;
using PawlyCAT.Core.Analytics;

namespace PawlyCAT.Core.Storage;

internal sealed class PawlyCATDatabase
{
    public string FilePath { get; }
    public string TmFilePath { get; }
    public string TbFilePath { get; }
    private readonly string _connectionString;

    public PawlyCATDatabase(string filePath, string tmFilePath, string tbFilePath)
    {
        FilePath = filePath;
        TmFilePath = tmFilePath;
        TbFilePath = tbFilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(tmFilePath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString();
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        AttachTranslationMemory(connection);
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS projects (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                source_lang TEXT NOT NULL,
                target_lang TEXT NOT NULL,
                description TEXT,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                last_opened_at TEXT
            );
            CREATE TABLE IF NOT EXISTS cloud_project_sync (
                account_id TEXT NOT NULL,
                project_id TEXT NOT NULL,
                cloud_version TEXT,
                last_synced_at TEXT NOT NULL,
                is_deleted INTEGER NOT NULL DEFAULT 0,
                deleted_at TEXT,
                PRIMARY KEY (account_id, project_id)
            );
            CREATE TABLE IF NOT EXISTS documents (
                id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
                name TEXT NOT NULL,
                format TEXT NOT NULL,
                source_path TEXT,
                line_ending TEXT NOT NULL,
                skeleton_json TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                UNIQUE(id, project_id)
            );
            CREATE INDEX IF NOT EXISTS ix_documents_project ON documents(project_id);
            CREATE TABLE IF NOT EXISTS segments (
                id TEXT PRIMARY KEY,
                document_id TEXT NOT NULL,
                project_id TEXT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
                seq INTEGER NOT NULL CHECK(seq > 0),
                source_text TEXT NOT NULL,
                target_text TEXT NOT NULL DEFAULT '',
                status TEXT NOT NULL DEFAULT 'Draft' CHECK(status IN ('Draft', 'Translated', 'Confirmed')),
                updated_at TEXT NOT NULL,
                FOREIGN KEY(document_id, project_id) REFERENCES documents(id, project_id) ON DELETE CASCADE,
                UNIQUE(document_id, seq)
            );
            CREATE INDEX IF NOT EXISTS ix_segments_project ON segments(project_id);
            CREATE TABLE IF NOT EXISTS translation_activity (
                segment_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                word_count INTEGER NOT NULL DEFAULT 0 CHECK(word_count >= 0),
                status TEXT NOT NULL DEFAULT 'Draft',
                activity_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_translation_activity_at ON translation_activity(activity_at);
            CREATE TABLE IF NOT EXISTS tm.tm_entries (
                id TEXT PRIMARY KEY,
                source_lang TEXT NOT NULL,
                target_lang TEXT NOT NULL,
                source_text TEXT NOT NULL,
                source_normalized TEXT NOT NULL,
                target_text TEXT NOT NULL,
                origin TEXT NOT NULL,
                project_id TEXT,
                usage_count INTEGER NOT NULL DEFAULT 1 CHECK(usage_count > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS tm.ix_tm_entries_pair
                ON tm_entries(source_lang, target_lang, updated_at);
            """;
        command.ExecuteNonQuery();
        // Serialize schema inspection and ALTERs so simultaneous Runtime startup is safe.
        using var migration = connection.BeginTransaction();
        AddColumn(connection, migration, "documents", "source_blob", "BLOB");
        AddColumn(connection, migration, "segments", "context_json", "TEXT");
        BackfillTranslationActivity(connection, migration);
        LibrarySchema.Migrate(connection, migration, "tm", "tm");
        foreach (var kind in new[] { "tm", "tb" })
        {
            var existed = LibrarySchema.TableExists(connection, migration, $"project_{kind}_mounts");
            using var mounts = connection.CreateCommand();
            mounts.Transaction = migration;
            var sync = kind == "tm" ? "sync_on_confirm" : "auto_sync";
            mounts.CommandText = $"""
                CREATE TABLE IF NOT EXISTS project_{kind}_mounts (
                    project_id TEXT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
                    library_id TEXT NOT NULL, is_enabled INTEGER NOT NULL, {sync} INTEGER NOT NULL,
                    priority INTEGER NOT NULL, PRIMARY KEY(project_id, library_id));
                """;
            mounts.ExecuteNonQuery();
            if (!existed)
            {
                mounts.CommandText = $"""
                    INSERT INTO project_{kind}_mounts
                    SELECT p.id, l.id, 1, 1, 0 FROM projects p, {kind}.{kind}_libraries l WHERE l.id = 'default-{kind}';
                    """;
                mounts.ExecuteNonQuery();
            }
        }
        migration.Commit();
    }

    private static void AddColumn(SqliteConnection connection, SqliteTransaction transaction, string table, string column, string type)
    {
        using var inspect = connection.CreateCommand();
        inspect.Transaction = transaction;
        inspect.CommandText = $"PRAGMA table_info({table});";
        using (var reader = inspect.ExecuteReader())
        {
            while (reader.Read()) if (reader.GetString(1) == column) return;
        }
        using var alter = connection.CreateCommand();
        alter.Transaction = transaction;
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {type} NULL;";
        alter.ExecuteNonQuery();
    }

    private static void BackfillTranslationActivity(SqliteConnection connection, SqliteTransaction transaction)
    {
        using (var countCmd = connection.CreateCommand())
        {
            countCmd.Transaction = transaction;
            countCmd.CommandText = "SELECT COUNT(1) FROM translation_activity;";
            if (Convert.ToInt64(countCmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                return;
        }

        var existing = new List<(string SegmentId, string ProjectId, string TargetText, string Status, string UpdatedAt)>();
        using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT id, project_id, target_text, status, updated_at FROM segments WHERE LENGTH(target_text) > 0;";
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                existing.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4)));
            }
        }

        if (existing.Count == 0)
            return;

        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT OR IGNORE INTO translation_activity (segment_id, project_id, word_count, status, activity_at)
            VALUES ($segmentId, $projectId, $wordCount, $status, $activityAt);
            """;
        var segParam = insert.Parameters.Add("$segmentId", SqliteType.Text);
        var projParam = insert.Parameters.Add("$projectId", SqliteType.Text);
        var countParam = insert.Parameters.Add("$wordCount", SqliteType.Integer);
        var statusParam = insert.Parameters.Add("$status", SqliteType.Text);
        var atParam = insert.Parameters.Add("$activityAt", SqliteType.Text);
        insert.Prepare();

        foreach (var row in existing)
        {
            var words = TextUnitCounter.CountUnits(row.TargetText);
            if (words <= 0)
                continue;

            segParam.Value = row.SegmentId;
            projParam.Value = row.ProjectId;
            countParam.Value = words;
            statusParam.Value = row.Status;
            atParam.Value = row.UpdatedAt;
            insert.ExecuteNonQuery();
        }
    }

    public async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            // ForeignKeys=True executes PRAGMA foreign_keys=ON on every connection.
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            AttachTranslationMemory(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private void AttachTranslationMemory(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "ATTACH DATABASE $path AS tm; ATTACH DATABASE $tbPath AS tb;";
        command.Parameters.AddWithValue("$path", TmFilePath);
        command.Parameters.AddWithValue("$tbPath", TbFilePath);
        command.ExecuteNonQuery();
    }

    public static string Timestamp() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
    public static DateTimeOffset ParseTimestamp(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
}
