using System.Net;
using System.Text;
using System.Text.Json;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Core.Documents;

internal sealed record HtmlTagPart(
    string? RawText,
    int? AttrSeq = null,
    string? OriginalAttrRaw = null);

internal sealed record HtmlTagTemplate(IReadOnlyList<HtmlTagPart> Parts);

internal sealed record HtmlSkeletonNode(
    string? RawText = null,
    int? TagTemplateIndex = null,
    int? SegmentSeq = null,
    string? OriginalRaw = null);

internal sealed record HtmlSkeleton(
    bool HasBom,
    IReadOnlyList<HtmlTagTemplate> TagTemplates,
    IReadOnlyList<HtmlSkeletonNode> Nodes);

internal sealed record HtmlTagSlot(
    bool IsProtected,
    IReadOnlyList<int>? PrefixTagIndices,
    IReadOnlyList<int>? SuffixTagIndices,
    int? RawTagIndex,
    string Prefix,
    string Suffix,
    string? Raw);

internal sealed record HtmlSegmentContext(
    string? Location,
    bool HasTags,
    IReadOnlyList<HtmlTagSlot>? Slots = null);

internal sealed partial class HtmlDocumentCodec : IDocumentCodec
{
    private static readonly HashSet<string> SkipContainerTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "noscript", "svg", "template", "pre"
    };

    private static readonly HashSet<string> VoidHtmlTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"
    };

    private static readonly HashSet<string> InlineFlowTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "abbr", "b", "bdi", "bdo", "big", "cite", "code", "data", "del", "dfn", "em",
        "font", "i", "ins", "kbd", "mark", "q", "rb", "rp", "rt", "rtc", "ruby", "s", "samp",
        "small", "span", "strong", "sub", "sup", "time", "tt", "u", "var"
    };

    private static readonly HashSet<string> InlineVoidTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "br", "wbr", "img"
    };

    private static readonly HashSet<string> MetaTranslatableKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "description", "keywords", "og:title", "og:description", "twitter:title", "twitter:description"
    };

    private sealed record HtmlAttributeSpan(
        string Name,
        int ValueStart,
        int ValueLength,
        char? QuoteChar,
        string DecodedValue);

    private enum LexKind
    {
        Literal,
        Text,
        OpenTag,
        CloseTag,
        VoidTag
    }

    private sealed record LexToken(
        LexKind Kind,
        string Raw,
        string TagName,
        int? TagTemplateIndex);

    public DocumentFormatInfo FormatInfo { get; } =
        new("html", ["html", "htm", "xhtml"], SupportsInlineTags: true, IsTextBased: true);

    public bool RejectsNewlinesInSegmentTarget => false;

    public ParsedDocument Parse(byte[] bytes, string format, ImportDocumentInput input, CancellationToken token)
    {
        var (hasBom, text, preferredEnding) = TextCodecSupport.DecodeUtf8(bytes, "HTML");
        var options = input.HtmlOptions ?? new HtmlImportOptions();

        var tagTemplates = new List<HtmlTagTemplate>();
        var segments = new List<ParsedDocumentSegment>();
        var tokens = Tokenize(text, options, tagTemplates, segments, token);

        var nodes = new List<HtmlSkeletonNode>(tokens.Count);
        var containerStack = new Stack<string>();
        var runTokens = new List<LexToken>();

        void EmitTagToken(LexToken lex)
        {
            if (lex.TagTemplateIndex is int tplIdx)
                nodes.Add(new HtmlSkeletonNode(TagTemplateIndex: tplIdx));
            else
                AddLiteralNode(nodes, lex.Raw);
        }

        void FlushInlineRun()
        {
            if (runTokens.Count == 0)
                return;

            var parentTag = containerStack.Count > 0 ? containerStack.Peek() : "document";

            // Trim leading/trailing pure-whitespace or void-tag boundaries when there is no text at all
            var hasMeaningfulText = runTokens.Any(t =>
                t.Kind == LexKind.Text && HasTranslatableCharacters(WebUtility.HtmlDecode(t.Raw)));

            if (!hasMeaningfulText)
            {
                foreach (var t in runTokens)
                    EmitTagToken(t);
                runTokens.Clear();
                return;
            }

            // Peel leading pure-whitespace text tokens and leading/trailing unmatched inline open/close tags when purely outer whitespace
            var start = 0;
            while (start < runTokens.Count && runTokens[start].Kind == LexKind.Text && string.IsNullOrWhiteSpace(runTokens[start].Raw))
            {
                AddLiteralNode(nodes, runTokens[start].Raw);
                start++;
            }

            var end = runTokens.Count - 1;
            while (end >= start && runTokens[end].Kind == LexKind.Text && string.IsNullOrWhiteSpace(runTokens[end].Raw))
            {
                end--;
            }

            var slice = runTokens.GetRange(start, end - start + 1);
            var originalRaw = string.Concat(slice.Select(t => t.Raw));

            // Build flat <g>/<x> slots from slice
            var htmlSlots = BuildInlineSlots(slice);
            var genericSlots = htmlSlots.Select(s =>
                new InlineTagSlot(s.IsProtected, s.Prefix, s.Suffix, s.Raw)).ToArray();

            var plainDecoded = DecodeAndConcatVisibleText(slice);
            var built = TextCodecSupport.BuildTaggedSource(plainDecoded, genericSlots);

            if (built.HasTags && TextCodecSupport.HasValidXmlChars(built.SourceText))
            {
                var seq = segments.Count + 1;
                var ctx = new HtmlSegmentContext(parentTag, HasTags: true, Slots: htmlSlots);
                segments.Add(new ParsedDocumentSegment(built.SourceText, parentTag, true, JsonSerializer.Serialize(ctx)));
                nodes.Add(new HtmlSkeletonNode(SegmentSeq: seq, OriginalRaw: originalRaw));
            }
            else
            {
                var seq = segments.Count + 1;
                var ctx = new HtmlSegmentContext(parentTag, HasTags: false);
                segments.Add(new ParsedDocumentSegment(plainDecoded, parentTag, false, JsonSerializer.Serialize(ctx)));
                nodes.Add(new HtmlSkeletonNode(SegmentSeq: seq, OriginalRaw: originalRaw));
            }

            for (var k = end + 1; k < runTokens.Count; k++)
                AddLiteralNode(nodes, runTokens[k].Raw);

            runTokens.Clear();
        }

        foreach (var tok in tokens)
        {
            token.ThrowIfCancellationRequested();
            switch (tok.Kind)
            {
                case LexKind.Text:
                    runTokens.Add(tok);
                    break;

                case LexKind.OpenTag when InlineFlowTags.Contains(tok.TagName):
                    runTokens.Add(tok);
                    break;

                case LexKind.CloseTag when InlineFlowTags.Contains(tok.TagName):
                    runTokens.Add(tok);
                    break;

                case LexKind.VoidTag when InlineVoidTags.Contains(tok.TagName):
                    runTokens.Add(tok);
                    break;

                case LexKind.OpenTag:
                    FlushInlineRun();
                    containerStack.Push(tok.TagName.ToLowerInvariant());
                    EmitTagToken(tok);
                    break;

                case LexKind.CloseTag:
                    FlushInlineRun();
                    PopTag(containerStack, tok.TagName);
                    EmitTagToken(tok);
                    break;

                default:
                    FlushInlineRun();
                    EmitTagToken(tok);
                    break;
            }
        }

        FlushInlineRun();

        var skeletonJson = JsonSerializer.Serialize(new HtmlSkeleton(hasBom, tagTemplates, nodes));
        return new ParsedDocument(preferredEnding, skeletonJson, null, segments);
    }

    public ExportDocumentPreflightResult Preflight(DocumentExportContext context, CancellationToken token)
    {
        var contexts = DeserializeContexts(context.SegmentContexts);
        return TextCodecSupport.PreflightSlots(
            context.Segments,
            seq => contexts.TryGetValue(seq, out var ctx) && ctx.Slots is { Count: > 0 } slots
                ? slots.Select(s => new InlineTagSlot(s.IsProtected, s.Prefix, s.Suffix, s.Raw)).ToArray()
                : null,
            token);
    }

    public byte[] Export(DocumentExportContext context, CancellationToken token)
    {
        var skeleton = JsonSerializer.Deserialize<HtmlSkeleton>(context.SkeletonJson)
            ?? throw new CommandException("invalid_document", "The HTML document skeleton is missing or invalid.");
        var bySeq = context.Segments.ToDictionary(segment => segment.Seq);
        var contexts = DeserializeContexts(context.SegmentContexts);

        var output = new StringBuilder();
        foreach (var node in skeleton.Nodes)
        {
            token.ThrowIfCancellationRequested();

            if (node.TagTemplateIndex is int tplIdx)
            {
                AppendTagTemplate(output, skeleton.TagTemplates[tplIdx], bySeq, isAttributeContext: true);
                continue;
            }

            if (node.SegmentSeq is int seq)
            {
                var segment = bySeq[seq];
                if (segment.TargetText.Length == 0)
                {
                    output.Append(node.OriginalRaw ?? segment.SourceText);
                    continue;
                }

                if (segment.HasTags && contexts.TryGetValue(seq, out var ctx) && ctx.Slots is { Count: > 0 } slots)
                {
                    var genericSlots = slots.Select(s => new InlineTagSlot(s.IsProtected, s.Prefix, s.Suffix, s.Raw)).ToArray();
                    if (TextCodecSupport.TryMatchSlots(segment.TargetText, genericSlots, out var runs))
                    {
                        for (var i = 0; i < slots.Count; i++)
                        {
                            var slot = slots[i];
                            if (slot.IsProtected)
                            {
                                if (slot.RawTagIndex is int rawTpl)
                                    AppendTagTemplate(output, skeleton.TagTemplates[rawTpl], bySeq, isAttributeContext: true);
                                else
                                    output.Append(slot.Raw);
                                continue;
                            }

                            var run = runs[i] ?? string.Empty;
                            if (run.Length == 0 && (slot.Prefix.Length > 0 || slot.Suffix.Length > 0))
                                continue;

                            AppendTagSequence(output, slot.PrefixTagIndices, slot.Prefix, skeleton.TagTemplates, bySeq);
                            output.Append(EncodeHtmlText(run));
                            AppendTagSequence(output, slot.SuffixTagIndices, slot.Suffix, skeleton.TagTemplates, bySeq);
                        }
                    }
                    else
                    {
                        output.Append(EncodeHtmlText(TextCodecSupport.SanitizeVisiblePlain(segment.TargetText)));
                    }
                }
                else
                {
                    output.Append(EncodeHtmlText(segment.TargetText));
                }

                continue;
            }

            output.Append(node.RawText);
        }

        return TextCodecSupport.EncodeUtf8(output.ToString(), skeleton.HasBom);
    }

    private static void AppendTagSequence(
        StringBuilder output,
        IReadOnlyList<int>? tagIndices,
        string fallbackRaw,
        IReadOnlyList<HtmlTagTemplate> templates,
        IReadOnlyDictionary<int, SegmentDto> bySeq)
    {
        if (tagIndices is not { Count: > 0 })
        {
            output.Append(fallbackRaw);
            return;
        }

        foreach (var idx in tagIndices)
        {
            if (idx >= 0 && idx < templates.Count)
                AppendTagTemplate(output, templates[idx], bySeq, isAttributeContext: true);
        }
    }

    private static void AppendTagTemplate(
        StringBuilder output,
        HtmlTagTemplate template,
        IReadOnlyDictionary<int, SegmentDto> bySeq,
        bool isAttributeContext)
    {
        foreach (var part in template.Parts)
        {
            if (part.AttrSeq is not int attrSeq)
            {
                output.Append(part.RawText);
                continue;
            }

            var seg = bySeq[attrSeq];
            if (seg.TargetText.Length == 0)
            {
                output.Append(part.OriginalAttrRaw);
            }
            else
            {
                output.Append(isAttributeContext ? EncodeHtmlAttributeValue(seg.TargetText) : EncodeHtmlText(seg.TargetText));
            }
        }
    }

    private static List<LexToken> Tokenize(
        string text,
        HtmlImportOptions options,
        List<HtmlTagTemplate> tagTemplates,
        List<ParsedDocumentSegment> segments,
        CancellationToken token)
    {
        var result = new List<LexToken>();
        var pos = 0;

        while (pos < text.Length)
        {
            token.ThrowIfCancellationRequested();
            if (text[pos] != '<')
            {
                var nextLt = text.IndexOf('<', pos);
                if (nextLt < 0)
                {
                    result.Add(new LexToken(LexKind.Text, text[pos..], string.Empty, null));
                    break;
                }

                result.Add(new LexToken(LexKind.Text, text[pos..nextLt], string.Empty, null));
                pos = nextLt;
                continue;
            }

            // Comment <!-- ... -->
            if (text.AsSpan(pos).StartsWith("<!--", StringComparison.Ordinal))
            {
                var closeIdx = text.IndexOf("-->", pos + 4, StringComparison.Ordinal);
                var end = closeIdx < 0 ? text.Length : closeIdx + 3;
                result.Add(new LexToken(LexKind.Literal, text[pos..end], string.Empty, null));
                pos = end;
                continue;
            }

            // CDATA <![CDATA[ ... ]]>
            if (text.AsSpan(pos).StartsWith("<![CDATA[", StringComparison.OrdinalIgnoreCase))
            {
                var closeIdx = text.IndexOf("]]>", pos + 9, StringComparison.Ordinal);
                var end = closeIdx < 0 ? text.Length : closeIdx + 3;
                result.Add(new LexToken(LexKind.Literal, text[pos..end], string.Empty, null));
                pos = end;
                continue;
            }

            // Doctype / declaration <! ... > or processing instruction <? ... ?>
            if (pos + 1 < text.Length && text[pos + 1] is '!' or '?')
            {
                var closeGt = FindTagEnd(text, pos + 2);
                var end = closeGt < 0 ? text.Length : closeGt + 1;
                result.Add(new LexToken(LexKind.Literal, text[pos..end], string.Empty, null));
                pos = end;
                continue;
            }

            // Stray '<' not starting a valid tag name or '</'
            if (pos + 1 >= text.Length || (!char.IsAsciiLetter(text[pos + 1]) && text[pos + 1] != '/'))
            {
                result.Add(new LexToken(LexKind.Text, "<", string.Empty, null));
                pos++;
                continue;
            }

            // Closing tag </tag>
            if (text[pos + 1] == '/')
            {
                var closeGt = FindTagEnd(text, pos + 2);
                if (closeGt < 0)
                {
                    result.Add(new LexToken(LexKind.Text, text[pos..], string.Empty, null));
                    break;
                }

                var rawClose = text[pos..(closeGt + 1)];
                var nameEnd = pos + 2;
                while (nameEnd < closeGt && IsTagNameChar(text[nameEnd]))
                    nameEnd++;
                var tagName = text[(pos + 2)..nameEnd];
                if (tagName.Length == 0)
                {
                    result.Add(new LexToken(LexKind.Text, rawClose, string.Empty, null));
                }
                else
                {
                    result.Add(new LexToken(LexKind.CloseTag, rawClose, tagName, null));
                }

                pos = closeGt + 1;
                continue;
            }

            // Opening or void tag <tag ...>
            var openCloseGt = FindTagEnd(text, pos + 1);
            if (openCloseGt < 0)
            {
                result.Add(new LexToken(LexKind.Text, text[pos..], string.Empty, null));
                break;
            }

            var rawTag = text[pos..(openCloseGt + 1)];
            var openNameEnd = pos + 1;
            while (openNameEnd < openCloseGt && IsTagNameChar(text[openNameEnd]))
                openNameEnd++;
            var openTagName = text[(pos + 1)..openNameEnd];

            if (openTagName.Length == 0)
            {
                result.Add(new LexToken(LexKind.Text, rawTag, string.Empty, null));
                pos = openCloseGt + 1;
                continue;
            }

            // Skip-container element (<script>, <style>, <noscript>, <svg>, <template>, <pre>)
            if (SkipContainerTags.Contains(openTagName) && !IsSelfClosingTag(rawTag))
            {
                var skipEnd = FindMatchingSkipContainerEnd(text, openCloseGt + 1, openTagName);
                result.Add(new LexToken(LexKind.Literal, text[pos..skipEnd], openTagName, null));
                pos = skipEnd;
                continue;
            }

            var isVoid = IsSelfClosingTag(rawTag) || VoidHtmlTags.Contains(openTagName);
            int? templateIdx = null;
            if (options.ExtractTranslatableAttributes)
                templateIdx = ExtractTagTemplateIfTranslatable(rawTag, openTagName, tagTemplates, segments);

            result.Add(new LexToken(
                isVoid ? LexKind.VoidTag : LexKind.OpenTag,
                rawTag,
                openTagName,
                templateIdx));

            pos = openCloseGt + 1;
        }

        return result;
    }

    private static int FindMatchingSkipContainerEnd(string text, int startAfterOpenTag, string tagName)
    {
        var depth = 1;
        var pos = startAfterOpenTag;
        var isRawTextContainer = tagName.Equals("script", StringComparison.OrdinalIgnoreCase)
            || tagName.Equals("style", StringComparison.OrdinalIgnoreCase);

        while (pos < text.Length)
        {
            var lt = text.IndexOf('<', pos);
            if (lt < 0)
                return text.Length;

            if (!isRawTextContainer && text.AsSpan(lt).StartsWith($"<{tagName}", StringComparison.OrdinalIgnoreCase))
            {
                var afterName = lt + 1 + tagName.Length;
                if (afterName < text.Length && (char.IsWhiteSpace(text[afterName]) || text[afterName] is '>' or '/'))
                {
                    var gt = FindTagEnd(text, afterName);
                    if (gt >= 0 && !IsSelfClosingTag(text[lt..(gt + 1)]))
                    {
                        depth++;
                        pos = gt + 1;
                        continue;
                    }
                }
            }

            if (text.AsSpan(lt).StartsWith($"</{tagName}", StringComparison.OrdinalIgnoreCase))
            {
                var afterName = lt + 2 + tagName.Length;
                if (afterName < text.Length && (char.IsWhiteSpace(text[afterName]) || text[afterName] == '>'))
                {
                    var gt = FindTagEnd(text, afterName);
                    if (gt >= 0)
                    {
                        depth--;
                        if (depth == 0)
                            return gt + 1;
                        pos = gt + 1;
                        continue;
                    }
                }
            }

            pos = lt + 1;
        }

        return text.Length;
    }

    private static int? ExtractTagTemplateIfTranslatable(
        string rawTag,
        string tagName,
        List<HtmlTagTemplate> tagTemplates,
        List<ParsedDocumentSegment> segments)
    {
        var attrs = ParseAttributes(rawTag, tagName.Length + 1);
        if (attrs.Count == 0)
            return null;

        var metaKey = tagName.Equals("meta", StringComparison.OrdinalIgnoreCase)
            ? attrs.FirstOrDefault(a => a.Name.Equals("name", StringComparison.OrdinalIgnoreCase)
                || a.Name.Equals("property", StringComparison.OrdinalIgnoreCase))?.DecodedValue
            : null;

        var candidateAttrs = new List<HtmlAttributeSpan>();
        foreach (var attr in attrs)
        {
            if (IsTranslatableAttribute(tagName, attr.Name, metaKey)
                && HasTranslatableCharacters(attr.DecodedValue))
            {
                candidateAttrs.Add(attr);
            }
        }

        if (candidateAttrs.Count == 0)
            return null;

        var parts = new List<HtmlTagPart>();
        var cursor = 0;
        foreach (var attr in candidateAttrs)
        {
            if (attr.ValueStart > cursor)
                parts.Add(new HtmlTagPart(rawTag[cursor..attr.ValueStart]));

            var seq = segments.Count + 1;
            var location = $"{tagName.ToLowerInvariant()}@{attr.Name.ToLowerInvariant()}";
            var ctx = new HtmlSegmentContext(location, HasTags: false);
            segments.Add(new ParsedDocumentSegment(attr.DecodedValue, location, false, JsonSerializer.Serialize(ctx)));

            var origAttrRaw = rawTag.Substring(attr.ValueStart, attr.ValueLength);
            parts.Add(new HtmlTagPart(null, AttrSeq: seq, OriginalAttrRaw: origAttrRaw));
            cursor = attr.ValueStart + attr.ValueLength;
        }

        if (cursor < rawTag.Length)
            parts.Add(new HtmlTagPart(rawTag[cursor..]));

        tagTemplates.Add(new HtmlTagTemplate(parts));
        return tagTemplates.Count - 1;
    }

    private static bool IsTranslatableAttribute(string tagName, string attrName, string? metaKey)
    {
        if (attrName.Equals("title", StringComparison.OrdinalIgnoreCase)
            || attrName.Equals("aria-label", StringComparison.OrdinalIgnoreCase))
            return true;

        if (attrName.Equals("alt", StringComparison.OrdinalIgnoreCase)
            && (tagName.Equals("img", StringComparison.OrdinalIgnoreCase)
                || tagName.Equals("area", StringComparison.OrdinalIgnoreCase)
                || tagName.Equals("input", StringComparison.OrdinalIgnoreCase)))
            return true;

        if (attrName.Equals("placeholder", StringComparison.OrdinalIgnoreCase)
            && (tagName.Equals("input", StringComparison.OrdinalIgnoreCase)
                || tagName.Equals("textarea", StringComparison.OrdinalIgnoreCase)))
            return true;

        if (attrName.Equals("content", StringComparison.OrdinalIgnoreCase)
            && tagName.Equals("meta", StringComparison.OrdinalIgnoreCase)
            && metaKey is not null
            && MetaTranslatableKeys.Contains(metaKey.Trim()))
            return true;

        return false;
    }

    private static List<HtmlAttributeSpan> ParseAttributes(string rawTag, int startAfterName)
    {
        var list = new List<HtmlAttributeSpan>();
        var len = rawTag.Length;
        var pos = startAfterName;

        while (pos < len)
        {
            while (pos < len && char.IsWhiteSpace(rawTag[pos]))
                pos++;

            if (pos >= len || rawTag[pos] is '>' or '/')
                break;

            var nameStart = pos;
            while (pos < len && !char.IsWhiteSpace(rawTag[pos]) && rawTag[pos] is not ('=' or '>' or '/'))
                pos++;
            if (pos == nameStart)
            {
                pos++;
                continue;
            }

            var name = rawTag[nameStart..pos];
            while (pos < len && char.IsWhiteSpace(rawTag[pos]))
                pos++;

            if (pos >= len || rawTag[pos] != '=')
                continue;

            pos++; // skip '='
            while (pos < len && char.IsWhiteSpace(rawTag[pos]))
                pos++;
            if (pos >= len || rawTag[pos] == '>')
                break;

            if (rawTag[pos] is '"' or '\'')
            {
                var quote = rawTag[pos];
                var valStart = pos + 1;
                var valEnd = rawTag.IndexOf(quote, valStart);
                if (valEnd < 0)
                    break;

                var valLen = valEnd - valStart;
                var decoded = WebUtility.HtmlDecode(rawTag.Substring(valStart, valLen));
                list.Add(new HtmlAttributeSpan(name, valStart, valLen, quote, decoded));
                pos = valEnd + 1;
            }
            else
            {
                // Unquoted attribute value (skip translating safely unless simple, still record span)
                var valStart = pos;
                while (pos < len && !char.IsWhiteSpace(rawTag[pos]) && rawTag[pos] != '>')
                    pos++;
                var valLen = pos - valStart;
                var decoded = WebUtility.HtmlDecode(rawTag.Substring(valStart, valLen));
                list.Add(new HtmlAttributeSpan(name, valStart, valLen, null, decoded));
            }
        }

        return list;
    }

    private static List<HtmlTagSlot> BuildInlineSlots(IReadOnlyList<LexToken> slice)
    {
        var slots = new List<HtmlTagSlot>();
        var idx = 0;

        while (idx < slice.Count)
        {
            var cur = slice[idx];
            if (cur.Kind == LexKind.Text)
            {
                slots.Add(new HtmlTagSlot(
                    IsProtected: false,
                    PrefixTagIndices: null,
                    SuffixTagIndices: null,
                    RawTagIndex: null,
                    Prefix: string.Empty,
                    Suffix: string.Empty,
                    Raw: WebUtility.HtmlDecode(cur.Raw)));
                idx++;
                continue;
            }

            if (cur.Kind == LexKind.VoidTag)
            {
                slots.Add(new HtmlTagSlot(
                    IsProtected: true,
                    PrefixTagIndices: null,
                    SuffixTagIndices: null,
                    RawTagIndex: cur.TagTemplateIndex,
                    Prefix: string.Empty,
                    Suffix: string.Empty,
                    Raw: cur.Raw));
                idx++;
                continue;
            }

            // Try to match cleanly paired wrapper chain <inline1><inline2>plain text</inline2></inline1>
            if (cur.Kind == LexKind.OpenTag && TryMatchInlineWrapperChain(slice, idx, out var slot, out var nextIdx))
            {
                slots.Add(slot);
                idx = nextIdx;
                continue;
            }

            // Unmatched or branching open/close inline tag -> protected <x/> placeholder
            slots.Add(new HtmlTagSlot(
                IsProtected: true,
                PrefixTagIndices: null,
                SuffixTagIndices: null,
                RawTagIndex: cur.TagTemplateIndex,
                Prefix: string.Empty,
                Suffix: string.Empty,
                Raw: cur.Raw));
            idx++;
        }

        return slots;
    }

    private static bool TryMatchInlineWrapperChain(
        IReadOnlyList<LexToken> slice,
        int start,
        out HtmlTagSlot slot,
        out int nextIndex)
    {
        slot = default!;
        nextIndex = start;

        var openChain = new List<LexToken>();
        var cursor = start;
        while (cursor < slice.Count && slice[cursor].Kind == LexKind.OpenTag)
        {
            openChain.Add(slice[cursor]);
            cursor++;
        }

        if (cursor >= slice.Count || slice[cursor].Kind != LexKind.Text)
            return false;

        var textTok = slice[cursor++];
        for (var k = openChain.Count - 1; k >= 0; k--)
        {
            if (cursor >= slice.Count
                || slice[cursor].Kind != LexKind.CloseTag
                || !string.Equals(slice[cursor].TagName, openChain[k].TagName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            cursor++;
        }

        var prefixIndices = openChain.Any(t => t.TagTemplateIndex.HasValue)
            ? openChain.Select(t => t.TagTemplateIndex ?? -1).ToArray()
            : null;

        // Note: when prefixIndices has mixed non-attribute tags alongside attribute tags, store raw literals in templates OR fall back:
        // Actually any tag in openChain without TagTemplateIndex only needs literal Raw if TagTemplateIndex is null;
        // Let's handle mixed openChain cleanly by only using TagTemplateIndex when all tags are uniform OR only storing Raw + Template if needed.
        // Simpler: if ANY tag in openChain has a TagTemplateIndex, store -1 sentinel? Wait: AppendTagSequence skipped <0!
        // Fix: don't skip non-templated open tags if another open tag in openChain had a template!
        // Instead, only match multi-tag chain with templates if <=1 open tag OR check below:
        if (prefixIndices is not null && openChain.Any(t => !t.TagTemplateIndex.HasValue))
            return false;

        var prefix = string.Concat(openChain.Select(t => t.Raw));
        var suffix = string.Concat(slice.Skip(start + openChain.Count + 1).Take(openChain.Count).Select(t => t.Raw));

        slot = new HtmlTagSlot(
            IsProtected: false,
            PrefixTagIndices: prefixIndices,
            SuffixTagIndices: null,
            RawTagIndex: null,
            Prefix: prefix,
            Suffix: suffix,
            Raw: WebUtility.HtmlDecode(textTok.Raw));
        nextIndex = cursor;
        return true;
    }

    private static string DecodeAndConcatVisibleText(IReadOnlyList<LexToken> slice)
    {
        var sb = new StringBuilder();
        foreach (var tok in slice)
        {
            if (tok.Kind == LexKind.Text)
                sb.Append(WebUtility.HtmlDecode(tok.Raw));
        }
        return sb.ToString();
    }

    private static bool HasTranslatableCharacters(string decoded)
    {
        foreach (var ch in decoded)
        {
            if (char.IsLetterOrDigit(ch))
                return true;
        }
        return false;
    }

    private static string EncodeHtmlText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            sb.Append(ch switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                _ => ch.ToString()
            });
        }
        return sb.ToString();
    }

    private static string EncodeHtmlAttributeValue(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            sb.Append(ch switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                '\'' => "&#39;",
                _ => ch.ToString()
            });
        }
        return sb.ToString();
    }

    private static int FindTagEnd(string text, int start)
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
        }
        return -1;
    }

    private static bool IsSelfClosingTag(string rawTag) =>
        rawTag.Length >= 2 && rawTag[^2] == '/';

    private static bool IsTagNameChar(char ch) =>
        char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or ':';

    private static void PopTag(Stack<string> stack, string tagName)
    {
        if (stack.Count == 0)
            return;

        if (!stack.Contains(tagName, StringComparer.OrdinalIgnoreCase))
            return;

        while (stack.Count > 0)
        {
            var top = stack.Pop();
            if (string.Equals(top, tagName, StringComparison.OrdinalIgnoreCase))
                break;
        }
    }

    private static void AddLiteralNode(List<HtmlSkeletonNode> nodes, string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        if (nodes.Count > 0
            && nodes[^1].RawText is { } prev
            && nodes[^1].SegmentSeq is null
            && nodes[^1].TagTemplateIndex is null)
        {
            nodes[^1] = nodes[^1] with { RawText = prev + text };
            return;
        }

        nodes.Add(new HtmlSkeletonNode(RawText: text));
    }

    private static Dictionary<int, HtmlSegmentContext> DeserializeContexts(IReadOnlyDictionary<int, string?> rawContexts)
    {
        var result = new Dictionary<int, HtmlSegmentContext>(rawContexts.Count);
        foreach (var (seq, json) in rawContexts)
        {
            if (string.IsNullOrWhiteSpace(json))
                continue;
            var ctx = JsonSerializer.Deserialize<HtmlSegmentContext>(json);
            if (ctx is not null)
                result[seq] = ctx;
        }
        return result;
    }
}
