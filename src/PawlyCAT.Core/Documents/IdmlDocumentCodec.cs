using System.IO.Compression;
using System.Xml.Linq;

namespace PawlyCAT.Core.Documents;

internal sealed class IdmlDocumentCodec : XmlPackageDocumentCodec
{
    public override DocumentFormatInfo FormatInfo { get; } = new("idml", ["idml"], true, false);

    protected override IEnumerable<string> GetParts(ZipArchive archive, CancellationToken token)
    {
        var entries = archive.Entries.Select(entry => entry.FullName)
            .Where(path => path.StartsWith("Stories/Story_", StringComparison.Ordinal)
                && path.EndsWith(".xml", StringComparison.Ordinal) && path.LastIndexOf('/') == "Stories".Length)
            .ToHashSet(StringComparer.Ordinal);
        if (archive.GetEntry("designmap.xml") is { } mapEntry)
        {
            var map = LoadXml(mapEntry);
            var storyList = (string?)map.Root?.Attribute("StoryList");
            var order = storyList?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(id => $"Stories/Story_{id}.xml")
                ?? map.Descendants().Where(element => element.Name.LocalName == "Story")
                    .Select(element => (string?)element.Attribute("src")).OfType<string>();
            foreach (var path in order)
            {
                token.ThrowIfCancellationRequested();
                if (entries.Remove(path))
                    yield return path;
            }
        }
        foreach (var path in entries.Order(StringComparer.Ordinal))
            yield return path;
    }

    protected override IEnumerable<Paragraph> ReadParagraphs(XDocument document, string entry, CancellationToken token)
    {
        var index = 0;
        var storyName = Path.GetFileNameWithoutExtension(entry)["Story_".Length..];
        foreach (var paragraph in document.Descendants().Where(element => element.Name.LocalName == "ParagraphStyleRange"
            && !element.Ancestors().Any(parent => parent.Name.LocalName == "ParagraphStyleRange")))
        {
            token.ThrowIfCancellationRequested();
            var inlines = new List<Inline>();
            void Visit(XElement element)
            {
                switch (element.Name.LocalName)
                {
                    case "CharacterStyleRange":
                    case "HyperlinkTextSource":
                    case "XMLElement":
                        foreach (var child in element.Elements())
                            Visit(child);
                        break;
                    case "Content":
                        foreach (var node in element.Nodes())
                            inlines.Add(node is XText ? new(node) : new(node, Protected: true));
                        break;
                    case "Properties":
                        break;
                    default:
                        inlines.Add(new(element, Protected: true));
                        break;
                }
            }
            foreach (var child in paragraph.Elements())
                Visit(child);
            yield return new($"Story {storyName} \u00b7 P{++index}", inlines);
        }
    }
}
