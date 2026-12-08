using System.Globalization;
using System.Text;

namespace PawlyCAT.Core.TermBase;

public static class TbMatcher
{
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Trim().ToUpperInvariant();
    }

    public static IReadOnlyList<TbMatchDto> Match(string sourceText, IEnumerable<TbEntryDto> entries,
        int maxResults = 50, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceText);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxResults);
        cancellationToken.ThrowIfCancellationRequested();
        var matches = new List<TbMatchDto>();
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var spans = FindSpans(sourceText, entry.SourceTerm, entry.CaseSensitive, cancellationToken);
            if (spans.Count > 0) matches.Add(new(entry, spans));
        }
        return matches.OrderBy(match => match.Spans[0].Start)
            .ThenByDescending(match => match.Entry.SourceTerm.Length)
            .ThenBy(match => match.Entry.Id, StringComparer.Ordinal).Take(maxResults).ToArray();
    }

    // Offsets and lengths use .NET/JavaScript UTF-16 code units, not Unicode scalar indices.
    public static IReadOnlyList<TbTermSpanDto> FindSpans(string sourceText, string term, bool caseSensitive = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceText);
        ArgumentNullException.ThrowIfNull(term);
        cancellationToken.ThrowIfCancellationRequested();
        var spans = new List<TbTermSpanDto>();
        if (term.Length == 0) return spans;
        var checkStart = IsLatinOrDigit(RuneAt(term, 0));
        var checkEnd = IsLatinOrDigit(RuneBefore(term, term.Length));
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var offset = 0;
        while (offset <= sourceText.Length - term.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = sourceText.IndexOf(term, offset, comparison);
            if (start < 0) break;
            var end = start + term.Length;
            if ((!checkStart || start == 0 || !IsWordContinuation(RuneBefore(sourceText, start)))
                && (!checkEnd || end == sourceText.Length || !IsWordContinuation(RuneAt(sourceText, end))))
                spans.Add(new(start, term.Length));
            // Include overlapping occurrences, including CJK substrings.
            offset = start + 1;
        }
        return spans;
    }

    private static Rune RuneAt(string text, int index) =>
        Rune.TryGetRuneAt(text, index, out var rune) ? rune : Rune.ReplacementChar;

    private static Rune RuneBefore(string text, int index) =>
        RuneAt(text, index >= 2 && char.IsLowSurrogate(text[index - 1]) && char.IsHighSurrogate(text[index - 2])
            ? index - 2 : index - 1);

    private static bool IsWordContinuation(Rune rune) => IsLatinOrDigit(rune) || rune.Value == '_'
        || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    private static bool IsLatinOrDigit(Rune rune) => Rune.IsDigit(rune) || Rune.IsLetter(rune)
        && rune.Value is <= 0x007F or >= 0x00C0 and <= 0x024F or >= 0x1D00 and <= 0x1DBF
            or >= 0x1E00 and <= 0x1EFF or >= 0x2C60 and <= 0x2C7F or >= 0xA720 and <= 0xA7FF
            or >= 0xAB30 and <= 0xAB6F or >= 0xFF21 and <= 0xFF3A or >= 0xFF41 and <= 0xFF5A
            or >= 0x10780 and <= 0x107BF or >= 0x1DF00 and <= 0x1DFFF;
}
