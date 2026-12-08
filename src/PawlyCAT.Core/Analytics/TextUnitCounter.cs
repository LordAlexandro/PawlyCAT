using System.Text;
using PawlyCAT.Core.Documents;

namespace PawlyCAT.Core.Analytics;

public static class TextUnitCounter
{
    public static int CountUnits(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        var visible = text.Contains('<')
            ? OfficeInlineTagMapper.GetVisibleText(text)
            : text;

        if (string.IsNullOrWhiteSpace(visible))
            return 0;

        var runes = visible.EnumerateRunes().ToArray();
        var count = 0;
        var inWord = false;

        for (var i = 0; i < runes.Length; i++)
        {
            var rune = runes[i];
            if (IsCjkUnit(rune))
            {
                inWord = false;
                count++;
                continue;
            }

            if (Rune.IsLetterOrDigit(rune))
            {
                if (!inWord)
                {
                    count++;
                    inWord = true;
                }
                continue;
            }

            if (inWord
                && IsWordJoiner(rune)
                && i + 1 < runes.Length
                && Rune.IsLetterOrDigit(runes[i + 1])
                && !IsCjkUnit(runes[i + 1]))
            {
                continue;
            }

            inWord = false;
        }

        return count;
    }

    private static bool IsWordJoiner(Rune rune) =>
        rune.Value is '\'' or '\u2019' or '-' or '.';

    private static bool IsCjkUnit(Rune rune) =>
        rune.Value is
            (>= 0x3400 and <= 0x4DBF) or
            (>= 0x4E00 and <= 0x9FFF) or
            (>= 0xF900 and <= 0xFAFF) or
            (>= 0x20000 and <= 0x2FA1F) or
            (>= 0x3040 and <= 0x309F) or
            (>= 0x30A0 and <= 0x30FF) or
            (>= 0xAC00 and <= 0xD7AF);
}
