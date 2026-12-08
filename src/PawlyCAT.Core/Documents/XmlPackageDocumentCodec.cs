using System.IO.Compression;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using PawlyCAT.Core.Commands;

namespace PawlyCAT.Core.Documents;

internal abstract class XmlPackageDocumentCodec : IDocumentCodec
{
    protected sealed record Inline(XNode Node, bool Protected = false, bool Styled = false);
    protected sealed record Paragraph(string Location, IReadOnlyList<Inline> Inlines);
    private sealed record Part(string Entry, int ParagraphIndex, IReadOnlyList<InlineTagSlot>? Slots);

    public abstract DocumentFormatInfo FormatInfo { get; }
    public bool RejectsNewlinesInSegmentTarget => false;

    protected abstract IEnumerable<string> GetParts(ZipArchive archive, CancellationToken token);
    protected abstract IEnumerable<Paragraph> ReadParagraphs(XDocument document, string entry, CancellationToken token);

    public ParsedDocument Parse(byte[] bytes, string format, ImportDocumentInput input, CancellationToken token)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
            var parts = new List<Part>();
            var segments = new List<ParsedDocumentSegment>();
            foreach (var entry in GetParts(archive, token))
            {
                token.ThrowIfCancellationRequested();
                var document = LoadXml(FindEntry(archive, entry));
                var index = -1;
                foreach (var paragraph in ReadParagraphs(document, entry, token))
                {
                    token.ThrowIfCancellationRequested();
                    index++;
                    var plain = string.Concat(paragraph.Inlines.Where(inline => !inline.Protected).Select(inline => ((XText)inline.Node).Value));
                    if (string.IsNullOrWhiteSpace(plain))
                        continue;

                    var slots = paragraph.Inlines.Select(inline => inline.Protected
                        ? new InlineTagSlot(true, "", "", null)
                        : new InlineTagSlot(false, "", "", ((XText)inline.Node).Value)).ToArray();
                    var tagged = paragraph.Inlines.Count > 1 || paragraph.Inlines.Any(inline => inline.Styled);
                    var source = tagged
                        ? OfficeInlineText.Serialize(slots.Select(slot => slot.IsProtected ? null : slot.Raw).ToArray())
                        : plain;
                    var context = JsonSerializer.Serialize(new SegmentContextHeader(paragraph.Location, tagged));
                    parts.Add(new(entry, index, tagged ? slots : null));
                    segments.Add(new(source, paragraph.Location, tagged, context));
                }
            }
            return new("\n", JsonSerializer.Serialize(parts), bytes, segments);
        }
        catch (Exception error) when (error is InvalidDataException or XmlException)
        {
            throw new CommandException("invalid_document", error.Message);
        }
    }

    public ExportDocumentPreflightResult Preflight(DocumentExportContext context, CancellationToken token)
    {
        var parts = ReadParts(context);
        return TextCodecSupport.PreflightSlots(context.Segments, seq => parts[seq - 1].Slots, token);
    }

    public byte[] Export(DocumentExportContext context, CancellationToken token)
    {
        var original = context.SourceBlob ?? throw new CommandException("invalid_document", "The original archive is missing.");
        if (context.Segments.All(segment => segment.TargetText.Length == 0))
            return original;

        var parts = ReadParts(context);
        var edits = context.Segments.Where(segment => segment.TargetText.Length > 0)
            .Select(segment => (Part: parts[segment.Seq - 1], segment.TargetText))
            .GroupBy(edit => edit.Part.Entry);
        using var output = new MemoryStream();
        output.Write(original);
        output.Position = 0;
        using (var archive = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
        {
            foreach (var group in edits)
            {
                token.ThrowIfCancellationRequested();
                var entry = FindEntry(archive, group.Key);
                var document = LoadXml(entry);
                var paragraphs = ReadParagraphs(document, group.Key, token).ToArray();
                foreach (var (part, target) in group)
                {
                    token.ThrowIfCancellationRequested();
                    Apply(paragraphs[part.ParagraphIndex], part.Slots, target);
                }
                using var stream = entry.Open();
                stream.SetLength(0);
                document.Save(stream, SaveOptions.DisableFormatting);
            }
        }
        return output.ToArray();
    }

    private static void Apply(Paragraph paragraph, IReadOnlyList<InlineTagSlot>? slots, string target)
    {
        List<string?> runs = [];
        var matched = slots is not null && TextCodecSupport.TryMatchSlots(target, slots, out runs);
        if (!matched && slots?.Any(slot => slot.IsProtected) == true)
            throw new CommandException("protected_content_mapping_required", "Protected content requires a valid translation mapping.");
        var remaining = slots is null ? target : TextCodecSupport.SanitizeVisiblePlain(target);
        for (var i = 0; i < paragraph.Inlines.Count; i++)
        {
            var inline = paragraph.Inlines[i];
            if (inline.Protected)
                continue;
            var replacement = matched ? runs[i]! : remaining;
            if (!TextCodecSupport.HasValidXmlChars(replacement))
                throw new CommandException("invalid_xml_text", "The translation contains characters forbidden in XML.");
            var text = (XText)inline.Node;
            if (text is XCData && replacement.Contains("]]>", StringComparison.Ordinal))
                text.ReplaceWith(new XText(replacement));
            else
                text.Value = replacement;
            remaining = "";
        }
    }

    protected static XDocument LoadXml(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static ZipArchiveEntry FindEntry(ZipArchive archive, string path) =>
        archive.GetEntry(path) ?? throw new CommandException("invalid_document", $"The archive is missing '{path}'.");

    private static List<Part> ReadParts(DocumentExportContext context) =>
        JsonSerializer.Deserialize<List<Part>>(context.SkeletonJson)
        ?? throw new CommandException("invalid_document", "The archive document skeleton is missing or invalid.");
}
