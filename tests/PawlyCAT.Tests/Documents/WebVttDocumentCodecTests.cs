using System.Text;

namespace PawlyCAT.Tests.Documents;

public sealed class WebVttDocumentCodecTests : IDisposable
{
    private readonly DocumentCodecTestWorkspace _workspace = new();
    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task PreservesHeaderMetadataAndTimestampTags()
    {
        const string input = "WEBVTT demo\r\nKind: captions\r\n\r\n"
            + "NOTE keep this\r\n00:00.000 --> 00:01.000\r\nnot a cue\r\n\r\n"
            + "STYLE\r\n::cue { color: red; }\r\n\r\nREGION\r\nid:main\r\n\r\n"
            + "my-id\r\n00:01.000 --> 00:03.000 align:start line:90%\r\n"
            + "<v Alice>Hello &amp; &lt;world&gt;</v>\r\n<00:02.000><c.red>Again</c></v>\r\n\r\n"
            + "00:03.000 --> 00:04.000\r\nLast";
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(input)).ToArray();
        var (document, segments) = await _workspace.ImportAsync("vtt", bytes);
        Assert.Equal("vtt", document.Format);
        Assert.Equal(["my-id \u00b7 00:01.000\u219200:03.000", "#2 \u00b7 00:03.000\u219200:04.000"],
            segments.Select(segment => segment.Location));
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));
        var cue = segments[0];
        Assert.Contains("<g id=\"1\">Hello &amp; &lt;world&gt;</g>", cue.SourceText);
        Assert.Contains("<x id=\"3\"/>", cue.SourceText);
        Assert.Contains("<g id=\"4\">Again</g>", cue.SourceText);
        Assert.Contains("<x id=\"5\"/>", cue.SourceText);
        await _workspace.UpdateAsync(cue.Id, "Lost timestamp");
        Assert.Equal(1, (await _workspace.PreflightAsync(document.Id)).ProtectedContentRiskCount);
        await _workspace.UpdateAsync(cue.Id, cue.SourceText.Replace("Hello", "Goodbye", StringComparison.Ordinal));
        Assert.Equal(0, (await _workspace.PreflightAsync(document.Id)).FormatLossCount);
        Assert.Equal(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(input.Replace(
            "Hello", "Goodbye", StringComparison.Ordinal))).ToArray(), await _workspace.ExportAsync(document.Id));
    }
}
