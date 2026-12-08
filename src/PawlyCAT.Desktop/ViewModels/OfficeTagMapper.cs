using System.Text;
using System.Text.RegularExpressions;
using PawlyCAT.Core.Documents;

namespace PawlyCAT.Desktop.ViewModels;

public sealed record VisibleTextProjection(
    string VisibleText,
    int[] RawToVisibleStart,
    int[] RawToVisibleEnd);

public static partial class OfficeTagMapper
{
    [GeneratedRegex("<g id=\"[0-9]+\">|</g>|<x id=\"[0-9]+\"/>", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex InlineTagRegex();

    public static bool ContainsInlineTags(string? text) =>
        OfficeInlineTagMapper.ContainsInlineTags(text);

    public static bool TryParseTokens(string? rawText, out List<OfficeTagToken> tokens) =>
        OfficeInlineTagMapper.TryParseTokens(rawText, out tokens);

    public static bool HasMatchingSchema(IReadOnlyList<OfficeTagToken> schema, IReadOnlyList<OfficeTagToken> candidate) =>
        OfficeInlineTagMapper.HasMatchingSchema(schema, candidate);

    public static string SerializeTokens(IReadOnlyList<OfficeTagToken> tokens) =>
        OfficeInlineTagMapper.SerializeTokens(tokens);

    public static string GetVisibleText(string? rawText) =>
        OfficeInlineTagMapper.GetVisibleText(rawText);

    public static HiddenEditMapResult TryMapHiddenEditToTaggedTarget(
        string? sourceText,
        string? currentTargetText,
        string? newVisibleText,
        bool allowCrossRunCollapseWhenNoInteriorProtectedX = false) =>
        OfficeInlineTagMapper.TryMapHiddenEditToTaggedTarget(
            sourceText,
            currentTargetText,
            newVisibleText,
            allowCrossRunCollapseWhenNoInteriorProtectedX);

    public static VisibleTextProjection ExtractVisibleTextWithSourceMap(string? rawText)
    {
        if (string.IsNullOrEmpty(rawText))
            return new VisibleTextProjection(string.Empty, [], []);

        var visible = new StringBuilder(rawText.Length);
        var rawToStart = new int[rawText.Length];
        var rawToEnd = new int[rawText.Length];

        var i = 0;
        while (i < rawText.Length)
        {
            // Skip inline <g id="N">, </g>, <x id="N"/> tags
            if (rawText[i] == '<')
            {
                var match = InlineTagRegex().Match(rawText, i);
                if (match.Success && match.Index == i)
                {
                    var visPos = visible.Length;
                    for (var k = 0; k < match.Length; k++)
                    {
                        rawToStart[i + k] = visPos;
                        rawToEnd[i + k] = visPos;
                    }

                    i += match.Length;
                    continue;
                }
            }

            // Decode XML predefined entities inside tagged text so TB spans map cleanly
            if (rawText[i] == '&' && TryReadPredefinedEntity(rawText, i, out var decodedChar, out var entityLen))
            {
                var visStart = visible.Length;
                visible.Append(decodedChar);
                var visEnd = visible.Length;
                for (var k = 0; k < entityLen; k++)
                {
                    rawToStart[i + k] = visStart;
                    rawToEnd[i + k] = visEnd;
                }

                i += entityLen;
                continue;
            }

            var start = visible.Length;
            visible.Append(rawText[i]);
            rawToStart[i] = start;
            rawToEnd[i] = start + 1;
            i++;
        }

        return new VisibleTextProjection(visible.ToString(), rawToStart, rawToEnd);
    }

    public static string FormatWhitespaceMarkers(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        return text.Replace('\t', '⇥').Replace(' ', '·');
    }

    public static string TrimTrailingWhitespace(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        return text.TrimEnd(' ', '\t');
    }

    private static bool TryReadPredefinedEntity(string text, int start, out char decoded, out int length)
    {
        var remaining = text.AsSpan(start);
        if (remaining.StartsWith("&lt;", StringComparison.Ordinal))
        {
            decoded = '<';
            length = 4;
            return true;
        }
        if (remaining.StartsWith("&gt;", StringComparison.Ordinal))
        {
            decoded = '>';
            length = 4;
            return true;
        }
        if (remaining.StartsWith("&amp;", StringComparison.Ordinal))
        {
            decoded = '&';
            length = 5;
            return true;
        }
        if (remaining.StartsWith("&quot;", StringComparison.Ordinal))
        {
            decoded = '"';
            length = 6;
            return true;
        }
        if (remaining.StartsWith("&apos;", StringComparison.Ordinal))
        {
            decoded = '\'';
            length = 6;
            return true;
        }

        decoded = default;
        length = 0;
        return false;
    }
}
