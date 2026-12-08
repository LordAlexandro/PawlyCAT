using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace PawlyCAT.Tests.Documents;

public sealed class EpubDocumentCodecTests : IDisposable
{
    private readonly DocumentCodecTestWorkspace _workspace = new();
    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task ReadsSpineOrderAndUpdatesOnlyTheTranslatedChapter()
    {
        const string container = """
            <container xmlns="urn:oasis:names:tc:opendocument:xmlns:container" version="1.0">
              <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
            </container>
            """;
        const string package = """
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
              <manifest>
                <item id="one" href="chapters/One%20Space.xhtml" media-type="application/xhtml+xml"/>
                <item id="two" href="./chapters/two.xhtml#start" media-type="application/xhtml+xml"/>
                <item id="css" href="style.css" media-type="text/css"/>
              </manifest>
              <spine><itemref idref="two"/><itemref idref="one"/></spine>
            </package>
            """;
        const string first = "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p>Read <b>this</b><br/> now.</p></body></html>";
        const string second = "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p id=\"start\">Second chapter</p></body></html>";
        const string firstPath = "OEBPS/chapters/One Space.xhtml";
        const string secondPath = "OEBPS/chapters/two.xhtml";
        var entries = new Dictionary<string, byte[]>
        {
            ["mimetype"] = Encoding.ASCII.GetBytes("application/epub+zip"),
            ["META-INF/container.xml"] = Encoding.UTF8.GetBytes(container),
            ["OEBPS/content.opf"] = Encoding.UTF8.GetBytes(package),
            [firstPath] = Encoding.UTF8.GetBytes(first),
            [secondPath] = Encoding.UTF8.GetBytes(second),
            ["OEBPS/style.css"] = Encoding.UTF8.GetBytes("body { color: black; }"),
            ["OEBPS/cover.png"] = [0x89, 0x50, 0x4e, 0x47, 0x00],
        };
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, bytes) in entries)
            {
                var entry = archive.CreateEntry(path, path == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                using var stream = entry.Open();
                stream.Write(bytes);
            }
        }

        var original = buffer.ToArray();
        var (document, segments) = await _workspace.ImportAsync("epub", original);
        Assert.Equal("epub", document.Format);
        Assert.Equal(2, segments.Count);
        Assert.StartsWith("two.xhtml \u00b7 ", segments[0].Location);
        Assert.StartsWith("One Space.xhtml \u00b7 ", segments[1].Location);
        Assert.Equal(original, await _workspace.ExportAsync(document.Id));

        var chapter = segments[1];
        await _workspace.UpdateAsync(chapter.Id, "Drop inline tags");
        Assert.Equal(1, (await _workspace.PreflightAsync(document.Id)).ProtectedContentRiskCount);
        await _workspace.UpdateAsync(chapter.Id, chapter.SourceText.Replace("Read", "Open", StringComparison.Ordinal));
        Assert.Equal(0, (await _workspace.PreflightAsync(document.Id)).FormatLossCount);
        var translated = await _workspace.ExportAsync(document.Id);

        Assert.Equal(0x04034b50u, BinaryPrimitives.ReadUInt32LittleEndian(translated));
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(translated.AsSpan(8)));
        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(translated.AsSpan(26));
        Assert.Equal("mimetype", Encoding.ASCII.GetString(translated.AsSpan(30, nameLength)));
        using var output = new ZipArchive(new MemoryStream(translated), ZipArchiveMode.Read);
        Assert.Equal(entries.Count, output.Entries.Count);
        foreach (var (path, bytes) in entries)
        {
            using var stream = output.GetEntry(path)!.Open();
            using var contents = new MemoryStream();
            stream.CopyTo(contents);
            var expected = path == firstPath ? Encoding.UTF8.GetBytes(first.Replace("Read", "Open", StringComparison.Ordinal)) : bytes;
            Assert.Equal(expected, contents.ToArray());
        }
    }
}
