using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Core.Documents;

internal sealed partial class PoDocumentCodec : LocalizationDocumentCodec
{
    private sealed record Field(string Name, int Start, int End, string Value, string Ending, int? Index = null);
    private sealed record Line(string Text, string Ending, int Start);

    public override DocumentFormatInfo FormatInfo { get; } = new("po", ["po", "pot"], true, true);

    [GeneratedRegex("^[ \\t]*(msgctxt|msgid_plural|msgid|msgstr(?:\\[([0-9]+)\\])?)[ \\t]+(?=\")")]
    private static partial Regex FieldPattern();

    protected override IReadOnlyList<Slice> Read(string text, CancellationToken token)
    {
        var lines = new List<Line>();
        var offset = 0;
        foreach (var (line, ending) in TextCodecSupport.SplitRawLines(text, token))
        {
            lines.Add(new(line, ending, offset));
            offset += line.Length + ending.Length;
        }

        var slices = new List<Slice>();
        var fields = new List<Field>();
        Edit? fuzzy = null;
        var endingFallback = TextCodecSupport.DetectPreferredLineEnding(text);

        void Finish()
        {
            var id = fields.Find(field => field.Name == "msgid")?.Value;
            if (!string.IsNullOrEmpty(id))
            {
                var context = fields.Find(field => field.Name == "msgctxt")?.Value;
                var location = string.IsNullOrEmpty(context) ? id : $"{context} \u00b7 {id}";
                var plural = fields.Find(field => field.Name == "msgid_plural")?.Value;
                foreach (var field in fields.Where(field => field.Name.StartsWith("msgstr", StringComparison.Ordinal)))
                {
                    if ((plural is null) != (field.Index is null))
                        continue;
                    var status = fuzzy is null ? SegmentStatus.Confirmed : SegmentStatus.Translated;
                    slices.Add(new(field.Start, field.End, field.Index is > 0 ? plural! : id,
                        field.Index is int index ? $"{location} [plural {index}]" : location,
                        field.Ending, field.Value, status, fuzzy));
                }
            }
            fields.Clear();
            fuzzy = null;
        }

        for (var i = 0; i < lines.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var line = lines[i];
            var value = line.Text.TrimStart();
            if (value.Length == 0)
            {
                Finish();
                continue;
            }

            if (value.StartsWith('#'))
            {
                if (fields.Count > 0)
                    Finish();
                if (value.StartsWith("#,", StringComparison.Ordinal))
                {
                    var flags = value[2..].Split(',', StringSplitOptions.TrimEntries);
                    if (flags.Contains("fuzzy", StringComparer.Ordinal))
                    {
                        var kept = flags.Where(flag => flag.Length > 0 && flag != "fuzzy").ToArray();
                        var replacement = kept.Length == 0 ? ""
                            : line.Text[..(line.Text.Length - value.Length)] + "#, " + string.Join(", ", kept) + line.Ending;
                        fuzzy = new(line.Start, line.Start + line.Text.Length + line.Ending.Length, replacement);
                    }
                }
                continue;
            }

            var match = FieldPattern().Match(line.Text);
            if (!match.Success)
                throw new CommandException("invalid_po", $"Unexpected gettext syntax at line {i + 1}.");

            var name = match.Groups[1].Value;
            if (name == "msgctxt" && fields.Count > 0 || name == "msgid" && fields.Any(field => field.Name == "msgid"))
                Finish();
            int? index = null;
            if (match.Groups[2].Success)
            {
                if (!int.TryParse(match.Groups[2].ValueSpan, CultureInfo.InvariantCulture, out var pluralIndex))
                    throw new CommandException("invalid_po", $"Invalid plural index at line {i + 1}.");
                index = pluralIndex;
            }
            var start = line.Start + match.Length;
            using var literal = new MemoryStream();
            DecodeLiteral(line.Text[match.Length..], literal);
            var ending = line.Ending.Length == 0 ? endingFallback : line.Ending;
            while (i + 1 < lines.Count && lines[i + 1].Text.TrimStart().StartsWith('"'))
            {
                token.ThrowIfCancellationRequested();
                line = lines[++i];
                DecodeLiteral(line.Text.TrimStart(), literal);
            }
            string decoded;
            try
            {
                decoded = new UTF8Encoding(false, true).GetString(literal.GetBuffer().AsSpan(0, (int)literal.Length));
            }
            catch (DecoderFallbackException)
            {
                throw new CommandException("invalid_po", "Gettext byte escapes must form valid UTF-8.");
            }
            fields.Add(new(name, start, line.Start + line.Text.Length, decoded, ending, index));
        }
        Finish();
        return slices;
    }

    protected override string Render(string text, string raw, string style)
    {
        if (!text.Contains('\n'))
            return Quote(text);

        var lines = text.Split('\n');
        var parts = new List<string> { "\"\"" };
        for (var i = 0; i < lines.Length - 1; i++)
            parts.Add(Quote(lines[i] + "\n"));
        if (lines[^1].Length > 0)
            parts.Add(Quote(lines[^1]));
        return string.Join(style, parts);
    }

    private static void DecodeLiteral(string literal, Stream output)
    {
        literal = literal.TrimEnd();
        if (literal.Length < 2 || literal[0] != '"' || literal[^1] != '"')
            throw new CommandException("invalid_po", "Expected a quoted gettext string.");
        var end = literal.Length - 1;
        for (var i = 1; i < end; i++)
        {
            var ch = literal[i];
            if (ch == '"')
                throw new CommandException("invalid_po", "An unescaped quote occurs in a gettext string.");
            if (ch != '\\')
            {
                var start = i;
                while (i + 1 < end && literal[i + 1] is not ('"' or '\\'))
                    i++;
                output.Write(Encoding.UTF8.GetBytes(literal[start..(i + 1)]));
                continue;
            }
            if (++i == end)
                throw new CommandException("invalid_po", "An incomplete gettext escape occurs at the end of a string.");

            ch = literal[i];
            if (ch == 'x' || ch is >= '0' and <= '7')
            {
                var radix = ch == 'x' ? 16 : 8;
                var start = radix == 16 ? i + 1 : i;
                var number = 0;
                var next = start;
                while (next < end && (radix == 16 || next - start < 3))
                {
                    var digit = "0123456789abcdef".IndexOf(char.ToLowerInvariant(literal[next]));
                    if (digit < 0 || digit >= radix)
                        break;
                    number = (number * radix + digit) & 0xff;
                    next++;
                }
                if (next == start)
                    throw new CommandException("invalid_po", "An invalid hexadecimal gettext escape was found.");
                output.WriteByte((byte)number);
                i = next - 1;
                continue;
            }
            output.WriteByte((byte)(ch switch
            {
                'a' => '\a', 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', 'v' => '\v',
                '\\' or '"' or '\'' or '?' => ch,
                _ => throw new CommandException("invalid_po", $"Unknown gettext escape '\\{ch}'.")
            }));
        }
    }

    private static string Quote(string text)
    {
        var output = new StringBuilder("\"");
        foreach (var ch in text)
        {
            output.Append(ch switch
            {
                '"' => "\\\"", '\\' => "\\\\", '\n' => "\\n", '\t' => "\\t", '\r' => "\\r",
                < ' ' or '\u007f' => "\\" + Convert.ToString(ch, 8).PadLeft(3, '0'),
                _ => ch.ToString()
            });
        }
        return output.Append('"').ToString();
    }
}
