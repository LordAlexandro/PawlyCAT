using System.Text;

namespace PawlyCAT.Tests.Documents;

public sealed class KeyValueDocumentCodecTests : IDisposable
{
    private readonly DocumentCodecTestWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task PropertiesDecodesEscapesAndPreservesContinuationLayout()
    {
        const string input = "# Heading\r\n! Note\napp\\ name : Caf\\u00E9\\\r\n  \\tmenu\r\npath C:\\\\folder\r\n";
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(input)).ToArray();
        var (document, segments) = await _workspace.ImportAsync("properties", bytes);
        Assert.Equal("kv", document.Format);
        Assert.Equal(["app name", "path"], segments.Select(segment => segment.Location));
        Assert.Equal(["Caf\u00e9\tmenu", "C:\\folder"], segments.Select(segment => segment.SourceText));
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));
        await _workspace.UpdateAsync(segments[0].Id, "\u4e2d\u6587 line\nmore");
        var edited = await _workspace.ExportAsync(document.Id);
        var output = Encoding.UTF8.GetString(edited);
        Assert.Contains("app\\ name : \\u4E2D\\u6587", output);
        Assert.Contains("\\\r\n  ", output);
        Assert.Contains("\\n", output);
        var (_, reimported) = await _workspace.ImportAsync("properties", edited);
        Assert.Equal("\u4e2d\u6587 line\nmore", reimported[0].SourceText);
    }

    [Fact]
    public async Task IniPreservesSectionsQuotesWhitespaceAndInlineComments()
    {
        const string input = """
            ; top
            app=Demo
            [Home]
            # title below
            title = "Say \"hi\""  ; keep
            label='Hello' # label
            color=#3366ff
            """;
        var bytes = Encoding.UTF8.GetBytes(input);
        var (document, segments) = await _workspace.ImportAsync("ini", bytes);
        Assert.Equal(["app", "Home.title", "Home.label", "Home.color"], segments.Select(segment => segment.Location));
        Assert.Equal("Say \"hi\"", segments[1].SourceText);
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));
        await _workspace.UpdateAsync(segments[1].Id, "\"New\" title");
        await _workspace.UpdateAsync(segments[2].Id, "It's ready");
        var edited = Encoding.UTF8.GetString(await _workspace.ExportAsync(document.Id));
        Assert.Contains("""title = "\"New\" title"  ; keep""", edited);
        Assert.Contains(@"label='It\'s ready' # label", edited);
    }

    [Fact]
    public async Task AppleStringsPreservesCommentsAndRestoresEscapes()
    {
        const string input = """
            /* A multiline
               comment with "quoted content" */
            "greeting" /* key note */ = "Say \"hello\"\nNext\tline"; // end
            "path" = "C:\\folder";
            """;
        var bytes = Encoding.UTF8.GetBytes(input);
        var (document, segments) = await _workspace.ImportAsync("strings", bytes);
        Assert.Equal(["greeting", "path"], segments.Select(segment => segment.Location));
        Assert.Equal("Say \"hello\"\nNext\tline", segments[0].SourceText);
        Assert.Equal("C:\\folder", segments[1].SourceText);
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));
        await _workspace.UpdateAsync(segments[0].Id, "\"Cool\"\\path\tok");
        var edited = await _workspace.ExportAsync(document.Id);
        Assert.Equal(input.Replace("""Say \"hello\"\nNext\tline""", """\"Cool\"\\path\tok""", StringComparison.Ordinal),
            Encoding.UTF8.GetString(edited));
        var (_, reimported) = await _workspace.ImportAsync("strings", edited);
        Assert.Equal("\"Cool\"\\path\tok", reimported[0].SourceText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AppleStringsPreservesUtf16BomAndByteOrder(bool bigEndian)
    {
        var encoding = new UnicodeEncoding(bigEndian, byteOrderMark: true);
        const string entry = "\"hello\" = \"Bonjour\";\r\n";
        byte[] Encode(string text) => encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
        var original = Encode(entry);
        var (document, segments) = await _workspace.ImportAsync("strings", original);
        Assert.Equal(original, await _workspace.ExportAsync(document.Id));
        await _workspace.UpdateAsync(Assert.Single(segments).Id, "\u4f60\u597d");
        Assert.Equal(Encode(entry.Replace("Bonjour", "\u4f60\u597d", StringComparison.Ordinal)),
            await _workspace.ExportAsync(document.Id));
    }
}
