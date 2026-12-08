namespace PawlyCAT.Tests.Documents;

public sealed class IdmlDocumentCodecTests : IDisposable
{
    private readonly DocumentCodecTestWorkspace _workspace = new();
    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreservesStoryOrderAndUpdatesOnlyTranslatedStory(bool hasStoryList)
    {
        const string story1 = """
            <Story Self="u1"><ParagraphStyleRange AppliedParagraphStyle="P1">
              <CharacterStyleRange AppliedCharacterStyle="C1"><Content>Hello </Content><Br/><Content>world</Content><Rectangle Self="object"/></CharacterStyleRange>
            </ParagraphStyleRange></Story>
            """;
        const string story2 = """<Story Self="u2"><ParagraphStyleRange><CharacterStyleRange><Content>Other story</Content></CharacterStyleRange></ParagraphStyleRange></Story>""";
        var designMap = hasStoryList ? "<Document StoryList=\"u2 u1\"/>" : "<Document/>";
        const string layout = "<Spread Self=\"s1\"/>";
        var original = XmlPackageTestFiles.Create(("mimetype", "application/vnd.adobe.indesign-idml-package"),
            ("designmap.xml", designMap), ("Stories/Story_u1.xml", story1), ("Stories/Story_u2.xml", story2),
            ("Spreads/Spread_s1.xml", layout));
        var (document, segments) = await _workspace.ImportAsync("idml", original);
        Assert.Equal("idml", document.Format);
        Assert.Equal(hasStoryList ? ["Story u2 \u00b7 P1", "Story u1 \u00b7 P1"] : new[] { "Story u1 \u00b7 P1", "Story u2 \u00b7 P1" },
            segments.Select(segment => segment.Location));
        var firstStory = segments[hasStoryList ? 1 : 0];
        Assert.Contains("<g id=\"1\">Hello </g><x id=\"2\"/><g id=\"3\">world</g><x id=\"4\"/>", firstStory.SourceText);
        Assert.Equal(original, await _workspace.ExportAsync(document.Id));

        await _workspace.UpdateAsync(firstStory.Id, "Missing object");
        Assert.Equal(1, (await _workspace.PreflightAsync(document.Id)).ProtectedContentRiskCount);
        await _workspace.UpdateAsync(firstStory.Id, firstStory.SourceText.Replace("world", "friends & family", StringComparison.Ordinal)
            .Replace(" & ", " &amp; ", StringComparison.Ordinal));
        Assert.Equal(0, (await _workspace.PreflightAsync(document.Id)).FormatLossCount);

        var translated = await _workspace.ExportAsync(document.Id);
        XmlPackageTestFiles.AssertStoredMimetype(translated);
        Assert.Equal(designMap, XmlPackageTestFiles.Read(translated, "designmap.xml"));
        Assert.Equal(layout, XmlPackageTestFiles.Read(translated, "Spreads/Spread_s1.xml"));
        Assert.Equal(story2, XmlPackageTestFiles.Read(translated, "Stories/Story_u2.xml"));
        var story = XmlPackageTestFiles.Read(translated, "Stories/Story_u1.xml");
        Assert.Contains("<Content>friends &amp; family</Content>", story);
        Assert.Contains("<Br", story);
        Assert.Contains("""<Rectangle Self="object" """.TrimEnd(), story);
    }
}
