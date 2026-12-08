using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace PawlyCAT.Tests.Documents;

public sealed class OpenDocumentCodecTests : IDisposable
{
    private readonly DocumentCodecTestWorkspace _workspace = new();
    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("odt", "text", "\u6b63\u6587 \u00b7 P1")]
    [InlineData("ods", "spreadsheet", "Data!R3C4")]
    [InlineData("odp", "presentation", "Slide 2 \u00b7 P1")]
    public async Task PreservesPackageAndRestoresStyledRunsAndProtectedNodes(string format, string kind, string location)
    {
        const string paragraph = """<text:p>Hello <text:span text:style-name="S1">world</text:span><text:tab/>end</text:p>""";
        var body = format switch
        {
            "ods" => """
                <table:table table:name="Data">
                  <table:table-row table:number-rows-repeated="2"><table:table-cell table:formula="of:=1"><text:p>Skip formula</text:p></table:table-cell></table:table-row>
                  <table:table-row><table:table-cell table:number-columns-repeated="3"/><table:table-cell>
                """ + paragraph + "</table:table-cell></table:table-row></table:table>",
            "odp" => "<draw:page/><draw:page><draw:frame><draw:text-box>" + paragraph + "</draw:text-box></draw:frame></draw:page>",
            _ => paragraph
        };
        var content = """
            <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
              xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
              xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
              xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0">
            """ + $"<office:body><office:{kind}>{body}</office:{kind}></office:body></office:document-content>";
        const string styles = """
            <office:document-styles xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
              xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0">
              <office:master-styles><style:master-page><style:header><text:p>Header</text:p></style:header></style:master-page></office:master-styles>
            </office:document-styles>
            """;
        var original = XmlPackageTestFiles.Create(("mimetype", $"application/vnd.oasis.opendocument.{kind}"),
            ("content.xml", content), ("styles.xml", styles));
        var (document, segments) = await _workspace.ImportAsync(format, original);
        Assert.Equal(format, document.Format);
        Assert.Equal(format == "odt" ? 2 : 1, segments.Count);
        if (format == "odt")
            Assert.EndsWith(" \u00b7 P1", segments[1].Location);
        var segment = segments[0];
        Assert.Equal(location, segment.Location);
        Assert.Contains("<g id=\"2\">world</g><x id=\"3\"/>", segment.SourceText);
        Assert.Equal(original, await _workspace.ExportAsync(document.Id));

        await _workspace.UpdateAsync(segment.Id, "Missing tab");
        Assert.Equal(1, (await _workspace.PreflightAsync(document.Id)).ProtectedContentRiskCount);
        await _workspace.UpdateAsync(segment.Id, segment.SourceText.Replace("world", "everyone", StringComparison.Ordinal));
        Assert.Equal(0, (await _workspace.PreflightAsync(document.Id)).FormatLossCount);
        var edited = await _workspace.ExportAsync(document.Id);
        XmlPackageTestFiles.AssertStoredMimetype(edited);
        Assert.Equal(styles, XmlPackageTestFiles.Read(edited, "styles.xml"));
        var exported = XmlPackageTestFiles.Read(edited, "content.xml");
        Assert.Contains("""<text:span text:style-name="S1">everyone</text:span>""", exported);
        Assert.Contains("<text:tab", exported);
        if (format == "ods")
            Assert.Contains("Skip formula", exported);
    }
}

internal static class XmlPackageTestFiles
{
    public static byte[] Create(params (string Path, string Value)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, value) in entries)
            {
                var entry = archive.CreateEntry(path, path == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                using var stream = entry.Open();
                stream.Write(Encoding.UTF8.GetBytes(value));
            }
        }
        return buffer.ToArray();
    }

    public static string Read(byte[] bytes, string path)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        using var reader = new StreamReader(archive.GetEntry(path)!.Open());
        return reader.ReadToEnd();
    }

    public static void AssertStoredMimetype(byte[] bytes)
    {
        Assert.Equal(0x04034b50u, BinaryPrimitives.ReadUInt32LittleEndian(bytes));
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8)));
        var length = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(26));
        Assert.Equal("mimetype", Encoding.ASCII.GetString(bytes.AsSpan(30, length)));
    }
}
