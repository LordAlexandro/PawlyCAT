using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PawlyCAT.Core.Accounts;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TranslationMemory;

namespace PawlyCAT.Core.Storage;

internal sealed record LocalCloudDocument(DocumentDto Document, ProjectDto Project, string SkeletonJson,
    byte[]? SourceBlob, IReadOnlyList<CloudSegmentRecord> Segments);

internal sealed partial class DocumentStore
{
    public async Task<LocalCloudDocument> ReadFullForCloudAsync(string documentId, CancellationToken ct)
    {
        using var connection = await database.OpenAsync(ct).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {DocumentColumns}, 0, 0, d.skeleton_json, d.source_blob, p.name, p.source_lang,
                p.target_lang, p.description, p.created_at, p.updated_at, p.last_opened_at
            FROM documents d JOIN projects p ON p.id = d.project_id WHERE d.id = $id;
            """;
        command.Parameters.AddWithValue("$id", documentId);
        DocumentDto document;
        ProjectDto project;
        string skeleton;
        byte[]? sourceBlob;
        using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false)) throw NotFound("document", documentId);
            document = ReadDocument(reader);
            skeleton = reader.GetString(10);
            sourceBlob = reader.IsDBNull(11) ? null : (byte[])reader[11];
            project = new(document.ProjectId, reader.GetString(12), reader.GetString(13), reader.GetString(14),
                reader.IsDBNull(15) ? null : reader.GetString(15), PawlyCATDatabase.ParseTimestamp(reader.GetString(16)),
                PawlyCATDatabase.ParseTimestamp(reader.GetString(17)), reader.IsDBNull(18) ? null : PawlyCATDatabase.ParseTimestamp(reader.GetString(18)));
        }
        command.CommandText = "SELECT id, seq, source_text, target_text, status, context_json, updated_at FROM segments WHERE document_id = $id ORDER BY seq;";
        var segments = new List<CloudSegmentRecord>();
        using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                segments.Add(new(reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3),
                    Enum.Parse<SegmentStatus>(reader.GetString(4)), reader.IsDBNull(5) ? null : reader.GetString(5),
                    PawlyCATDatabase.ParseTimestamp(reader.GetString(6))));
        transaction.Commit();
        return new(document with { SegmentCount = segments.Count, ConfirmedCount = CountConfirmed(segments) }, project, skeleton, sourceBlob, segments);
    }

    public async Task<DocumentDto> ImportFromCloudAsync(CloudDocumentSummary summary, string skeletonJson, byte[]? sourceBlob,
        IReadOnlyList<CloudSegmentRecord> segments, CancellationToken ct)
    {
        using var connection = await database.OpenAsync(ct).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        await EnsureExists(connection, transaction, "projects", summary.ProjectId, "project", ct).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO documents (id, project_id, name, format, line_ending, skeleton_json, source_blob, created_at, updated_at)
            VALUES ($id, $project, $name, $format, $ending, $skeleton, $blob, $created, $updated)
            ON CONFLICT(id) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$id", summary.Id);
        command.Parameters.AddWithValue("$project", summary.ProjectId);
        command.Parameters.AddWithValue("$name", summary.Name);
        command.Parameters.AddWithValue("$format", summary.Format);
        command.Parameters.AddWithValue("$ending", summary.LineEnding);
        command.Parameters.AddWithValue("$skeleton", skeletonJson);
        command.Parameters.Add("$blob", SqliteType.Blob).Value = (object?)sourceBlob ?? DBNull.Value;
        command.Parameters.AddWithValue("$created", CloudTimestamp(summary.CreatedAt));
        command.Parameters.AddWithValue("$updated", CloudTimestamp(summary.UpdatedAt));
        if (await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 0)
            throw new AccountRequestException("local_document_exists");

        command.Parameters.Clear();
        command.CommandText = """
            INSERT INTO segments (id, document_id, project_id, seq, source_text, target_text, status, context_json, updated_at)
            VALUES ($id, $document, $project, $seq, $source, $target, $status, $context, $updated);
            """;
        command.Parameters.AddWithValue("$document", summary.Id);
        command.Parameters.AddWithValue("$project", summary.ProjectId);
        var id = command.Parameters.Add("$id", SqliteType.Text);
        var seq = command.Parameters.Add("$seq", SqliteType.Integer);
        var source = command.Parameters.Add("$source", SqliteType.Text);
        var target = command.Parameters.Add("$target", SqliteType.Text);
        var status = command.Parameters.Add("$status", SqliteType.Text);
        var context = command.Parameters.Add("$context", SqliteType.Text);
        var updated = command.Parameters.Add("$updated", SqliteType.Text);
        command.Prepare();
        foreach (var record in segments)
        {
            ct.ThrowIfCancellationRequested();
            id.Value = record.Id;
            seq.Value = record.Seq;
            source.Value = record.SourceText;
            target.Value = record.TargetText;
            status.Value = record.Status.ToString();
            context.Value = (object?)record.ContextJson ?? DBNull.Value;
            updated.Value = CloudTimestamp(record.UpdatedAt);
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return new(summary.Id, summary.ProjectId, summary.Name, summary.Format, null, summary.LineEnding,
            summary.CreatedAt, summary.UpdatedAt, segments.Count, CountConfirmed(segments));
    }

    internal async Task<IReadOnlyList<TmEntryDto>> SyncConfirmedSegmentToLocalTmAsync(string projectId, SegmentDto segment,
        CancellationToken ct)
    {
        if (segment.ProjectId != projectId || segment.Status != SegmentStatus.Confirmed)
            throw new ArgumentException("A confirmed segment from the requested project is required.", nameof(segment));
        using var connection = await database.OpenAsync(ct).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        await EnsureExists(connection, transaction, "projects", projectId, "project", ct).ConfigureAwait(false);
        await RecordTranslationActivityAsync(connection, transaction, segment, ct).ConfigureAwait(false);
        var entries = await SyncSegmentTmAsync(connection, transaction, segment, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return entries;
    }

    internal static DocumentExportContext CreateCloudExportSnapshot(CloudDocumentSummary doc, string skeletonJson,
        byte[]? sourceBlob, IReadOnlyList<CloudSegmentRecord> records) => new(doc.Format, skeletonJson, sourceBlob,
        records.Select(record => ToSegmentDto(doc, record)).ToArray(), records.ToDictionary(record => record.Seq, record => record.ContextJson));

    internal static SegmentDto ToSegmentDto(CloudDocumentSummary doc, CloudSegmentRecord record)
    {
        var context = record.ContextJson is null ? null : JsonSerializer.Deserialize<SegmentContextHeader>(record.ContextJson);
        return new(record.Id, doc.Id, doc.ProjectId, record.Seq, record.SourceText, record.TargetText,
            record.Status, record.UpdatedAt, context?.Location, context?.HasTags ?? false);
    }

    internal static int CountConfirmed(IReadOnlyList<CloudSegmentRecord> records) => records.Count(s => s.Status == SegmentStatus.Confirmed);
    private static string CloudTimestamp(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
