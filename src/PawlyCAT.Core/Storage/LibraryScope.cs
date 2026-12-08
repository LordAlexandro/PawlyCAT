using Microsoft.Data.Sqlite;

namespace PawlyCAT.Core.Storage;

internal static class LibraryScope
{
    // Explicit IDs (including []) override the project's enabled mounts.
    internal static void Apply(SqliteCommand command, string kind, string? projectId, IReadOnlyList<string>? ids, bool hasProjects = true)
    {
        if (ids is not null)
        {
            foreach (var id in ids) LibraryStore.Require(id, "LibraryIds");
            if (ids.Count == 0) { command.CommandText += " AND 0 = 1"; return; }
            var parameters = ids.Select((id, index) =>
            {
                var parameter = $"$library{index}";
                command.Parameters.AddWithValue(parameter, id);
                return parameter;
            });
            command.CommandText += $" AND library_id IN ({string.Join(",", parameters)})";
        }
        else if (projectId is not null)
        {
            LibraryStore.Require(projectId, "ProjectId");
            if (!hasProjects) { command.CommandText += " AND 0 = 1"; return; }
            command.CommandText += $" AND library_id IN (SELECT library_id FROM project_{kind}_mounts WHERE project_id = $scopeProject AND is_enabled = 1)";
            command.Parameters.AddWithValue("$scopeProject", projectId);
        }
    }

    internal static async Task<Dictionary<string, int>> Priorities(SqliteConnection connection, string kind, string? projectId, CancellationToken token)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (projectId is null) return result;
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT library_id, priority FROM project_{kind}_mounts WHERE project_id = $id AND is_enabled = 1 ORDER BY priority, library_id;";
        command.Parameters.AddWithValue("$id", projectId);
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        while (await reader.ReadAsync(token).ConfigureAwait(false)) result.Add(reader.GetString(0), reader.GetInt32(1));
        return result;
    }
}
