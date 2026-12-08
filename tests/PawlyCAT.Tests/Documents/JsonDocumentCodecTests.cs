using System.Text;
using System.Text.Json;
using PawlyCAT.Core.Documents;

namespace PawlyCAT.Tests.Documents;

public sealed class JsonDocumentCodecTests : IDisposable
{
    private readonly DocumentCodecTestWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task ArbPreservesMetadataAndUntouchedTokensWhileExportingPlaceholders()
    {
        const string input = """
            {
              // keep this comment
              "@@locale": "en",
              "greeting": "Hi {name}, %.2f",
              "@greeting": { "description": "Greeting shown on home", "example": "skip" },
              "items": [{ "label": "\u4e2d" }],
            }
            """;
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(input)).ToArray();
        var (document, segments) = await _workspace.ImportAsync("arb", bytes);
        Assert.Equal("json", document.Format);
        Assert.Equal(2, segments.Count);
        Assert.Equal("greeting \u00b7 Greeting shown on home", segments[0].Location);
        Assert.Equal("items[0].label", segments[1].Location);
        Assert.Equal("\u4e2d", segments[1].SourceText);
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));

        var greeting = segments[0];
        Assert.Contains("<x id=\"2\"/>", greeting.SourceText);
        Assert.Contains("<x id=\"4\"/>", greeting.SourceText);
        await _workspace.UpdateAsync(greeting.Id, "Missing placeholders");
        Assert.Equal(new ExportDocumentPreflightResult(1, 1), await _workspace.PreflightAsync(document.Id));

        await _workspace.UpdateAsync(greeting.Id, greeting.SourceText.Replace("Hi ", "Hello\n", StringComparison.Ordinal));
        Assert.Equal(new ExportDocumentPreflightResult(0, 0), await _workspace.PreflightAsync(document.Id));
        var expected = input.Replace("\"Hi {name}, %.2f\"", JsonSerializer.Serialize("Hello\n{name}, %.2f"), StringComparison.Ordinal);
        Assert.Equal(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(expected)).ToArray(),
            await _workspace.ExportAsync(document.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProtectsFormatPlaceholdersButKeepsDecodedNewlineInVisibleText(bool protect)
    {
        var bytes = Encoding.UTF8.GetBytes("""["Line\n{{user}} %(key)d {0:D2} %1$s %@","100% safe","bad\u0001 {name}"]""");
        var (_, segments) = await _workspace.ImportAsync("json", bytes, localizationOptions: new(ProtectPlaceholders: protect));
        Assert.Equal(protect, segments[0].HasTags);
        if (protect)
        {
            Assert.Contains("<g id=\"1\">Line\n</g>", segments[0].SourceText);
            Assert.Contains("<x id=\"10\"/>", segments[0].SourceText);
        }
        Assert.False(segments[1].HasTags);
        Assert.False(segments[2].HasTags);
    }
}
