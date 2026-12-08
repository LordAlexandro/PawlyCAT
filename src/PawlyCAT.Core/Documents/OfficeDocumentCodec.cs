using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Segments;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace PawlyCAT.Core.Documents;

internal sealed record OfficeContext(string PartUri, string Kind, int Index, string? CellRef, string Location, bool HasTags);
internal sealed record OfficeSource(string Text, OfficeContext Context);

// Modify only selected XML entries in the original package. All relationships and binary parts remain intact.
internal static class OfficeDocumentCodec
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Sx = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly HashSet<XName> Protected = [W + "br", W + "cr", W + "tab", W + "drawing", W + "pict", W + "fldChar", W + "instrText", A + "br", A + "fld"];

    public static IReadOnlyList<OfficeSource> Parse(byte[] bytes, string format, CancellationToken token, OfficeImportOptions? options = null)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var result = new List<OfficeSource>();
            if (format == "docx")
            {
                using var package = WordprocessingDocument.Open(new MemoryStream(bytes, false), false);
                var main = package.MainDocumentPart ?? throw Invalid();
                var parts = new List<(OpenXmlPart Part, string Label)> { (main, "正文") };
                if (options?.IncludeHeadersFooters != false)
                {
                    parts.AddRange(main.HeaderParts.OrderBy(part => part.Uri.ToString()).Select(part => ((OpenXmlPart)part, "页眉")));
                    parts.AddRange(main.FooterParts.OrderBy(part => part.Uri.ToString()).Select(part => ((OpenXmlPart)part, "页脚")));
                }
                if (options?.IncludeNotesComments != false)
                {
                    if (main.WordprocessingCommentsPart is { } comments) parts.Add((comments, "批注"));
                    if (main.FootnotesPart is { } footnotes) parts.Add((footnotes, "脚注"));
                    if (main.EndnotesPart is { } endnotes) parts.Add((endnotes, "尾注"));
                }
                foreach (var (part, label) in parts)
                    AddParagraphs(archive, part.Uri.ToString(), W + "p", "word", label, result, token);
            }
            else if (format == "pptx")
            {
                using var package = PresentationDocument.Open(new MemoryStream(bytes, false), false);
                var presentation = package.PresentationPart ?? throw Invalid();
                var number = 0;
                foreach (var slide in presentation.Presentation?.SlideIdList?.Elements<DocumentFormat.OpenXml.Presentation.SlideId>() ?? [])
                {
                    token.ThrowIfCancellationRequested();
                    var part = (SlidePart)presentation.GetPartById(slide.RelationshipId!);
                    AddParagraphs(archive, part.Uri.ToString(), A + "p", "drawing", $"Slide {++number}", result, token);
                }
            }
            else if (format == "xlsx")
            {
                using var package = SpreadsheetDocument.Open(new MemoryStream(bytes, false), false);
                var workbook = package.WorkbookPart ?? throw Invalid();
                var shared = workbook.SharedStringTablePart is { } sharedPart
                    ? Load(archive, sharedPart.Uri.ToString()).Root!.Elements(Sx + "si").ToArray() : [];
                foreach (var sheet in workbook.Workbook?.Sheets?.Elements<S.Sheet>() ?? [])
                {
                    token.ThrowIfCancellationRequested();
                    if (options?.IncludeHiddenSheets == false &&
                        (sheet.State?.Value == S.SheetStateValues.Hidden || sheet.State?.Value == S.SheetStateValues.VeryHidden)) continue;
                    var part = (WorksheetPart)workbook.GetPartById(sheet.Id!);
                    var uri = part.Uri.ToString();
                    foreach (var cell in Load(archive, uri).Descendants(Sx + "c"))
                    {
                        token.ThrowIfCancellationRequested();
                        if (cell.Element(Sx + "f") is not null) continue;
                        var type = (string?)cell.Attribute("t");
                        XElement? content = null;
                        if (type == "s" && int.TryParse(cell.Element(Sx + "v")?.Value, out var index) && index >= 0 && index < shared.Length)
                            content = shared[index];
                        else if (type == "inlineStr") content = cell.Element(Sx + "is");
                        else if (type == "str") content = new XElement(Sx + "is", new XElement(Sx + "t", cell.Element(Sx + "v")?.Value ?? ""));
                        if (content is null) continue;
                        var reference = (string?)cell.Attribute("r");
                        if (string.IsNullOrEmpty(reference)) continue;
                        var source = Extract(content, "spreadsheet");
                        if (source is null) continue;
                        result.Add(new(source.Value.Text, new(uri, "spreadsheet", 0, reference,
                            $"{sheet.Name}!{reference}", source.Value.HasTags)));
                    }
                }
            }
            else throw new CommandException("unsupported_format", "Supported formats are .txt, .docx, .xlsx and .pptx.");
            return result;
        }
        catch (Exception exception) when (exception is OpenXmlPackageException or InvalidDataException or XmlException or ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            throw Invalid();
        }
    }

    public static ExportDocumentPreflightResult Preflight(byte[] original, string format, IReadOnlyList<SegmentDto> segments,
        IReadOnlyDictionary<int, OfficeContext> contexts, CancellationToken token)
    {
        using var archive = new ZipArchive(new MemoryStream(original, false), ZipArchiveMode.Read);
        var documents = new Dictionary<string, XDocument>();
        var paragraphs = new Dictionary<(string Uri, XName Name), XElement[]>();
        var cells = new Dictionary<string, ILookup<string?, XElement>>();
        XElement[]? shared = null;
        XDocument Part(string uri)
        {
            if (!documents.TryGetValue(uri, out var document))
                documents[uri] = document = Load(archive, uri);
            return document;
        }
        var formatLoss = 0;
        var protectedRisk = 0;
        foreach (var segment in segments.Where(segment => segment.TargetText.Length > 0))
        {
            token.ThrowIfCancellationRequested();
            var context = contexts[segment.Seq];
            XElement root;
            if (context.Kind == "spreadsheet")
            {
                if (!cells.TryGetValue(context.PartUri, out var index))
                    cells[context.PartUri] = index = Part(context.PartUri).Descendants(Sx + "c")
                        .ToLookup(element => (string?)element.Attribute("r"));
                var cell = index[context.CellRef].Single();
                var type = (string?)cell.Attribute("t");
                if (type == "s")
                {
                    if (shared is null)
                    {
                        using var package = SpreadsheetDocument.Open(new MemoryStream(original, false), false);
                        var part = package.WorkbookPart!.SharedStringTablePart!;
                        shared = Part(part.Uri.ToString()).Root!.Elements(Sx + "si").ToArray();
                    }
                    root = shared[int.Parse(cell.Element(Sx + "v")!.Value)];
                }
                else root = type == "inlineStr" ? cell.Element(Sx + "is")! :
                    new XElement(Sx + "is", new XElement(Sx + "t", cell.Element(Sx + "v")?.Value ?? ""));
            }
            else
            {
                var name = context.Kind == "word" ? W + "p" : A + "p";
                var key = (context.PartUri, name);
                if (!paragraphs.TryGetValue(key, out var index))
                    paragraphs[key] = index = Part(context.PartUri).Descendants(name).ToArray();
                root = index[context.Index];
            }
            var tokens = Tokens(root, context.Kind);
            if (tokens.Count <= 1 || TryReadTags(segment.TargetText, tokens, context.Kind == "word" ? W + "t" : context.Kind == "drawing" ? A + "t" : Sx + "t", out _)) continue;
            formatLoss++;
            if (tokens.Any(element => Protected.Contains(element.Name))) protectedRisk++;
        }
        return new(formatLoss, protectedRisk);
    }

    public static byte[] Export(byte[] original, string format, IReadOnlyList<SegmentDto> segments,
        IReadOnlyDictionary<int, OfficeContext> contexts, CancellationToken token)
    {
        // With no translations, return the exact input bytes without even rewriting the ZIP directory.
        if (segments.All(segment => segment.TargetText.Length == 0)) return original;
        using var output = new MemoryStream();
        output.Write(original);
        using (var archive = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
        {
            XElement[]? shared = null;
            if (format == "xlsx")
            {
                using var package = SpreadsheetDocument.Open(new MemoryStream(original, false), false);
                if (package.WorkbookPart?.SharedStringTablePart is { } part)
                    shared = Load(archive, part.Uri.ToString()).Root!.Elements(Sx + "si").ToArray();
            }
            foreach (var group in segments.Where(segment => segment.TargetText.Length > 0).GroupBy(segment => contexts[segment.Seq].PartUri))
            {
                token.ThrowIfCancellationRequested();
                var xml = Load(archive, group.Key);
                foreach (var segment in group)
                {
                    token.ThrowIfCancellationRequested();
                    var context = contexts[segment.Seq];
                    if (context.Kind == "spreadsheet")
                    {
                        var cell = xml.Descendants(Sx + "c").Single(element => (string?)element.Attribute("r") == context.CellRef);
                        var type = (string?)cell.Attribute("t");
                        var content = type == "s" ? new XElement(shared![int.Parse(cell.Element(Sx + "v")!.Value)])
                            : type == "inlineStr" ? new XElement(cell.Element(Sx + "is")!)
                            : new XElement(Sx + "is", new XElement(Sx + "t", cell.Element(Sx + "v")?.Value ?? ""));
                        Apply(content, context.Kind, segment.TargetText);
                        content.Name = Sx + "is";
                        cell.Element(Sx + "v")?.Remove();
                        cell.Element(Sx + "is")?.Remove();
                        cell.SetAttributeValue("t", "inlineStr");
                        // Inline strings must precede extLst under the cell schema.
                        if (cell.Element(Sx + "extLst") is { } extension) extension.AddBeforeSelf(content);
                        else cell.Add(content);
                    }
                    else
                    {
                        var name = context.Kind == "word" ? W + "p" : A + "p";
                        var paragraph = xml.Descendants(name).ElementAt(context.Index);
                        Apply(paragraph, context.Kind, segment.TargetText);
                    }
                }
                var entry = archive.GetEntry(group.Key.TrimStart('/'))!;
                using var destination = entry.Open();
                destination.SetLength(0);
                xml.Save(destination, SaveOptions.DisableFormatting);
            }
        }
        return output.ToArray();
    }

    private static void AddParagraphs(ZipArchive archive, string uri, XName name, string kind, string label,
        List<OfficeSource> result, CancellationToken token)
    {
        var index = 0;
        foreach (var paragraph in Load(archive, uri).Descendants(name))
        {
            token.ThrowIfCancellationRequested();
            var source = Extract(paragraph, kind);
            if (source is { } value)
                result.Add(new(value.Text, new(uri, kind, index, null, $"{label} · 第 {index + 1} 段", value.HasTags)));
            index++;
        }
    }

    private static List<XElement> Tokens(XElement root, string kind)
    {
        var textName = kind == "word" ? W + "t" : kind == "drawing" ? A + "t" : Sx + "t";
        return root.Descendants().Where(element =>
            (element.Name == textName || Protected.Contains(element.Name)) &&
            !element.Ancestors().TakeWhile(parent => parent != root).Any(parent => Protected.Contains(parent.Name)) &&
            // A Word drawing can contain nested paragraphs; each gets its own segment.
            (kind != "word" || element.Ancestors(W + "p").FirstOrDefault() == root) &&
            // Phonetic guides are resources, not independently translatable cell text.
            !element.Ancestors(Sx + "rPh").Any()).ToList();
    }

    private static (string Text, bool HasTags)? Extract(XElement root, string kind)
    {
        var tokens = Tokens(root, kind);
        var textName = kind == "word" ? W + "t" : kind == "drawing" ? A + "t" : Sx + "t";
        if (!tokens.Any(element => element.Name == textName && !string.IsNullOrWhiteSpace(element.Value))) return null;
        var tagged = tokens.Count > 1;
        if (!tagged) return (tokens[0].Value, false);
        var source = new StringBuilder();
        for (var index = 0; index < tokens.Count; index++)
        {
            var element = tokens[index];
            if (element.Name == textName)
                source.Append(new XElement("g", new XAttribute("id", index + 1), element.Value).ToString(SaveOptions.DisableFormatting));
            else source.Append($"<x id=\"{index + 1}\"/>");
        }
        return (source.ToString(), true);
    }

    private static void Apply(XElement root, string kind, string target)
    {
        var tokens = Tokens(root, kind);
        var textName = kind == "word" ? W + "t" : kind == "drawing" ? A + "t" : Sx + "t";
        var tagged = tokens.Count > 1;
        if (tagged && TryReadTags(target, tokens, textName, out var translated))
        {
            foreach (var (index, text) in translated) SetText(tokens[index], text);
            return;
        }
        // Retain paragraph/run properties, hyperlinks, drawings and protected elements even on malformed input.
        var plain = tagged ? StripTags(target) : target;
        var first = true;
        foreach (var element in tokens.Where(element => element.Name == textName))
        {
            SetText(element, first ? plain : "");
            first = false;
        }
    }

    private static bool TryReadTags(string target, List<XElement> tokens, XName textName, out Dictionary<int, string> translated)
    {
        translated = [];
        if (!OfficeInlineText.TryParse(target, out var runs) || runs.Count != tokens.Count)
            return false;

        for (var index = 0; index < runs.Count; index++)
        {
            var isText = tokens[index].Name == textName;
            if (isText != (runs[index] is not null)) return false;
            if (runs[index] is { } text) translated[index] = text;
        }

        return true;
    }

    internal static string StripTags(string target)
    {
        var plain = Regex.Replace(target, @"</?(?:g|x)\b[^>]*>", "", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        // Only decode XML's five predefined entities; no HTML or document entity expansion.
        return plain.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"")
            .Replace("&apos;", "'").Replace("&amp;", "&");
    }

    private static void SetText(XElement element, string text)
    {
        element.Value = text;
        element.SetAttributeValue(XNamespace.Xml + "space", "preserve");
    }

    private static XDocument Load(ZipArchive archive, string uri)
    {
        using var stream = (archive.GetEntry(uri.TrimStart('/')) ?? throw Invalid()).Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }
    private static CommandException Invalid() => new("invalid_document", "The file is not a supported, readable OpenXML document.");
}
