using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PawlyCAT.Core.Commands;

namespace PawlyCAT.Core.Documents;

internal sealed partial class RtfDocumentCodec : IDocumentCodec
{
    private sealed record RtfPart(int Start, int End, IReadOnlyList<InlineTagSlot>? Slots);
    private sealed record RtfState(int UnicodeSkip = 1);
    private readonly record struct Lexeme(int Start, int End, string Kind, int? Parameter = null);
    private static readonly HashSet<string> Destinations = new(StringComparer.Ordinal)
    {
        "*", "fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "field",
        "header", "headerl", "headerr", "headerf", "footer", "footerl", "footerr", "footerf",
        "listtable", "listoverridetable", "generator", "filetbl", "themedata", "datastore",
        "xmlnstbl", "rsidtbl", "latentstyles", "colorschememapping", "footnote", "annotation"
    };

    [GeneratedRegex(@"\\ansicpg([0-9]+)(?![0-9])")]
    private static partial Regex CodePagePattern();

    public DocumentFormatInfo FormatInfo { get; } = new("rtf", ["rtf"], true, true);
    public bool RejectsNewlinesInSegmentTarget => false;

    public ParsedDocument Parse(byte[] bytes, string format, ImportDocumentInput input, CancellationToken token)
    {
        // Latin-1 maps every byte to one character, keeping all skeleton offsets byte-aligned.
        var raw = Encoding.Latin1.GetString(bytes);
        var start = raw.StartsWith("\u00ef\u00bb\u00bf", StringComparison.Ordinal) ? 3 : 0;
        if (!raw.AsSpan(start).StartsWith(@"{\rtf", StringComparison.Ordinal))
            throw new CommandException("invalid_rtf", "An RTF document must begin with an RTF header.");

        var encoding = GetEncoding(raw, start);
        var parts = new List<RtfPart>();
        var segments = new List<ParsedDocumentSegment>();
        var slots = new List<InlineTagSlot>();
        var visible = new StringBuilder();
        var pending = new StringBuilder();
        var encoded = new List<byte>();
        var states = new Stack<RtfState>();
        var state = new RtfState();
        var position = start;
        var partStart = -1;
        var lastEnd = -1;
        var runStart = -1;
        var styleStart = -1;
        var paragraph = 1;

        void DecodeBytes()
        {
            if (encoded.Count == 0)
                return;
            pending.Append(encoding.GetString(encoded.ToArray()));
            encoded.Clear();
        }

        void BeginRun(int offset)
        {
            if (runStart >= 0)
                return;
            runStart = offset;
            if (partStart < 0)
            {
                partStart = styleStart >= 0 ? styleStart : offset;
                lastEnd = partStart;
            }
        }

        void FlushRun(int end)
        {
            if (runStart < 0)
                return;
            DecodeBytes();
            var value = pending.ToString();
            slots.Add(new(false, raw[lastEnd..runStart], "", value));
            visible.Append(value);
            lastEnd = end;
            pending.Clear();
            runStart = -1;
        }

        void Protect(int from, int to)
        {
            FlushRun(from);
            if (partStart < 0)
            {
                partStart = styleStart >= 0 ? styleStart : from;
                lastEnd = partStart;
            }
            slots.Add(new(true, raw[lastEnd..from], "", raw[from..to]));
            lastEnd = to;
        }

        void FinishParagraph(int end)
        {
            FlushRun(end);
            if (!string.IsNullOrWhiteSpace(visible.ToString()))
            {
                var tagged = TextCodecSupport.BuildTaggedSource(visible.ToString(), slots);
                var location = $"P{paragraph}";
                var savedSlots = tagged.Slots?.ToArray();
                parts.Add(new(partStart, lastEnd, savedSlots));
                segments.Add(new(tagged.SourceText, location, tagged.HasTags,
                    JsonSerializer.Serialize(new SegmentContextHeader(location, tagged.HasTags))));
            }
            slots.Clear();
            visible.Clear();
            partStart = -1;
            styleStart = -1;
        }

        while (position < raw.Length)
        {
            token.ThrowIfCancellationRequested();
            var item = Read(raw, ref position);
            switch (item.Kind)
            {
                case "{":
                    FlushRun(item.Start);
                    var lookahead = position;
                    while (lookahead < raw.Length && raw[lookahead] is '\r' or '\n')
                        lookahead++;
                    var first = lookahead < raw.Length ? Read(raw, ref lookahead).Kind : "";
                    if (Destinations.Contains(first))
                    {
                        position = SkipGroup(raw, position, token);
                        if (slots.Count > 0 || first == "field")
                            Protect(item.Start, position);
                        break;
                    }
                    if (states.Count > 0 && partStart < 0 && styleStart < 0 && first != "uc")
                        styleStart = item.Start;
                    states.Push(state);
                    break;
                case "}":
                    FlushRun(item.Start);
                    if (states.TryPop(out var previous))
                        state = previous;
                    if (partStart < 0)
                        styleStart = -1;
                    break;
                case "par":
                case "pard":
                    var hadText = partStart >= 0;
                    FinishParagraph(item.Start);
                    if (item.Kind == "par" || hadText)
                        paragraph++;
                    break;
                case "tab":
                case "line":
                case "~":
                case "-":
                case "_":
                    Protect(item.Start, item.End);
                    break;
                case "text":
                    if (states.Count == 0)
                        break;
                    BeginRun(item.Start);
                    encoded.Add((byte)raw[item.Start]);
                    break;
                case "'":
                    BeginRun(item.Start);
                    if (item.Parameter is int hex)
                        encoded.Add((byte)hex);
                    break;
                case "literal":
                    BeginRun(item.Start);
                    encoded.Add((byte)raw[item.Start + 1]);
                    break;
                case "u" when item.Parameter is int unit:
                    BeginRun(item.Start);
                    DecodeBytes();
                    pending.Append(unchecked((char)unit));
                    SkipFallback(raw, ref position, state.UnicodeSkip);
                    break;
                case "newline":
                    break;
                default:
                    FlushRun(item.Start);
                    if (item.Kind == "uc" && item.Parameter is int count)
                        state = new(Math.Max(0, count));
                    break;
            }
        }
        FinishParagraph(raw.Length);
        return new(TextCodecSupport.DetectPreferredLineEnding(raw), JsonSerializer.Serialize(parts), bytes, segments);
    }

    public ExportDocumentPreflightResult Preflight(DocumentExportContext context, CancellationToken token)
    {
        var parts = ReadParts(context);
        return TextCodecSupport.PreflightSlots(context.Segments, seq => parts[seq - 1].Slots, token);
    }

    public byte[] Export(DocumentExportContext context, CancellationToken token)
    {
        var original = context.SourceBlob
            ?? throw new CommandException("invalid_document", "The original RTF document is missing.");
        if (context.Segments.All(segment => segment.TargetText.Length == 0))
            return original;

        var parts = ReadParts(context);
        using var output = new MemoryStream();
        var offset = 0;
        foreach (var segment in context.Segments.OrderBy(segment => segment.Seq))
        {
            token.ThrowIfCancellationRequested();
            if (segment.TargetText.Length == 0)
                continue;
            var part = parts[segment.Seq - 1];
            output.Write(original.AsSpan(offset, part.Start - offset));
            output.Write(Encoding.Latin1.GetBytes(Render(segment.TargetText, part.Slots)));
            offset = part.End;
        }
        output.Write(original.AsSpan(offset));
        return output.ToArray();
    }

    private static List<RtfPart> ReadParts(DocumentExportContext context) =>
        JsonSerializer.Deserialize<List<RtfPart>>(context.SkeletonJson)
        ?? throw new CommandException("invalid_document", "The RTF document skeleton is missing or invalid.");

    private static string Render(string text, IReadOnlyList<InlineTagSlot>? slots)
    {
        if (slots is null)
            return Escape(TextCodecSupport.SanitizeVisiblePlain(text));

        var matched = TextCodecSupport.TryMatchSlots(text, slots, out var runs);
        var remaining = matched ? "" : TextCodecSupport.SanitizeVisiblePlain(text);
        var result = new StringBuilder();
        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            result.Append(slot.Prefix);
            if (slot.IsProtected)
                result.Append(slot.Raw);
            else
            {
                result.Append(Escape(matched ? runs[i]! : remaining));
                remaining = "";
            }
            result.Append(slot.Suffix);
        }
        return result.ToString();
    }

    private static string Escape(string value)
    {
        var result = new StringBuilder(@"{\uc1 ");
        foreach (var ch in value.ReplaceLineEndings("\n"))
        {
            switch (ch)
            {
                case '{':
                case '}':
                case '\\':
                    result.Append('\\').Append(ch);
                    break;
                case '\t':
                    result.Append(@"\tab ");
                    break;
                case '\n':
                    result.Append(@"\line ");
                    break;
                default:
                    if (ch is >= ' ' and <= '~')
                        result.Append(ch);
                    else
                        result.Append(@"\u").Append(unchecked((short)ch).ToString(CultureInfo.InvariantCulture)).Append('?');
                    break;
            }
        }
        return result.Append('}').ToString();
    }

    private static Encoding GetEncoding(string raw, int start)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var match = CodePagePattern().Match(raw);
        var codePage = start > 0 ? 65001 : 1252;
        if (match.Success && int.TryParse(match.Groups[1].ValueSpan, out var parsed) && parsed > 0)
            codePage = parsed;
        try
        {
            return Encoding.GetEncoding(codePage);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        {
            return Encoding.Latin1;
        }
    }

    private static int SkipGroup(string raw, int position, CancellationToken token)
    {
        var depth = 1;
        while (position < raw.Length && depth > 0)
        {
            token.ThrowIfCancellationRequested();
            var item = Read(raw, ref position);
            if (item.Kind == "{")
                depth++;
            else if (item.Kind == "}")
                depth--;
        }
        return position;
    }

    private static void SkipFallback(string raw, ref int position, int count)
    {
        while (count > 0 && position < raw.Length && raw[position] is not ('{' or '}'))
        {
            if (Read(raw, ref position).Kind != "newline")
                count--;
        }
    }

    private static Lexeme Read(string raw, ref int position)
    {
        var start = position;
        var symbol = raw[position++];
        if (symbol is '{' or '}')
            return new(start, position, symbol == '{' ? "{" : "}");
        if (symbol is '\r' or '\n')
            return new(start, position, "newline");
        if (symbol != '\\' || position == raw.Length)
            return new(start, position, "text");

        symbol = raw[position++];
        if (symbol is '{' or '}' or '\\')
            return new(start, position, "literal");
        if (symbol == '\'' && raw.Length - position >= 2
            && byte.TryParse(raw.AsSpan(position, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
        {
            position += 2;
            return new(start, position, "'", hex);
        }
        if (!char.IsAsciiLetter(symbol))
            return new(start, position, symbol.ToString());

        while (position < raw.Length && char.IsAsciiLetter(raw[position]))
            position++;
        var kind = raw[(start + 1)..position];
        var numberStart = position;
        if (position + 1 < raw.Length && raw[position] == '-' && char.IsAsciiDigit(raw[position + 1]))
            position++;
        while (position < raw.Length && char.IsAsciiDigit(raw[position]))
            position++;
        int? parameter = int.TryParse(raw.AsSpan(numberStart, position - numberStart), NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out var number) ? number : null;
        if (position < raw.Length && raw[position] == ' ')
            position++;
        if (kind == "bin" && parameter is > 0)
            position += Math.Min(parameter.Value, raw.Length - position);
        return new(start, position, kind, parameter);
    }
}
