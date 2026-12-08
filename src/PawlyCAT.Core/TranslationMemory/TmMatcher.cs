using System.Text;
using System.Text.RegularExpressions;
using PawlyCAT.Core.Documents;

namespace PawlyCAT.Core.TranslationMemory;

public static partial class TmMatcher
{
    // Storage identity retains tags: differently formatted sources must not overwrite each other.
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Trim().ToUpperInvariant();
    }

    public static string PlainText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.Contains('<'))
            return text;

        if (OfficeInlineTagMapper.TryParseTokens(text, out var tokens))
            return string.Concat(tokens.Where(t => t.IsTextRun).Select(t => t.Text));

        var plain = PlaceholderRegex().Replace(text, "");
        return plain == text ? text : plain.Replace("&lt;", "<").Replace("&gt;", ">")
            .Replace("&quot;", "\"").Replace("&apos;", "'").Replace("&amp;", "&");
    }

    public static int MatchPercent(string source, string candidate, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(candidate);
        cancellationToken.ThrowIfCancellationRequested();

        var plainSource = PlainText(source);
        var plainCandidate = PlainText(candidate);
        if (string.Equals(plainSource, plainCandidate, StringComparison.Ordinal))
            return 100;

        var normalizedSource = Normalize(plainSource);
        var normalizedCandidate = Normalize(plainCandidate);
        if (string.Equals(normalizedSource, normalizedCandidate, StringComparison.Ordinal))
            return 99;

        var left = normalizedSource.EnumerateRunes().ToArray();
        var right = normalizedCandidate.EnumerateRunes().ToArray();
        var longest = Math.Max(left.Length, right.Length);
        if (left.Length == 0 || right.Length == 0) return 0;
        // Two rows and the shorter string as columns keep space O(min(m,n)).
        if (left.Length > right.Length) (left, right) = (right, left);
        var previous = Enumerable.Range(0, left.Length + 1).ToArray();
        var current = new int[left.Length + 1];
        for (var row = 1; row <= right.Length; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            current[0] = row;
            for (var column = 1; column <= left.Length; column++)
                current[column] = Math.Min(Math.Min(current[column - 1] + 1, previous[column] + 1),
                    previous[column - 1] + (left[column - 1] == right[row - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return Math.Clamp((int)Math.Round(100d * (1d - (double)previous[left.Length] / longest),
            MidpointRounding.AwayFromZero), 0, 98);
    }

    [GeneratedRegex(@"</?g\b[^>]*>|<x\b[^>]*/\s*>", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex PlaceholderRegex();
}
