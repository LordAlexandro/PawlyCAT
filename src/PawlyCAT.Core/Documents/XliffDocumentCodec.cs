using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Core.Documents;

internal sealed class XliffDocumentCodec : IDocumentCodec
{
    private sealed record Part(int SourceIndex, string InitialTarget, IReadOnlyList<InlineTagSlot>? Slots);
    private sealed record Skeleton(bool Version2, List<Part> Parts);
    private static readonly HashSet<string> Wrappers = new(StringComparer.Ordinal) { "g", "pc", "mrk" };

    public DocumentFormatInfo FormatInfo { get; } = new("xliff", ["xlf", "xliff"], true, true);
    public bool RejectsNewlinesInSegmentTarget => false;

    public ParsedDocument Parse(byte[] bytes, string format, ImportDocumentInput input, CancellationToken token)
    {
        var document = LoadXml(bytes);
        var root = document.Root!;
        var ns = root.Name.Namespace;
        var version = (string?)root.Attribute("version");
        var version2 = version?.StartsWith("2.", StringComparison.Ordinal) == true
            || ns.NamespaceName == "urn:oasis:names:tc:xliff:document:2.0";
        if (root.Name.LocalName != "xliff" || !version2 && version?.StartsWith("1.", StringComparison.Ordinal) != true
            && ns.NamespaceName != "urn:oasis:names:tc:xliff:document:1.2")
            throw new CommandException("invalid_xliff", "Expected an XLIFF 1.x or 2.x document.");

        var parts = new List<Part>();
        var segments = new List<ParsedDocumentSegment>();
        var sources = root.Descendants(ns + "source");
        var sourceIndex = -1;
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            sourceIndex++;
            var container = source.Parent!;
            var unit = version2 ? container.Parent : container;
            if (container.Name != ns + (version2 ? "segment" : "trans-unit") || unit is null
                || version2 && unit.Name != ns + "unit" || !unit.Ancestors(ns + "file").Any()
                || !version2 && !unit.Ancestors(ns + "body").Any()
                || (string?)container.AncestorsAndSelf().Select(node => node.Attribute("translate")).FirstOrDefault(attr => attr is not null) == "no")
                continue;

            var id = (string?)unit.Attribute("id") ?? (segments.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var segmentId = (string?)container.Attribute("id");
            var location = version2 ? $"Unit:{id}{(segmentId is null ? "" : "#" + segmentId)}"
                : (string?)unit.Attribute("resname") ?? $"TU:{id}";
            var (sourceText, tagged, slots) = ReadInline(source);
            var target = container.Element(ns + "target");
            var initial = "";
            var status = SegmentStatus.Draft;
            if (target is not null && input.LocalizationOptions?.ImportExistingTranslations != false)
            {
                var (targetText, _, targetSlots) = ReadInline(target);
                initial = targetText;
                var state = (string?)(version2 ? container.Attribute("state") : target.Attribute("state"));
                status = GetStatus(version2, state, initial);
                if (slots is not null && targetSlots is not null && TextCodecSupport.TryMatchSlots(initial, slots, out _)
                    && slots.Zip(targetSlots).All(pair => !pair.First.IsProtected || pair.First.Raw == pair.Second.Raw))
                    slots = targetSlots;
            }

            var context = JsonSerializer.Serialize(new SegmentContextHeader(location, tagged));
            segments.Add(new(sourceText, location, tagged, context, initial, status));
            parts.Add(new(sourceIndex, initial, slots));
        }

        return new(DetectLineEnding(bytes), JsonSerializer.Serialize(new Skeleton(version2, parts)), bytes, segments);
    }

    public ExportDocumentPreflightResult Preflight(DocumentExportContext context, CancellationToken token)
    {
        var skeleton = ReadSkeleton(context);
        var changed = context.Segments.Where(segment => segment.TargetText != skeleton.Parts[segment.Seq - 1].InitialTarget).ToArray();
        return TextCodecSupport.PreflightSlots(changed, seq => skeleton.Parts[seq - 1].Slots, token);
    }

    public byte[] Export(DocumentExportContext context, CancellationToken token)
    {
        var bytes = context.SourceBlob ?? throw new CommandException("invalid_document", "The original XLIFF file is missing.");
        var skeleton = ReadSkeleton(context);
        var changed = context.Segments.Where(segment => segment.TargetText != skeleton.Parts[segment.Seq - 1].InitialTarget).ToArray();
        if (changed.Length == 0)
            return bytes;

        var document = LoadXml(bytes);
        var ns = document.Root!.Name.Namespace;
        var sources = document.Descendants(ns + "source").ToArray();
        foreach (var segment in changed)
        {
            token.ThrowIfCancellationRequested();
            var part = skeleton.Parts[segment.Seq - 1];
            var source = sources[part.SourceIndex];
            var container = source.Parent!;
            var target = container.Element(ns + "target");
            if (target is null)
            {
                target = new XElement(ns + "target");
                source.AddAfterSelf(target);
            }

            target.ReplaceNodes(RenderInline(segment.TargetText, part.Slots));
            var state = segment.Status switch
            {
                SegmentStatus.Confirmed => "final",
                _ when segment.TargetText.Length > 0 => "translated",
                _ => skeleton.Version2 ? "initial" : "new"
            };
            (skeleton.Version2 ? container : target).SetAttributeValue("state", state);
        }

        using var output = new MemoryStream();
        document.Save(output, SaveOptions.DisableFormatting);
        return output.ToArray();
    }

    private static SegmentStatus GetStatus(bool version2, string? state, string text)
    {
        if (text.Length == 0)
            return SegmentStatus.Draft;
        if (state == "final" || state == (version2 ? "reviewed" : "signed-off"))
            return SegmentStatus.Confirmed;
        return (version2 ? state == "translated" : state is not (null or "" or "new"))
            ? SegmentStatus.Translated : SegmentStatus.Draft;
    }

    private static (string SourceText, bool HasTags, IReadOnlyList<InlineTagSlot>? Slots) ReadInline(XElement element)
    {
        var slots = new List<InlineTagSlot>();
        void Visit(XNode node)
        {
            if (node is XText text)
                slots.Add(new(false, "", "", text.Value));
            else if (node is XElement nested && nested.Name.Namespace == element.Name.Namespace
                && Wrappers.Contains(nested.Name.LocalName) && nested.Nodes().Any())
            {
                var shell = new XElement(nested.Name, nested.Attributes(), new XText("")).ToString(SaveOptions.DisableFormatting);
                var split = shell.LastIndexOf("</", StringComparison.Ordinal);
                var prefix = shell[..split];
                var suffix = shell[split..];
                if (nested.Nodes().All(child => child is XText))
                    slots.Add(new(false, prefix, suffix, nested.Value));
                else
                {
                    slots.Add(new(true, "", "", prefix));
                    foreach (var child in nested.Nodes())
                        Visit(child);
                    slots.Add(new(true, "", "", suffix));
                }
            }
            else
                slots.Add(new(true, "", "", node.ToString(SaveOptions.DisableFormatting)));
        }
        foreach (var node in element.Nodes())
            Visit(node);
        var plain = string.Concat(slots.Where(slot => !slot.IsProtected).Select(slot => slot.Raw));
        if (slots.Any(slot => slot.IsProtected) && string.IsNullOrWhiteSpace(plain))
            return (OfficeInlineText.Serialize(slots.Select(slot => slot.IsProtected ? null : slot.Raw).ToArray()), true, slots);
        return TextCodecSupport.BuildTaggedSource(plain, slots);
    }

    private static object RenderInline(string target, IReadOnlyList<InlineTagSlot>? slots)
    {
        if (slots is null || target.Length == 0)
            return target;
        if (!TextCodecSupport.TryMatchSlots(target, slots, out var runs))
            return TextCodecSupport.SanitizeVisiblePlain(target);
        var markup = new StringBuilder("<root>");
        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            if (slot.IsProtected)
                markup.Append(slot.Raw);
            else
                markup.Append(slot.Prefix).Append(System.Security.SecurityElement.Escape(runs[i])).Append(slot.Suffix);
        }
        return XElement.Parse(markup.Append("</root>").ToString(), LoadOptions.PreserveWhitespace).Nodes().ToArray();
    }

    private static XDocument LoadXml(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        try
        {
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException error)
        {
            throw new CommandException("invalid_xliff", error.Message);
        }
    }

    private static string DetectLineEnding(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes, writable: false), detectEncodingFromByteOrderMarks: true);
        return TextCodecSupport.DetectPreferredLineEnding(reader.ReadToEnd());
    }

    private static Skeleton ReadSkeleton(DocumentExportContext context) =>
        JsonSerializer.Deserialize<Skeleton>(context.SkeletonJson)
        ?? throw new CommandException("invalid_document", "The XLIFF document skeleton is missing or invalid.");
}
