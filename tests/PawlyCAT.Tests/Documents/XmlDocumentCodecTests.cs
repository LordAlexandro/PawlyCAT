using System.Text;

namespace PawlyCAT.Tests.Documents;

public sealed class XmlDocumentCodecTests : IDisposable
{
    private readonly DocumentCodecTestWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task ResxExtractsOnlyStringValuesAndUsesCommentsForContext()
    {
        const string input = """
            <root>
              <resheader name="version"><value>2.0</value></resheader>
              <data name="Welcome" xml:space="preserve"><value>Hello &amp; goodbye</value><comment>Home screen</comment></data>
              <data name="Icon" type="System.Drawing.Icon"><value>file.ico</value></data>
              <data name="Binary" mimetype="application/octet-stream"><value>AAAA</value></data>
            </root>
            """;
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(input)).ToArray();
        var (document, segments) = await _workspace.ImportAsync("resx", bytes);
        var segment = Assert.Single(segments);
        Assert.Equal("xml", document.Format);
        Assert.Equal("Welcome \u00b7 Home screen", segment.Location);
        Assert.Equal("Hello & goodbye", segment.SourceText);
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));
        await _workspace.UpdateAsync(segment.Id, "New <message> & text");
        var edited = await _workspace.ExportAsync(document.Id);
        Assert.Equal(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(input.Replace(
            "Hello &amp; goodbye", "New &lt;message&gt; &amp; text", StringComparison.Ordinal))).ToArray(), edited);
    }

    [Fact]
    public async Task AndroidExtractsArraysAndPluralsAndPreservesInlineMarkup()
    {
        const string input = """
            <resources>
              <string name="app_id" translatable="false">keep me</string>
              <string name="greeting">Hi <b>%1$s</b>, it\'s ready\nOK</string>
              <string-array name="days"><item>Monday</item><item translatable="false">X</item><item>Wednesday</item></string-array>
              <plurals name="files"><item quantity="one">One file</item><item quantity="other">%1$d files</item></plurals>
            </resources>
            """;
        var bytes = Encoding.UTF8.GetBytes(input);
        var (document, segments) = await _workspace.ImportAsync("xml", bytes);
        Assert.Equal(["greeting", "days[0]", "days[2]", "files:one", "files:other"], segments.Select(segment => segment.Location));
        var greeting = segments[0];
        Assert.Contains("<x id=\"3\"/>", greeting.SourceText);
        Assert.Contains("it's ready\nOK", greeting.SourceText);
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));
        await _workspace.UpdateAsync(greeting.Id, "No tags");
        var preflight = await _workspace.PreflightAsync(document.Id);
        Assert.Equal(1, preflight.FormatLossCount);
        Assert.Equal(1, preflight.ProtectedContentRiskCount);
        await _workspace.UpdateAsync(greeting.Id, greeting.SourceText.Replace("Hi ", "Welcome & ", StringComparison.Ordinal)
            .Replace("Welcome & ", "Welcome &amp; ", StringComparison.Ordinal));
        Assert.Equal(0, (await _workspace.PreflightAsync(document.Id)).ProtectedContentRiskCount);
        Assert.Contains(@"Welcome &amp; <b>%1$s</b>, it\'s ready\nOK", Encoding.UTF8.GetString(await _workspace.ExportAsync(document.Id)));
    }

    [Fact]
    public async Task GenericXmlExtractsLeafPathsAndPreservesNamespacesAndOtherNodes()
    {
        const string input = "<?xml version='1.0'?>\r\n<catalog xmlns:p='urn:book'><!--keep-->\r\n"
            + "<book id='1'><p:title>First &#x26; best</p:title></book>\r\n"
            + "<book id='2'><p:title>Second</p:title><raw><![CDATA[ignore text]]></raw><?ignore text?></book>\r\n</catalog>";
        var bytes = Encoding.UTF8.GetBytes(input);
        var (document, segments) = await _workspace.ImportAsync("xml", bytes);
        Assert.Equal(["catalog.book[0].p:title", "catalog.book[1].p:title"], segments.Select(segment => segment.Location));
        Assert.Equal("First & best", segments[0].SourceText);
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));
        await _workspace.UpdateAsync(segments[1].Id, "A < B");
        Assert.Equal(input.Replace("Second", "A &lt; B", StringComparison.Ordinal),
            Encoding.UTF8.GetString(await _workspace.ExportAsync(document.Id)));
    }
}
