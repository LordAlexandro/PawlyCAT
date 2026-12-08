using System.Text;

namespace PawlyCAT.Tests.Documents;

public sealed class SrtDocumentCodecTests : IDisposable
{
    private readonly DocumentCodecTestWorkspace _workspace = new();
    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task PreservesCueStructureAndRestoresFormattingAndPositionTags()
    {
        const string input = "007\r\n00:00:01,000 --> 00:00:02,000 X1:10 X2:20\r\n"
            + "{\\an8}<font color=\"red\">First</font>\n<b>Second</b><br/>\r\n\r\n\r\n"
            + "00:00:03,100 --> 00:00:04,200\nPlain\n";
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(input)).ToArray();
        var (document, segments) = await _workspace.ImportAsync("srt", bytes);
        Assert.Equal("srt", document.Format);
        Assert.Equal(["#007 \u00b7 00:00:01,000\u219200:00:02,000", "#2 \u00b7 00:00:03,100\u219200:00:04,200"],
            segments.Select(segment => segment.Location));
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));
        var cue = segments[0];
        Assert.Contains("<x id=\"1\"/>", cue.SourceText);
        Assert.Contains("<g id=\"2\">First</g>", cue.SourceText);
        Assert.Contains("<g id=\"4\">Second</g>", cue.SourceText);

        await _workspace.UpdateAsync(cue.Id, "Lost structure");
        Assert.Equal(1, (await _workspace.PreflightAsync(document.Id)).ProtectedContentRiskCount);
        await _workspace.UpdateAsync(cue.Id, cue.SourceText.Replace("First", "\u4f60\u597d", StringComparison.Ordinal));
        Assert.Equal(0, (await _workspace.PreflightAsync(document.Id)).FormatLossCount);
        Assert.Equal(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(input.Replace(
            "First", "\u4f60\u597d", StringComparison.Ordinal))).ToArray(), await _workspace.ExportAsync(document.Id));
    }
}
