using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PawlyCAT.Core;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;
using Xunit.Abstractions;

namespace PawlyCAT.Tests;

public sealed class DocumentCommandTests(ITestOutputHelper output) : IDisposable
{
    private readonly DocumentTestWorkspace _workspace = new();

    [Theory]
    [InlineData(false, "\n")]
    [InlineData(true, "\n")]
    [InlineData(false, "\r\n")]
    [InlineData(true, "\r\n")]
    public async Task ImportAndExportPreserveBytesAndPublishEvent(bool bom, string ending)
    {
        var text = $"{ending} \t{ending}\t  Hello 世界  \t{ending}{ending} Goodbye \t";
        var project = await _workspace.CreateProject();
        var path = await _workspace.WriteTxt(text, bom);
        DocumentImportedEvent? importedEvent = null;
        _workspace.Runtime.Events.Subscribe<DocumentImportedEvent>(value => importedEvent = value);
        var imported = await _workspace.Execute<ImportTxtDocumentInput, ImportDocumentResult>(
            "document.import_txt", new(project.Id, path));
        Assert.Equal(2, imported.SegmentCount);
        Assert.Equal(imported.Document, importedEvent!.Document);
        Assert.Equal(2, importedEvent.SegmentCount);
        Assert.Equal(ending, imported.Document.LineEnding);
        Assert.Equal(path, imported.Document.SourcePath);
        Assert.Equal("txt", imported.Document.Format);
        Assert.Equal("source.txt", imported.Document.Name);
        var segments = await Segments(imported.Document.Id);
        Assert.Equal(new[] { "Hello 世界", "Goodbye" }, segments.Select(segment => segment.SourceText));
        Assert.Equal(new[] { 1, 2 }, segments.Select(segment => segment.Seq));
        Assert.All(segments, segment =>
        {
            Assert.Equal(project.Id, segment.ProjectId);
            Assert.Equal(imported.Document.Id, segment.DocumentId);
            Assert.Equal("", segment.TargetText);
            Assert.Equal(SegmentStatus.Draft, segment.Status);
        });
        var result = await Export(imported.Document.Id);
        Assert.Equal(2, result.ExportedSegmentCount);
        Assert.Equal(await File.ReadAllBytesAsync(path), await File.ReadAllBytesAsync(result.OutputPath));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData(" \t\r\n\r\n  ")]
    [InlineData("no trailing newline")]
    [InlineData("a\r\nb\nc\r\n")]
    [InlineData("a\n\n")]
    public async Task EmptyWhitespaceAndMixedEndingDocumentsRoundTrip(string text)
    {
        var project = await _workspace.CreateProject();
        var path = await _workspace.WriteTxt(text, bom: true);
        var imported = await _workspace.Execute<ImportTxtDocumentInput, ImportDocumentResult>("document.import_txt", new(project.Id, path));
        var exported = await Export(imported.Document.Id);
        Assert.Equal(await File.ReadAllBytesAsync(path), await File.ReadAllBytesAsync(exported.OutputPath));
        var documents = await _workspace.Execute<ListDocumentsInput, IReadOnlyList<DocumentDto>>("document.list", new(project.Id));
        Assert.Equal(imported.SegmentCount, Assert.Single(documents).SegmentCount);
    }

    [Fact]
    public async Task UpdateConfirmProgressEventsAndExportPersistAcrossRuntimes()
    {
        var imported = await Import("  First  \n\tSecond\t\nThird");
        var segments = await Segments(imported.Document.Id);
        var events = new List<SegmentUpdatedEvent>();
        _workspace.Runtime.Events.Subscribe<SegmentUpdatedEvent>(events.Add);
        var updated = await _workspace.Execute<UpdateSegmentInput, SegmentDto>("segment.update", new(segments[0].Id, "第一"));
        Assert.Equal(SegmentStatus.Translated, updated.Status);
        var confirmed = await _workspace.Execute<ConfirmSegmentInput, SegmentDto>("segment.confirm", new(updated.Id));
        Assert.Equal("第一", confirmed.TargetText);
        Assert.Equal(SegmentStatus.Confirmed, confirmed.Status);
        var second = await _workspace.Execute<ConfirmSegmentInput, SegmentDto>("segment.confirm", new(segments[1].Id, "第二"));
        Assert.Equal(SegmentStatus.Confirmed, second.Status);
        Assert.Equal(second, events.Last().Segment);
        Assert.Equal(3, events.Count);
        var documents = await _workspace.Execute<ListDocumentsInput, IReadOnlyList<DocumentDto>>("document.list", new(imported.Document.ProjectId));
        Assert.Equal(2, Assert.Single(documents).ConfirmedCount);
        var exported = await Export(imported.Document.Id);
        Assert.Equal("  第一  \n\t第二\t\nThird", await File.ReadAllTextAsync(exported.OutputPath));
        var runtime = new PawlyCATRuntime(_workspace.DatabasePath);
        var persisted = await runtime.Commands.ExecuteAsync<ListSegmentsInput, IReadOnlyList<SegmentDto>>("segment.list", new(imported.Document.Id));
        Assert.True(persisted.Success);
        Assert.Equal("第一", persisted.Data![0].TargetText);
        Assert.Equal(SegmentStatus.Confirmed, persisted.Data[0].Status);
        Assert.True(Assert.Single(documents).UpdatedAt >= imported.Document.UpdatedAt);
    }

    [Fact]
    public async Task UpdatingConfirmedTranslationResetsStatusUnlessExplicitlyProvided()
    {
        var imported = await Import("source");
        var id = (await Segments(imported.Document.Id))[0].Id;
        await _workspace.Execute<ConfirmSegmentInput, SegmentDto>("segment.confirm", new(id, "confirmed"));
        var translated = await _workspace.Execute<UpdateSegmentInput, SegmentDto>("segment.update", new(id, "edited"));
        Assert.Equal(SegmentStatus.Translated, translated.Status);
        var draft = await _workspace.Execute<UpdateSegmentInput, SegmentDto>("segment.update", new(id, ""));
        Assert.Equal(SegmentStatus.Draft, draft.Status);
        var explicitStatus = await _workspace.Execute<UpdateSegmentInput, SegmentDto>("segment.update", new(id, "", SegmentStatus.Confirmed));
        Assert.Equal(SegmentStatus.Confirmed, explicitStatus.Status);
        var exported = await Export(imported.Document.Id);
        Assert.Equal("source", await File.ReadAllTextAsync(exported.OutputPath));
    }

    [Fact]
    public async Task DeleteDocumentPublishesAndCascadesAndDeleteProjectCascades()
    {
        var imported = await Import("a\nb");
        DocumentDeletedEvent? deletedEvent = null;
        _workspace.Runtime.Events.Subscribe<DocumentDeletedEvent>(value => deletedEvent = value);
        var deleted = await _workspace.Execute<DeleteDocumentInput, DeleteDocumentResult>("document.delete", new(imported.Document.Id));
        Assert.Equal(imported.Document.Id, deleted.DocumentId);
        Assert.Equal(imported.Document.ProjectId, deletedEvent!.ProjectId);
        Assert.Equal(imported.Document.Id, deletedEvent.DocumentId);
        Assert.Equal(0L, await Count("segments"));
        Assert.Equal(0L, await Count("documents"));
        var path = await _workspace.WriteTxt("c\nd");
        await _workspace.Execute<ImportTxtDocumentInput, ImportDocumentResult>("document.import_txt", new(imported.Document.ProjectId, path));
        await _workspace.Execute<DeleteProjectInput, DeleteProjectResult>("project.delete", new(imported.Document.ProjectId));
        Assert.Equal(0L, await Count("segments"));
        Assert.Equal(0L, await Count("documents"));
    }

    [Fact]
    public async Task TenThousandLinesImportAndRoundTripUsingBatchTransaction()
    {
        var text = string.Join("\r\n", Enumerable.Range(1, 10000).Select(index => $"  Line {index} \t")) + "\r\n";
        var project = await _workspace.CreateProject();
        var path = await _workspace.WriteTxt(text);
        var stopwatch = Stopwatch.StartNew();
        var imported = await _workspace.Execute<ImportTxtDocumentInput, ImportDocumentResult>("document.import_txt", new(project.Id, path));
        stopwatch.Stop();
        output.WriteLine($"10,000-line import: {stopwatch.ElapsedMilliseconds} ms");
        Assert.Equal(10000, imported.SegmentCount);
        var segments = await Segments(imported.Document.Id);
        Assert.Equal(10000, segments.Count);
        Assert.Equal(Enumerable.Range(1, 10000), segments.Select(segment => segment.Seq));
        Assert.Equal("Line 10000", segments[^1].SourceText);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30), "10,000-line transaction should complete within 30 seconds.");
        var exported = await Export(imported.Document.Id);
        Assert.Equal(await File.ReadAllBytesAsync(path), await File.ReadAllBytesAsync(exported.OutputPath));
    }

    [Fact]
    public async Task ImportRollsBackDocumentAndEarlierSegmentsOnDatabaseFailure()
    {
        var project = await _workspace.CreateProject();
        using (var connection = OpenConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TRIGGER fail_import BEFORE INSERT ON segments WHEN NEW.seq = 3
                BEGIN SELECT RAISE(ABORT, 'Injected insertion failure'); END;
                """;
            command.ExecuteNonQuery();
        }
        var events = 0;
        _workspace.Runtime.Events.Subscribe<DocumentImportedEvent>(_ => events++);
        var path = await _workspace.WriteTxt("one\ntwo\nthree\nfour");
        var result = await _workspace.Runtime.Commands.ExecuteAsync<ImportTxtDocumentInput, ImportDocumentResult>("document.import_txt", new(project.Id, path));
        Assert.Equal("storage_error", result.Error!.Code);
        Assert.Equal(0L, await Count("documents"));
        Assert.Equal(0L, await Count("segments"));
        Assert.Equal(0, events);
    }

    [Fact]
    public async Task MissingEntitiesAndInvalidTargetsReturnErrorsWithoutEvents()
    {
        var imported = await Import("source");
        var segment = (await Segments(imported.Document.Id))[0];
        var events = 0;
        _workspace.Runtime.Events.Subscribe<SegmentUpdatedEvent>(_ => events++);
        var invalid = await _workspace.Runtime.Commands.ExecuteAsync<UpdateSegmentInput, SegmentDto>("segment.update", new(segment.Id, "a\nb"));
        Assert.Equal("validation_error", invalid.Error!.Code);
        var invalidStatus = await _workspace.Runtime.Commands.ExecuteAsync<UpdateSegmentInput, SegmentDto>("segment.update", new(segment.Id, "text", (SegmentStatus)99));
        Assert.Equal("validation_error", invalidStatus.Error!.Code);
        var nullTarget = await _workspace.Runtime.Commands.ExecuteAsync<UpdateSegmentInput, SegmentDto>("segment.update", new(segment.Id, null!));
        Assert.Equal("validation_error", nullTarget.Error!.Code);
        var missing = await _workspace.Runtime.Commands.ExecuteAsync<ConfirmSegmentInput, SegmentDto>("segment.confirm", new("missing"));
        Assert.Equal("segment_not_found", missing.Error!.Code);
        Assert.Equal(0, events);
        Assert.Equal("", (await Segments(imported.Document.Id))[0].TargetText);
        foreach (var (command, json, code) in new[]
        {
            ("document.list", "{\"projectId\":\"missing\"}", "project_not_found"),
            ("document.delete", "{\"documentId\":\"missing\"}", "document_not_found"),
            ("segment.list", "{\"documentId\":\"missing\"}", "document_not_found"),
            ("segment.update", "{\"segmentId\":\"missing\",\"targetText\":\"text\"}", "segment_not_found"),
            ("segment.confirm", "{\"segmentId\":\" \"}", "validation_error"),
            ("segment.update", "{\"segmentId\":\"id\",\"targetText\":\"text\",\"status\":\"Invalid\"}", "validation_error")
        })
        {
            var result = await _workspace.Runtime.Commands.ExecuteJsonAsync(command, json);
            Assert.Equal(code, result.Error!.Code);
        }
    }

    [Theory]
    [InlineData("bad.txt", new byte[] { 0xFF, 0xFE, 0x41, 0x00 }, "invalid_encoding")]
    [InlineData("bad.txt", new byte[] { 0xC3, 0x28 }, "invalid_encoding")]
    [InlineData("bad.txt", new byte[] { 0x61, 0x0D, 0x62 }, "unsupported_line_ending")]
    [InlineData("bad.csv", new byte[] { 0x61 }, "unsupported_format")]
    public async Task UnsupportedFilesDoNotWriteData(string name, byte[] bytes, string code)
    {
        var project = await _workspace.CreateProject();
        var path = _workspace.PathFor(name);
        await File.WriteAllBytesAsync(path, bytes);
        var result = await _workspace.Runtime.Commands.ExecuteAsync<ImportTxtDocumentInput, ImportDocumentResult>("document.import_txt", new(project.Id, path));
        Assert.Equal(code, result.Error!.Code);
        Assert.Equal(0L, await Count("documents"));
    }

    [Fact]
    public async Task FileErrorsAndExportDatabaseProtectionAreReported()
    {
        var imported = await Import("source");
        var missingFile = await _workspace.Runtime.Commands.ExecuteAsync<ImportTxtDocumentInput, ImportDocumentResult>("document.import_txt",
            new(imported.Document.ProjectId, _workspace.PathFor("absent.txt")));
        Assert.Equal("file_not_found", missingFile.Error!.Code);
        var protectedPath = await _workspace.Runtime.Commands.ExecuteAsync<ExportTxtDocumentInput, ExportDocumentResult>("document.export_txt",
            new(imported.Document.Id, _workspace.DatabasePath));
        Assert.Equal("validation_error", protectedPath.Error!.Code);
        var missingOutput = await _workspace.Runtime.Commands.ExecuteAsync<ExportTxtDocumentInput, ExportDocumentResult>("document.export_txt",
            new(imported.Document.Id, _workspace.PathFor("absent/output.txt")));
        Assert.Equal("file_error", missingOutput.Error!.Code);
        var missingDocument = await _workspace.Runtime.Commands.ExecuteAsync<ExportTxtDocumentInput, ExportDocumentResult>("document.export_txt",
            new("missing", _workspace.PathFor("output.txt")));
        Assert.Equal("document_not_found", missingDocument.Error!.Code);
        Assert.False(File.Exists(_workspace.PathFor("output.txt")));
        Assert.Empty(Directory.GetFiles(_workspace.DirectoryPath, ".pawlycat-*.tmp"));
    }

    [Fact]
    public async Task Slice1DatabaseIsExtendedWithoutLosingExistingProjects()
    {
        var path = _workspace.PathFor("slice1.db");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE projects (id TEXT PRIMARY KEY, name TEXT NOT NULL, source_lang TEXT NOT NULL,
                    target_lang TEXT NOT NULL, description TEXT, created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL, last_opened_at TEXT);
                INSERT INTO projects VALUES ('existing', 'Existing project', 'en', 'zh', NULL,
                    '2026-01-01T00:00:00.0000000+00:00', '2026-01-01T00:00:00.0000000+00:00', NULL);
                """;
            command.ExecuteNonQuery();
        }
        var runtime = new PawlyCATRuntime(path);
        var projects = await runtime.Commands.ExecuteAsync<ListProjectsInput, IReadOnlyList<ProjectDto>>("project.list", new());
        Assert.Equal("existing", Assert.Single(projects.Data!).Id);
        var imported = await runtime.Commands.ExecuteAsync<ImportTxtDocumentInput, ImportDocumentResult>("document.import_txt",
            new("existing", await _workspace.WriteTxt("source")));
        Assert.True(imported.Success, imported.Error?.Message);
        Assert.Equal(1, imported.Data!.SegmentCount);
    }

    [Fact]
    public async Task MissingProjectAndCancelledImportLeaveNoDocumentsOrEvents()
    {
        var path = await _workspace.WriteTxt("one\ntwo");
        var notifications = 0;
        _workspace.Runtime.Events.Subscribe<DocumentImportedEvent>(_ => notifications++);
        var missing = await _workspace.Runtime.Commands.ExecuteAsync<ImportTxtDocumentInput, ImportDocumentResult>("document.import_txt", new("missing", path));
        Assert.Equal("project_not_found", missing.Error!.Code);
        var project = await _workspace.CreateProject();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = await _workspace.Runtime.Commands.ExecuteAsync<ImportTxtDocumentInput, ImportDocumentResult>("document.import_txt",
            new(project.Id, path), cancellation.Token);
        Assert.Equal("cancelled", cancelled.Error!.Code);
        Assert.Equal(0L, await Count("documents"));
        Assert.Equal(0L, await Count("segments"));
        Assert.Equal(0, notifications);
    }

    [Fact]
    public async Task ConfirmWithExplicitEmptyTargetClearsTranslationAndExportReplacesExistingFile()
    {
        var imported = await Import("  source  \n");
        var segmentId = (await Segments(imported.Document.Id))[0].Id;
        await _workspace.Execute<UpdateSegmentInput, SegmentDto>("segment.update", new(segmentId, "translation"));
        var confirmed = await _workspace.Execute<ConfirmSegmentInput, SegmentDto>("segment.confirm", new(segmentId, ""));
        Assert.Equal(SegmentStatus.Confirmed, confirmed.Status);
        Assert.Equal("", confirmed.TargetText);
        await File.WriteAllTextAsync(_workspace.PathFor("export.txt"), "old contents");
        var exported = await Export(imported.Document.Id);
        Assert.Equal("  source  \n", await File.ReadAllTextAsync(exported.OutputPath));
        Assert.Empty(Directory.GetFiles(_workspace.DirectoryPath, ".pawlycat-*.tmp"));
    }

    [Fact]
    public void AllCommandsExportSchemasAndSegmentStatusIsStringEnum()
    {
        var definitions = _workspace.Runtime.Commands.ExportDefinitions();
        Assert.Equal(39, definitions.Count);
        var definition = Assert.Single(definitions, item => item.Name == "segment.update");
        var schema = definition.InputSchema.ToJsonString();
        Assert.Contains("Confirmed", schema, StringComparison.Ordinal);
        Assert.Contains("Translated", schema, StringComparison.Ordinal);
        Assert.Equal("\"Confirmed\"", JsonSerializer.Serialize(SegmentStatus.Confirmed));
    }

    private async Task<ImportDocumentResult> Import(string text)
    {
        var project = await _workspace.CreateProject();
        return await _workspace.Execute<ImportTxtDocumentInput, ImportDocumentResult>("document.import_txt",
            new(project.Id, await _workspace.WriteTxt(text)));
    }
    private Task<IReadOnlyList<SegmentDto>> Segments(string documentId) =>
        _workspace.Execute<ListSegmentsInput, IReadOnlyList<SegmentDto>>("segment.list", new(documentId));
    private Task<ExportDocumentResult> Export(string documentId) =>
        _workspace.Execute<ExportTxtDocumentInput, ExportDocumentResult>("document.export_txt", new(documentId, _workspace.PathFor("export.txt")));
    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = _workspace.DatabasePath, Pooling = false, ForeignKeys = true }.ToString());
        connection.Open();
        return connection;
    }
    private async Task<long> Count(string table)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table};";
        return (long)(await command.ExecuteScalarAsync())!;
    }
    public void Dispose() => _workspace.Dispose();
}
