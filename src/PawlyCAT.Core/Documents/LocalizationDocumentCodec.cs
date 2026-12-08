using System.Text;
using System.Text.Json;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Core.Documents;

internal abstract class LocalizationDocumentCodec : IDocumentCodec
{
    protected sealed record Edit(int Start, int End, string Replacement);
    protected sealed record Slice(int Start, int End, string Source, string Location, string Style = "",
        string InitialTarget = "", SegmentStatus Status = SegmentStatus.Draft, Edit? OnChange = null,
        IReadOnlyList<InlineTagSlot>? InlineSlots = null);
    private sealed record Part(int Start, int End, string Style, IReadOnlyList<InlineTagSlot>? Slots,
        string InitialTarget, Edit? OnChange);
    private sealed record Skeleton(bool HasBom, string Text, List<Part> Parts, int? Utf16CodePage = null);

    public abstract DocumentFormatInfo FormatInfo { get; }
    public bool RejectsNewlinesInSegmentTarget => false;
    protected virtual bool SupportsUtf16Bom => false;

    protected abstract IReadOnlyList<Slice> Read(string text, CancellationToken token);
    protected virtual IReadOnlyList<Slice> Read(string text, ImportDocumentInput input, CancellationToken token) =>
        Read(text, token);
    protected abstract string Render(string text, string raw, string style);
    protected virtual string RenderTarget(string target, string raw, string style, IReadOnlyList<InlineTagSlot>? slots) =>
        Render(slots is null ? target : TextCodecSupport.RenderSlotSegment(target, slots), raw, style);

    public ParsedDocument Parse(byte[] bytes, string format, ImportDocumentInput input, CancellationToken token)
    {
        var utf16 = SupportsUtf16Bom ? DetectUtf16(bytes) : null;
        var (hasBom, text, ending) = utf16 is null
            ? TextCodecSupport.DecodeUtf8(bytes, FormatInfo.CanonicalFormat)
            : DecodeUtf16(bytes, utf16);
        var options = input.LocalizationOptions ?? new();
        var segments = new List<ParsedDocumentSegment>();
        var parts = new List<Part>();
        foreach (var slice in Read(text, input, token))
        {
            var (source, hasTags, slots) = slice.InlineSlots is { } inline
                ? TextCodecSupport.BuildTaggedSource(slice.Source, inline)
                : options.ProtectPlaceholders
                ? TextCodecSupport.TokenizePlaceholders(slice.Source)
                : (slice.Source, false, null);
            var initial = options.ImportExistingTranslations ? EncodeInitial(slice.InitialTarget, slots) : "";
            var status = initial.Length > 0 ? slice.Status : SegmentStatus.Draft;
            var context = JsonSerializer.Serialize(new SegmentContextHeader(slice.Location, hasTags));
            segments.Add(new(source, slice.Location, hasTags, context, initial, status));
            parts.Add(new(slice.Start, slice.End, slice.Style, slots, initial, slice.OnChange));
        }
        return new(ending, JsonSerializer.Serialize(new Skeleton(hasBom, text, parts, utf16?.CodePage)), null, segments);
    }

    public ExportDocumentPreflightResult Preflight(DocumentExportContext context, CancellationToken token)
    {
        var parts = Load(context).Parts;
        var changed = context.Segments.Where(segment => segment.TargetText != parts[segment.Seq - 1].InitialTarget).ToArray();
        return TextCodecSupport.PreflightSlots(changed, seq => parts[seq - 1].Slots, token);
    }

    public byte[] Export(DocumentExportContext context, CancellationToken token)
    {
        var skeleton = Load(context);
        var edits = new List<Edit>();
        foreach (var segment in context.Segments)
        {
            token.ThrowIfCancellationRequested();
            var part = skeleton.Parts[segment.Seq - 1];
            if (segment.TargetText.Length == 0 || segment.TargetText == part.InitialTarget)
                continue;
            edits.Add(new(part.Start, part.End, RenderTarget(segment.TargetText,
                skeleton.Text[part.Start..part.End], part.Style, part.Slots)));
            if (part.OnChange is { } extra)
                edits.Add(extra);
        }

        var result = new StringBuilder();
        var offset = 0;
        foreach (var edit in edits.Distinct().OrderBy(edit => edit.Start))
        {
            result.Append(skeleton.Text.AsSpan(offset, edit.Start - offset)).Append(edit.Replacement);
            offset = edit.End;
        }
        result.Append(skeleton.Text.AsSpan(offset));
        if (skeleton.Utf16CodePage is int codePage)
        {
            var encoding = new UnicodeEncoding(bigEndian: codePage == 1201, byteOrderMark: true, throwOnInvalidBytes: true);
            return encoding.GetPreamble().Concat(encoding.GetBytes(result.ToString())).ToArray();
        }
        return TextCodecSupport.EncodeUtf8(result.ToString(), skeleton.HasBom);
    }

    private static UnicodeEncoding? DetectUtf16(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 2)
            return null;
        if (bytes[0] == 0xff && bytes[1] == 0xfe)
            return new(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true);
        if (bytes[0] == 0xfe && bytes[1] == 0xff)
            return new(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true);
        return null;
    }

    private static (bool, string, string) DecodeUtf16(byte[] bytes, UnicodeEncoding encoding)
    {
        try
        {
            var text = encoding.GetString(bytes.AsSpan(2));
            return (true, text, TextCodecSupport.DetectPreferredLineEnding(text));
        }
        catch (DecoderFallbackException)
        {
            throw new CommandException("invalid_encoding", "The file contains invalid UTF-16.");
        }
    }

    private static string EncodeInitial(string initial, IReadOnlyList<InlineTagSlot>? sourceSlots)
    {
        if (initial.Length == 0 || sourceSlots is null)
            return initial;
        var (tagged, _, targetSlots) = TextCodecSupport.TokenizePlaceholders(initial);
        return targetSlots is not null && targetSlots.Count == sourceSlots.Count
            && targetSlots.Zip(sourceSlots).All(pair => pair.First.IsProtected == pair.Second.IsProtected
                && (!pair.First.IsProtected || pair.First.Raw == pair.Second.Raw))
            ? tagged : initial;
    }

    private static Skeleton Load(DocumentExportContext context) =>
        JsonSerializer.Deserialize<Skeleton>(context.SkeletonJson)
        ?? throw new CommandException("invalid_document", "The localization document skeleton is missing or invalid.");
}
