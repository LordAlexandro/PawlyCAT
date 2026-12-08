using System.Globalization;
using Microsoft.Data.Sqlite;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Core.Storage;

internal sealed record SegmentReplacementWrite(SegmentDto Expected, string Target, SegmentStatus Status, string? ValidationCode = null);

internal sealed partial class DocumentStore
{
    public async Task<(string Format, string ProjectId, IReadOnlyList<SegmentDto> Segments)> ReadReplacementSnapshot(
        string documentId, CancellationToken token)
    {
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction(deferred: true);
        var (format, projectId) = await ReadDocumentIdentity(connection, transaction, documentId, token).ConfigureAwait(false)
            ?? throw NotFound("document", documentId);
        var segments = await ReadSegments(connection, transaction, documentId, token).ConfigureAwait(false);
        transaction.Commit();
        return (format, projectId, segments);
    }

    public async Task<IReadOnlyList<SegmentDto>> WriteReplacementBatch(string documentId,
        IReadOnlyList<SegmentReplacementWrite> rows, CancellationToken token)
    {
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        var (format, projectId) = await ReadDocumentIdentity(connection, transaction, documentId, token).ConfigureAwait(false)
            ?? throw ReplacementConflict();
        var updated = new List<SegmentDto>(rows.Count);

        foreach (var row in rows)
        {
            var current = await ReadSegmentForWrite(connection, transaction, row.Expected.Id, token).ConfigureAwait(false);
            if (current is null || current.DocumentId != documentId || current != row.Expected)
                throw ReplacementConflict();

            var code = row.ValidationCode ?? SegmentReplacementText.Validate(format, current, row.Target);
            if (code is not null)
                throw new CommandException(code, $"Segment {current.Seq} has an invalid replacement target.");

            if (current.TargetText == row.Target && current.Status == row.Status) continue;
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                UPDATE segments SET target_text = $target, status = $status, updated_at = $now
                WHERE id = $id RETURNING {SegmentColumns};
                """;
            command.Parameters.AddWithValue("$target", row.Target);
            command.Parameters.AddWithValue("$status", row.Status.ToString());
            command.Parameters.AddWithValue("$now", NextVersion(current.UpdatedAt));
            command.Parameters.AddWithValue("$id", current.Id);
            using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            if (!await reader.ReadAsync(token).ConfigureAwait(false)) throw ReplacementConflict();
            var replacedSegment = ReadSegment(reader);
            await RecordTranslationActivityAsync(connection, transaction, replacedSegment, token).ConfigureAwait(false);
            updated.Add(replacedSegment);
        }

        if (updated.Count == 0)
            throw new CommandException("validation_error", "No translations changed.");

        var now = updated.Max(segment => segment.UpdatedAt).ToString("O", CultureInfo.InvariantCulture);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "UPDATE documents SET updated_at = $now WHERE id = $id;";
            command.Parameters.AddWithValue("$now", now);
            command.Parameters.AddWithValue("$id", documentId);
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }
        await TouchProject(connection, transaction, projectId, now, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        transaction.Commit();
        return updated;
    }

    private static async Task<(string Format, string ProjectId)?> ReadDocumentIdentity(SqliteConnection connection,
        SqliteTransaction transaction, string documentId, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT format, project_id FROM documents WHERE id = $id;";
        command.Parameters.AddWithValue("$id", documentId);
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        return await reader.ReadAsync(token).ConfigureAwait(false) ? (reader.GetString(0), reader.GetString(1)) : null;
    }

    private static async Task<SegmentDto?> ReadSegmentForWrite(SqliteConnection connection,
        SqliteTransaction transaction, string id, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {SegmentColumns} FROM segments WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        return await reader.ReadAsync(token).ConfigureAwait(false) ? ReadSegment(reader) : null;
    }

    private static string NextVersion(DateTimeOffset previous)
    {
        var now = DateTimeOffset.UtcNow;
        return (now > previous ? now : previous.ToUniversalTime().AddTicks(1)).ToString("O", CultureInfo.InvariantCulture);
    }

    private static CommandException ReplacementConflict() =>
        new("replace_conflict", "A selected segment changed or no longer belongs to the document.");
}
