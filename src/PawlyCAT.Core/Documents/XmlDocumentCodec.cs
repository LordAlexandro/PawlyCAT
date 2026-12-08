using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using PawlyCAT.Core.Commands;

namespace PawlyCAT.Core.Documents;

internal sealed partial class XmlDocumentCodec : LocalizationDocumentCodec
{
    protected override bool SupportsUtf16Bom => true;

    public override DocumentFormatInfo FormatInfo { get; } = new("xml", ["xml", "resx"], true, true);

    [GeneratedRegex("""<!--[\s\S]*?-->|<!\[CDATA\[[\s\S]*?\]\]>|<\?[\s\S]*?\?>|</?(?:[^<>"']|"[^"]*"|'[^']*')+>""")]
    private static partial Regex Markup();

    [GeneratedRegex(@"\\(?:u[0-9a-fA-F]{4}|[nrt\\'""@?])")]
    private static partial Regex AndroidEscape();

    protected override IReadOnlyList<Slice> Read(string text, CancellationToken token) =>
        ReadXml(text, true, false, token);

    protected override IReadOnlyList<Slice> Read(string text, ImportDocumentInput input, CancellationToken token) =>
        ReadXml(text, input.LocalizationOptions?.ProtectPlaceholders != false,
            Path.GetExtension(input.FilePath).Equals(".resx", StringComparison.OrdinalIgnoreCase), token);

    private static List<Slice> ReadXml(string text, bool protect, bool resx, CancellationToken token)
    {
        XElement root;
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { XmlResolver = null });
            root = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root!;
        }
        catch (XmlException error)
        {
            throw new CommandException("invalid_xml", error.Message);
        }

        var spans = FindContentSpans(text, root, token);
        var slices = new List<Slice>();

        void Add(XElement element, string location, bool android = false)
        {
            token.ThrowIfCancellationRequested();
            if (!spans.TryGetValue(element, out var span))
                return;
            var (start, end) = span;
            var raw = text[start..end];
            var slots = new List<InlineTagSlot>();
            var plain = new StringBuilder();

            void AddText(string chunk)
            {
                if (chunk.Length == 0)
                    return;
                var decoded = XElement.Parse("<t>" + chunk + "</t>", LoadOptions.PreserveWhitespace).Value;
                if (android)
                    decoded = AndroidEscape().Replace(decoded, match => match.Value[1] switch
                    {
                        'n' => "\n", 'r' => "\r", 't' => "\t",
                        'u' => ((char)int.Parse(match.Value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString(),
                        var ch => ch.ToString()
                    });
                plain.Append(decoded);
                if (protect && TextCodecSupport.HasValidXmlChars(decoded))
                    slots.AddRange(TextCodecSupport.CollectPlaceholderSlots(decoded).Select(slot => slot.IsProtected
                        ? slot with { Raw = Encode(slot.Raw!, android) } : slot));
                else
                    slots.Add(new(false, "", "", decoded));
            }

            var offset = 0;
            foreach (Match match in Markup().Matches(raw))
            {
                AddText(raw[offset..match.Index]);
                slots.Add(new(true, "", "", match.Value));
                offset = match.Index + match.Length;
            }
            AddText(raw[offset..]);
            var source = plain.ToString();
            if (!string.IsNullOrWhiteSpace(source))
                slices.Add(new(start, end, source, location, android ? "android" : "xml",
                    InlineSlots: TextCodecSupport.HasValidXmlChars(source) ? slots : null));
        }

        if (resx || root.Elements("resheader").Any()
            || root.Name.LocalName == "root" && root.Elements("data").Any(element => element.Attribute("name") is not null))
        {
            foreach (var data in root.Elements("data"))
            {
                if (data.Attribute("type") is not null || data.Attribute("mimetype") is not null
                    || data.Attribute("name") is not { Value: var name } || data.Element("value") is not { } value)
                    continue;
                var comment = data.Element("comment")?.Value.Trim();
                Add(value, string.IsNullOrEmpty(comment) ? name : $"{name} \u00b7 {comment}");
            }
        }
        else if (root.Name.LocalName == "resources")
        {
            foreach (var element in root.Elements())
            {
                if (IsExcluded(element) || element.Attribute("name") is not { Value: var name })
                    continue;
                switch (element.Name.LocalName)
                {
                    case "string":
                        Add(element, name, android: true);
                        break;
                    case "string-array":
                        var index = 0;
                        foreach (var item in element.Elements(element.Name.Namespace + "item"))
                        {
                            if (!IsExcluded(item))
                                Add(item, $"{name}[{index}]", android: true);
                            index++;
                        }
                        break;
                    case "plurals":
                        foreach (var item in element.Elements(element.Name.Namespace + "item"))
                        {
                            if (!IsExcluded(item) && item.Attribute("quantity") is { Value: var quantity })
                                Add(item, $"{name}:{quantity}", android: true);
                        }
                        break;
                }
            }
        }
        else
        {
            void Walk(XElement element, string location)
            {
                token.ThrowIfCancellationRequested();
                if (!element.HasElements)
                {
                    Add(element, location);
                    return;
                }

                foreach (var child in element.Elements().GroupBy(child => child.Name).SelectMany(group =>
                    group.Select((node, index) => (Node: node, Suffix: group.Count() > 1 ? $"[{index}]" : "")))
                    .OrderBy(child => spans.GetValueOrDefault(child.Node).Start))
                    Walk(child.Node, $"{location}.{QualifiedName(child.Node)}{child.Suffix}");
            }

            Walk(root, QualifiedName(root));
        }
        return slices;
    }

    private static Dictionary<XElement, (int Start, int End)> FindContentSpans(
        string text, XElement root, CancellationToken token)
    {
        using var elements = root.DescendantsAndSelf().GetEnumerator();
        var spans = new Dictionary<XElement, (int, int)>();
        var open = new Stack<(XElement Element, int Start)>();
        foreach (Match match in Markup().Matches(text))
        {
            token.ThrowIfCancellationRequested();
            var tag = match.ValueSpan;
            if (tag[1] is '!' or '?')
                continue;
            if (tag[1] == '/')
            {
                var element = open.Pop();
                spans.Add(element.Element, (element.Start, match.Index));
            }
            else
            {
                elements.MoveNext();
                if (tag[^2] != '/')
                    open.Push((elements.Current, match.Index + match.Length));
            }
        }
        return spans;
    }

    private static bool IsExcluded(XElement element) =>
        string.Equals((string?)element.Attribute("translatable"), "false", StringComparison.OrdinalIgnoreCase);

    private static string QualifiedName(XElement element) =>
        element.GetPrefixOfNamespace(element.Name.Namespace) is { Length: > 0 } prefix
            ? $"{prefix}:{element.Name.LocalName}" : element.Name.LocalName;

    protected override string Render(string text, string raw, string style) => Encode(text, style == "android");

    protected override string RenderTarget(string target, string raw, string style, IReadOnlyList<InlineTagSlot>? slots)
    {
        if (slots is null)
            return Render(target, raw, style);
        if (!TextCodecSupport.TryMatchSlots(target, slots, out var runs))
            throw new CommandException("invalid_xml_tags", "The translation must preserve its inline XML tags.");
        var output = new StringBuilder();
        for (var i = 0; i < slots.Count; i++)
            output.Append(slots[i].IsProtected ? slots[i].Raw : Encode(runs[i]!, style == "android"));
        return output.ToString();
    }

    private static string Encode(string text, bool android)
    {
        if (android)
        {
            text = text.Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("\n", "\\n", StringComparison.Ordinal)
                .Replace("\r", "\\r", StringComparison.Ordinal)
                .Replace("\t", "\\t", StringComparison.Ordinal)
                .Replace("'", "\\'", StringComparison.Ordinal)
                .Replace("\"", "\\\"", StringComparison.Ordinal);
            if (text.Length > 0 && text[0] is '@' or '?')
                text = "\\" + text;
        }
        if (!TextCodecSupport.HasValidXmlChars(text))
            throw new CommandException("invalid_xml_text", "The translation contains characters forbidden in XML.");
        return text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\r", "&#xD;", StringComparison.Ordinal);
    }
}
