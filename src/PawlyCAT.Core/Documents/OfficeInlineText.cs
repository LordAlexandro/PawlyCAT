using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace PawlyCAT.Core.Documents;

internal static class OfficeInlineText
{
    // Null entries denote protected elements. The position in the list is the inline tag ID minus one.
    public static bool TryParse(string value, out List<string?> runs)
    {
        runs = [];
        try
        {
            using var reader = XmlReader.Create(new StringReader("<root>" + value + "</root>"),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XElement.Load(reader, LoadOptions.PreserveWhitespace);
            if (root.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)))
                return false;

            foreach (var element in root.Elements())
            {
                if ((string?)element.Attribute("id") != (runs.Count + 1).ToString()
                    || element.Attributes().Count() != 1 || element.HasElements)
                    return false;

                if (element.Name == "g") runs.Add(element.Value);
                else if (element.Name == "x" && element.Value.Length == 0) runs.Add(null);
                else return false;
            }

            return runs.Count > 0;
        }
        catch (XmlException) { return false; }
    }

    public static bool HasSchema(IReadOnlyList<string?> source, IReadOnlyList<string?> target) =>
        source.Count == target.Count && source.Select(run => run is null).SequenceEqual(target.Select(run => run is null));

    public static string Serialize(IReadOnlyList<string?> runs)
    {
        var result = new StringBuilder();
        using var writer = XmlWriter.Create(result, new XmlWriterSettings
        {
            ConformanceLevel = ConformanceLevel.Fragment,
            NewLineHandling = NewLineHandling.Entitize
        });
        for (var index = 0; index < runs.Count; index++)
        {
            var id = index + 1;
            if (runs[index] is { } text)
            {
                // Escape carriage returns as references so XML line normalization cannot change the translation.
                new XElement("g", new XAttribute("id", id), text).WriteTo(writer);
            }
            else
            {
                writer.WriteRaw($"<x id=\"{id}\"/>");
            }
        }
        writer.Flush();
        return result.ToString();
    }

    public static string VisibleText(string value) => TryParse(value, out var runs)
        ? string.Concat(runs)
        : OfficeDocumentCodec.StripTags(value);
}
