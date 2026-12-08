using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using PawlyCAT.Core.Commands;

namespace PawlyCAT.Core.Documents;

internal sealed class OpenDocumentCodec(string format) : XmlPackageDocumentCodec
{
    private static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    private static readonly XNamespace Style = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";
    private static readonly HashSet<XName> ProtectedNodes =
    [
        Text + "s", Text + "tab", Text + "line-break", Draw + "frame",
        Office + "annotation", Office + "annotation-end"
    ];

    public override DocumentFormatInfo FormatInfo { get; } = new(format, [format], true, false);

    protected override IEnumerable<string> GetParts(ZipArchive archive, CancellationToken token)
    {
        yield return "content.xml";
        if (format == "odt" && archive.GetEntry("styles.xml") is not null)
            yield return "styles.xml";
    }

    protected override IEnumerable<Paragraph> ReadParagraphs(XDocument document, string entry, CancellationToken token)
    {
        if (entry == "styles.xml")
        {
            var headers = document.Descendants().Where(node => node.Name.Namespace == Style && node.Name.LocalName is
                "header" or "header-left" or "header-first" or "footer" or "footer-left" or "footer-first");
            return Numbered(headers.SelectMany(Paragraphs), "\u6837\u5f0f/\u9875\u7709\u9875\u811a", token);
        }

        var body = document.Root?.Element(Office + "body");
        return format switch
        {
            "odt" => Numbered(Paragraphs(RequireBody(body, "text")), "\u6b63\u6587", token),
            "ods" => ReadSheets(RequireBody(body, "spreadsheet"), token),
            "odp" => RequireBody(body, "presentation").Elements(Draw + "page")
                .SelectMany((slide, index) => Numbered(Paragraphs(slide), $"Slide {index + 1}", token)),
            _ => throw new CommandException("invalid_document", $"Unsupported OpenDocument format '{format}'.")
        };
    }

    private static XElement RequireBody(XElement? body, string name) =>
        body?.Element(Office + name) ?? throw new CommandException("invalid_document", $"Missing OpenDocument {name} body.");

    private static IEnumerable<XElement> Paragraphs(XElement container) =>
        container.Descendants().Where(node => IsParagraph(node)
            && !node.Ancestors().TakeWhile(parent => parent != container)
                .Any(parent => IsParagraph(parent) || parent.Name == Office + "annotation"));

    private static bool IsParagraph(XElement node) => node.Name == Text + "p" || node.Name == Text + "h";

    private static IEnumerable<Paragraph> Numbered(IEnumerable<XElement> elements, string label, CancellationToken token)
    {
        var index = 0;
        foreach (var element in elements)
        {
            token.ThrowIfCancellationRequested();
            yield return ReadParagraph(element, $"{label} \u00b7 P{++index}");
        }
    }

    private static IEnumerable<Paragraph> ReadSheets(XElement spreadsheet, CancellationToken token)
    {
        foreach (var sheet in spreadsheet.Elements(Table + "table"))
        {
            var name = (string?)sheet.Attribute(Table + "name") ?? "Sheet";
            long row = 1;
            foreach (var rowElement in sheet.Descendants(Table + "table-row")
                .Where(element => element.Ancestors(Table + "table").First() == sheet))
            {
                token.ThrowIfCancellationRequested();
                long column = 1;
                foreach (var cell in rowElement.Elements().Where(element =>
                    element.Name == Table + "table-cell" || element.Name == Table + "covered-table-cell"))
                {
                    token.ThrowIfCancellationRequested();
                    if (cell.Name == Table + "table-cell" && cell.Attribute(Table + "formula") is null)
                    {
                        foreach (var paragraph in cell.Elements(Text + "p"))
                            yield return ReadParagraph(paragraph, $"{name}!R{row}C{column}");
                    }
                    column = Advance(column, cell, "number-columns-repeated");
                }
                row = Advance(row, rowElement, "number-rows-repeated");
            }
        }
    }

    private static long Advance(long current, XElement element, string attribute)
    {
        if (element.Attribute(Table + attribute) is not { } repeat)
            return current + 1;
        if (!long.TryParse(repeat.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            || count < 1 || count > long.MaxValue - current)
            throw new CommandException("invalid_document", $"Invalid OpenDocument repetition count '{repeat.Value}'.");
        return current + count;
    }

    private static Paragraph ReadParagraph(XElement element, string location)
    {
        var inlines = new List<Inline>();
        void Visit(XNode node, bool styled)
        {
            if (node is XText text)
                inlines.Add(new(text, Styled: styled));
            else if (node is XElement inline && !ProtectedNodes.Contains(inline.Name) && !IsParagraph(inline) && inline.Nodes().Any())
            {
                foreach (var child in inline.Nodes())
                    Visit(child, styled: true);
            }
            else
                inlines.Add(new(node, Protected: true));
        }
        foreach (var node in element.Nodes())
            Visit(node, styled: false);
        return new(location, inlines);
    }
}
