using Microsoft.Data.Sqlite;
using PawlyCAT.Core.Storage;

namespace PawlyCAT.Core.TermBase;

internal sealed class TbDatabase
{
    private readonly string _connectionString;
    public string FilePath { get; }

    public TbDatabase(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = Path.GetFullPath(filePath);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = FilePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString();
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS tb_entries (
                id TEXT PRIMARY KEY,
                source_lang TEXT NOT NULL,
                target_lang TEXT NOT NULL,
                source_term TEXT NOT NULL,
                source_normalized TEXT NOT NULL,
                target_term TEXT NOT NULL,
                note TEXT,
                case_sensitive INTEGER NOT NULL DEFAULT 0,
                domain TEXT,
                project_id TEXT,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_tb_entries_pair
                ON tb_entries(source_lang, target_lang);
            """;
        command.ExecuteNonQuery();
        using var migration = connection.BeginTransaction();
        LibrarySchema.Migrate(connection, migration, "tb", "main");
        migration.Commit();
    }

    public async Task<SqliteConnection> OpenAsync(CancellationToken token)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(token).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
