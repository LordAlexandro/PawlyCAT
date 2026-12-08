using System.Diagnostics;
using System.Text.Json;
using PawlyCAT.Cli;
using PawlyCAT.Core.Agent;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Ipc;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TranslationMemory;

namespace PawlyCAT.Tests;

public sealed class SegmentReplacementTests : IDisposable
{
    private readonly DocumentTestWorkspace _workspace = new();

    [Fact]
    public void FindsOrderedLiteralMatchesInSelectedFieldsAndStatuses()
    {
        var tagged = new SegmentDto("office", "doc", "project", 2,
            "<g id=\"1\">a&amp;</g><x id=\"2\"/><g id=\"3\">B</g>",
            "<g id=\"1\">A&amp;</g><x id=\"2\"/><g id=\"3\">b</g>", SegmentStatus.Confirmed, default, HasTags: true);
        var plain = new SegmentDto("plain", "doc", "project", 1, "A&b A&B", "a&b",
            SegmentStatus.Translated, default);

        var hits = SegmentSearch.Find([tagged, plain], new("a&b"));
        Assert.Equal(new SegmentSearchHit[]
        {
            new("plain", SegmentSearchField.Source, 0, 3),
            new("plain", SegmentSearchField.Source, 4, 3),
            new("plain", SegmentSearchField.Target, 0, 3),
            new("office", SegmentSearchField.Source, 0, 3),
            new("office", SegmentSearchField.Target, 0, 3)
        }, hits);
        Assert.Empty(SegmentSearch.Find([tagged, plain], new("a&b", SegmentSearchField.Target, true, SegmentSearchStatusFilter.Confirmed)));
        Assert.Single(SegmentSearch.Find([tagged, plain], new("a&b", SegmentSearchField.Target, true, SegmentSearchStatusFilter.Unconfirmed)));
        Assert.Equal("validation_error", Assert.Throws<CommandException>(() => SegmentSearch.Find([plain], new(""))).Code);
    }

    [Fact]
    public async Task AppliesInSequenceAndUndoesTextAndStatusWithPostCommitEvents()
    {
        var (document, first, second) = await CreateTxt();
        first = await SetTarget(first, "word", SegmentStatus.Confirmed);
        second = await SetTarget(second, "WORD word");
        var original = new[] { first, second };

        var notifications = new List<(SegmentDto Segment, IReadOnlyList<SegmentDto> Snapshot)>();
        using var changed = _workspace.Runtime.Events.Subscribe<SegmentUpdatedEvent>(change =>
            notifications.Add((change.Segment, List(document).GetAwaiter().GetResult())));
        var tmWrites = 0;
        using var tm = _workspace.Runtime.Events.Subscribe<TmEntryUpsertedEvent>(_ => tmWrites++);
        var preview = await Preview(document, "word", "");
        Assert.Equal(original.Select(s => s.Id), preview.Rows.Select(row => row.SegmentId));
        Assert.All(preview.Rows, row => Assert.Null(row.ValidationCode));
        Assert.Equal(first.UpdatedAt, preview.Rows[0].UpdatedAt);
        Assert.Empty(notifications);

        var applied = await _workspace.Execute<SegmentReplaceApplyInput, SegmentReplaceApplyResult>(SegmentCommandNames.ReplaceApply,
            new(document, preview.PreviewId, [second.Id, first.Id]));
        Assert.Equal(original.Select(s => s.Id), applied.Segments.Select(s => s.Id));
        Assert.Equal("", applied.Segments[0].TargetText);
        Assert.Equal(SegmentStatus.Draft, applied.Segments[0].Status);
        Assert.Equal(" ", applied.Segments[1].TargetText);
        Assert.Equal(SegmentStatus.Translated, applied.Segments[1].Status);
        Assert.Equal(applied.Segments, notifications.Select(n => n.Segment));
        Assert.All(notifications, n => Assert.Equal(applied.Segments, n.Snapshot));

        notifications.Clear();
        var restored = await _workspace.Execute<SegmentReplaceUndoInput, SegmentReplaceUndoResult>(SegmentCommandNames.ReplaceUndo,
            new(document, applied.UndoId));
        Assert.Equal(original, restored.Segments.Select((segment, index) =>
        {
            Assert.True(segment.UpdatedAt > applied.Segments[index].UpdatedAt);
            return segment with { UpdatedAt = original[index].UpdatedAt };
        }));
        Assert.Equal(restored.Segments, notifications.Select(n => n.Segment));
        Assert.All(notifications, n => Assert.Equal(restored.Segments, n.Snapshot));
        Assert.Equal(0, tmWrites);
        Assert.Equal("replace_undo_unavailable", (await ExecuteUndo(document, applied.UndoId)).Error?.Code);
        Assert.Equal("replace_preview_unavailable", (await ExecuteApply(document, preview.PreviewId, [first.Id])).Error?.Code);
    }

    [Fact]
    public async Task RejectsCrossDocumentSelectionAndRollsBackStalePreviewAndUndo()
    {
        var (document, first, second) = await CreateTxt();
        var (otherDocument, foreign, _) = await CreateTxt();
        first = await SetTarget(first, "hit");
        second = await SetTarget(second, "hit");
        var preview = await Preview(document, "hit", "next");
        Assert.Equal("replace_preview_unavailable", (await ExecuteApply(otherDocument, preview.PreviewId, [first.Id])).Error?.Code);
        Assert.Equal("replace_conflict", (await ExecuteApply(document, preview.PreviewId, [first.Id, foreign.Id])).Error?.Code);

        // A repeated write with identical text and status still invalidates its old version.
        var updatedSecond = await SetTarget(second, "hit");
        Assert.True(updatedSecond.UpdatedAt > second.UpdatedAt);
        var eventCount = 0;
        using var subscription = _workspace.Runtime.Events.Subscribe<SegmentUpdatedEvent>(_ => eventCount++);
        Assert.Equal("replace_conflict", (await ExecuteApply(document, preview.PreviewId, [first.Id, second.Id])).Error?.Code);
        Assert.Equal(new[] { first, updatedSecond }, await List(document));
        Assert.Equal(0, eventCount);

        var fresh = await Preview(document, "hit", "next");
        var applied = (await ExecuteApply(document, fresh.PreviewId, [first.Id, second.Id])).Data!;
        updatedSecond = await SetTarget(second, "newer", SegmentStatus.Confirmed);
        eventCount = 0;
        Assert.Equal("replace_conflict", (await ExecuteUndo(document, applied.UndoId)).Error?.Code);
        Assert.Equal("replace_conflict", (await ExecuteUndo(document, applied.UndoId)).Error?.Code);
        Assert.Equal(new[] { applied.Segments[0], updatedSecond }, await List(document));
        Assert.Equal(0, eventCount);
    }

    [Fact]
    public async Task ConcurrentApplyConsumesPreviewOnceEvenForDisjointSelections()
    {
        var (document, first, second) = await CreateTxt();
        first = await SetTarget(first, "hit", SegmentStatus.Confirmed);
        second = await SetTarget(second, "hit");
        var confirmed = await _workspace.Execute<SegmentReplacePreviewInput, SegmentReplacePreviewResult>(
            SegmentCommandNames.ReplacePreview, new(document, "hit", "new", StatusFilter: SegmentSearchStatusFilter.Confirmed));
        Assert.Equal(first.Id, Assert.Single(confirmed.Rows).SegmentId);

        var preview = await Preview(document, "hit", "new");
        var results = await Task.WhenAll(
            Task.Run(() => ExecuteApply(document, preview.PreviewId, [first.Id])),
            Task.Run(() => ExecuteApply(document, preview.PreviewId, [second.Id])));
        var winner = Assert.Single(results, result => result.Success).Data!;
        Assert.Equal("replace_preview_unavailable", Assert.Single(results, result => !result.Success).Error?.Code);
        Assert.Single(await List(document), segment => segment.TargetText == "new");
        Assert.True((await ExecuteUndo(document, winner.UndoId)).Success);
    }

    [Fact]
    public async Task InvalidAndCancelledOperationsKeepExistingReceiptAndPreview()
    {
        var (document, first, second) = await CreateTxt();
        first = await SetTarget(first, "hit");
        second = await SetTarget(second, "hit");
        var preview = await Preview(document, "hit", "new");
        var invalid = await Preview(document, "hit", "a\nb");
        Assert.All(invalid.Rows, row => Assert.Equal("txt_multiline", row.ValidationCode));
        Assert.Equal("txt_multiline", (await ExecuteApply(document, invalid.PreviewId, [first.Id, second.Id])).Error?.Code);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Equal("cancelled", (await ExecuteApply(document, preview.PreviewId, [first.Id], cancellation.Token)).Error?.Code);
        Assert.Equal(new[] { first, second }, await List(document));
        var applied = (await ExecuteApply(document, preview.PreviewId, [first.Id, second.Id])).Data!;
        Assert.Equal("cancelled", (await ExecuteUndo(document, applied.UndoId, cancellation.Token)).Error?.Code);
        Assert.Equal(applied.Segments, await List(document));
        Assert.True((await ExecuteUndo(document, applied.UndoId)).Success);
    }

    [Theory]
    [InlineData("docx")]
    [InlineData("xlsx")]
    [InlineData("pptx")]
    public async Task OfficeReplacementReusesExportSchemaAndEscapesXml(string format)
    {
        var project = await _workspace.CreateProject();
        var path = _workspace.PathFor("source." + format);
        await File.WriteAllBytesAsync(path, OfficeFixtures.Create(format));
        var imported = await _workspace.Execute<ImportDocumentInput, ImportDocumentResult>("document.import", new(project.Id, path));
        var document = imported.Document.Id;
        var segment = (await List(document))[0];
        Assert.True(segment.HasTags);
        var source = System.Xml.Linq.XElement.Parse("<root>" + segment.SourceText + "</root>");
        var firstRun = source.Elements("g").First();
        var search = firstRun.Value;
        var before = await SetTarget(segment, segment.SourceText, SegmentStatus.Confirmed);
        var preview = await Preview(document, search, "<&>\r\n");
        var row = Assert.Single(preview.Rows);
        Assert.Null(row.ValidationCode);
        Assert.Equal(before.Location, row.Location);
        var after = System.Xml.Linq.XElement.Parse("<root>" + row.AfterTarget + "</root>");
        Assert.Equal("<&>\r\n", after.Elements("g").First().Value);
        Assert.Equal(source.Elements().Select(el => (el.Name, (string?)el.Attribute("id"))),
            after.Elements().Select(el => (el.Name, (string?)el.Attribute("id"))));
        var applied = (await ExecuteApply(document, preview.PreviewId, [segment.Id])).Data!;
        var preflight = await _workspace.Execute<ExportDocumentPreflightInput, ExportDocumentPreflightResult>(
            "document.export_preflight", new(document));
        Assert.Equal(new ExportDocumentPreflightResult(0, 0), preflight);
        Assert.True((await ExecuteUndo(document, applied.UndoId)).Success);
        Assert.Equal(before.TargetText, (await List(document))[0].TargetText);
    }

    [Fact]
    public async Task OfficeCrossBoundaryAndMalformedTargetsReportReasons()
    {
        var project = await _workspace.CreateProject();
        var path = _workspace.PathFor("source.docx");
        await File.WriteAllBytesAsync(path, OfficeFixtures.Create("docx"));
        var imported = await _workspace.Execute<ImportDocumentInput, ImportDocumentResult>("document.import", new(project.Id, path));
        var document = imported.Document.Id;
        var segment = (await List(document))[0];
        var before = await SetTarget(segment, segment.SourceText);
        var visible = string.Concat(System.Xml.Linq.XElement.Parse("<root>" + before.TargetText + "</root>").Elements("g").Select(run => run.Value));
        var preview = await Preview(document, visible, "new");
        var row = Assert.Single(preview.Rows);
        Assert.Equal("office_protected_boundary", row.ValidationCode);
        Assert.Equal(row.ValidationCode, (await ExecuteApply(document, preview.PreviewId, [before.Id])).Error?.Code);
        Assert.Equal(before, (await List(document))[0]);
        var malformed = await SetTarget(segment, "plain target");
        var malformedPreview = await Preview(document, "plain", "new");
        Assert.Equal("office_invalid_tags", Assert.Single(malformedPreview.Rows).ValidationCode);
        Assert.Equal(malformed, (await List(document))[0]);
    }

    [Fact]
    public async Task LifecycleDiscardsOnlyOwnedReceiptsAndDeleteClearsDocument()
    {
        var (document, first, _) = await CreateTxt();
        first = await SetTarget(first, "hit");
        var firstPreview = await Preview(document, "hit", "first");
        var secondPreview = await Preview(document, "hit", "second");
        _workspace.Runtime.Events.Publish(new SegmentReplaceDiscardedEvent(document, firstPreview.PreviewId));
        Assert.Equal("replace_preview_unavailable", (await ExecuteApply(document, firstPreview.PreviewId, [first.Id])).Error?.Code);
        var applied = (await ExecuteApply(document, secondPreview.PreviewId, [first.Id])).Data!;
        var pending = await Preview(document, "second", "new");
        await _workspace.Execute<DeleteDocumentInput, DeleteDocumentResult>("document.delete", new(document));
        Assert.Equal("replace_preview_unavailable", (await ExecuteApply(document, pending.PreviewId, [first.Id])).Error?.Code);
        Assert.Equal("replace_undo_unavailable", (await ExecuteUndo(document, applied.UndoId)).Error?.Code);
    }

    [Fact]
    public async Task NewCommandsAreRegisteredLocallyAndExcludedFromAgentAndIpc()
    {
        var runtime = _workspace.Runtime;
        var gateway = new AgentToolGateway(runtime.Commands);
        var approvals = 0;
        await using var server = AgentIpcServer.Start(runtime, (_, _, _) => { approvals++; return Task.FromResult(true); });
        foreach (var (name, permission) in new[]
        {
            (SegmentCommandNames.ReplacePreview, CommandPermission.Read),
            (SegmentCommandNames.ReplaceApply, CommandPermission.Write),
            (SegmentCommandNames.ReplaceUndo, CommandPermission.Write)
        })
        {
            Assert.Equal(permission, Assert.Single(runtime.Commands.ExportDefinitions(), entry => entry.Name == name).Permission);
            Assert.DoesNotContain(gateway.GetTools(AgentCallerScope.BuiltInGlobal), tool => tool.Name == name);
            Assert.Null(gateway.ResolveCanonicalToolName(name));
            var response = await AgentIpcClient.ExecuteAsync(server.PipeName, server.Capability, name, "{}");
            Assert.Equal("command_not_found", response.Error?.Code);
        }
        Assert.Equal(0, approvals);
        var invalid = await runtime.Commands.ExecuteJsonAsync(SegmentCommandNames.ReplacePreview,
            """{"documentId":"doc","searchText":"","replacementText":""}""");
        Assert.Equal("validation_error", invalid.Error?.Code);
    }

    [Fact]
    public async Task OfflineAgentCliRejectsDesktopCommandsWithValidDocumentAndReceipts()
    {
        var (document, segment, _) = await CreateTxt();
        segment = await SetTarget(segment, "original translation");
        var preview = await Preview(document, "original", "new");

        await AssertOfflineCommandUnavailable(SegmentCommandNames.ReplacePreview,
            new SegmentReplacePreviewInput(document, "original", "new"));
        var apply = new SegmentReplaceApplyInput(document, preview.PreviewId, [segment.Id]);
        await AssertOfflineCommandUnavailable(SegmentCommandNames.ReplaceApply, apply);

        var applied = await _workspace.Execute<SegmentReplaceApplyInput, SegmentReplaceApplyResult>(
            SegmentCommandNames.ReplaceApply, apply);
        var undo = new SegmentReplaceUndoInput(document, applied.UndoId);
        await AssertOfflineCommandUnavailable(SegmentCommandNames.ReplaceUndo, undo);

        var restored = await _workspace.Execute<SegmentReplaceUndoInput, SegmentReplaceUndoResult>(
            SegmentCommandNames.ReplaceUndo, undo);
        Assert.Equal(segment.TargetText, Assert.Single(restored.Segments).TargetText);
    }

    private async Task AssertOfflineCommandUnavailable<TInput>(string command, TInput input)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, UseShellExecute = false };
        start.Environment.Remove(AgentIpcServer.PipeEnvironmentVariable);
        start.Environment.Remove(AgentIpcServer.CapabilityEnvironmentVariable);
        foreach (var arg in new[] { typeof(CliApplication).Assembly.Location, "agent", "tool", command,
            "--input", JsonSerializer.Serialize(input, CommandJson.CreateOptions()), "--db", _workspace.DatabasePath })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        Assert.Equal(1, process.ExitCode);
        using var json = JsonDocument.Parse(output);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("data").ValueKind);
        Assert.Equal("command_not_found", json.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    private async Task<(string Document, SegmentDto First, SegmentDto Second)> CreateTxt()
    {
        var project = await _workspace.CreateProject();
        var path = await _workspace.WriteTxt("first\nsecond", name: project.Id + ".txt");
        var imported = await _workspace.Execute<ImportTxtDocumentInput, ImportDocumentResult>("document.import_txt", new(project.Id, path));
        var segments = await List(imported.Document.Id);
        return (imported.Document.Id, segments[0], segments[1]);
    }

    private Task<IReadOnlyList<SegmentDto>> List(string document) =>
        _workspace.Execute<ListSegmentsInput, IReadOnlyList<SegmentDto>>("segment.list", new(document));

    private Task<SegmentDto> SetTarget(SegmentDto segment, string target, SegmentStatus? status = null) =>
        _workspace.Execute<UpdateSegmentInput, SegmentDto>("segment.update", new(segment.Id, target, status));

    private Task<SegmentReplacePreviewResult> Preview(string document, string search, string replacement) =>
        _workspace.Execute<SegmentReplacePreviewInput, SegmentReplacePreviewResult>(SegmentCommandNames.ReplacePreview, new(document, search, replacement));

    private Task<CommandResult<SegmentReplaceApplyResult>> ExecuteApply(string document, string preview, IReadOnlyList<string> ids,
        CancellationToken token = default) => _workspace.Runtime.Commands.ExecuteAsync<SegmentReplaceApplyInput, SegmentReplaceApplyResult>(
        SegmentCommandNames.ReplaceApply, new(document, preview, ids), token);

    private Task<CommandResult<SegmentReplaceUndoResult>> ExecuteUndo(string document, string undo,
        CancellationToken token = default) => _workspace.Runtime.Commands.ExecuteAsync<SegmentReplaceUndoInput, SegmentReplaceUndoResult>(
        SegmentCommandNames.ReplaceUndo, new(document, undo), token);

    public void Dispose() => _workspace.Dispose();
}
