using System.Text;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Tests.Documents;

public sealed class PoDocumentCodecTests : IDisposable
{
    private readonly DocumentCodecTestWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("po")]
    [InlineData("pot")]
    public async Task ImportsStatusesAndPluralFormsAndPreservesUntouchedBytes(string extension)
    {
        const string input = """
            # Catalog
            msgid ""
            msgstr ""
            "Language: fr\n"

            # Translator note
            #. Button label
            #: app.cs:10
            msgctxt "home"
            msgid ""
            "Hello "
            "world"
            msgstr "Bonjour"

            #, fuzzy, c-format
            msgid "%d file"
            msgid_plural "%d files"
            msgstr[0] "%d fichier"
            msgstr[1] ""
            "%d fichiers"
            """;
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(input)).ToArray();
        var (document, segments) = await _workspace.ImportAsync(extension, bytes);
        Assert.Equal("po", document.Format);
        Assert.Equal(1, document.ConfirmedCount);
        Assert.Equal(3, segments.Count);
        Assert.Equal("home \u00b7 Hello world", segments[0].Location);
        Assert.Equal("Bonjour", segments[0].TargetText);
        Assert.Equal([SegmentStatus.Confirmed, SegmentStatus.Translated, SegmentStatus.Translated],
            segments.Select(segment => segment.Status));
        Assert.Equal("%d file [plural 0]", segments[1].Location);
        Assert.Contains("<g id=\"2\"> files</g>", segments[2].SourceText);
        Assert.Contains("<x id=\"1\"/>", segments[2].TargetText);
        Assert.Equal(0, (await _workspace.PreflightAsync(document.Id)).FormatLossCount);
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));

        await _workspace.UpdateAsync(segments[0].Id, "Say \"hello\"\\there\nNext\tline");
        await _workspace.UpdateAsync(segments[2].Id, segments[2].TargetText.Replace("fichiers", "documents", StringComparison.Ordinal));
        var edited = await _workspace.ExportAsync(document.Id);
        var output = Encoding.UTF8.GetString(edited);
        Assert.Contains(""" "Say \"hello\"\\there\n" """.Trim(), output);
        Assert.Contains(""" "Next\tline" """.Trim(), output);
        Assert.Contains("#, c-format", output);
        Assert.DoesNotContain("fuzzy", output);
        Assert.Contains("msgstr[1] \"%d documents\"", output);
        var (_, reimported) = await _workspace.ImportAsync(extension, edited);
        Assert.Equal("Say \"hello\"\\there\nNext\tline", reimported[0].TargetText);
    }

    [Fact]
    public async Task ExistingTranslationsCanBeLeftOutWithoutChangingOriginalExport()
    {
        var bytes = Encoding.UTF8.GetBytes("msgid \"Hello\"\r\nmsgstr \"Bonjour\"\r\n");
        var (document, segments) = await _workspace.ImportAsync("po", bytes, localizationOptions: new(ImportExistingTranslations: false));
        var segment = Assert.Single(segments);
        Assert.Empty(segment.TargetText);
        Assert.Equal(SegmentStatus.Draft, segment.Status);
        Assert.Equal(0, document.ConfirmedCount);
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));
    }

    [Fact]
    public async Task DecodesUtf8OctalAndHexEscapesAcrossContinuedStrings()
    {
        const string input = """
            msgid "Currency"
            msgstr "\342"
            "\x82\254"
            """;
        var bytes = Encoding.UTF8.GetBytes(input);
        var (document, segments) = await _workspace.ImportAsync("po", bytes);
        Assert.Equal("\u20ac", Assert.Single(segments).TargetText);
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));
    }
}
