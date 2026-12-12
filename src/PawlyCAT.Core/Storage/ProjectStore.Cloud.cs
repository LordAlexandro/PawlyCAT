using System.Globalization;
using Microsoft.Data.Sqlite;
using PawlyCAT.Core.Accounts;
using PawlyCAT.Core.Projects;

namespace PawlyCAT.Core.Storage;

internal sealed record ProjectCloudSyncRow(string ProjectId, string? CloudVersion, DateTimeOffset LastSyncedAt,
    DateTimeOffset? DeletedAt);

internal sealed partial class ProjectStore
{
    public async Task<ProjectDto?> FindAsync(string projectId, CancellationToken ct)
    {
        using var connection = await database.OpenAsync(ct).ConfigureAwait(false);
        return await FindAsync(connection, null, projectId, ct).ConfigureAwait(false);
    }

    private static async Task<ProjectDto?> FindAsync(SqliteConnection connection, SqliteTransaction? transaction,
        string projectId, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {Columns} FROM projects WHERE id = $id;";
        command.Parameters.AddWithValue("$id", projectId);
        using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadProject(reader) : null;
    }

    /// <returns>True on creation, false on update, null if the expected local row changed.</returns>
    public async Task<bool?> UpsertFromCloudAsync(CloudProjectDto project, CancellationToken ct,
        ProjectDto? expected = null, bool verifyExpected = false)
    {
        using var connection = await database.OpenAsync(ct).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        var current = await FindAsync(connection, transaction, project.Id, ct).ConfigureAwait(false);
        if (verifyExpected && current != expected)
            return null;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO projects (id, name, source_lang, target_lang, description, created_at, updated_at, last_opened_at)
            VALUES ($id, $name, $source, $target, $description, $created, $updated, $opened)
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, description = excluded.description,
                updated_at = excluded.updated_at, last_opened_at = excluded.last_opened_at;
            """;
        command.Parameters.AddWithValue("$id", project.Id);
        command.Parameters.AddWithValue("$name", project.Name);
        command.Parameters.AddWithValue("$source", project.SourceLang);
        command.Parameters.AddWithValue("$target", project.TargetLang);
        command.Parameters.AddWithValue("$description", (object?)project.Description ?? DBNull.Value);
        command.Parameters.AddWithValue("$created", CloudTime(project.CreatedAt));
        command.Parameters.AddWithValue("$updated", CloudTime(project.UpdatedAt));
        command.Parameters.AddWithValue("$opened", project.LastOpenedAt is { } opened ? CloudTime(opened) : DBNull.Value);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (current is null)
        {
            LibrarySchema.EnsureDefault(connection, transaction, "tm", "tm");
            LibrarySchema.EnsureDefault(connection, transaction, "tb", "tb");
            await ProjectSettingsStore.ReplaceMounts(connection, transaction, project.Id,
                [new("default-tm")], [new("default-tb")], ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return current is null;
    }

    public async Task<bool> DeleteLocallyIfExistsAsync(string projectId, CancellationToken ct, ProjectDto? expected = null)
    {
        using var connection = await database.OpenAsync(ct).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        if (expected is not null && await FindAsync(connection, transaction, projectId, ct).ConfigureAwait(false) != expected)
            return false;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM projects WHERE id = $id;";
        command.Parameters.AddWithValue("$id", projectId);
        var removed = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 0;
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return removed;
    }

    public async Task MarkCloudDeletionAsync(string accountId, string projectId, CancellationToken ct)
    {
        using var connection = await database.OpenAsync(ct).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO cloud_project_sync (account_id, project_id, last_synced_at, is_deleted, deleted_at)
            VALUES ($account, $project, $now, 1, $now)
            ON CONFLICT(account_id, project_id) DO UPDATE SET is_deleted = 1, deleted_at = $now
            WHERE cloud_project_sync.is_deleted = 0;
            """;
        command.Parameters.AddWithValue("$account", accountId);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$now", PawlyCATDatabase.Timestamp());
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<string, ProjectCloudSyncRow>> ReadCloudSyncAsync(string accountId, CancellationToken ct)
    {
        using var connection = await database.OpenAsync(ct).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT project_id, cloud_version, last_synced_at, is_deleted, deleted_at FROM cloud_project_sync WHERE account_id = $account;";
        command.Parameters.AddWithValue("$account", accountId);
        using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var result = new Dictionary<string, ProjectCloudSyncRow>(StringComparer.Ordinal);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var row = new ProjectCloudSyncRow(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1),
                PawlyCATDatabase.ParseTimestamp(reader.GetString(2)), reader.GetBoolean(3) && !reader.IsDBNull(4)
                    ? PawlyCATDatabase.ParseTimestamp(reader.GetString(4)) : null);
            result.Add(row.ProjectId, row);
        }
        return result;
    }

    public async Task SaveCloudSyncAsync(string accountId, string projectId, string? cloudVersion,
        DateTimeOffset? deletedAt, CancellationToken ct, bool trackedActiveProject = false)
    {
        using var connection = await database.OpenAsync(ct).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        if (trackedActiveProject && await FindAsync(connection, transaction, projectId, ct).ConfigureAwait(false) is null)
        {
            // A local deletion won a race with a successful push or pull. Keep it pending for the next pass.
            cloudVersion = null;
            deletedAt = DateTimeOffset.UtcNow;
        }
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO cloud_project_sync (account_id, project_id, cloud_version, last_synced_at, is_deleted, deleted_at)
            VALUES ($account, $project, $version, $now, $isDeleted, $deleted)
            ON CONFLICT(account_id, project_id) DO UPDATE SET cloud_version = excluded.cloud_version,
                last_synced_at = excluded.last_synced_at, is_deleted = excluded.is_deleted, deleted_at = excluded.deleted_at;
            """;
        command.Parameters.AddWithValue("$account", accountId);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$version", (object?)cloudVersion ?? DBNull.Value);
        command.Parameters.AddWithValue("$now", PawlyCATDatabase.Timestamp());
        command.Parameters.AddWithValue("$isDeleted", deletedAt is not null);
        command.Parameters.AddWithValue("$deleted", deletedAt is { } deleted ? CloudTime(deleted) : DBNull.Value);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    private static string CloudTime(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
