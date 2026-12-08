using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using PawlyCAT.Core;
using PawlyCAT.Core.Agent;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TranslationMemory;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace PawlyCAT.Tests.Agent;

public sealed class OfficeHiddenTagAgentTests : IDisposable
{
    private readonly string _tempDir;
    private readonly PawlyCATRuntime _runtime;

    public OfficeHiddenTagAgentTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "pawlycat-agent-hidden-tags-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _runtime = new PawlyCATRuntime(Path.Combine(_tempDir, "pawlycat.db"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void Mapper_LeadingProtectedXAndMultipleRuns_MapsPlainTextAndAllowsSequentialEdits()
    {
        const string source =
            """<x id="1"/><x id="2"/><g id="3">● ROS</g><g id="4"> Support</g>""";

        var initial = OfficeInlineTagMapper.TryMapHiddenEditToTaggedTarget(
            source,
            string.Empty,
            "● ROS 支持");

        Assert.True(initial.IsSuccess);
        Assert.Equal(HiddenEditConflictReason.None, initial.ConflictReason);
        Assert.Equal("""<x id="1"/><x id="2"/><g id="3">● ROS 支持</g><g id="4"></g>""", initial.MappedTargetText);
        Assert.Equal("● ROS 支持", OfficeInlineTagMapper.GetVisibleText(initial.MappedTargetText));

        var appended = OfficeInlineTagMapper.TryMapHiddenEditToTaggedTarget(
            source,
            initial.MappedTargetText,
            "● ROS 支持（全部功能）");

        Assert.True(appended.IsSuccess);
        Assert.Equal("""<x id="1"/><x id="2"/><g id="3">● ROS 支持（全部功能）</g><g id="4"></g>""", appended.MappedTargetText);
    }

    [Fact]
    public void Mapper_MultiRunWithoutInteriorProtectedX_HandlesLocalizedAndWholeEdits()
    {
        const string source = """<g id="1">Bold</g><g id="2"> Italic</g>""";

        var emptyToPlain = OfficeInlineTagMapper.TryMapHiddenEditToTaggedTarget(source, string.Empty, "粗体 斜体");
        Assert.True(emptyToPlain.IsSuccess);
        Assert.Equal("""<g id="1">粗体 斜体</g><g id="2"></g>""", emptyToPlain.MappedTargetText);

        const string twoNonEmptyCurrent = """<g id="1">粗体</g><g id="2"> 斜体</g>""";
        var singleRunEdit = OfficeInlineTagMapper.TryMapHiddenEditToTaggedTarget(source, twoNonEmptyCurrent, "粗体 斜体文本");
        Assert.True(singleRunEdit.IsSuccess);
        Assert.Equal("""<g id="1">粗体</g><g id="2"> 斜体文本</g>""", singleRunEdit.MappedTargetText);

        var strictCrossBoundary = OfficeInlineTagMapper.TryMapHiddenEditToTaggedTarget(
            source,
            twoNonEmptyCurrent,
            "粗[改]体",
            allowCrossRunCollapseWhenNoInteriorProtectedX: false);
        Assert.False(strictCrossBoundary.IsSuccess);
        Assert.Equal(HiddenEditConflictReason.CrossesTagBoundary, strictCrossBoundary.ConflictReason);

        var collapseAllowed = OfficeInlineTagMapper.TryMapHiddenEditToTaggedTarget(
            source,
            twoNonEmptyCurrent,
            "全新整句译文",
            allowCrossRunCollapseWhenNoInteriorProtectedX: true);
        Assert.True(collapseAllowed.IsSuccess);
        Assert.Equal("""<g id="1">全新整句译文</g><g id="2"></g>""", collapseAllowed.MappedTargetText);
    }

    [Fact]
    public void Mapper_InteriorProtectedX_FailsClosedOnEmptyOrCrossBoundaryButAllowsLocalizedRunEdit()
    {
        const string source = """<g id="1">Before</g><x id="2"/><g id="3">After</g>""";

        var emptyTarget = OfficeInlineTagMapper.TryMapHiddenEditToTaggedTarget(source, string.Empty, "之前之后");
        Assert.False(emptyTarget.IsSuccess);
        Assert.Equal(HiddenEditConflictReason.EmptyMultiTagSegment, emptyTarget.ConflictReason);

        const string taggedCurrent = """<g id="1">之前</g><x id="2"/><g id="3">之后</g>""";
        var localized = OfficeInlineTagMapper.TryMapHiddenEditToTaggedTarget(source, taggedCurrent, "之（已校对）前之后");
        Assert.True(localized.IsSuccess);
        Assert.Equal("""<g id="1">之（已校对）前</g><x id="2"/><g id="3">之后</g>""", localized.MappedTargetText);

        var onBoundaryX = OfficeInlineTagMapper.TryMapHiddenEditToTaggedTarget(source, taggedCurrent, "之前（插入）之后");
        Assert.False(onBoundaryX.IsSuccess);
        Assert.Equal(HiddenEditConflictReason.ProtectedElementBoundary, onBoundaryX.ConflictReason);

        var crossX = OfficeInlineTagMapper.TryMapHiddenEditToTaggedTarget(source, taggedCurrent, "整句覆盖");
        Assert.False(crossX.IsSuccess);
        Assert.Equal(HiddenEditConflictReason.ProtectedElementBoundary, crossX.ConflictReason);
    }

    [Fact]
    public async Task AgentToolGateway_HiddenMode_ProjectsPlainTextAndPreservesDocxExport()
    {
        var (doc, segments) = await CreateAndImportRichDocxAsync();
        Assert.Equal(3, segments.Count);

        var gateway = new AgentToolGateway(_runtime);
        var jsonOptions = CommandJson.CreateOptions();

        // segment.list in hidden mode returns clean plain text without <g> or <x>
        var listResult = await gateway.ExecuteToolAsync(
            SegmentCommandNames.List,
            JsonSerializer.Serialize(new ListSegmentsInput(doc.Id), jsonOptions),
            AgentCallerScope.BuiltInWorkspace,
            AgentAuthorizationLevel.FullAccess,
            externalMcpMaxLevel: null,
            manualApprovalHandler: null,
            officeTagVisibility: AgentOfficeTagVisibility.AllHidden);

        Assert.True(listResult.Success, listResult.Error?.Message);
        var listed = listResult.Data!.Value.Deserialize<SegmentDto[]>(jsonOptions)!;
        Assert.Equal(3, listed.Length);
        Assert.Equal("LeadBold Italic", listed[0].SourceText);
        Assert.Equal("PlainOne PlainTwo", listed[1].SourceText);
        Assert.Equal("BeforeAfter", listed[2].SourceText);
        Assert.All(listed, s => Assert.False(OfficeInlineTagMapper.ContainsInlineTags(s.SourceText)));

        // segment.update with plain text on (a) leading <x> + multi-<g>
        var updateA = await gateway.ExecuteToolAsync(
            SegmentCommandNames.Update,
            JsonSerializer.Serialize(new UpdateSegmentInput(segments[0].Id, "前导粗体斜体"), jsonOptions),
            AgentCallerScope.BuiltInWorkspace,
            AgentAuthorizationLevel.FullAccess,
            externalMcpMaxLevel: null,
            manualApprovalHandler: null,
            officeTagVisibility: AgentOfficeTagVisibility.AllHidden);

        Assert.True(updateA.Success, updateA.Error?.Message);
        var returnedA = updateA.Data!.Value.Deserialize<SegmentDto>(jsonOptions)!;
        Assert.Equal("前导粗体斜体", returnedA.TargetText);
        Assert.False(OfficeInlineTagMapper.ContainsInlineTags(returnedA.TargetText));

        // segment.confirm with plain text on (b) multi-<g> without <x>
        var confirmB = await gateway.ExecuteToolAsync(
            SegmentCommandNames.Confirm,
            JsonSerializer.Serialize(new ConfirmSegmentInput(segments[1].Id, "双段加粗"), jsonOptions),
            AgentCallerScope.BuiltInWorkspace,
            AgentAuthorizationLevel.FullAccess,
            externalMcpMaxLevel: null,
            manualApprovalHandler: null,
            officeTagVisibility: AgentOfficeTagVisibility.AllHidden);

        Assert.True(confirmB.Success, confirmB.Error?.Message);
        var returnedB = confirmB.Data!.Value.Deserialize<SegmentDto>(jsonOptions)!;
        Assert.Equal("双段加粗", returnedB.TargetText);
        Assert.Equal(SegmentStatus.Confirmed, returnedB.Status);

        // segment.update with plain text on (c) interior <x> fails closed and leaves DB unchanged
        var updateC = await gateway.ExecuteToolAsync(
            SegmentCommandNames.Update,
            JsonSerializer.Serialize(new UpdateSegmentInput(segments[2].Id, "不能跨越换行"), jsonOptions),
            AgentCallerScope.BuiltInWorkspace,
            AgentAuthorizationLevel.FullAccess,
            externalMcpMaxLevel: null,
            manualApprovalHandler: null,
            officeTagVisibility: AgentOfficeTagVisibility.AllHidden);

        Assert.False(updateC.Success);
        Assert.Equal("hidden_tag_mapping_conflict", updateC.Error?.Code);

        // Verify SQLite stores full valid canonical <g>/<x> schemas underneath for (a) and (b), and untouched (c)
        var rawStored = (await _runtime.Commands.ExecuteAsync<ListSegmentsInput, IReadOnlyList<SegmentDto>>(
            SegmentCommandNames.List, new(doc.Id))).Data!;
        Assert.Equal("""<x id="1"/><g id="2">前导粗体斜体</g><g id="3"></g>""", rawStored[0].TargetText);
        Assert.Equal("""<g id="1">双段加粗</g><g id="2"></g>""", rawStored[1].TargetText);
        Assert.Equal(string.Empty, rawStored[2].TargetText);

        // Export preflight has zero format loss / protected risk, and OpenXML export succeeds cleanly
        var preflight = await _runtime.Commands.ExecuteAsync<ExportDocumentPreflightInput, ExportDocumentPreflightResult>(
            "document.export_preflight", new(doc.Id));
        Assert.True(preflight.Success, preflight.Error?.Message);
        Assert.Equal(new ExportDocumentPreflightResult(0, 0), preflight.Data);

        var exportPath = Path.Combine(_tempDir, "exported.docx");
        var exported = await _runtime.Commands.ExecuteAsync<ExportDocumentInput, ExportDocumentResult>(
            DocumentCommandNames.Export, new(doc.Id, exportPath));
        Assert.True(exported.Success, exported.Error?.Message);

        using (var exportedDoc = WordprocessingDocument.Open(exportPath, false))
        {
            var paragraphs = exportedDoc.MainDocumentPart!.Document!.Body!.Elements<W.Paragraph>().ToArray();
            Assert.Single(paragraphs[0].Descendants<W.TabChar>());
            Assert.Equal("前导粗体斜体", paragraphs[0].InnerText);
            Assert.Equal("双段加粗", paragraphs[1].InnerText);
        }

        // tm.search and tm.list project tagged TM entries to clean plain text in hidden mode
        var tmSearch = await gateway.ExecuteToolAsync(
            TmCommandNames.Search,
            JsonSerializer.Serialize(new SearchTmInput("PlainOne PlainTwo", "en-US", "zh-CN", MinMatchPercent: 10), jsonOptions),
            AgentCallerScope.BuiltInWorkspace,
            AgentAuthorizationLevel.FullAccess,
            externalMcpMaxLevel: null,
            manualApprovalHandler: null,
            officeTagVisibility: AgentOfficeTagVisibility.AllHidden);
        Assert.True(tmSearch.Success, tmSearch.Error?.Message);
        var tmMatches = tmSearch.Data!.Value.Deserialize<TmMatchDto[]>(jsonOptions)!;
        Assert.NotEmpty(tmMatches);
        Assert.DoesNotContain("<g", tmMatches[0].Entry.SourceText, StringComparison.Ordinal);
        Assert.DoesNotContain("<g", tmMatches[0].Entry.TargetText, StringComparison.Ordinal);
        Assert.Equal("双段加粗", tmMatches[0].Entry.TargetText);

        var tmList = await gateway.ExecuteToolAsync(
            TmCommandNames.List,
            JsonSerializer.Serialize(new ListTmInput("en-US", "zh-CN"), jsonOptions),
            AgentCallerScope.BuiltInWorkspace,
            AgentAuthorizationLevel.FullAccess,
            externalMcpMaxLevel: null,
            manualApprovalHandler: null,
            officeTagVisibility: AgentOfficeTagVisibility.AllHidden);
        Assert.True(tmList.Success, tmList.Error?.Message);
        var tmEntries = tmList.Data!.Value.Deserialize<TmEntryDto[]>(jsonOptions)!;
        Assert.NotEmpty(tmEntries);
        Assert.DoesNotContain("<g", tmEntries[0].TargetText, StringComparison.Ordinal);

        // Visible mode returns canonical raw tags
        var listVisible = await gateway.ExecuteToolAsync(
            SegmentCommandNames.List,
            JsonSerializer.Serialize(new ListSegmentsInput(doc.Id), jsonOptions),
            AgentCallerScope.BuiltInWorkspace,
            AgentAuthorizationLevel.FullAccess,
            externalMcpMaxLevel: null,
            manualApprovalHandler: null,
            officeTagVisibility: AgentOfficeTagVisibility.AllVisible);
        Assert.True(listVisible.Success);
        var visibleListed = listVisible.Data!.Value.Deserialize<SegmentDto[]>(jsonOptions)!;
        Assert.Contains("<x id=\"1\"/>", visibleListed[0].SourceText, StringComparison.Ordinal);
        Assert.Contains("<g id=\"2\">", visibleListed[0].TargetText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PawlyAgentEngine_HiddenModePromptAndToolRoundWorkWithPlainTextOnly()
    {
        var (doc, segments) = await CreateAndImportRichDocxAsync();
        var llm = new RecordingToolRoundLlmClient(doc.Id, segments[0].Id);
        var gateway = new AgentToolGateway(_runtime);
        var engine = new PawlyAgentEngine(llm, gateway);

        var hiddenContext = new AgentTurnContext(
            SessionId: "s-hidden",
            CallerScope: AgentCallerScope.BuiltInWorkspace,
            ProjectId: doc.ProjectId,
            DocumentId: doc.Id,
            DocumentName: doc.Name,
            DocumentFormat: "docx",
            OfficeTagVisibility: AgentOfficeTagVisibility.AllHidden);

        var result = await engine.RunTurnAsync(
            hiddenContext,
            "Translate segment 1",
            new AgentLlmOptions("https://example.invalid", "k", "m"),
            AgentAuthorizationLevel.FullAccess);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.NotNull(llm.LastSystemPrompt);
        Assert.Contains("hidden-tag mode", llm.LastSystemPrompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("do not emit <g> or <x> formatting tags", llm.LastSystemPrompt, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(llm.CapturedListToolResponse);
        Assert.DoesNotContain("<g id=", llm.CapturedListToolResponse, StringComparison.Ordinal);
        Assert.DoesNotContain("<x id=", llm.CapturedListToolResponse, StringComparison.Ordinal);

        // Show-tags mode instructs preserving tags explicitly
        var visibleLlm = new RecordingToolRoundLlmClient(doc.Id, segments[0].Id, skipTools: true);
        var visibleEngine = new PawlyAgentEngine(visibleLlm, gateway);
        var visibleContext = hiddenContext with
        {
            SessionId = "s-visible",
            OfficeTagVisibility = AgentOfficeTagVisibility.AllVisible
        };

        var visibleResult = await visibleEngine.RunTurnAsync(
            visibleContext,
            "Check segment 1",
            new AgentLlmOptions("https://example.invalid", "k", "m"),
            AgentAuthorizationLevel.FullAccess);

        Assert.True(visibleResult.Success, visibleResult.ErrorMessage);
        Assert.NotNull(visibleLlm.LastSystemPrompt);
        Assert.Contains("Format tags are currently shown", visibleLlm.LastSystemPrompt, StringComparison.Ordinal);
    }

    private async Task<(DocumentDto Document, IReadOnlyList<SegmentDto> Segments)> CreateAndImportRichDocxAsync()
    {
        var projectResult = await _runtime.Commands.ExecuteAsync<CreateProjectInput, ProjectDto>(
            ProjectCommandNames.Create,
            new("AgentHiddenTagTest", "en-US", "zh-CN"));
        Assert.True(projectResult.Success, projectResult.Error?.Message);

        var docxPath = Path.Combine(_tempDir, "rich.docx");
        using (var doc = WordprocessingDocument.Create(docxPath, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var paraLeadingX = new W.Paragraph(
                new W.Run(new W.TabChar()),
                new W.Run(new W.RunProperties(new W.Bold()), new W.Text("LeadBold ")),
                new W.Run(new W.RunProperties(new W.Italic()), new W.Text("Italic")));
            var paraMultiG = new W.Paragraph(
                new W.Run(new W.RunProperties(new W.Bold()), new W.Text("PlainOne ")),
                new W.Run(new W.Text("PlainTwo")));
            var paraInteriorX = new W.Paragraph(
                new W.Run(new W.Text("Before")),
                new W.Run(new W.Break()),
                new W.Run(new W.Text("After")));

            main.Document = new W.Document(new W.Body(paraLeadingX, paraMultiG, paraInteriorX));
        }

        var importResult = await _runtime.Commands.ExecuteAsync<ImportDocumentInput, ImportDocumentResult>(
            DocumentCommandNames.Import,
            new(projectResult.Data!.Id, docxPath));
        Assert.True(importResult.Success, importResult.Error?.Message);

        var listResult = await _runtime.Commands.ExecuteAsync<ListSegmentsInput, IReadOnlyList<SegmentDto>>(
            SegmentCommandNames.List,
            new(importResult.Data!.Document.Id));
        Assert.True(listResult.Success, listResult.Error?.Message);

        return (importResult.Data.Document, listResult.Data!);
    }

    private sealed class RecordingToolRoundLlmClient(string documentId, string segmentId, bool skipTools = false) : ILlmClient
    {
        private int _round;
        public string? LastSystemPrompt { get; private set; }
        public string? CapturedListToolResponse { get; private set; }

        public Task<LlmCompletionResult> StreamCompletionAsync(
            AgentLlmOptions options,
            IReadOnlyList<AgentMessage> messages,
            IReadOnlyList<AgentToolDefinition> tools,
            Action<string>? onTextDelta,
            CancellationToken cancellationToken = default)
        {
            LastSystemPrompt = messages.FirstOrDefault(m => m.Role == "system")?.Content;

            if (skipTools)
                return Task.FromResult(new LlmCompletionResult("Done.", []));

            _round++;
            if (_round == 1)
            {
                return Task.FromResult(new LlmCompletionResult(
                    string.Empty,
                    [new AgentToolCall("call-1", AgentToolGateway.ToWireToolName(SegmentCommandNames.List), JsonSerializer.Serialize(new { documentId }))]));
            }

            if (_round == 2)
            {
                CapturedListToolResponse = messages.LastOrDefault(m => m.Role == "tool")?.Content;
                return Task.FromResult(new LlmCompletionResult(
                    string.Empty,
                    [new AgentToolCall("call-2", AgentToolGateway.ToWireToolName(SegmentCommandNames.Update), JsonSerializer.Serialize(new { segmentId, targetText = "纯文本译文" }))]));
            }

            return Task.FromResult(new LlmCompletionResult("Updated cleanly.", []));
        }
    }
}
