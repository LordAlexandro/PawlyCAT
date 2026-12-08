using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Core.Documents;

internal sealed record MarkdownSkeletonPart(
    string? RawText,
    int? Seq,
    bool IsTableCell = false,
    string? OriginalRaw = null);

internal sealed record MarkdownSkeleton(bool HasBom, IReadOnlyList<MarkdownSkeletonPart> Parts);

internal sealed record MarkdownSegmentContext(
    string? Location,
    bool HasTags,
    IReadOnlyList<InlineTagSlot>? Slots = null);

internal sealed partial class MarkdownDocumentCodec : IDocumentCodec
{
    private static readonly HashSet<string> TranslatableFrontmatterKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "title", "subtitle", "description", "summary", "excerpt", "caption", "author", "keywords"
    };

    private static readonly HashSet<string> InlineHtmlPairTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "b", "i", "u", "s", "em", "strong", "del", "ins", "mark", "sub", "sup", "kbd", "span", "abbr", "cite"
    };

    private static readonly HashSet<string> InlineHtmlVoidTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "br", "hr", "img", "wbr"
    };

    [GeneratedRegex(@"^(\s{0,3})(#{1,6})([ \t]+)(.+?)([ \t]+#+[ \t]*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex AtxHeadingRegex();

    [GeneratedRegex(@"^\s{0,3}(?:([-*_])(?:[ \t]*\1){2,})[ \t]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ThematicBreakRegex();

    [GeneratedRegex(@"^\s{0,3}\[[^\]]+\]:[ \t]*\S", RegexOptions.CultureInvariant)]
    private static partial Regex LinkDefinitionRegex();

    [GeneratedRegex(@"^(\s*(?:(?:title|subtitle|description|summary|excerpt|caption|author|keywords)\s*:\s*))(.+?)([ \t]*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex YamlScalarRegex();

    [GeneratedRegex(@"^(\s*(?:(?:title|subtitle|description|summary|excerpt|caption|author|keywords)\s*=\s*))(.+?)([ \t]*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TomlScalarRegex();

    [GeneratedRegex(@"^\|?(?:[ \t]*:?-{1,}:?[ \t]*\|)+[ \t]*:?-{1,}:?[ \t]*\|?[ \t]*$", RegexOptions.CultureInvariant)]
    private static partial Regex TableSeparatorRegex();

    public DocumentFormatInfo FormatInfo { get; } =
        new("md", ["md", "markdown"], SupportsInlineTags: true, IsTextBased: true);

    public bool RejectsNewlinesInSegmentTarget => false;

    public ParsedDocument Parse(byte[] bytes, string format, ImportDocumentInput input, CancellationToken token)
    {
        var (hasBom, text, preferredEnding) = TextCodecSupport.DecodeUtf8(bytes, "Markdown");
        var options = input.MarkdownOptions ?? new MarkdownImportOptions();
        var rawLines = TextCodecSupport.SplitRawLines(text, token);

        var parts = new List<MarkdownSkeletonPart>(rawLines.Count);
        var segments = new List<ParsedDocumentSegment>();

        var lineIdx = 0;

        // 1. Optional frontmatter only at line 0 (--- ... ---/..., or +++ ... +++)
        if (rawLines.Count > 0 && TryDetectFrontmatterEnd(rawLines, out var fmEnd, out var isToml))
        {
            ParseFrontmatter(rawLines, fmEnd, isToml, options, parts, segments, token);
            lineIdx = fmEnd + 1;
        }

        // 2. Body lines
        while (lineIdx < rawLines.Count)
        {
            token.ThrowIfCancellationRequested();
            var (content, ending) = rawLines[lineIdx];

            // Fenced code block (``` or ~~~)
            if (TryGetFenceOpening(content, out var fenceChar, out var fenceLen))
            {
                var sb = new StringBuilder();
                sb.Append(content).Append(ending);
                lineIdx++;
                while (lineIdx < rawLines.Count)
                {
                    token.ThrowIfCancellationRequested();
                    var (c2, e2) = rawLines[lineIdx];
                    sb.Append(c2).Append(e2);
                    lineIdx++;
                    if (IsClosingFence(c2, fenceChar, fenceLen))
                        break;
                }
                AddLiteral(parts, sb.ToString());
                continue;
            }

            // HTML comment block (<!-- ... -->)
            var trimmedStart = content.TrimStart();
            if (trimmedStart.StartsWith("<!--", StringComparison.Ordinal))
            {
                var sb = new StringBuilder();
                sb.Append(content).Append(ending);
                if (!content.Contains("-->", StringComparison.Ordinal))
                {
                    lineIdx++;
                    while (lineIdx < rawLines.Count)
                    {
                        token.ThrowIfCancellationRequested();
                        var (c2, e2) = rawLines[lineIdx];
                        sb.Append(c2).Append(e2);
                        lineIdx++;
                        if (c2.Contains("-->", StringComparison.Ordinal))
                            break;
                    }
                }
                else
                {
                    lineIdx++;
                }
                AddLiteral(parts, sb.ToString());
                continue;
            }

            var lineNumber = lineIdx + 1;

            // Blank line / thematic break / reference link definition
            if (string.IsNullOrWhiteSpace(content)
                || ThematicBreakRegex().IsMatch(content)
                || LinkDefinitionRegex().IsMatch(content))
            {
                AddLiteral(parts, content + ending);
                lineIdx++;
                continue;
            }

            // GFM pipe table row or separator
            if (IsPipeTableLine(content, lineIdx, rawLines))
            {
                if (TableSeparatorRegex().IsMatch(content.Trim()))
                {
                    AddLiteral(parts, content + ending);
                    lineIdx++;
                    continue;
                }

                ParseTableRow(content, ending, lineNumber, options, parts, segments);
                lineIdx++;
                continue;
            }

            // ATX heading
            var headingMatch = AtxHeadingRegex().Match(content);
            if (headingMatch.Success)
            {
                var prefix = headingMatch.Groups[1].Value + headingMatch.Groups[2].Value + headingMatch.Groups[3].Value;
                var body = headingMatch.Groups[4].Value;
                var suffix = headingMatch.Groups[5].Success ? headingMatch.Groups[5].Value : string.Empty;
                var level = headingMatch.Groups[2].Length;
                AddTextSegment(prefix, body, suffix + ending, $"H{level} · L{lineNumber}", isTableCell: false, options, parts, segments);
                lineIdx++;
                continue;
            }

            // Blockquote / List markers + paragraph body
            SplitBlockPrefixes(content, lineNumber, out var linePrefix, out var innerContent, out var lineSuffix, out var location);
            if (string.IsNullOrWhiteSpace(innerContent))
            {
                AddLiteral(parts, content + ending);
            }
            else
            {
                AddTextSegment(linePrefix, innerContent, lineSuffix + ending, location, isTableCell: false, options, parts, segments);
            }

            lineIdx++;
        }

        var skeletonJson = JsonSerializer.Serialize(new MarkdownSkeleton(hasBom, parts));
        return new ParsedDocument(preferredEnding, skeletonJson, null, segments);
    }

    public ExportDocumentPreflightResult Preflight(DocumentExportContext context, CancellationToken token)
    {
        var contexts = DeserializeContexts(context.SegmentContexts);
        return TextCodecSupport.PreflightSlots(
            context.Segments,
            seq => contexts.TryGetValue(seq, out var ctx) ? ctx.Slots : null,
            token);
    }

    public byte[] Export(DocumentExportContext context, CancellationToken token)
    {
        var skeleton = JsonSerializer.Deserialize<MarkdownSkeleton>(context.SkeletonJson)
            ?? throw new CommandException("invalid_document", "The Markdown document skeleton is missing or invalid.");
        var bySeq = context.Segments.ToDictionary(segment => segment.Seq);
        var contexts = DeserializeContexts(context.SegmentContexts);

        var output = new StringBuilder();
        foreach (var part in skeleton.Parts)
        {
            token.ThrowIfCancellationRequested();
            if (part.Seq is not int seq)
            {
                output.Append(part.RawText);
                continue;
            }

            var segment = bySeq[seq];
            if (segment.TargetText.Length == 0)
            {
                output.Append(part.OriginalRaw ?? segment.SourceText);
                continue;
            }

            string rendered;
            if (segment.HasTags && contexts.TryGetValue(seq, out var segContext) && segContext.Slots is { Count: > 0 } slots)
            {
                rendered = RenderTaggedSegment(segment.TargetText, slots);
            }
            else
            {
                rendered = segment.TargetText;
            }

            if (part.IsTableCell)
                rendered = EscapeTableCellText(rendered);

            output.Append(rendered);
        }

        return TextCodecSupport.EncodeUtf8(output.ToString(), skeleton.HasBom);
    }

    private static string RenderTaggedSegment(string targetText, IReadOnlyList<InlineTagSlot> slots)
    {
        if (!TextCodecSupport.TryMatchSlots(targetText, slots, out var runs))
            return TextCodecSupport.SanitizeVisiblePlain(targetText);

        var sb = new StringBuilder();
        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            if (slot.IsProtected)
            {
                sb.Append(slot.Raw);
                continue;
            }

            var run = runs[i] ?? string.Empty;
            if (run.Length == 0 && (slot.Prefix.Length > 0 || slot.Suffix.Length > 0))
                continue;

            sb.Append(slot.Prefix).Append(run).Append(slot.Suffix);
        }

        return sb.ToString();
    }

    private static string EscapeTableCellText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        var normalized = text.Replace("\r\n", "<br/>").Replace("\n", "<br/>").Replace("\r", "<br/>");
        var sb = new StringBuilder(normalized.Length);
        for (var i = 0; i < normalized.Length; i++)
        {
            var ch = normalized[i];
            if (ch == '|' && (i == 0 || normalized[i - 1] != '\\'))
                sb.Append("\\|");
            else
                sb.Append(ch);
        }
        return sb.ToString();
    }

    private static void ParseFrontmatter(
        IReadOnlyList<(string Content, string Ending)> rawLines,
        int fmEnd,
        bool isToml,
        MarkdownImportOptions options,
        List<MarkdownSkeletonPart> parts,
        List<ParsedDocumentSegment> segments,
        CancellationToken token)
    {
        if (!options.ExtractFrontmatter)
        {
            var sb = new StringBuilder();
            for (var i = 0; i <= fmEnd; i++)
                sb.Append(rawLines[i].Content).Append(rawLines[i].Ending);
            AddLiteral(parts, sb.ToString());
            return;
        }

        AddLiteral(parts, rawLines[0].Content + rawLines[0].Ending);
        var regex = isToml ? TomlScalarRegex() : YamlScalarRegex();
        for (var i = 1; i < fmEnd; i++)
        {
            token.ThrowIfCancellationRequested();
            var (content, ending) = rawLines[i];
            var match = regex.Match(content);
            if (!match.Success)
            {
                AddLiteral(parts, content + ending);
                continue;
            }

            var prefix = match.Groups[1].Value;
            var rawVal = match.Groups[2].Value;
            var suffix = match.Groups[3].Value;

            // Skip YAML multiline/collection indicators or comment lines
            if (rawVal is "|" or ">" or "|-" or ">-" or "|+" or ">+"
                || rawVal.StartsWith('[')
                || rawVal.StartsWith('{')
                || rawVal.StartsWith('#'))
            {
                AddLiteral(parts, content + ending);
                continue;
            }

            var trimmedVal = rawVal.TrimEnd();
            if (trimmedVal.Length >= 2 &&
                ((trimmedVal[0] == '"' && trimmedVal[^1] == '"') ||
                 (trimmedVal[0] == '\'' && trimmedVal[^1] == '\'')))
            {
                var quote = trimmedVal[0];
                var inner = trimmedVal[1..^1];
                if (string.IsNullOrWhiteSpace(inner))
                {
                    AddLiteral(parts, content + ending);
                    continue;
                }

                var keyName = prefix.Split([':', '='], 2)[0].Trim();
                AddLiteral(parts, prefix + quote);
                var seq = segments.Count + 1;
                var ctx = new MarkdownSegmentContext($"Frontmatter: {keyName}", HasTags: false);
                segments.Add(new ParsedDocumentSegment(inner, ctx.Location, false, JsonSerializer.Serialize(ctx)));
                parts.Add(new MarkdownSkeletonPart(null, seq, IsTableCell: false, OriginalRaw: inner));
                AddLiteral(parts, quote + suffix + ending);
            }
            else if (!string.IsNullOrWhiteSpace(rawVal))
            {
                var keyName = prefix.Split([':', '='], 2)[0].Trim();
                AddLiteral(parts, prefix);
                var seq = segments.Count + 1;
                var ctx = new MarkdownSegmentContext($"Frontmatter: {keyName}", HasTags: false);
                segments.Add(new ParsedDocumentSegment(rawVal, ctx.Location, false, JsonSerializer.Serialize(ctx)));
                parts.Add(new MarkdownSkeletonPart(null, seq, IsTableCell: false, OriginalRaw: rawVal));
                AddLiteral(parts, suffix + ending);
            }
            else
            {
                AddLiteral(parts, content + ending);
            }
        }
        AddLiteral(parts, rawLines[fmEnd].Content + rawLines[fmEnd].Ending);
    }

    private static bool TryDetectFrontmatterEnd(
        IReadOnlyList<(string Content, string Ending)> lines,
        out int endIndex,
        out bool isToml)
    {
        endIndex = -1;
        isToml = false;
        var first = lines[0].Content.TrimEnd();
        if (first != "---" && first != "+++")
            return false;

        isToml = first == "+++";
        for (var i = 1; i < lines.Count; i++)
        {
            var trimmed = lines[i].Content.TrimEnd();
            if (isToml ? trimmed == "+++" : (trimmed == "---" || trimmed == "..."))
            {
                endIndex = i;
                return true;
            }
        }

        return false;
    }

    private static bool TryGetFenceOpening(string content, out char fenceChar, out int fenceLen)
    {
        fenceChar = '\0';
        fenceLen = 0;
        var i = 0;
        while (i < content.Length && i < 3 && content[i] == ' ')
            i++;
        if (i >= content.Length || content[i] is not ('`' or '~'))
            return false;

        fenceChar = content[i];
        while (i + fenceLen < content.Length && content[i + fenceLen] == fenceChar)
            fenceLen++;

        if (fenceLen < 3)
            return false;

        // Backtick info strings cannot contain backticks in CommonMark
        if (fenceChar == '`' && content.AsSpan(i + fenceLen).Contains('`'))
            return false;

        return true;
    }

    private static bool IsClosingFence(string content, char fenceChar, int minLen)
    {
        var i = 0;
        while (i < content.Length && i < 3 && content[i] == ' ')
            i++;
        var count = 0;
        while (i + count < content.Length && content[i + count] == fenceChar)
            count++;
        if (count < minLen)
            return false;
        for (var k = i + count; k < content.Length; k++)
        {
            if (content[k] is not (' ' or '\t'))
                return false;
        }
        return true;
    }

    private static bool IsPipeTableLine(
        string content,
        int index,
        IReadOnlyList<(string Content, string Ending)> lines)
    {
        var trimmed = content.Trim();
        if (trimmed.Length == 0 || !ContainsUnescapedPipeOutsideCode(trimmed))
            return false;

        if (trimmed.StartsWith('|'))
            return true;

        var prevSep = index > 0 && TableSeparatorRegex().IsMatch(lines[index - 1].Content.Trim());
        var nextSep = index + 1 < lines.Count && TableSeparatorRegex().IsMatch(lines[index + 1].Content.Trim());
        return prevSep || nextSep;
    }

    private static bool ContainsUnescapedPipeOutsideCode(string text)
    {
        var inCode = false;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                i++;
                continue;
            }
            if (text[i] == '`')
            {
                inCode = !inCode;
                continue;
            }
            if (!inCode && text[i] == '|')
                return true;
        }
        return false;
    }

    private static void ParseTableRow(
        string content,
        string ending,
        int lineNumber,
        MarkdownImportOptions options,
        List<MarkdownSkeletonPart> parts,
        List<ParsedDocumentSegment> segments)
    {
        var pos = 0;
        while (pos < content.Length && char.IsWhiteSpace(content[pos]))
            pos++;
        if (pos > 0)
            AddLiteral(parts, content[..pos]);

        var hasLeadingPipe = pos < content.Length && content[pos] == '|';
        if (hasLeadingPipe)
        {
            AddLiteral(parts, "|");
            pos++;
        }

        var cellIndex = 0;
        while (pos <= content.Length)
        {
            var nextPipe = FindNextUnescapedPipe(content, pos);
            if (nextPipe < 0)
            {
                var tail = content[pos..];
                if (tail.Length > 0 && !string.IsNullOrWhiteSpace(tail))
                {
                    cellIndex++;
                    EmitTableCell(tail, ending, lineNumber, cellIndex, options, parts, segments);
                }
                else
                {
                    AddLiteral(parts, tail + ending);
                }
                break;
            }

            var rawCell = content[pos..nextPipe];
            cellIndex++;
            if (string.IsNullOrWhiteSpace(rawCell))
            {
                AddLiteral(parts, rawCell + "|");
            }
            else
            {
                EmitTableCell(rawCell, "|", lineNumber, cellIndex, options, parts, segments);
            }
            pos = nextPipe + 1;
        }
    }

    private static void EmitTableCell(
        string rawCell,
        string afterCell,
        int lineNumber,
        int colNumber,
        MarkdownImportOptions options,
        List<MarkdownSkeletonPart> parts,
        List<ParsedDocumentSegment> segments)
    {
        var left = 0;
        while (left < rawCell.Length && char.IsWhiteSpace(rawCell[left]))
            left++;
        var right = rawCell.Length;
        while (right > left && char.IsWhiteSpace(rawCell[right - 1]))
            right--;

        var prefix = rawCell[..left];
        var inner = rawCell[left..right];
        var suffix = rawCell[right..] + afterCell;
        AddTextSegment(prefix, inner, suffix, $"Table L{lineNumber} C{colNumber}", isTableCell: true, options, parts, segments);
    }

    private static int FindNextUnescapedPipe(string text, int start)
    {
        var inCode = false;
        for (var i = start; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                i++;
                continue;
            }
            if (text[i] == '`')
            {
                inCode = !inCode;
                continue;
            }
            if (!inCode && text[i] == '|')
                return i;
        }
        return -1;
    }

    private static void SplitBlockPrefixes(
        string content,
        int lineNumber,
        out string prefix,
        out string inner,
        out string suffix,
        out string location)
    {
        var pos = 0;
        var hasQuote = false;
        var hasList = false;

        while (true)
        {
            var before = pos;
            while (pos < content.Length && content[pos] is ' ' or '\t')
                pos++;

            if (pos < content.Length && content[pos] == '>')
            {
                pos++;
                if (pos < content.Length && content[pos] == ' ')
                    pos++;
                hasQuote = true;
                continue;
            }

            if (TryMatchListMarker(content, pos, out var afterList))
            {
                pos = afterList;
                hasList = true;
                continue;
            }

            pos = before;
            break;
        }

        while (pos < content.Length && char.IsWhiteSpace(content[pos]))
            pos++;

        var end = content.Length;
        while (end > pos && char.IsWhiteSpace(content[end - 1]))
            end--;

        prefix = content[..pos];
        inner = content[pos..end];
        suffix = content[end..];
        location = hasQuote ? $"Quote · L{lineNumber}"
            : hasList ? $"List · L{lineNumber}"
            : $"L{lineNumber}";
    }

    private static bool TryMatchListMarker(string content, int start, out int afterMarker)
    {
        afterMarker = start;
        var i = start;

        // Unordered list: -, *, + followed by space/tab
        if (i < content.Length && content[i] is '-' or '*' or '+')
        {
            i++;
            if (i < content.Length && content[i] is ' ' or '\t')
            {
                i++;
                // Optional GFM task box: [ ] or [x] or [X] followed by space
                if (i + 3 < content.Length && content[i] == '[' && content[i + 1] is ' ' or 'x' or 'X' && content[i + 2] == ']' && content[i + 3] is ' ' or '\t')
                    i += 4;
                afterMarker = i;
                return true;
            }
            return false;
        }

        // Ordered list: 1-9 digits followed by . or ) and space/tab
        var digits = 0;
        while (i + digits < content.Length && digits < 9 && char.IsAsciiDigit(content[i + digits]))
            digits++;
        if (digits > 0 && i + digits + 1 < content.Length && content[i + digits] is '.' or ')' && content[i + digits + 1] is ' ' or '\t')
        {
            afterMarker = i + digits + 2;
            return true;
        }

        return false;
    }

    private static void AddTextSegment(
        string prefix,
        string innerRaw,
        string suffix,
        string location,
        bool isTableCell,
        MarkdownImportOptions options,
        List<MarkdownSkeletonPart> parts,
        List<ParsedDocumentSegment> segments)
    {
        AddLiteral(parts, prefix);

        string sourceText;
        bool hasTags;
        IReadOnlyList<InlineTagSlot>? slots = null;

        if (options.PreserveInlineTags)
        {
            var tokenized = ParseInlineSlots(innerRaw);
            var built = TextCodecSupport.BuildTaggedSource(innerRaw, tokenized);
            if (built.HasTags && TextCodecSupport.HasValidXmlChars(built.SourceText))
            {
                sourceText = built.SourceText;
                hasTags = true;
                slots = built.Slots;
            }
            else
            {
                sourceText = innerRaw;
                hasTags = false;
            }
        }
        else
        {
            sourceText = innerRaw;
            hasTags = false;
        }

        var seq = segments.Count + 1;
        var ctx = new MarkdownSegmentContext(location, hasTags, slots);
        segments.Add(new ParsedDocumentSegment(sourceText, location, hasTags, JsonSerializer.Serialize(ctx)));
        parts.Add(new MarkdownSkeletonPart(null, seq, isTableCell, innerRaw));

        AddLiteral(parts, suffix);
    }

    private static IReadOnlyList<InlineTagSlot> ParseInlineSlots(string text)
    {
        var slots = new List<InlineTagSlot>();
        var plain = new StringBuilder();
        var i = 0;

        void FlushPlain()
        {
            if (plain.Length == 0)
                return;
            slots.Add(new InlineTagSlot(IsProtected: false, Prefix: string.Empty, Suffix: string.Empty, Raw: plain.ToString()));
            plain.Clear();
        }

        while (i < text.Length)
        {
            // Backslash escape: treat escaped character as indivisible plain characters
            if (text[i] == '\\' && i + 1 < text.Length && IsAsciiPunctuation(text[i + 1]))
            {
                plain.Append(text, i, 2);
                i += 2;
                continue;
            }

            // 1. Inline code span (`...`)
            if (text[i] == '`' && TryReadCodeSpan(text, i, out var codeEnd))
            {
                FlushPlain();
                slots.Add(new InlineTagSlot(IsProtected: true, Prefix: string.Empty, Suffix: string.Empty, Raw: text[i..codeEnd]));
                i = codeEnd;
                continue;
            }

            // 2. Autolink (<https://...> or <mailto:...>) or inline HTML (<tag...>)
            if (text[i] == '<')
            {
                if (TryReadAutolink(text, i, out var autoEnd))
                {
                    FlushPlain();
                    slots.Add(new InlineTagSlot(IsProtected: true, Prefix: string.Empty, Suffix: string.Empty, Raw: text[i..autoEnd]));
                    i = autoEnd;
                    continue;
                }

                if (TryReadInlineHtml(text, i, out var htmlEnd, out var openTag, out var innerHtml, out var closeTag, out var isVoid))
                {
                    if (isVoid)
                    {
                        FlushPlain();
                        slots.Add(new InlineTagSlot(IsProtected: true, Prefix: string.Empty, Suffix: string.Empty, Raw: text[i..htmlEnd]));
                        i = htmlEnd;
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(innerHtml))
                    {
                        FlushPlain();
                        slots.Add(new InlineTagSlot(IsProtected: false, Prefix: openTag, Suffix: closeTag, Raw: innerHtml));
                        i = htmlEnd;
                        continue;
                    }
                }
            }

            // 3. Inline image ![alt](url)
            if (text[i] == '!' && i + 1 < text.Length && text[i + 1] == '[' &&
                TryReadBracketLink(text, i + 1, out var imgLabel, out var imgDestPart, out var imgEnd))
            {
                if (imgLabel.Length > 0 && !ContainsNestedInlineSyntax(imgLabel))
                {
                    FlushPlain();
                    slots.Add(new InlineTagSlot(IsProtected: false, Prefix: "![", Suffix: imgDestPart, Raw: imgLabel));
                    i = imgEnd;
                    continue;
                }

                FlushPlain();
                slots.Add(new InlineTagSlot(IsProtected: true, Prefix: string.Empty, Suffix: string.Empty, Raw: text[i..imgEnd]));
                i = imgEnd;
                continue;
            }

            // 4. Inline link [text](url)
            if (text[i] == '[' && TryReadBracketLink(text, i, out var linkLabel, out var linkDestPart, out var linkEnd))
            {
                if (linkLabel.Length > 0 && !ContainsNestedInlineSyntax(linkLabel))
                {
                    FlushPlain();
                    slots.Add(new InlineTagSlot(IsProtected: false, Prefix: "[", Suffix: linkDestPart, Raw: linkLabel));
                    i = linkEnd;
                    continue;
                }
            }

            // 5. Emphasis / Strikethrough (**, __, ~~, *, _)
            if (TryReadEmphasis(text, i, out var marker, out var emphInner, out var emphEnd))
            {
                if (TryReadSingleWrapperBody(emphInner, out var innerPrefix, out var innerSuffix, out var coreText))
                {
                    FlushPlain();
                    slots.Add(new InlineTagSlot(IsProtected: false, Prefix: marker + innerPrefix, Suffix: innerSuffix + marker, Raw: coreText));
                    i = emphEnd;
                    continue;
                }

                if (!ContainsNestedInlineSyntax(emphInner))
                {
                    FlushPlain();
                    slots.Add(new InlineTagSlot(IsProtected: false, Prefix: marker, Suffix: marker, Raw: emphInner));
                    i = emphEnd;
                    continue;
                }
            }

            plain.Append(text[i]);
            i++;
        }

        FlushPlain();
        return slots;
    }

    private static bool TryReadSingleWrapperBody(string body, out string prefix, out string suffix, out string coreText)
    {
        prefix = string.Empty;
        suffix = string.Empty;
        coreText = string.Empty;

        if (body.Length >= 4 && body[0] == '[' && TryReadBracketLink(body, 0, out var label, out var destPart, out var end) &&
            end == body.Length && label.Length > 0 && !ContainsNestedInlineSyntax(label))
        {
            prefix = "[";
            suffix = destPart;
            coreText = label;
            return true;
        }

        return false;
    }

    private static bool ContainsNestedInlineSyntax(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '\\' && i + 1 < text.Length)
            {
                i++;
                continue;
            }
            if (ch is '`' or '<' or '[')
                return true;
            if (ch is '*' or '~')
                return true;
            if (ch == '_' && IsWordBoundaryUnderscore(text, i))
                return true;
        }
        return false;
    }

    private static bool TryReadCodeSpan(string text, int start, out int end)
    {
        end = -1;
        var tickCount = 0;
        while (start + tickCount < text.Length && text[start + tickCount] == '`')
            tickCount++;
        if (tickCount == 0)
            return false;

        var i = start + tickCount;
        while (i < text.Length)
        {
            if (text[i] == '`')
            {
                var run = 0;
                while (i + run < text.Length && text[i + run] == '`')
                    run++;
                if (run == tickCount)
                {
                    if (i > start + tickCount)
                    {
                        end = i + run;
                        return true;
                    }
                }
                i += run;
                continue;
            }
            i++;
        }

        return false;
    }

    private static bool TryReadAutolink(string text, int start, out int end)
    {
        end = -1;
        var close = text.IndexOf('>', start + 1);
        if (close <= start + 1)
            return false;

        var inner = text[(start + 1)..close];
        if (inner.IndexOfAny([' ', '\t', '<']) >= 0)
            return false;

        if (inner.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || inner.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || inner.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            end = close + 1;
            return true;
        }

        return false;
    }

    private static bool TryReadInlineHtml(
        string text,
        int start,
        out int end,
        out string openTag,
        out string innerHtml,
        out string closeTag,
        out bool isVoid)
    {
        end = -1;
        openTag = string.Empty;
        innerHtml = string.Empty;
        closeTag = string.Empty;
        isVoid = false;

        if (start + 2 >= text.Length || text[start + 1] == '/')
            return false;

        var closeAngle = FindTagCloseAngle(text, start + 1);
        if (closeAngle < 0)
            return false;

        var rawTag = text[start..(closeAngle + 1)];
        var nameEnd = start + 1;
        while (nameEnd < closeAngle && char.IsAsciiLetterOrDigit(text[nameEnd]))
            nameEnd++;
        if (nameEnd == start + 1)
            return false;

        var tagName = text[(start + 1)..nameEnd];
        var selfClosing = text[closeAngle - 1] == '/' || InlineHtmlVoidTags.Contains(tagName);
        if (selfClosing)
        {
            isVoid = true;
            end = closeAngle + 1;
            return true;
        }

        if (!InlineHtmlPairTags.Contains(tagName))
            return false;

        var expectedClose = $"</{tagName}>";
        var closeIdx = text.IndexOf(expectedClose, closeAngle + 1, StringComparison.OrdinalIgnoreCase);
        if (closeIdx < 0)
            return false;

        var inner = text[(closeAngle + 1)..closeIdx];
        if (inner.Contains('<') || inner.Contains('`'))
            return false;

        openTag = rawTag;
        innerHtml = inner;
        closeTag = text[closeIdx..(closeIdx + expectedClose.Length)];
        end = closeIdx + expectedClose.Length;
        return true;
    }

    private static int FindTagCloseAngle(string text, int start)
    {
        char? quote = null;
        for (var i = start; i < text.Length; i++)
        {
            var ch = text[i];
            if (quote is { } q)
            {
                if (ch == q)
                    quote = null;
            }
            else if (ch is '"' or '\'')
            {
                quote = ch;
            }
            else if (ch == '>')
            {
                return i;
            }
            else if (ch == '<')
            {
                return -1;
            }
        }
        return -1;
    }

    private static bool TryReadBracketLink(
        string text,
        int bracketStart,
        out string label,
        out string destinationSuffix,
        out int end)
    {
        label = string.Empty;
        destinationSuffix = string.Empty;
        end = -1;

        var pos = bracketStart + 1;
        var depth = 1;
        while (pos < text.Length && depth > 0)
        {
            if (text[pos] == '\\' && pos + 1 < text.Length)
            {
                pos += 2;
                continue;
            }
            if (text[pos] == '[') depth++;
            else if (text[pos] == ']') depth--;
            pos++;
        }

        if (depth != 0)
            return false;

        var closeBracket = pos - 1;
        if (closeBracket + 1 >= text.Length || text[closeBracket + 1] != '(')
            return false;

        var parenPos = closeBracket + 2;
        var parenDepth = 1;
        while (parenPos < text.Length && parenDepth > 0)
        {
            if (text[parenPos] == '\\' && parenPos + 1 < text.Length)
            {
                parenPos += 2;
                continue;
            }
            if (text[parenPos] == '(') parenDepth++;
            else if (text[parenPos] == ')') parenDepth--;
            parenPos++;
        }

        if (parenDepth != 0)
            return false;

        label = text[(bracketStart + 1)..closeBracket];
        destinationSuffix = text[closeBracket..parenPos];
        end = parenPos;
        return true;
    }

    private static bool TryReadEmphasis(string text, int start, out string marker, out string inner, out int end)
    {
        marker = string.Empty;
        inner = string.Empty;
        end = -1;

        var ch = text[start];
        if (ch is not ('*' or '_' or '~'))
            return false;

        if (ch == '_' && !CanOpenUnderscore(text, start))
            return false;

        string candidate;
        if (start + 1 < text.Length && text[start + 1] == ch)
            candidate = new string(ch, 2);
        else if (ch == '~')
            return false; // single ~ is not GFM strikethrough
        else
            candidate = ch.ToString();

        var bodyStart = start + candidate.Length;
        if (bodyStart >= text.Length || char.IsWhiteSpace(text[bodyStart]))
            return false;

        var pos = bodyStart;
        while (pos <= text.Length - candidate.Length)
        {
            if (text[pos] == '\\' && pos + 1 < text.Length)
            {
                pos += 2;
                continue;
            }
            if (text[pos] == '`' && TryReadCodeSpan(text, pos, out var codeEnd))
            {
                pos = codeEnd;
                continue;
            }

            if (text.AsSpan(pos).StartsWith(candidate.AsSpan(), StringComparison.Ordinal))
            {
                if (pos > bodyStart && !char.IsWhiteSpace(text[pos - 1]))
                {
                    if (ch == '_' && !CanCloseUnderscore(text, pos + candidate.Length - 1))
                    {
                        pos++;
                        continue;
                    }

                    marker = candidate;
                    inner = text[bodyStart..pos];
                    end = pos + candidate.Length;
                    return true;
                }
            }
            pos++;
        }

        return false;
    }

    private static bool IsWordBoundaryUnderscore(string text, int index) =>
        CanOpenUnderscore(text, index) || CanCloseUnderscore(text, index);

    private static bool CanOpenUnderscore(string text, int index)
    {
        var prevIsWord = index > 0 && char.IsLetterOrDigit(text[index - 1]);
        var nextIdx = index + 1;
        while (nextIdx < text.Length && text[nextIdx] == '_')
            nextIdx++;
        var nextIsSpace = nextIdx >= text.Length || char.IsWhiteSpace(text[nextIdx]);
        return !prevIsWord && !nextIsSpace;
    }

    private static bool CanCloseUnderscore(string text, int index)
    {
        var prevIsSpace = index == 0 || char.IsWhiteSpace(text[index - 1]);
        var nextIsWord = index + 1 < text.Length && char.IsLetterOrDigit(text[index + 1]);
        return !prevIsSpace && !nextIsWord;
    }

    private static bool IsAsciiPunctuation(char ch) =>
        ch is (>= '!' and <= '/') or (>= ':' and <= '@') or (>= '[' and <= '`') or (>= '{' and <= '~');

    private static void AddLiteral(List<MarkdownSkeletonPart> parts, string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        if (parts.Count > 0 && parts[^1].Seq is null)
        {
            parts[^1] = parts[^1] with { RawText = parts[^1].RawText + text };
            return;
        }

        parts.Add(new MarkdownSkeletonPart(text, null));
    }

    private static Dictionary<int, MarkdownSegmentContext> DeserializeContexts(IReadOnlyDictionary<int, string?> rawContexts)
    {
        var result = new Dictionary<int, MarkdownSegmentContext>(rawContexts.Count);
        foreach (var (seq, json) in rawContexts)
        {
            if (string.IsNullOrWhiteSpace(json))
                continue;
            var ctx = JsonSerializer.Deserialize<MarkdownSegmentContext>(json);
            if (ctx is not null)
                result[seq] = ctx;
        }
        return result;
    }
}
