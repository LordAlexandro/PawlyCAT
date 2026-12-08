using Microsoft.Data.Sqlite;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Projects;

namespace PawlyCAT.Core.Storage;

internal static class ProjectSettingsStore
{
    internal static async Task ReplaceMounts(SqliteConnection connection, SqliteTransaction transaction, string projectId,
        IReadOnlyList<ProjectTmMountInput> tmMounts, IReadOnlyList<ProjectTbMountInput> tbMounts, CancellationToken token)
    {
        if (tmMounts is null || tbMounts is null) throw new CommandException("validation_error", "Mount lists must not be null.");
        await Replace("tm", tmMounts.Select(m => m is null ? throw Invalid() : (m.LibraryId, m.IsEnabled, m.SyncOnConfirm, m.Priority)).ToArray());
        await Replace("tb", tbMounts.Select(m => m is null ? throw Invalid() : (m.LibraryId, m.IsEnabled, m.AutoSync, m.Priority)).ToArray());

        async Task Replace(string kind, (string Id, bool Enabled, bool Sync, int Priority)[] mounts)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var mount in mounts)
            {
                LibraryStore.Require(mount.Id, "LibraryId");
                if (!ids.Add(mount.Id)) throw new CommandException("validation_error", "Duplicate mounted library.");
                await LibraryStore.EnsureLibrary(connection, transaction, $"{kind}.{kind}_libraries", mount.Id, token).ConfigureAwait(false);
            }
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM project_{kind}_mounts WHERE project_id = $project;";
            command.Parameters.AddWithValue("$project", projectId);
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            foreach (var mount in mounts)
            {
                command.Parameters.Clear();
                command.CommandText = $"INSERT INTO project_{kind}_mounts VALUES ($project, $library, $enabled, $sync, $priority);";
                command.Parameters.AddWithValue("$project", projectId);
                command.Parameters.AddWithValue("$library", mount.Id);
                command.Parameters.AddWithValue("$enabled", mount.Enabled ? 1 : 0);
                command.Parameters.AddWithValue("$sync", mount.Sync ? 1 : 0);
                command.Parameters.AddWithValue("$priority", mount.Priority);
                await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }
    }

    internal static async Task<ProjectSettingsDto> Read(SqliteConnection connection, SqliteTransaction transaction, string id, CancellationToken token)
    {
        ProjectDto project;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT id, name, source_lang, target_lang, description, created_at, updated_at, last_opened_at FROM projects WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);
            using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            if (!await reader.ReadAsync(token).ConfigureAwait(false)) throw new CommandException("project_not_found", $"Project '{id}' was not found.");
            project = new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4), PawlyCATDatabase.ParseTimestamp(reader.GetString(5)),
                PawlyCATDatabase.ParseTimestamp(reader.GetString(6)), reader.IsDBNull(7) ? null : PawlyCATDatabase.ParseTimestamp(reader.GetString(7)));
        }
        var tm = new List<ProjectTmMountDto>();
        var tb = new List<ProjectTbMountDto>();
        foreach (var kind in new[] { "tm", "tb" })
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                SELECT l.id, l.name, l.source_lang, l.target_lang,
                    (SELECT COUNT(*) FROM {kind}.{kind}_entries e WHERE e.library_id = l.id),
                    m.is_enabled, m.{(kind == "tm" ? "sync_on_confirm" : "auto_sync")}, m.priority
                FROM project_{kind}_mounts m JOIN {kind}.{kind}_libraries l ON l.id = m.library_id
                WHERE m.project_id = $id ORDER BY m.priority, l.id;
                """;
            command.Parameters.AddWithValue("$id", id);
            using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                var source = reader.IsDBNull(2) ? null : reader.GetString(2);
                var target = reader.IsDBNull(3) ? null : reader.GetString(3);
                if (kind == "tm") tm.Add(new(reader.GetString(0), reader.GetString(1), source, target, reader.GetInt64(4), reader.GetBoolean(5), reader.GetBoolean(6), reader.GetInt32(7)));
                else tb.Add(new(reader.GetString(0), reader.GetString(1), source, target, reader.GetInt64(4), reader.GetBoolean(5), reader.GetBoolean(6), reader.GetInt32(7)));
            }
        }
        return new(project, tm, tb);
    }

    private static CommandException Invalid() => new("validation_error", "Mount entries must not be null.");
}
