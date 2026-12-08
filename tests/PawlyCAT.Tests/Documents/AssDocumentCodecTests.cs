using System.Text;

namespace PawlyCAT.Tests.Documents;

public sealed class AssDocumentCodecTests : IDisposable
{
    private readonly DocumentCodecTestWorkspace _workspace = new();
    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("ass", "Name", "[V4+ Styles]")]
    [InlineData("ssa", "Actor", "[V4 Styles]")]
    public async Task UsesDynamicEventColumnsAndPreservesOverrideTagsAndCommas(string extension, string actor, string styles)
    {
        var input = "[Script Info]\r\nTitle: Untouched\r\n\r\n" + styles + "\r\nStyle: Default,Arial\r\n\r\n"
            + "[Events]\r\nFormat: Style, End, " + actor + ", Start, Text\r\n"
            + "Comment: Default,0:00:03.00,Actor,0:00:01.00,Skip me\r\n"
            + "Dialogue: Default,0:00:03.00,Actor,0:00:01.00,{\\an8}{\\pos(10,20)}Hello, world\\NSecond\\hline\\nend\r\n"
            + "Format: Start, End, Style, Text\r\nDialogue: 0:00:04.00,0:00:05.00,Default,Plain\r\n"
            + "[Fonts]\r\nfontname: demo\r\n[Graphics]\r\nfilename: picture\r\n";
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(input)).ToArray();
        var (document, segments) = await _workspace.ImportAsync(extension, bytes);
        Assert.Equal("ass", document.Format);
        Assert.Equal(["Default/Actor \u00b7 0:00:01.00\u21920:00:03.00", "Default \u00b7 0:00:04.00\u21920:00:05.00"],
            segments.Select(segment => segment.Location));
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));
        var cue = segments[0];
        Assert.Contains("<x id=\"1\"/><x id=\"2\"/>", cue.SourceText);
        Assert.Contains("<g id=\"3\">Hello, world</g><x id=\"4\"/>", cue.SourceText);
        Assert.Contains("<x id=\"6\"/>", cue.SourceText);
        Assert.Contains("<x id=\"8\"/>", cue.SourceText);

        await _workspace.UpdateAsync(cue.Id, "Discard tags");
        Assert.Equal(1, (await _workspace.PreflightAsync(document.Id)).ProtectedContentRiskCount);
        await _workspace.UpdateAsync(cue.Id, cue.SourceText.Replace("Hello, world", "Hello, friend, again", StringComparison.Ordinal));
        await _workspace.UpdateAsync(segments[1].Id, "New\nline");
        Assert.Equal(0, (await _workspace.PreflightAsync(document.Id)).FormatLossCount);
        var expected = input.Replace("Hello, world", "Hello, friend, again", StringComparison.Ordinal)
            .Replace(",Plain", @",New\Nline", StringComparison.Ordinal);
        Assert.Equal(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(expected)).ToArray(),
            await _workspace.ExportAsync(document.Id));
    }
}
