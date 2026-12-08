using System.Text;
using System.Text.Json;
using PawlyCAT.Core;
using PawlyCAT.Core.Agent;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Tests.Documents;

public sealed class MarkdownDocumentCodecTests : IDisposable
{
    private readonly string _tempDir;
    private readonly PawlyCATRuntime _runtime;

    public MarkdownDocumentCodecTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "pawlycat-md-tests-" + Guid.NewGuid().ToString("N"));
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
    public async Task UntranslatedMarkdown_RoundTripsByteForByte()
    {
        var project = await CreateProjectAsync();
        const string markdown =
            "---\r\n" +
            "title: Original Title\r\n" +
            "description: Keep verbatim when untranslated\r\n" +
            "---\r\n\r\n" +
            "# Welcome to **PawlyCAT** Docs\r\n\r\n" +
            "- Read the [User Guide](https://example.com/guide) and run `pawlycat status`.\r\n" +
            "> Note: [ref]: https://example.com\r\n\r\n" +
            "```bash\r\necho \"do not translate # code\"\r\n```\r\n\r\n" +
            "| Feature | Status |\r\n" +
            "| --- | --- |\r\n" +
            "| Markdown | Ready |\r\n";

        var inputPath = Path.Combine(_tempDir, "guide.markdown");
        var bomBytes = new UTF8Encoding(true).GetBytes(markdown);
        await File.WriteAllBytesAsync(inputPath, bomBytes);

        var imported = await _runtime.Commands.ExecuteAsync<ImportDocumentInput, ImportDocumentResult>(
            DocumentCommandNames.Import,
            new ImportDocumentInput(project.Id, inputPath));
        Assert.True(imported.Success, imported.Error?.Message);
        Assert.Equal("md", imported.Data!.Document.Format);

        var outputPath = Path.Combine(_tempDir, "guide.out.md");
        var exported = await _runtime.Commands.ExecuteAsync<ExportDocumentInput, ExportDocumentResult>(
            DocumentCommandNames.Export,
            new ExportDocumentInput(imported.Data.Document.Id, outputPath));
        Assert.True(exported.Success, exported.Error?.Message);

        var exportedBytes = await File.ReadAllBytesAsync(outputPath);
        Assert.Equal(bomBytes, exportedBytes);
    }

    [Fact]
    public async Task Markdown_ExtractsInlineTagsFrontmatterTablesAndReconstructsCorrectly()
    {
        var project = await CreateProjectAsync();
        const string markdown =
            "---\n" +
            "title: \"API Overview\"\n" +
            "author: Alex\n" +
            "---\n\n" +
            "# Install **PawlyCAT**\n\n" +
            "1. Open [Downloads](https://pawlycat.dev/dl) or run `dotnet build`.\n\n" +
            "| Column A | Column B |\n" +
            "| --- | --- |\n" +
            "| First cell | Second cell |\n\n" +
            "```json\n{\"hello\": \"world\"}\n```\n";

        var inputPath = Path.Combine(_tempDir, "README.md");
        await File.WriteAllTextAsync(inputPath, markdown, new UTF8Encoding(false));

        var imported = await _runtime.Commands.ExecuteAsync<ImportDocumentInput, ImportDocumentResult>(
            DocumentCommandNames.Import,
            new ImportDocumentInput(project.Id, inputPath, MarkdownOptions: new MarkdownImportOptions(ExtractFrontmatter: true, PreserveInlineTags: true)));
        Assert.True(imported.Success, imported.Error?.Message);

        var segments = (await _runtime.Commands.ExecuteAsync<ListSegmentsInput, IReadOnlyList<SegmentDto>>(
            SegmentCommandNames.List, new(imported.Data!.Document.Id))).Data!;

        // Fenced code JSON must NOT be extracted
        Assert.DoesNotContain(segments, s => s.SourceText.Contains("\"hello\"", StringComparison.Ordinal));

        var titleSeg = segments.Single(s => s.Location == "Frontmatter: title");
        Assert.Equal("API Overview", titleSeg.SourceText);

        var headingSeg = segments.First(s => s.Location is not null && s.Location.StartsWith("H1", StringComparison.Ordinal));
        Assert.True(headingSeg.HasTags);
        Assert.Contains("""<g id="2">PawlyCAT</g>""", headingSeg.SourceText);

        var linkCodeSeg = segments.First(s => s.SourceText.Contains("Downloads", StringComparison.Ordinal));
        Assert.True(linkCodeSeg.HasTags);
        Assert.Contains("""<x id="4"/>""", linkCodeSeg.SourceText); // protected inline code span `dotnet build`

        // Translate title, heading, link+code, and table cell (with unescaped pipe in translation)
        await _runtime.Commands.ExecuteAsync<ConfirmSegmentInput, SegmentDto>(
            SegmentCommandNames.Confirm, new(titleSeg.Id, "API 概览"));

        await _runtime.Commands.ExecuteAsync<ConfirmSegmentInput, SegmentDto>(
            SegmentCommandNames.Confirm,
            new(headingSeg.Id, """<g id="1">安装 </g><g id="2">PawlyCAT</g>"""));

        await _runtime.Commands.ExecuteAsync<ConfirmSegmentInput, SegmentDto>(
            SegmentCommandNames.Confirm,
            new(linkCodeSeg.Id, """<g id="1">打开 </g><g id="2">下载页</g><g id="3"> 或运行 </g><x id="4"/><g id="5">。</g>"""));

        var cellSeg = segments.Single(s => s.SourceText == "First cell");
        await _runtime.Commands.ExecuteAsync<ConfirmSegmentInput, SegmentDto>(
            SegmentCommandNames.Confirm, new(cellSeg.Id, "第一列 | 备注"));

        var outputPath = Path.Combine(_tempDir, "README.zh.md");
        var exported = await _runtime.Commands.ExecuteAsync<ExportDocumentInput, ExportDocumentResult>(
            DocumentCommandNames.Export, new(imported.Data.Document.Id, outputPath));
        Assert.True(exported.Success, exported.Error?.Message);

        var result = await File.ReadAllTextAsync(outputPath);
        Assert.Contains("title: \"API 概览\"", result);
        Assert.Contains("# 安装 **PawlyCAT**", result);
        Assert.Contains("1. 打开 [下载页](https://pawlycat.dev/dl) 或运行 `dotnet build`。", result);
        Assert.Contains(@"| 第一列 \| 备注 | Second cell |", result);
        Assert.Contains("```json\n{\"hello\": \"world\"}\n```", result);
    }

    [Fact]
    public async Task Markdown_HiddenTagAgentGatewayAndPreflightWorkEndToEnd()
    {
        var project = await CreateProjectAsync();
        var inputPath = Path.Combine(_tempDir, "post.md");
        await File.WriteAllTextAsync(inputPath, "# Read **[the docs](https://docs.example)** and `keep`.\n", new UTF8Encoding(false));

        var imported = await _runtime.Commands.ExecuteAsync<ImportDocumentInput, ImportDocumentResult>(
            DocumentCommandNames.Import, new(project.Id, inputPath));
        var docId = imported.Data!.Document.Id;

        var gateway = new AgentToolGateway(_runtime);
        var jsonOptions = CommandJson.CreateOptions();

        var listRes = await gateway.ExecuteToolAsync(
            SegmentCommandNames.List,
            JsonSerializer.Serialize(new ListSegmentsInput(docId), jsonOptions),
            AgentCallerScope.BuiltInWorkspace,
            AgentAuthorizationLevel.FullAccess,
            externalMcpMaxLevel: null,
            manualApprovalHandler: null,
            officeTagVisibility: AgentOfficeTagVisibility.AllHidden);
        Assert.True(listRes.Success);
        var listed = listRes.Data!.Value.Deserialize<SegmentDto[]>(jsonOptions)!;
        Assert.Single(listed);
        Assert.Equal("Read the docs and .", listed[0].SourceText);

        // Agent attempts to drop tags in a protected-code segment via segment.update -> rejected safely when mapping hits interior <x/>
        var conflictRes = await gateway.ExecuteToolAsync(
            SegmentCommandNames.Update,
            JsonSerializer.Serialize(new UpdateSegmentInput(listed[0].Id, "请阅读文档"), jsonOptions),
            AgentCallerScope.BuiltInWorkspace,
            AgentAuthorizationLevel.FullAccess,
            externalMcpMaxLevel: null,
            manualApprovalHandler: null,
            officeTagVisibility: AgentOfficeTagVisibility.AllHidden);
        Assert.False(conflictRes.Success);
        Assert.Equal("hidden_tag_mapping_conflict", conflictRes.Error?.Code);

        // Direct edit breaking protected <x/> triggers preflight ProtectedContentRiskCount
        await _runtime.Commands.ExecuteAsync<UpdateSegmentInput, SegmentDto>(
            SegmentCommandNames.Update, new(listed[0].Id, "Plain text losing protected code"));

        var preflight = await _runtime.Commands.ExecuteAsync<ExportDocumentPreflightInput, ExportDocumentPreflightResult>(
            "document.export_preflight", new(docId));
        Assert.True(preflight.Success);
        Assert.Equal(1, preflight.Data!.FormatLossCount);
        Assert.Equal(1, preflight.Data.ProtectedContentRiskCount);
    }

    private async Task<ProjectDto> CreateProjectAsync()
    {
        var res = await _runtime.Commands.ExecuteAsync<CreateProjectInput, ProjectDto>(
            ProjectCommandNames.Create, new("MdTestProj", "en-US", "zh-CN"));
        Assert.True(res.Success, res.Error?.Message);
        return res.Data!;
    }
}
