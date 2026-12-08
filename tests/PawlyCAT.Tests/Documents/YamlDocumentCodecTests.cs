using System.Text;

namespace PawlyCAT.Tests.Documents;

public sealed class YamlDocumentCodecTests : IDisposable
{
    private readonly DocumentCodecTestWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("yaml")]
    [InlineData("yml")]
    public async Task PreservesAnchorsCommentsQuotesAndBlockStyles(string extension)
    {
        const string input = "---\r\nmessages:\r\n  welcome: &a 'Hello {name}' # keep\r\n  copy: *a\r\n"
            + "  literal: |- # literal\r\n    first\r\n    second\r\n"
            + "  folded: > # folded\r\n    first\r\n    second\r\n"
            + "  enabled: false\r\n  count: 0xFF\r\n  absent: null\r\n  quoted: \"false\"\r\n...\r\n";
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(input)).ToArray();
        var (document, segments) = await _workspace.ImportAsync(extension, bytes);
        Assert.Equal("yaml", document.Format);
        Assert.Equal(["messages.welcome", "messages.literal", "messages.folded", "messages.quoted"],
            segments.Select(segment => segment.Location));
        Assert.Equal("first\nsecond", segments[1].SourceText);
        Assert.Equal("first second\n", segments[2].SourceText);
        Assert.Equal("false", segments[3].SourceText);
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));

        await _workspace.UpdateAsync(segments[0].Id, segments[0].SourceText.Replace("Hello", "It's", StringComparison.Ordinal));
        await _workspace.UpdateAsync(segments[1].Id, "new\nlines");
        await _workspace.UpdateAsync(segments[2].Id, "folded\nagain\n");
        var edited = await _workspace.ExportAsync(document.Id);
        var output = Encoding.UTF8.GetString(edited);
        Assert.Contains("&a 'It''s {name}' # keep", output);
        Assert.Contains("|- # literal\r\n    new\r\n    lines\r\n", output);
        Assert.Contains("> # folded\r\n    folded\r\n\r\n    again\r\n", output);
        Assert.Contains("  copy: *a\r\n", output);
        var (_, reimported) = await _workspace.ImportAsync(extension, edited);
        Assert.Equal("new\nlines", reimported[1].SourceText);
        Assert.Equal("folded\nagain\n", reimported[2].SourceText);
    }

    [Fact]
    public async Task UnsafePlainTranslationIsQuotedAndRemainsAString()
    {
        var (document, segments) = await _workspace.ImportAsync("yaml", Encoding.UTF8.GetBytes("items: [hello, world]\n"));
        Assert.Equal("items[0]", segments[0].Location);
        await _workspace.UpdateAsync(segments[0].Id, "false");
        await _workspace.UpdateAsync(segments[1].Id, "\U0001f600: # value");
        var bytes = await _workspace.ExportAsync(document.Id);
        var (_, reimported) = await _workspace.ImportAsync("yaml", bytes);
        Assert.Equal(["false", "\U0001f600: # value"], reimported.Select(segment => segment.SourceText));
    }

    [Fact]
    public async Task KeepsPlainBlockStyleForSafeTextWithPlaceholders()
    {
        var (document, segments) = await _workspace.ImportAsync("yaml", Encoding.UTF8.GetBytes("hello: Hi {name} # note\n"));
        var segment = Assert.Single(segments);
        await _workspace.UpdateAsync(segment.Id, segment.SourceText.Replace("Hi", "Welcome", StringComparison.Ordinal));
        Assert.Equal("hello: Welcome {name} # note\n", Encoding.UTF8.GetString(await _workspace.ExportAsync(document.Id)));
    }
}
