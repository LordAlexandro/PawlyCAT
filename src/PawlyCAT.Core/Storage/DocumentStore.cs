using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PawlyCAT.Core.Analytics;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TranslationMemory;

namespace PawlyCAT.Core.Storage;

internal sealed record SegmentUpdateResult(SegmentDto Segment, IReadOnlyList<TmEntryDto> TmEntries);

internal sealed partial class DocumentStore(PawlyCATDatabase database)
{
    private const string DocumentColumns = "d.id, d.project_id, d.name, d.format, d.source_path, d.line_ending, d.created_at, d.updated_at";
    private const string SegmentColumns = "id, document_id, project_id, seq, source_text, target_text, status, updated_at, context_json";
    private const string Counts = "COUNT(s.id), COALESCE(SUM(CASE WHEN s.status = 'Confirmed' THEN 1 ELSE 0 END), 0)";

    public Task<ImportDocumentResult> ImportAsync(ImportTxtDocumentInput input, CancellationToken token) =>
        ImportAsync(new ImportDocumentInput(input.ProjectId, input.FilePath), token, txtOnly: true);

    public async Task<ImportDocumentResult> ImportAsync(ImportDocumentInput input, CancellationToken token, bool txtOnly = false)
    {
        var path = FullPath(input.FilePath);
        var ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        if (txtOnly && ext != "txt")
            throw new CommandException("unsupported_format", "Only .txt documents are supported.");

        var codec = DocumentCodecRegistry.Resolve(ext);
        var format = codec.FormatInfo.CanonicalFormat;
        var bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
        var parsed = codec.Parse(bytes, format, input, token);

        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        await EnsureExists(connection, transaction, "projects", input.ProjectId, "project", token).ConfigureAwait(false);
        var now = PawlyCATDatabase.Timestamp();
        var id = Guid.NewGuid().ToString("D");
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO documents (id, project_id, name, format, source_path, line_ending, skeleton_json, created_at, updated_at, source_blob)
                VALUES ($id, $project, $name, $format, $path, $ending, $skeleton, $now, $now, $blob);
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$project", input.ProjectId);
            command.Parameters.AddWithValue("$name", Path.GetFileName(path));
            command.Parameters.AddWithValue("$path", path);
            command.Parameters.AddWithValue("$format", format);
            command.Parameters.AddWithValue("$ending", parsed.LineEnding);
            command.Parameters.AddWithValue("$skeleton", parsed.SkeletonJson);
            command.Parameters.Add("$blob", SqliteType.Blob).Value = parsed.SourceBlob is { } blob ? blob : DBNull.Value;
            command.Parameters.AddWithValue("$now", now);
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO segments (id, document_id, project_id, seq, source_text, target_text, status, updated_at, context_json)
                VALUES ($id, $document, $project, $seq, $source, $target, $status, $now, $context);
                """;
            var idParameter = command.Parameters.Add("$id", SqliteType.Text);
            command.Parameters.AddWithValue("$document", id);
            command.Parameters.AddWithValue("$project", input.ProjectId);
            var seqParameter = command.Parameters.Add("$seq", SqliteType.Integer);
            var sourceParameter = command.Parameters.Add("$source", SqliteType.Text);
            var targetParameter = command.Parameters.Add("$target", SqliteType.Text);
            var statusParameter = command.Parameters.Add("$status", SqliteType.Text);
            var contextParameter = command.Parameters.Add("$context", SqliteType.Text);
            command.Parameters.AddWithValue("$now", now);
            command.Prepare();
            for (var index = 0; index < parsed.Segments.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var seg = parsed.Segments[index];
                idParameter.Value = Guid.NewGuid().ToString("D");
                seqParameter.Value = index + 1;
                sourceParameter.Value = seg.SourceText;
                targetParameter.Value = seg.InitialTargetText;
                statusParameter.Value = seg.InitialStatus.ToString();
                contextParameter.Value = seg.ContextJson is { } contextJson ? contextJson : DBNull.Value;
                await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }
        await TouchProject(connection, transaction, input.ProjectId, now, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        transaction.Commit();
        var confirmedCount = parsed.Segments.Count(s => s.InitialStatus == SegmentStatus.Confirmed);
        var document = new DocumentDto(id, input.ProjectId, Path.GetFileName(path), format, path, parsed.LineEnding,
            PawlyCATDatabase.ParseTimestamp(now), PawlyCATDatabase.ParseTimestamp(now), parsed.Segments.Count, confirmedCount);
        return new(document, parsed.Segments.Count);
    }

    public async Task<IReadOnlyList<DocumentDto>> ListDocumentsAsync(string projectId, CancellationToken token)
    {
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        await EnsureExists(connection, null, "projects", projectId, "project", token).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {DocumentColumns}, {Counts} FROM documents d
            LEFT JOIN segments s ON s.document_id = d.id WHERE d.project_id = $id
            GROUP BY d.id ORDER BY d.updated_at DESC, d.id ASC;
            """;
        command.Parameters.AddWithValue("$id", projectId);
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var documents = new List<DocumentDto>();
        while (await reader.ReadAsync(token).ConfigureAwait(false)) documents.Add(ReadDocument(reader));
        return documents;
    }

    public async Task<DocumentDeletedEvent> DeleteAsync(string documentId, CancellationToken token, DateTimeOffset? expectedUpdatedAt = null)
    {
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        string projectId;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM documents WHERE id = $id AND ($updated IS NULL OR updated_at = $updated) RETURNING project_id;";
            command.Parameters.AddWithValue("$id", documentId);
            command.Parameters.AddWithValue("$updated", expectedUpdatedAt is { } at ? CloudTimestamp(at) : DBNull.Value);
            projectId = (string?)await command.ExecuteScalarAsync(token).ConfigureAwait(false)
                ?? throw (expectedUpdatedAt is null ? NotFound("document", documentId)
                    : new CommandException("storage_changed", "The local document changed during upload."));
        }
        await TouchProject(connection, transaction, projectId, PawlyCATDatabase.Timestamp(), token).ConfigureAwait(false);
        transaction.Commit();
        return new(documentId, projectId);
    }

    public async Task<IReadOnlyList<SegmentDto>> ListSegmentsAsync(string documentId, CancellationToken token)
    {
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        await EnsureExists(connection, null, "documents", documentId, "document", token).ConfigureAwait(false);
        return await ReadSegments(connection, null, documentId, token).ConfigureAwait(false);
    }

    public async Task<string?> GetDocumentFormatAsync(string documentId, CancellationToken token)
    {
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT format FROM documents WHERE id = $id;";
        command.Parameters.AddWithValue("$id", documentId);
        return (string?)await command.ExecuteScalarAsync(token).ConfigureAwait(false);
    }

    public async Task<(SegmentDto Segment, string Format)?> GetSegmentWithFormatAsync(string segmentId, CancellationToken token)
    {
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.id, s.document_id, s.project_id, s.seq, s.source_text, s.target_text, s.status, s.updated_at, s.context_json, d.format
            FROM segments s
            JOIN documents d ON d.id = s.document_id
            WHERE s.id = $id;
            """;
        command.Parameters.AddWithValue("$id", segmentId);
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
            return null;

        return (ReadSegment(reader), reader.GetString(9));
    }

    public async Task<SegmentUpdateResult> UpdateAsync(string segmentId, string? target, SegmentStatus? status, bool confirm, CancellationToken token)
    {
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        if (target?.IndexOfAny(['\r', '\n']) >= 0)
        {
            using var inspect = connection.CreateCommand();
            inspect.Transaction = transaction;
            inspect.CommandText = "SELECT d.format FROM segments s JOIN documents d ON s.document_id = d.id WHERE s.id = $id;";
            inspect.Parameters.AddWithValue("$id", segmentId);
            if ((string?)await inspect.ExecuteScalarAsync(token).ConfigureAwait(false) is { } docFormat
                && DocumentCodecRegistry.Resolve(docFormat).RejectsNewlinesInSegmentTarget)
                throw new CommandException("validation_error", "A TXT segment translation must fit on one line.");
        }
        var current = await ReadSegmentForWrite(connection, transaction, segmentId, token).ConfigureAwait(false)
            ?? throw NotFound("segment", segmentId);
        var now = NextVersion(current.UpdatedAt);
        SegmentDto segment;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = $"""
                UPDATE segments SET target_text = COALESCE($target, target_text),
                    status = COALESCE($status, CASE WHEN LENGTH(COALESCE($target, target_text)) > 0 THEN 'Translated' ELSE 'Draft' END),
                    updated_at = $now WHERE id = $id RETURNING {SegmentColumns};
                """;
            command.Parameters.AddWithValue("$target", (object?)target ?? DBNull.Value);
            command.Parameters.AddWithValue("$status", confirm ? "Confirmed" : status is null ? DBNull.Value : status.ToString());
            command.Parameters.AddWithValue("$now", now);
            command.Parameters.AddWithValue("$id", segmentId);
            using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            if (!await reader.ReadAsync(token).ConfigureAwait(false)) throw NotFound("segment", segmentId);
            segment = ReadSegment(reader);
        }
        await RecordTranslationActivityAsync(connection, transaction, segment, token).ConfigureAwait(false);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "UPDATE documents SET updated_at = $now WHERE id = $id;";
            command.Parameters.AddWithValue("$now", now);
            command.Parameters.AddWithValue("$id", segment.DocumentId);
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }
        await TouchProject(connection, transaction, segment.ProjectId, now, token).ConfigureAwait(false);
        var tmEntries = confirm ? await SyncSegmentTmAsync(connection, transaction, segment, token).ConfigureAwait(false) : [];
        token.ThrowIfCancellationRequested();
        transaction.Commit();
        return new(segment, tmEntries);
    }

    private static async Task<IReadOnlyList<TmEntryDto>> SyncSegmentTmAsync(SqliteConnection connection,
        SqliteTransaction transaction, SegmentDto segment, CancellationToken token)
    {
        var tmEntries = new List<TmEntryDto>();
        var tmSource = segment.HasTags ? TmMatcher.PlainText(segment.SourceText) : segment.SourceText;
        var tmTarget = segment.HasTags ? TmMatcher.PlainText(segment.TargetText) : segment.TargetText;
        if (!string.IsNullOrWhiteSpace(tmSource) && !string.IsNullOrEmpty(tmTarget))
        {
            string sourceLang;
            string targetLang;
            using (var project = connection.CreateCommand())
            {
                project.Transaction = transaction;
                project.CommandText = "SELECT source_lang, target_lang FROM projects WHERE id = $id;";
                project.Parameters.AddWithValue("$id", segment.ProjectId);
                using var reader = await project.ExecuteReaderAsync(token).ConfigureAwait(false);
                if (!await reader.ReadAsync(token).ConfigureAwait(false)) throw NotFound("project", segment.ProjectId);
                sourceLang = reader.GetString(0);
                targetLang = reader.GetString(1);
            }
            var libraryIds = new List<string>();
            using (var mounts = connection.CreateCommand())
            {
                mounts.Transaction = transaction;
                mounts.CommandText = "SELECT m.library_id FROM project_tm_mounts m JOIN tm.tm_libraries l ON l.id = m.library_id WHERE m.project_id = $id AND m.is_enabled = 1 AND m.sync_on_confirm = 1 ORDER BY m.priority, m.library_id;";
                mounts.Parameters.AddWithValue("$id", segment.ProjectId);
                using var reader = await mounts.ExecuteReaderAsync(token).ConfigureAwait(false);
                while (await reader.ReadAsync(token).ConfigureAwait(false)) libraryIds.Add(reader.GetString(0));
            }
            foreach (var libraryId in libraryIds)
                tmEntries.Add(await TmStore.UpsertAsync(connection, transaction,
                    new(sourceLang, targetLang, tmSource, tmTarget, "segment.confirm", segment.ProjectId, libraryId), token).ConfigureAwait(false));
        }
        return tmEntries;
    }

    public async Task<ExportDocumentPreflightResult> ExportPreflightAsync(string documentId, CancellationToken token)
    {
        var snapshot = await ReadExportSnapshot(documentId, false, token).ConfigureAwait(false);
        return Preflight(snapshot, token);
    }

    public async Task<TranslationActivitySummaryDto> GetTranslationActivityAsync(
        int weeks,
        DateOnly? todayLocal,
        TimeZoneInfo? timeZone,
        CancellationToken token)
    {
        using var connection = await database.OpenAsync(token).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT activity_at, word_count, status FROM translation_activity WHERE word_count > 0;";
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var records = new List<TranslationActivityRecord>();
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            var activityAt = PawlyCATDatabase.ParseTimestamp(reader.GetString(0));
            var words = reader.GetInt32(1);
            var status = reader.GetString(2);
            records.Add(new TranslationActivityRecord(activityAt, words, status));
        }

        return TranslationActivityAggregator.Build(records, weeks, todayLocal, timeZone);
    }

    private static async Task RecordTranslationActivityAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        SegmentDto segment,
        CancellationToken token)
    {
        var wordCount = TextUnitCounter.CountUnits(segment.TargetText);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        if (wordCount > 0)
        {
            command.CommandText = """
                INSERT INTO translation_activity (segment_id, project_id, word_count, status, activity_at)
                VALUES ($segmentId, $projectId, $wordCount, $status, $activityAt)
                ON CONFLICT(segment_id) DO UPDATE SET
                    project_id = excluded.project_id,
                    word_count = excluded.word_count,
                    status = excluded.status,
                    activity_at = excluded.activity_at;
                """;
            command.Parameters.AddWithValue("$segmentId", segment.Id);
            command.Parameters.AddWithValue("$projectId", segment.ProjectId);
            command.Parameters.AddWithValue("$wordCount", wordCount);
            command.Parameters.AddWithValue("$status", segment.Status.ToString());
            command.Parameters.AddWithValue("$activityAt", segment.UpdatedAt.ToString("O", CultureInfo.InvariantCulture));
        }
        else
        {
            command.CommandText = "DELETE FROM translation_activity WHERE segment_id = $segmentId;";
            command.Parameters.AddWithValue("$segmentId", segment.Id);
        }

        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    internal static ExportDocumentPreflightResult Preflight(DocumentExportContext snapshot, CancellationToken token) =>
        DocumentCodecRegistry.Resolve(snapshot.Format).Preflight(snapshot, token);

    public async Task<ExportDocumentResult> ExportAsync(string documentId, string outputPath, CancellationToken token, bool txtOnly = false, bool allowFormatLoss = false)
    {
        var snapshot = await ReadExportSnapshot(documentId, txtOnly, token).ConfigureAwait(false);
        return await ExportSnapshotAsync(documentId, outputPath, snapshot, allowFormatLoss, token).ConfigureAwait(false);
    }

    internal async Task<ExportDocumentResult> ExportSnapshotAsync(string documentId, string outputPath,
        DocumentExportContext snapshot, bool allowFormatLoss, CancellationToken token)
    {
        var path = FullPath(outputPath);
        if (new[] { database.FilePath, database.TmFilePath, database.TbFilePath }.Any(file =>
            new[] { file, file + "-wal", file + "-shm", file + "-journal" }.Any(protectedPath =>
                string.Equals(path, protectedPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))))
            throw new CommandException("validation_error", "The export path must not overwrite the PawlyCAT database.");
        var codec = DocumentCodecRegistry.Resolve(snapshot.Format);
        var risks = codec.Preflight(snapshot, token);
        if (risks.ProtectedContentRiskCount > 0 && allowFormatLoss)
            throw new CommandException("protected_content_mapping_required", "Protected content requires a valid translation mapping.");
        if (!allowFormatLoss && (risks.FormatLossCount > 0 || risks.ProtectedContentRiskCount > 0))
            throw new CommandException("format_loss_confirmation_required", "Export would lose formatting or protected content mapping.");
        var exportedBytes = codec.Export(snapshot, token);
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".pawlycat-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, exportedBytes, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        return new(documentId, path, snapshot.Segments.Count);
    }

    private async Task<DocumentExportContext> ReadExportSnapshot(string documentId, bool txtOnly, CancellationToken token)
    {
        string format;
        string skeletonJson;
        byte[]? original;
        var contexts = new Dictionary<int, string?>();
        IReadOnlyList<SegmentDto> segments;
        // Read skeleton and translations from the same SQLite snapshot.
        using (var connection = await database.OpenAsync(token).ConfigureAwait(false))
        using (var transaction = connection.BeginTransaction(deferred: true))
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT format, skeleton_json, source_blob FROM documents WHERE id = $id;";
            command.Parameters.AddWithValue("$id", documentId);
            using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(token).ConfigureAwait(false)) throw NotFound("document", documentId);
                format = reader.GetString(0);
                if (txtOnly && format != "txt") throw new CommandException("unsupported_format", "document.export_txt requires a TXT document.");
                skeletonJson = reader.IsDBNull(1) ? "{}" : reader.GetString(1);
                original = reader.IsDBNull(2) ? null : (byte[])reader[2];
            }
            segments = await ReadSegments(connection, transaction, documentId, token).ConfigureAwait(false);
            if (format != "txt")
            {
                using var contextCommand = connection.CreateCommand();
                contextCommand.Transaction = transaction;
                contextCommand.CommandText = "SELECT seq, context_json FROM segments WHERE document_id = $id;";
                contextCommand.Parameters.AddWithValue("$id", documentId);
                using var reader = await contextCommand.ExecuteReaderAsync(token).ConfigureAwait(false);
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                    contexts[reader.GetInt32(0)] = reader.IsDBNull(1) ? null : reader.GetString(1);
            }
            transaction.Commit();
        }
        return new(format, skeletonJson, original, segments, contexts);
    }

    private static async Task<IReadOnlyList<SegmentDto>> ReadSegments(SqliteConnection connection, SqliteTransaction? transaction,
        string documentId, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {SegmentColumns} FROM segments WHERE document_id = $id ORDER BY seq;";
        command.Parameters.AddWithValue("$id", documentId);
        using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var result = new List<SegmentDto>();
        while (await reader.ReadAsync(token).ConfigureAwait(false)) result.Add(ReadSegment(reader));
        return result;
    }

    private static async Task EnsureExists(SqliteConnection connection, SqliteTransaction? transaction, string table,
        string id, string entity, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT 1 FROM {table} WHERE id = $id;"; // table is an internal constant.
        command.Parameters.AddWithValue("$id", id);
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is null) throw NotFound(entity, id);
    }

    private static async Task TouchProject(SqliteConnection connection, SqliteTransaction transaction, string projectId,
        string now, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE projects SET updated_at = $now WHERE id = $id;";
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$id", projectId);
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    private static DocumentDto ReadDocument(SqliteDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5),
        PawlyCATDatabase.ParseTimestamp(reader.GetString(6)), PawlyCATDatabase.ParseTimestamp(reader.GetString(7)),
        reader.GetInt32(8), reader.GetInt32(9));

    private static SegmentDto ReadSegment(SqliteDataReader reader)
    {
        var context = reader.IsDBNull(8) ? null : JsonSerializer.Deserialize<SegmentContextHeader>(reader.GetString(8));
        return new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), reader.GetString(4), reader.GetString(5),
            Enum.Parse<SegmentStatus>(reader.GetString(6)), PawlyCATDatabase.ParseTimestamp(reader.GetString(7)), context?.Location, context?.HasTags ?? false);
    }

    private static string FullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch (ArgumentException) { throw new CommandException("validation_error", "A valid file path is required."); }
    }
    private static CommandException NotFound(string entity, string id) => new($"{entity}_not_found", $"{entity} '{id}' was not found.");
}
