using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace PawlyCAT.Core.Documents;

internal abstract partial class SubtitleDocumentCodec : LocalizationDocumentCodec
{
    protected sealed record Line(string Text, string Ending, int Start)
    {
        public int End => Start + Text.Length;
    }

    [GeneratedRegex("""\{\\[^{}\r\n]*\}|<(?<close>/)?(?<name>[a-z][a-z0-9]*)(?=[ \t.>/])(?:[^<>"'\r\n]|"[^"\r\n]*"|'[^'\r\n]*')*>|<(?:\d{2,}:)?\d{2}:\d{2}\.\d{3}>""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CueMarkup();

    [GeneratedRegex(@"\{[^{}\r\n]*\}|\\[Nnh]")]
    private static partial Regex AssMarkup();

    protected static IEnumerable<Line> ReadLines(string text, CancellationToken token)
    {
        var offset = 0;
        foreach (var (content, ending) in TextCodecSupport.SplitRawLines(text, token))
        {
            yield return new(content, ending, offset);
            offset += content.Length + ending.Length;
        }
    }

    protected static IEnumerable<Line[]> ReadBlocks(string text, CancellationToken token)
    {
        var block = new List<Line>();
        foreach (var line in ReadLines(text, token))
        {
            if (!string.IsNullOrWhiteSpace(line.Text))
                block.Add(line);
            else if (block.Count > 0)
            {
                yield return block.ToArray();
                block.Clear();
            }
        }
        if (block.Count > 0)
            yield return block.ToArray();
    }

    protected virtual bool IsAss => false;
    protected virtual IReadOnlySet<string> PairedTags => EmptyTags;
    private static readonly HashSet<string> EmptyTags = [];

    protected Slice CreateCue(string text, int start, int end, string location, string ending)
    {
        var raw = text[start..end];
        var matches = (IsAss ? AssMarkup() : CueMarkup()).Matches(raw);
        var slots = new List<InlineTagSlot>();
        var position = 0;

        void AddText(string value, string prefix = "", string suffix = "")
        {
            if (value.Length > 0)
                slots.Add(new(false, prefix, suffix, Decode(value)));
        }

        for (var i = 0; i < matches.Count; i++)
        {
            var item = matches[i];
            AddText(raw[position..item.Index]);
            position = item.Index + item.Length;
            if (!IsAss && i + 1 < matches.Count && !item.Groups["close"].Success && !item.Value.EndsWith("/>", StringComparison.Ordinal))
            {
                var next = matches[i + 1];
                var name = item.Groups["name"].Value;
                if (next.Index > position && PairedTags.Contains(name) && next.Groups["close"].Success
                    && string.Equals(name, next.Groups["name"].Value, StringComparison.OrdinalIgnoreCase))
                {
                    AddText(raw[position..next.Index], item.Value, next.Value);
                    position = next.Index + next.Length;
                    i++;
                    continue;
                }
            }
            slots.Add(new(true, "", "", item.Value));
        }

        AddText(raw[position..]);
        var plain = string.Concat(slots.Where(slot => !slot.IsProtected).Select(slot => slot.Raw));
        if (!TextCodecSupport.HasValidXmlChars(plain))
            slots.Clear();
        return new(start, end, plain.Length > 0 ? plain : raw, location, ending, InlineSlots: slots);
    }

    private string Decode(string text) => IsAss ? text : WebUtility.HtmlDecode(text);

    protected override string Render(string text, string raw, string style) =>
        IsAss ? text.ReplaceLineEndings(@"\N") : text
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

    protected override string RenderTarget(string target, string raw, string style, IReadOnlyList<InlineTagSlot>? slots)
    {
        if (slots is null || !TextCodecSupport.TryMatchSlots(target, slots, out var runs))
            return RestoreLineEndings(Render(slots is null ? target : TextCodecSupport.SanitizeVisiblePlain(target), raw, style),
                raw, style);

        var rendered = new StringBuilder();
        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            if (slot.IsProtected)
                rendered.Append(slot.Raw);
            else if (runs[i] is { Length: > 0 } text)
                rendered.Append(slot.Prefix).Append(Render(text, raw, style)).Append(slot.Suffix);
        }
        return RestoreLineEndings(rendered.ToString(), raw, style);
    }

    private string RestoreLineEndings(string text, string raw, string fallback)
    {
        if (IsAss)
            return text;
        var original = TextCodecSupport.SplitRawLines(raw, CancellationToken.None);
        var translated = TextCodecSupport.SplitRawLines(text.ReplaceLineEndings("\n"), CancellationToken.None);
        var result = new StringBuilder();
        for (var i = 0; i < translated.Count; i++)
        {
            var (content, ending) = translated[i];
            result.Append(content);
            if (ending.Length > 0)
                result.Append(i < original.Count && original[i].Ending.Length > 0 ? original[i].Ending : fallback);
        }
        return result.ToString();
    }
}
