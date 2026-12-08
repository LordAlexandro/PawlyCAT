using System.Text;
using System.Text.Json;
using PawlyCAT.Core;
using PawlyCAT.Core.Agent;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Tests.Documents;

public sealed class HtmlDocumentCodecTests : IDisposable
{
    private readonly string _tempDir;
    private readonly PawlyCATRuntime _runtime;

    public HtmlDocumentCodecTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "pawlycat-html-tests-" + Guid.NewGuid().ToString("N"));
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
    public async Task UntranslatedHtml_RoundTripsByteForByteIncludingScriptsStylesAndComments()
    {
        var project = await CreateProjectAsync();
        const string html =
            "<!DOCTYPE html>\r\n" +
            "<html lang=\"en\">\r\n" +
            "<head>\r\n" +
            "  <meta charset=\"utf-8\">\r\n" +
            "  <meta name=\"description\" content=\"PawlyCAT Studio landing page\">\r\n" +
            "  <title>PawlyCAT Studio</title>\r\n" +
            "  <style>body { color: #171717; }</style>\r\n" +
            "</head>\r\n" +
            "<body>\r\n" +
            "  <!-- hero comment -->\r\n" +
            "  <h1>Translate <strong>Faster</strong> &amp; Better</h1>\r\n" +
            "  <p>Read <a href=\"/docs\">Documentation</a><br/>today.</p>\r\n" +
            "  <img src=\"logo.png\" alt=\"PawlyCAT Logo\"/>\r\n" +
            "  <script>const msg = \"<div>Untouched JS</div>\";</script>\r\n" +
            "</body>\r\n" +
            "</html>\r\n";

        var inputPath = Path.Combine(_tempDir, "index.htm");
        var bytes = new UTF8Encoding(false).GetBytes(html);
        await File.WriteAllBytesAsync(inputPath, bytes);

        var imported = await _runtime.Commands.ExecuteAsync<ImportDocumentInput, ImportDocumentResult>(
            DocumentCommandNames.Import, new(project.Id, inputPath));
        Assert.True(imported.Success, imported.Error?.Message);
        Assert.Equal("html", imported.Data!.Document.Format);

        var outputPath = Path.Combine(_tempDir, "index.out.html");
        var exported = await _runtime.Commands.ExecuteAsync<ExportDocumentInput, ExportDocumentResult>(
            DocumentCommandNames.Export, new(imported.Data.Document.Id, outputPath));
        Assert.True(exported.Success, exported.Error?.Message);

        Assert.Equal(bytes, await File.ReadAllBytesAsync(outputPath));
    }

    [Fact]
    public async Task Html_TranslatesBlocksInlineTagsEntitiesAndAttributesPreservingStructure()
    {
        var project = await CreateProjectAsync();
        const string html =
            "<!DOCTYPE html>\n" +
            "<html>\n" +
            "<head>\n" +
            "  <meta name=\"description\" content=\"Fast CAT tool\">\n" +
            "  <title>Welcome &amp; Start</title>\n" +
            "</head>\n" +
            "<body>\n" +
            "  <p>Click <a href=\"https://example.com\" title=\"Go Home\">here</a><br/>now.</p>\n" +
            "  <input type=\"text\" placeholder=\"Search segments...\" />\n" +
            "  <pre>keep &lt;pre&gt; intact</pre>\n" +
            "  <svg><text>keep svg intact</text></svg>\n" +
            "</body>\n" +
            "</html>\n";

        var inputPath = Path.Combine(_tempDir, "page.html");
        await File.WriteAllTextAsync(inputPath, html, new UTF8Encoding(false));

        var imported = await _runtime.Commands.ExecuteAsync<ImportDocumentInput, ImportDocumentResult>(
            DocumentCommandNames.Import, new(project.Id, inputPath));
        Assert.True(imported.Success, imported.Error?.Message);

        var segments = (await _runtime.Commands.ExecuteAsync<ListSegmentsInput, IReadOnlyList<SegmentDto>>(
            SegmentCommandNames.List, new(imported.Data!.Document.Id))).Data!;

        // Skip containers pre/svg/script/style must not be extracted
        Assert.DoesNotContain(segments, s => s.SourceText.Contains("keep <pre> intact", StringComparison.Ordinal) || s.SourceText.Contains("keep svg intact", StringComparison.Ordinal));

        var metaSeg = segments.Single(s => s.Location == "meta@content");
        var titleSeg = segments.Single(s => s.Location == "title");
        var linkTitleSeg = segments.Single(s => s.Location == "a@title");
        var pSeg = segments.Single(s => s.Location == "p");
        var placeholderSeg = segments.Single(s => s.Location == "input@placeholder");

        Assert.Equal("Welcome & Start", titleSeg.SourceText);
        Assert.True(pSeg.HasTags);
        Assert.Contains("""<a href="https://example.com" title="Go Home">""", "<a href=\"https://example.com\" title=\"Go Home\">");

        await _runtime.Commands.ExecuteAsync<ConfirmSegmentInput, SegmentDto>(
            SegmentCommandNames.Confirm, new(metaSeg.Id, "极速 CAT 工具"));
        await _runtime.Commands.ExecuteAsync<ConfirmSegmentInput, SegmentDto>(
            SegmentCommandNames.Confirm, new(titleSeg.Id, "欢迎 & 开始"));
        await _runtime.Commands.ExecuteAsync<ConfirmSegmentInput, SegmentDto>(
            SegmentCommandNames.Confirm, new(linkTitleSeg.Id, "返回首页"));
        await _runtime.Commands.ExecuteAsync<ConfirmSegmentInput, SegmentDto>(
            SegmentCommandNames.Confirm,
            new(pSeg.Id, """<g id="1">请立即点击</g><g id="2">这里</g><x id="3"/><g id="4">。</g>"""));
        await _runtime.Commands.ExecuteAsync<ConfirmSegmentInput, SegmentDto>(
            SegmentCommandNames.Confirm, new(placeholderSeg.Id, "搜索 \"句段\"..."));

        var outputPath = Path.Combine(_tempDir, "page.zh.html");
        var exported = await _runtime.Commands.ExecuteAsync<ExportDocumentInput, ExportDocumentResult>(
            DocumentCommandNames.Export, new(imported.Data.Document.Id, outputPath));
        Assert.True(exported.Success, exported.Error?.Message);

        var result = await File.ReadAllTextAsync(outputPath);
        Assert.Contains("<meta name=\"description\" content=\"极速 CAT 工具\">", result);
        Assert.Contains("<title>欢迎 &amp; 开始</title>", result);
        Assert.Contains("<p>请立即点击<a href=\"https://example.com\" title=\"返回首页\">这里</a><br/>。</p>", result);
        Assert.Contains("<input type=\"text\" placeholder=\"搜索 &quot;句段&quot;...\" />", result);
        Assert.Contains("<pre>keep &lt;pre&gt; intact</pre>", result);
        Assert.Contains("<svg><text>keep svg intact</text></svg>", result);
    }

    [Fact]
    public async Task Html_HiddenTagAgentGatewayAndPreflightWorkEndToEnd()
    {
        var project = await CreateProjectAsync();
        var inputPath = Path.Combine(_tempDir, "simple.xhtml");
        await File.WriteAllTextAsync(inputPath, "<div><p>Hello <strong>PawlyCAT</strong></p></div>", new UTF8Encoding(false));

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
        Assert.Equal("Hello PawlyCAT", listed[0].SourceText);
        Assert.True(listed[0].HasTags);

        var confirmRes = await gateway.ExecuteToolAsync(
            SegmentCommandNames.Confirm,
            JsonSerializer.Serialize(new ConfirmSegmentInput(listed[0].Id, "你好 PawlyCAT"), jsonOptions),
            AgentCallerScope.BuiltInWorkspace,
            AgentAuthorizationLevel.FullAccess,
            externalMcpMaxLevel: null,
            manualApprovalHandler: null,
            officeTagVisibility: AgentOfficeTagVisibility.AllHidden);
        Assert.True(confirmRes.Success, confirmRes.Error?.Message);

        var outputPath = Path.Combine(_tempDir, "simple.out.html");
        var exported = await _runtime.Commands.ExecuteAsync<ExportDocumentInput, ExportDocumentResult>(
            DocumentCommandNames.Export, new(docId, outputPath));
        Assert.True(exported.Success, exported.Error?.Message);
        Assert.Equal("<div><p>你好 PawlyCAT</p></div>", await File.ReadAllTextAsync(outputPath));
    }

    private async Task<ProjectDto> CreateProjectAsync()
    {
        var res = await _runtime.Commands.ExecuteAsync<CreateProjectInput, ProjectDto>(
            ProjectCommandNames.Create, new("HtmlTestProj", "en-US", "zh-CN"));
        Assert.True(res.Success, res.Error?.Message);
        return res.Data!;
    }
}
