using System.Diagnostics;
using System.Text.Json;
using PawlyCAT.Cli;

namespace PawlyCAT.Tests;

public sealed class DocumentCliTests : IDisposable
{
    private readonly DocumentTestWorkspace _workspace = new();

    [Fact]
    public async Task SeparateCliProcessesImportEditConfirmExportAndDelete()
    {
        var created = await Process("project", "create", "--name", "CLI TXT", "--source", "en", "--target", "zh");
        var projectId = created.GetProperty("id").GetString()!;
        var source = await _workspace.WriteTxt("  Hello  \r\n\r\n\tWorld\t\r\n", bom: true);
        var imported = await Process("document", "import", "--project", projectId, "--file", source);
        var documentId = imported.GetProperty("document").GetProperty("id").GetString()!;
        Assert.Equal(2, imported.GetProperty("segmentCount").GetInt32());
        var documents = await Process("document", "list", "--project", projectId);
        Assert.Single(documents.EnumerateArray());
        var segments = await Process("segment", "list", "--doc", documentId);
        var firstId = segments[0].GetProperty("id").GetString()!;
        var secondId = segments[1].GetProperty("id").GetString()!;
        var updated = await Process("segment", "update", firstId, "--target", "你好", "--status", "Translated");
        Assert.Equal("Translated", updated.GetProperty("status").GetString());
        var confirmed = await Process("segment", "confirm", firstId);
        Assert.Equal("你好", confirmed.GetProperty("targetText").GetString());
        Assert.Equal("Confirmed", confirmed.GetProperty("status").GetString());
        await Process("segment", "confirm", secondId, "--target", "世界");
        documents = await Process("document", "list", "--project", projectId);
        Assert.Equal(2, documents[0].GetProperty("confirmedCount").GetInt32());
        var target = _workspace.PathFor("translated.txt");
        var exported = await Process("document", "export", documentId, "--out", target);
        Assert.Equal(2, exported.GetProperty("exportedSegmentCount").GetInt32());
        Assert.Equal("  你好  \r\n\r\n\t世界\t\r\n", await File.ReadAllTextAsync(target));
        var deleted = await Process("document", "delete", documentId);
        Assert.Equal(documentId, deleted.GetProperty("documentId").GetString());
        documents = await Process("document", "list", "--project", projectId);
        Assert.Empty(documents.EnumerateArray());
    }

    [Theory]
    [InlineData("document", "import", "--project", "id")]
    [InlineData("document", "list")]
    [InlineData("document", "export", "id")]
    [InlineData("document", "delete")]
    [InlineData("segment", "list")]
    [InlineData("segment", "update", "id")]
    [InlineData("segment", "confirm")]
    [InlineData("segment", "update", "id", "--target", "text", "--status", "Invalid")]
    [InlineData("segment", "update", "id", "--target", "text", "--status", "3")]
    [InlineData("segment", "confirm", "id", "--status", "Confirmed")]
    public async Task InvalidArgumentsUseJsonStderrAndExitTwo(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await CliApplication.RunAsync([.. args, "--db", _workspace.DatabasePath, "--json"], output, error);
        Assert.Equal(2, code);
        Assert.Equal("", output.ToString());
        Assert.Equal("usage_error", JsonDocument.Parse(error.ToString()).RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task HumanOutputAndDocumentFailureUseCorrectStreams()
    {
        var project = await _workspace.CreateProject();
        var path = await _workspace.WriteTxt("source");
        var imported = await Run("document", "import", "--project", project.Id, "--file", path);
        Assert.Equal(0, imported.Code);
        Assert.Contains("source.txt", imported.Output, StringComparison.Ordinal);
        Assert.Empty(imported.Error);
        var document = (await Process("document", "list", "--project", project.Id))[0];
        var documentId = document.GetProperty("id").GetString()!;
        Assert.Contains("0/1", (await Run("document", "list", "--project", project.Id)).Output, StringComparison.Ordinal);
        var segment = (await Process("segment", "list", "--doc", documentId))[0];
        var segmentId = segment.GetProperty("id").GetString()!;
        Assert.Contains("source", (await Run("segment", "list", "--doc", documentId)).Output, StringComparison.Ordinal);
        Assert.Contains("Translated", (await Run("segment", "update", segmentId, "--target", "译文")).Output, StringComparison.Ordinal);
        Assert.Contains("Confirmed", (await Run("segment", "confirm", segmentId)).Output, StringComparison.Ordinal);
        Assert.Contains("Exported 1", (await Run("document", "export", documentId, "--out", _workspace.PathFor("out.txt"))).Output, StringComparison.Ordinal);
        Assert.Contains("Deleted document", (await Run("document", "delete", documentId)).Output, StringComparison.Ordinal);
        var failure = await Run("segment", "list", "--doc", documentId, "--json");
        Assert.Equal(1, failure.Code);
        Assert.Empty(failure.Output);
        Assert.Equal("document_not_found", JsonDocument.Parse(failure.Error).RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    private async Task<JsonElement> Process(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        start.ArgumentList.Add(typeof(CliApplication).Assembly.Location);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        foreach (var arg in new[] { "--json", "--db", _workspace.DatabasePath }) start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        Assert.Equal(0, process.ExitCode);
        Assert.Empty(await stderr);
        using var document = JsonDocument.Parse(await stdout);
        Assert.True(document.RootElement.GetProperty("success").GetBoolean());
        return document.RootElement.GetProperty("data").Clone();
    }

    private async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await CliApplication.RunAsync([.. args, "--db", _workspace.DatabasePath], output, error);
        return (code, output.ToString(), error.ToString());
    }
    public void Dispose() => _workspace.Dispose();
}
