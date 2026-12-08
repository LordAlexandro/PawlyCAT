using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Core.Documents;

public sealed record DocumentFormatInfo(
    string CanonicalFormat,
    IReadOnlyList<string> Extensions,
    bool SupportsInlineTags,
    bool IsTextBased);

internal sealed record SegmentContextHeader(string? Location, bool HasTags);

internal sealed record InlineTagSlot(
    bool IsProtected,
    string Prefix,
    string Suffix,
    string? Raw);

internal sealed record ParsedDocumentSegment(
    string SourceText,
    string? Location,
    bool HasTags,
    string? ContextJson,
    string InitialTargetText = "",
    SegmentStatus InitialStatus = SegmentStatus.Draft);

internal sealed record ParsedDocument(
    string LineEnding,
    string SkeletonJson,
    byte[]? SourceBlob,
    IReadOnlyList<ParsedDocumentSegment> Segments);

internal sealed record DocumentExportContext(
    string Format,
    string SkeletonJson,
    byte[]? SourceBlob,
    IReadOnlyList<SegmentDto> Segments,
    IReadOnlyDictionary<int, string?> SegmentContexts);

internal interface IDocumentCodec
{
    DocumentFormatInfo FormatInfo { get; }
    bool RejectsNewlinesInSegmentTarget { get; }
    ParsedDocument Parse(byte[] bytes, string format, ImportDocumentInput input, CancellationToken token);
    ExportDocumentPreflightResult Preflight(DocumentExportContext context, CancellationToken token);
    byte[] Export(DocumentExportContext context, CancellationToken token);
}

public static class DocumentCodecRegistry
{
    private static readonly IDocumentCodec[] AllCodecs =
    [
        new TxtAdapterCodec(),
        new OfficeAdapterCodec("docx", ["docx"]),
        new OfficeAdapterCodec("xlsx", ["xlsx"]),
        new OfficeAdapterCodec("pptx", ["pptx"]),
        new MarkdownDocumentCodec(),
        new HtmlDocumentCodec(),
        new CsvDocumentCodec(),
        new RtfDocumentCodec(),
        new JsonDocumentCodec(),
        new YamlDocumentCodec(),
        new PoDocumentCodec(),
        new XmlDocumentCodec(),
        new KeyValueDocumentCodec(),
        new SrtDocumentCodec(),
        new WebVttDocumentCodec(),
        new AssDocumentCodec(),
        new XliffDocumentCodec(),
        new EpubDocumentCodec(),
        new OpenDocumentCodec("odt"),
        new OpenDocumentCodec("ods"),
        new OpenDocumentCodec("odp"),
        new IdmlDocumentCodec()
    ];

    private static readonly Dictionary<string, IDocumentCodec> CodecsByExtension = BuildExtensionMap();
    private static readonly IReadOnlyList<DocumentFormatInfo> FormatInfos = AllCodecs.Select(c => c.FormatInfo).ToArray();
    private static readonly IReadOnlyList<string> ExtensionList = AllCodecs.SelectMany(c => c.FormatInfo.Extensions).ToArray();

    public static IReadOnlyList<DocumentFormatInfo> SupportedFormats => FormatInfos;
    public static IReadOnlyList<string> SupportedExtensions => ExtensionList;

    public static string? NormalizeFormat(string? formatOrExtension)
    {
        if (string.IsNullOrWhiteSpace(formatOrExtension))
            return null;

        var key = formatOrExtension.Trim().TrimStart('.').ToLowerInvariant();
        return CodecsByExtension.TryGetValue(key, out var codec)
            ? codec.FormatInfo.CanonicalFormat
            : null;
    }

    public static bool IsSupported(string? formatOrExtension) =>
        NormalizeFormat(formatOrExtension) is not null;

    public static bool SupportsInlineTags(string? formatOrExtension)
    {
        var canonical = NormalizeFormat(formatOrExtension);
        return canonical is not null && CodecsByExtension[canonical].FormatInfo.SupportsInlineTags;
    }

    public static bool IsTextBased(string? formatOrExtension)
    {
        var canonical = NormalizeFormat(formatOrExtension);
        return canonical is not null && CodecsByExtension[canonical].FormatInfo.IsTextBased;
    }

    internal static IDocumentCodec Resolve(string? formatOrExtension)
    {
        var key = (formatOrExtension ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
        if (key.Length > 0 && CodecsByExtension.TryGetValue(key, out var codec))
            return codec;

        throw new CommandException(
            "unsupported_format",
            $"Supported formats are {string.Join(", ", ExtensionList.Select(ext => "." + ext))}.");
    }

    private static Dictionary<string, IDocumentCodec> BuildExtensionMap()
    {
        var map = new Dictionary<string, IDocumentCodec>(StringComparer.OrdinalIgnoreCase);
        foreach (var codec in AllCodecs)
        {
            map[codec.FormatInfo.CanonicalFormat] = codec;
            foreach (var ext in codec.FormatInfo.Extensions)
                map[ext] = codec;
        }
        return map;
    }

    private sealed class TxtAdapterCodec : IDocumentCodec
    {
        public DocumentFormatInfo FormatInfo { get; } = new("txt", ["txt"], SupportsInlineTags: false, IsTextBased: true);
        public bool RejectsNewlinesInSegmentTarget => true;

        public ParsedDocument Parse(byte[] bytes, string format, ImportDocumentInput input, CancellationToken token)
        {
            var parsed = TxtDocumentCodec.Parse(bytes, token);
            var segments = parsed.Sources
                .Select(source => new ParsedDocumentSegment(source, null, false, null))
                .ToArray();
            var skeletonJson = JsonSerializer.Serialize(parsed.Skeleton);
            return new ParsedDocument(parsed.LineEnding, skeletonJson, null, segments);
        }

        public ExportDocumentPreflightResult Preflight(DocumentExportContext context, CancellationToken token) =>
            new(0, 0);

        public byte[] Export(DocumentExportContext context, CancellationToken token)
        {
            var skeleton = JsonSerializer.Deserialize<TxtSkeleton>(context.SkeletonJson)
                ?? throw new CommandException("invalid_document", "The TXT document skeleton is missing or invalid.");
            var bySeq = context.Segments.ToDictionary(segment => segment.Seq);
            var text = new StringBuilder();
            foreach (var line in skeleton.Lines)
            {
                token.ThrowIfCancellationRequested();
                text.Append(line.Prefix);
                if (line.Seq is int seq)
                {
                    var segment = bySeq[seq];
                    text.Append(segment.TargetText.Length > 0 ? segment.TargetText : segment.SourceText);
                }
                text.Append(line.Suffix).Append(line.Ending);
            }
            return TextCodecSupport.EncodeUtf8(text.ToString(), skeleton.HasBom);
        }
    }

    private sealed class OfficeAdapterCodec(string canonicalFormat, IReadOnlyList<string> extensions) : IDocumentCodec
    {
        public DocumentFormatInfo FormatInfo { get; } = new(canonicalFormat, extensions, SupportsInlineTags: true, IsTextBased: false);
        public bool RejectsNewlinesInSegmentTarget => false;

        public ParsedDocument Parse(byte[] bytes, string format, ImportDocumentInput input, CancellationToken token)
        {
            var office = OfficeDocumentCodec.Parse(bytes, FormatInfo.CanonicalFormat, token, input.OfficeOptions);
            var segments = office
                .Select(item => new ParsedDocumentSegment(
                    item.Text,
                    item.Context.Location,
                    item.Context.HasTags,
                    JsonSerializer.Serialize(item.Context)))
                .ToArray();
            return new ParsedDocument("\n", "{}", bytes, segments);
        }

        public ExportDocumentPreflightResult Preflight(DocumentExportContext context, CancellationToken token)
        {
            var original = context.SourceBlob ?? throw new CommandException("invalid_document", "The original Office package is missing.");
            var officeContexts = DeserializeOfficeContexts(context.SegmentContexts);
            return OfficeDocumentCodec.Preflight(original, FormatInfo.CanonicalFormat, context.Segments, officeContexts, token);
        }

        public byte[] Export(DocumentExportContext context, CancellationToken token)
        {
            var original = context.SourceBlob ?? throw new CommandException("invalid_document", "The original Office package is missing.");
            var officeContexts = DeserializeOfficeContexts(context.SegmentContexts);
            return OfficeDocumentCodec.Export(original, FormatInfo.CanonicalFormat, context.Segments, officeContexts, token);
        }

        private static Dictionary<int, OfficeContext> DeserializeOfficeContexts(IReadOnlyDictionary<int, string?> rawContexts)
        {
            var result = new Dictionary<int, OfficeContext>(rawContexts.Count);
            foreach (var (seq, json) in rawContexts)
            {
                if (string.IsNullOrWhiteSpace(json))
                    continue;
                var ctx = JsonSerializer.Deserialize<OfficeContext>(json);
                if (ctx is not null)
                    result[seq] = ctx;
            }
            return result;
        }
    }
}

internal static partial class TextCodecSupport
{
    [GeneratedRegex(@"\{\{[^{}\r\n]+\}\}|\{(?:\d+|[A-Za-z_][A-Za-z0-9_.-]*)(?:[:,][^{}\r\n]*)?\}|(?<![%\d])%(?:\([^()\r\n]+\)[-#+ 0]*\d*(?:\.\d+)?[a-zA-Z]|(?:\d+\$)?[-+0#]*(?:\d+|\*)?(?:\.(?:\d+|\*))?(?:ll|l|hh|h)?[sdifuxXoegEGcp@])(?![A-Za-z0-9_])")]
    private static partial Regex PlaceholderPattern();

    public static (string SourceText, bool HasTags, IReadOnlyList<InlineTagSlot>? Slots) TokenizePlaceholders(string text)
    {
        if (!HasValidXmlChars(text))
            return (text, false, null);

        return BuildTaggedSource(text, CollectPlaceholderSlots(text));
    }

    public static IReadOnlyList<InlineTagSlot> CollectPlaceholderSlots(string text)
    {
        var slots = new List<InlineTagSlot>();
        var start = 0;
        foreach (Match match in PlaceholderPattern().Matches(text))
        {
            if (match.Index > start)
                slots.Add(new(false, "", "", text[start..match.Index]));
            slots.Add(new(true, "", "", match.Value));
            start = match.Index + match.Length;
        }

        if (start < text.Length)
            slots.Add(new(false, "", "", text[start..]));
        return slots;
    }

    public static string RenderSlotSegment(string targetText, IReadOnlyList<InlineTagSlot>? slots)
    {
        if (slots is null || slots.Count == 0 || !TryMatchSlots(targetText, slots, out var runs))
            return SanitizeVisiblePlain(targetText);

        var output = new StringBuilder();
        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            if (slot.IsProtected)
                output.Append(slot.Raw);
            else if (runs[i] is { Length: > 0 } run)
                output.Append(slot.Prefix).Append(run).Append(slot.Suffix);
        }
        return output.ToString();
    }

    public static (bool HasBom, string Text, string PreferredEnding) DecodeUtf8(byte[] bytes, string formatLabel)
    {
        var hasBom = bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF });
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));
        }
        catch (DecoderFallbackException)
        {
            throw new CommandException("invalid_encoding", $"{formatLabel} files must use valid UTF-8 encoding.");
        }

        var preferredEnding = DetectPreferredLineEnding(text);
        return (hasBom, text, preferredEnding);
    }

    public static byte[] EncodeUtf8(string text, bool hasBom)
    {
        var byteCount = Encoding.UTF8.GetByteCount(text);
        var preambleLen = hasBom ? 3 : 0;
        var bytes = new byte[preambleLen + byteCount];
        if (hasBom)
        {
            bytes[0] = 0xEF;
            bytes[1] = 0xBB;
            bytes[2] = 0xBF;
        }
        Encoding.UTF8.GetBytes(text, 0, text.Length, bytes, preambleLen);
        return bytes;
    }

    public static string DetectPreferredLineEnding(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                return i + 1 < text.Length && text[i + 1] == '\n' ? "\r\n" : "\n";
            }
            if (text[i] == '\n')
                return "\n";
        }
        return "\n";
    }

    public static List<(string Content, string Ending)> SplitRawLines(string text, CancellationToken token)
    {
        var lines = new List<(string Content, string Ending)>();
        var start = 0;
        while (start < text.Length)
        {
            token.ThrowIfCancellationRequested();
            var end = start;
            while (end < text.Length && text[end] is not ('\r' or '\n'))
                end++;

            var content = text[start..end];
            var ending = end == text.Length
                ? string.Empty
                : text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n'
                    ? "\r\n"
                    : text[end].ToString();
            lines.Add((content, ending));
            start = end + ending.Length;
        }

        return lines;
    }

    public static (string SourceText, bool HasTags, IReadOnlyList<InlineTagSlot>? Slots) BuildTaggedSource(
        string plainFallback,
        IReadOnlyList<InlineTagSlot> slots)
    {
        if (slots.Count == 0)
            return (plainFallback, false, null);

        if (slots.Count == 1 && !slots[0].IsProtected && slots[0].Prefix.Length == 0 && slots[0].Suffix.Length == 0)
            return (slots[0].Raw ?? plainFallback, false, null);

        // If every protected-free text slot has no wrapping markers, return plain text.
        if (slots.All(slot => !slot.IsProtected && slot.Prefix.Length == 0 && slot.Suffix.Length == 0))
            return (string.Concat(slots.Select(s => s.Raw)), false, null);

        var hasNonWhitespaceText = slots.Any(s => !s.IsProtected && !string.IsNullOrWhiteSpace(s.Raw));
        if (!hasNonWhitespaceText)
            return (plainFallback, false, null);

        var runs = slots.Select(slot => slot.IsProtected ? null : (slot.Raw ?? string.Empty)).ToArray();
        return (OfficeInlineText.Serialize(runs), true, slots);
    }

    public static ExportDocumentPreflightResult PreflightSlots(
        IReadOnlyList<SegmentDto> segments,
        Func<int, IReadOnlyList<InlineTagSlot>?> getSlots,
        CancellationToken token)
    {
        var formatLoss = 0;
        var protectedRisk = 0;

        foreach (var segment in segments.Where(s => s.TargetText.Length > 0))
        {
            token.ThrowIfCancellationRequested();
            if (!segment.HasTags)
                continue;

            var slots = getSlots(segment.Seq);
            if (slots is null || slots.Count == 0)
                continue;

            if (TryMatchSlots(segment.TargetText, slots, out _))
                continue;

            formatLoss++;
            if (slots.Any(slot => slot.IsProtected))
                protectedRisk++;
        }

        return new(formatLoss, protectedRisk);
    }

    public static bool TryMatchSlots(
        string targetText,
        IReadOnlyList<InlineTagSlot> slots,
        out List<string?> runs)
    {
        runs = [];
        if (!OfficeInlineText.TryParse(targetText, out var parsed) || parsed.Count != slots.Count)
            return false;

        for (var i = 0; i < slots.Count; i++)
        {
            var isText = !slots[i].IsProtected;
            if (isText != (parsed[i] is not null))
                return false;
        }

        runs = parsed;
        return true;
    }

    public static bool HasValidXmlChars(string text)
    {
        if (string.IsNullOrEmpty(text))
            return true;
        try
        {
            XmlConvert.VerifyXmlChars(text);
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    public static string SanitizeVisiblePlain(string value) =>
        OfficeInlineText.TryParse(value, out var runs)
            ? string.Concat(runs)
            : OfficeDocumentCodec.StripTags(value);
}
