using System.Globalization;
using Microsoft.Data.Sqlite;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Projects;

namespace PawlyCAT.Core.Storage;

internal sealed partial class ProjectStore(PawlyCATDatabase database)
{
    private const string Columns = "id, name, source_lang, target_lang, description, created_at, updated_at, last_opened_at";

    public async Task<IReadOnlyList<ProjectDto>> ListAsync(CancellationToken cancellationToken)
    {
        using var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {Columns} FROM projects
            ORDER BY MAX(updated_at, COALESCE(last_opened_at, updated_at)) DESC,
                     updated_at DESC, COALESCE(last_opened_at, updated_at) DESC, id ASC;
            """;
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var projects = new List<ProjectDto>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) projects.Add(ReadProject(reader));
        return projects;
    }

    public async Task<ProjectDto> CreateAsync(CreateProjectInput input, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var project = new ProjectDto(Guid.NewGuid().ToString("D"), input.Name.Trim(), input.SourceLang.Trim(),
            input.TargetLang.Trim(), input.Description?.Trim(), now, now, null);
        using var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        using var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO projects (id, name, source_lang, target_lang, description, created_at, updated_at)
            VALUES ($id, $name, $source, $target, $description, $now, $now);
            """;
        command.Parameters.AddWithValue("$id", project.Id);
        command.Parameters.AddWithValue("$name", project.Name);
        command.Parameters.AddWithValue("$source", project.SourceLang);
        command.Parameters.AddWithValue("$target", project.TargetLang);
        command.Parameters.AddWithValue("$description", (object?)project.Description ?? DBNull.Value);
        command.Parameters.AddWithValue("$now", project.CreatedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (input.TmMounts is null) LibrarySchema.EnsureDefault(connection, transaction, "tm", "tm");
        if (input.TbMounts is null) LibrarySchema.EnsureDefault(connection, transaction, "tb", "tb");
        await ProjectSettingsStore.ReplaceMounts(connection, transaction, project.Id,
            input.TmMounts ?? [new("default-tm")], input.TbMounts ?? [new("default-tb")], cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return project;
    }

    public async Task<ProjectDto> OpenProjectAsync(string id, CancellationToken cancellationToken)
    {
        using var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = $"UPDATE projects SET last_opened_at = $now WHERE id = $id RETURNING {Columns};";
        command.Parameters.AddWithValue("$now", PawlyCATDatabase.Timestamp());
        command.Parameters.AddWithValue("$id", id);
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) throw NotFound(id);
        return ReadProject(reader);
    }

    public async Task DeleteAsync(string id, CancellationToken cancellationToken)
    {
        using var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM projects WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0) throw NotFound(id);
        command.CommandText = "UPDATE cloud_project_sync SET is_deleted = 1, deleted_at = $now, cloud_version = NULL WHERE project_id = $id AND is_deleted = 0;";
        command.Parameters.AddWithValue("$now", PawlyCATDatabase.Timestamp());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    public async Task<ProjectSettingsDto> GetSettingsAsync(string id, CancellationToken token)
    {
        LibraryStore.Require(id, "ProjectId");
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction(deferred: true);
        var settings = await ProjectSettingsStore.Read(connection, transaction, id, token).ConfigureAwait(false);
        transaction.Commit();
        return settings;
    }

    public async Task<ProjectSettingsDto> UpdateSettingsAsync(UpdateProjectSettingsInput input, CancellationToken token)
    {
        LibraryStore.Require(input.ProjectId, "ProjectId");
        LibraryStore.Require(input.Name, "Name");
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE projects SET name = $name, description = $description, updated_at = $now WHERE id = $id;";
        command.Parameters.AddWithValue("$id", input.ProjectId);
        command.Parameters.AddWithValue("$name", input.Name.Trim());
        command.Parameters.AddWithValue("$description", (object?)input.Description?.Trim() ?? DBNull.Value);
        command.Parameters.AddWithValue("$now", PawlyCATDatabase.Timestamp());
        if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 0) throw NotFound(input.ProjectId);
        await ProjectSettingsStore.ReplaceMounts(connection, transaction, input.ProjectId, input.TmMounts, input.TbMounts, token).ConfigureAwait(false);
        var settings = await ProjectSettingsStore.Read(connection, transaction, input.ProjectId, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        transaction.Commit();
        return settings;
    }

    private static ProjectDto ReadProject(SqliteDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4), PawlyCATDatabase.ParseTimestamp(reader.GetString(5)),
        PawlyCATDatabase.ParseTimestamp(reader.GetString(6)),
        reader.IsDBNull(7) ? null : PawlyCATDatabase.ParseTimestamp(reader.GetString(7)));

    private static CommandException NotFound(string id) => new("project_not_found", $"Project '{id}' was not found.");
}
