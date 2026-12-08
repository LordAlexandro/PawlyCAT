using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PawlyCAT.Core.Documents;

public enum HiddenEditConflictReason
{
    None = 0,
    EmptyMultiTagSegment = 1,
    MalformedExistingTarget = 2,
    CrossesTagBoundary = 3,
    ProtectedElementBoundary = 4
}

public sealed record HiddenEditMapResult(
    bool IsSuccess,
    string? MappedTargetText,
    HiddenEditConflictReason ConflictReason);

public sealed record OfficeTagToken(
    bool IsTextRun,
    int Id,
    string Text);

public static partial class OfficeInlineTagMapper
{
    [GeneratedRegex("<g id=\"[0-9]+\">|</g>|<x id=\"[0-9]+\"/>", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex InlineTagRegex();

    [GeneratedRegex("</?(?:g|x)\\b[^>]*>", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex LooseTagStripRegex();

    public static bool ContainsInlineTags(string? text) =>
        !string.IsNullOrEmpty(text) && InlineTagRegex().IsMatch(text);

    public static bool TryParseTokens(string? rawText, out List<OfficeTagToken> tokens)
    {
        tokens = [];
        if (string.IsNullOrEmpty(rawText))
            return false;

        try
        {
            using var reader = XmlReader.Create(
                new StringReader("<root>" + rawText + "</root>"),
                new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                });
            var root = XElement.Load(reader, LoadOptions.PreserveWhitespace);
            var elements = root.Elements().ToArray();
            if (elements.Length == 0)
                return false;

            if (root.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
                return false;

            for (var i = 0; i < elements.Length; i++)
            {
                var el = elements[i];
                var expectedId = (i + 1).ToString();
                if ((string?)el.Attribute("id") != expectedId || el.Attributes().Count() != 1 || el.HasElements)
                {
                    tokens.Clear();
                    return false;
                }

                if (el.Name == "g")
                {
                    tokens.Add(new OfficeTagToken(IsTextRun: true, Id: i + 1, Text: el.Value));
                }
                else if (el.Name == "x" && el.Value.Length == 0)
                {
                    tokens.Add(new OfficeTagToken(IsTextRun: false, Id: i + 1, Text: string.Empty));
                }
                else
                {
                    tokens.Clear();
                    return false;
                }
            }

            return true;
        }
        catch (XmlException)
        {
            tokens.Clear();
            return false;
        }
    }

    public static bool HasMatchingSchema(IReadOnlyList<OfficeTagToken> schema, IReadOnlyList<OfficeTagToken> candidate)
    {
        if (schema.Count != candidate.Count)
            return false;

        for (var i = 0; i < schema.Count; i++)
        {
            if (schema[i].IsTextRun != candidate[i].IsTextRun || schema[i].Id != candidate[i].Id)
                return false;
        }

        return true;
    }

    public static string SerializeTokens(IReadOnlyList<OfficeTagToken> tokens)
    {
        var result = new StringBuilder();
        using var writer = XmlWriter.Create(result, new XmlWriterSettings
        {
            ConformanceLevel = ConformanceLevel.Fragment,
            NewLineHandling = NewLineHandling.Entitize
        });

        foreach (var token in tokens)
        {
            if (token.IsTextRun)
            {
                new XElement("g", new XAttribute("id", token.Id), token.Text).WriteTo(writer);
            }
            else
            {
                writer.WriteRaw($"<x id=\"{token.Id}\"/>");
            }
        }

        writer.Flush();
        return result.ToString();
    }

    public static string GetVisibleText(string? rawText)
    {
        if (string.IsNullOrEmpty(rawText))
            return string.Empty;

        if (TryParseTokens(rawText, out var tokens))
        {
            var sb = new StringBuilder();
            foreach (var token in tokens)
            {
                if (token.IsTextRun)
                    sb.Append(token.Text);
            }

            return sb.ToString();
        }

        if (!ContainsInlineTags(rawText))
            return rawText;

        return DecodePredefinedEntities(LooseTagStripRegex().Replace(rawText, string.Empty));
    }

    public static HiddenEditMapResult TryMapHiddenEditToTaggedTarget(
        string? sourceText,
        string? currentTargetText,
        string? newVisibleText,
        bool allowCrossRunCollapseWhenNoInteriorProtectedX = false)
    {
        var normalizedNew = newVisibleText ?? string.Empty;
        var source = sourceText ?? string.Empty;
        var current = currentTargetText ?? string.Empty;

        // If source has no inline tags and current target has no inline tags, direct 1:1 edit.
        if (!TryParseTokens(source, out var sourceTokens))
        {
            if (ContainsInlineTags(source) || ContainsInlineTags(current))
                return new HiddenEditMapResult(false, null, HiddenEditConflictReason.MalformedExistingTarget);

            return new HiddenEditMapResult(true, normalizedNew, HiddenEditConflictReason.None);
        }

        // Clearing translation completely is always safe and reversible (empty target = untranslated).
        if (normalizedNew.Length == 0)
            return new HiddenEditMapResult(true, string.Empty, HiddenEditConflictReason.None);

        var textRunIndices = new List<int>();
        for (var i = 0; i < sourceTokens.Count; i++)
        {
            if (sourceTokens[i].IsTextRun)
                textRunIndices.Add(i);
        }

        if (textRunIndices.Count == 0)
            return new HiddenEditMapResult(false, null, HiddenEditConflictReason.EmptyMultiTagSegment);

        // Leading <x> before the first <g> and trailing <x> after the last <g> are boundary markers;
        // only <x> strictly between text runs creates an interior break whose placement cannot be inferred.
        var firstTextIdx = textRunIndices[0];
        var lastTextIdx = textRunIndices[^1];
        var hasInteriorProtectedX = false;
        for (var i = firstTextIdx + 1; i < lastTextIdx; i++)
        {
            if (!sourceTokens[i].IsTextRun)
            {
                hasInteriorProtectedX = true;
                break;
            }
        }

        // Single <g> token (with optional leading/trailing <x> protected tokens): 100% unambiguous reversible mapping.
        if (textRunIndices.Count == 1)
        {
            return new HiddenEditMapResult(
                true,
                MapToSingleTextRun(sourceTokens, firstTextIdx, normalizedNew),
                HiddenEditConflictReason.None);
        }

        // Empty or plain-text target for a multi-<g> tagged segment:
        // If there is no interior <x>, place the visible text in the first <g> run while preserving leading/trailing <x>
        // and keeping empty remaining <g> runs so the full Office tag schema remains valid.
        if (current.Length == 0 || !ContainsInlineTags(current))
        {
            if (!hasInteriorProtectedX)
            {
                return new HiddenEditMapResult(
                    true,
                    MapToSingleTextRun(sourceTokens, firstTextIdx, normalizedNew),
                    HiddenEditConflictReason.None);
            }

            return new HiddenEditMapResult(false, null, HiddenEditConflictReason.EmptyMultiTagSegment);
        }

        // Target already contains inline tags — validate schema before applying edit.
        if (!TryParseTokens(current, out var currentTokens) || !HasMatchingSchema(sourceTokens, currentTokens))
            return new HiddenEditMapResult(false, null, HiddenEditConflictReason.MalformedExistingTarget);

        var nonEmptyGIndices = new List<int>();
        for (var i = 0; i < currentTokens.Count; i++)
        {
            if (currentTokens[i].IsTextRun && currentTokens[i].Text.Length > 0)
                nonEmptyGIndices.Add(i);
        }

        // When no interior <x> exists and at most one <g> currently holds text, keep updating that single active <g>
        // run rather than triggering false cross-boundary conflicts against adjacent empty <g> runs.
        if (!hasInteriorProtectedX && nonEmptyGIndices.Count <= 1)
        {
            var activeRun = nonEmptyGIndices.Count == 1 ? nonEmptyGIndices[0] : firstTextIdx;
            return new HiddenEditMapResult(
                true,
                MapToSingleTextRun(currentTokens, activeRun, normalizedNew),
                HiddenEditConflictReason.None);
        }

        // Compute visible spans of each <g> token and visible positions of each <x> protected token.
        var oldVisibleSb = new StringBuilder();
        var gSpans = new List<(int TokenIndex, int Start, int End)>();
        var xPositions = new HashSet<int>();

        for (var i = 0; i < currentTokens.Count; i++)
        {
            var token = currentTokens[i];
            if (token.IsTextRun)
            {
                var start = oldVisibleSb.Length;
                oldVisibleSb.Append(token.Text);
                gSpans.Add((i, start, oldVisibleSb.Length));
            }
            else
            {
                xPositions.Add(oldVisibleSb.Length);
            }
        }

        var oldVisible = oldVisibleSb.ToString();
        if (string.Equals(oldVisible, normalizedNew, StringComparison.Ordinal))
            return new HiddenEditMapResult(true, current, HiddenEditConflictReason.None);

        // Minimal single-span diff between oldVisible and normalizedNew.
        var prefix = 0;
        var minLen = Math.Min(oldVisible.Length, normalizedNew.Length);
        while (prefix < minLen && oldVisible[prefix] == normalizedNew[prefix])
            prefix++;

        var suffix = 0;
        while (suffix < (minLen - prefix) &&
               oldVisible[oldVisible.Length - 1 - suffix] == normalizedNew[normalizedNew.Length - 1 - suffix])
        {
            suffix++;
        }

        var editStart = prefix;
        var editEnd = oldVisible.Length - suffix;
        var replacement = normalizedNew.Substring(prefix, normalizedNew.Length - prefix - suffix);

        // Pure insertion
        if (editStart == editEnd)
        {
            // Never silently guess before vs. after a protected <x> element.
            if (xPositions.Contains(editStart))
                return new HiddenEditMapResult(false, null, HiddenEditConflictReason.ProtectedElementBoundary);

            var matchingSpans = new List<(int TokenIndex, int Start, int End)>();
            foreach (var span in gSpans)
            {
                if (editStart >= span.Start && editStart <= span.End)
                    matchingSpans.Add(span);
            }

            if (matchingSpans.Count > 1)
            {
                var nonEmptyMatching = matchingSpans.Where(s => s.End > s.Start).ToList();
                if (nonEmptyMatching.Count == 1)
                    matchingSpans = nonEmptyMatching;
            }

            if (matchingSpans.Count != 1)
                return new HiddenEditMapResult(false, null, HiddenEditConflictReason.CrossesTagBoundary);

            var chosen = matchingSpans[0];
            var localInsertOffset = editStart - chosen.Start;
            var updatedTokens = currentTokens.ToList();
            var existingText = updatedTokens[chosen.TokenIndex].Text;
            updatedTokens[chosen.TokenIndex] = updatedTokens[chosen.TokenIndex] with
            {
                Text = existingText.Insert(localInsertOffset, replacement)
            };

            return new HiddenEditMapResult(true, SerializeTokens(updatedTokens), HiddenEditConflictReason.None);
        }

        // Deletion / replacement: must stay strictly within a single <g> run and not cross any <x> unless collapsing cleanly.
        foreach (var xPos in xPositions)
        {
            if (xPos > editStart && xPos < editEnd)
                return new HiddenEditMapResult(false, null, HiddenEditConflictReason.ProtectedElementBoundary);
        }

        var enclosingCandidates = gSpans
            .Where(span => editStart >= span.Start && editEnd <= span.End)
            .ToList();

        if (enclosingCandidates.Count > 0)
        {
            var chosenIdx = 0;
            for (var i = 0; i < enclosingCandidates.Count; i++)
            {
                if (enclosingCandidates[i].End > enclosingCandidates[i].Start)
                {
                    chosenIdx = i;
                    break;
                }
            }

            var enclosing = enclosingCandidates[chosenIdx];

            var localStart = editStart - enclosing.Start;
            var localLength = editEnd - editStart;
            var nextTokens = currentTokens.ToList();
            var oldTokenText = nextTokens[enclosing.TokenIndex].Text;
            var newTokenText = oldTokenText.Remove(localStart, localLength).Insert(localStart, replacement);
            nextTokens[enclosing.TokenIndex] = nextTokens[enclosing.TokenIndex] with { Text = newTokenText };

            return new HiddenEditMapResult(true, SerializeTokens(nextTokens), HiddenEditConflictReason.None);
        }

        if (!hasInteriorProtectedX
            && (allowCrossRunCollapseWhenNoInteriorProtectedX || (editStart == 0 && editEnd == oldVisible.Length)))
        {
            return new HiddenEditMapResult(
                true,
                MapToSingleTextRun(currentTokens, firstTextIdx, normalizedNew),
                HiddenEditConflictReason.None);
        }

        return new HiddenEditMapResult(false, null, HiddenEditConflictReason.CrossesTagBoundary);
    }

    private static string MapToSingleTextRun(
        IReadOnlyList<OfficeTagToken> template,
        int activeRunIndex,
        string text)
    {
        var mapped = new List<OfficeTagToken>(template.Count);
        for (var i = 0; i < template.Count; i++)
        {
            var token = template[i];
            if (!token.IsTextRun)
            {
                mapped.Add(token);
            }
            else if (i == activeRunIndex)
            {
                mapped.Add(token with { Text = text });
            }
            else
            {
                mapped.Add(token with { Text = string.Empty });
            }
        }

        return SerializeTokens(mapped);
    }

    private static string DecodePredefinedEntities(string text) =>
        text.Replace("&lt;", "<", StringComparison.Ordinal)
            .Replace("&gt;", ">", StringComparison.Ordinal)
            .Replace("&quot;", "\"", StringComparison.Ordinal)
            .Replace("&apos;", "'", StringComparison.Ordinal)
            .Replace("&amp;", "&", StringComparison.Ordinal);
}
