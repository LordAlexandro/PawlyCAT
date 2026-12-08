using System.Xml;
using System.Xml.Linq;

namespace PawlyCAT.LibraryConverter;

internal enum ResourceFormat { Tmx, MultiTermXml }

internal sealed class ResourceReader : IDisposable
{
    private readonly XmlReader reader;

    private ResourceReader(XmlReader reader)
    {
        this.reader = reader;
        reader.MoveToContent();
        Format = reader.LocalName switch
        {
            "tmx" => ResourceFormat.Tmx,
            "mtf" => ResourceFormat.MultiTermXml,
            "tbx" or "martif" => throw new InvalidDataException("Export the termbase as MultiTerm XML. TBX is not supported yet."),
            _ => throw new InvalidDataException("Expected a TMX or MultiTerm XML resource (root element tmx or mtf).")
        };
        if (Format == ResourceFormat.MultiTermXml)
            return;

        var version = reader.GetAttribute("version");
        if (version is not null && !version.StartsWith("1.", StringComparison.Ordinal))
            throw new InvalidDataException($"Unsupported TMX version: {version}.");
        if (reader.IsEmptyElement || reader.Read() is false || reader.MoveToContent() != XmlNodeType.Element
            || reader.Depth != 1 || reader.LocalName != "header")
            throw new InvalidDataException("TMX is missing its header.");

        Header = ReadElement();
        reader.Read();
        if (reader.MoveToContent() != XmlNodeType.Element || reader.Depth != 1 || reader.LocalName != "body")
            throw new InvalidDataException("TMX is missing its body.");
    }

    internal ResourceFormat Format { get; }
    internal XElement? Header { get; }

    internal static ResourceReader Open(Stream stream)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        var reader = XmlReader.Create(stream, settings);
        try { return new ResourceReader(reader); }
        catch { reader.Dispose(); throw; }
    }

    internal IEnumerable<XElement> ReadRecords(CancellationToken token)
    {
        var containerDepth = reader.Depth;
        var recordName = Format == ResourceFormat.Tmx ? "tu" : "conceptGrp";
        if (!reader.IsEmptyElement)
        {
            while (reader.Read() && reader.Depth > containerDepth)
            {
                token.ThrowIfCancellationRequested();
                if (reader.NodeType == XmlNodeType.Element && reader.Depth == containerDepth + 1)
                {
                    if (reader.LocalName != recordName)
                        throw new InvalidDataException($"Unexpected element {reader.LocalName} in the resource. Expected {recordName}.");
                    yield return ReadElement();
                }
            }
        }
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.Element)
                throw new InvalidDataException($"Unexpected element {reader.LocalName} after the resource entries.");
        }
    }

    internal static IEnumerable<(string? Language, XElement Element)> Variants(XElement record, ResourceFormat format)
    {
        if (format == ResourceFormat.Tmx)
            return Children(record, "tuv").Select(variant =>
                (LanguageCode.Normalize((string?)variant.Attribute(XNamespace.Xml + "lang") ?? (string?)variant.Attribute("lang")), variant));

        return Children(record, "languageGrp").Select(group =>
            (LanguageCode.Normalize((string?)Child(group, "language")?.Attribute("lang")), group));
    }

    internal static string RecordId(XElement record)
    {
        var line = $"line {((IXmlLineInfo)record).LineNumber}";
        var id = (string?)record.Attribute("tuid") ?? Child(record, "concept")?.Value;
        return string.IsNullOrWhiteSpace(id) ? line : $"{id} ({line})";
    }

    internal static XElement? Child(XElement element, string name) => Children(element, name).FirstOrDefault();

    internal static IEnumerable<XElement> Children(XElement element, string name) =>
        element.Elements().Where(child => child.Name.LocalName == name);

    private XElement ReadElement()
    {
        using var subtree = reader.ReadSubtree();
        return XElement.Load(subtree, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
    }

    public void Dispose() => reader.Dispose();
}

internal static class LanguageCode
{
    internal static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var code = raw.Trim().Replace('_', '-').ToLowerInvariant();
        var parts = code.Split('-');
        if (parts[0].Length is < 1 or > 8 || !parts[0].All(char.IsAsciiLetter)
            || (parts[0].Length == 1 && parts.Length == 1)
            || parts.Skip(1).Any(part => part.Length is < 1 or > 8 || !part.All(char.IsAsciiLetterOrDigit)))
            return null;
        return code;
    }
}
