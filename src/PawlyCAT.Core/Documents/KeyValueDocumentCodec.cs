using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PawlyCAT.Core.Commands;

namespace PawlyCAT.Core.Documents;

internal sealed partial class KeyValueDocumentCodec : LocalizationDocumentCodec
{
    protected override bool SupportsUtf16Bom => true;

    public override DocumentFormatInfo FormatInfo { get; } = new("kv", ["properties", "ini", "strings"], true, true);

    [GeneratedRegex(@"\G(?:\s+|//[^\r\n]*|/\*[\s\S]*?\*/)*")]
    private static partial Regex AppleTrivia();

    [GeneratedRegex("""\G"(?:\\[\s\S]|[^"\\])*" """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex AppleLiteral();

    [GeneratedRegex("""^("(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*')(?=[ \t]*(?:[;#]|$))""")]
    private static partial Regex IniLiteral();

    protected override IReadOnlyList<Slice> Read(string text, CancellationToken token) => ReadProperties(text, token);

    protected override IReadOnlyList<Slice> Read(string text, ImportDocumentInput input, CancellationToken token) =>
        Path.GetExtension(input.FilePath).ToLowerInvariant() switch
        {
            ".ini" => ReadIni(text, token),
            ".strings" => ReadApple(text, token),
            _ => ReadProperties(text, token)
        };

    private static List<Slice> ReadProperties(string text, CancellationToken token)
    {
        var lines = TextCodecSupport.SplitRawLines(text, token);
        var slices = new List<Slice>();
        var offset = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var (line, ending) = lines[i];
            var start = offset;
            offset += line.Length + ending.Length;
            var trim = SkipPropertyWhitespace(line, 0);
            if (trim == line.Length || line[trim] is '#' or '!')
                continue;

            var logical = new StringBuilder();
            var positions = new List<int>();
            var rawEnd = start + line.Length;
            while (true)
            {
                var slash = line.Length;
                while (slash > trim && line[slash - 1] == '\\')
                    slash--;
                var continues = (line.Length - slash) % 2 != 0;
                var length = line.Length - trim - (continues ? 1 : 0);
                logical.Append(line, trim, length);
                for (var j = 0; j < length; j++)
                    positions.Add(start + trim + j);
                if (!continues || i + 1 == lines.Count)
                    break;

                token.ThrowIfCancellationRequested();
                (line, ending) = lines[++i];
                start = offset;
                trim = SkipPropertyWhitespace(line, 0);
                rawEnd = start + line.Length;
                offset += line.Length + ending.Length;
            }

            var value = logical.ToString();
            var keyEnd = 0;
            while (keyEnd < value.Length && value[keyEnd] is not ('=' or ':' or ' ' or '\t' or '\f'))
            {
                if (value[keyEnd] == '\\' && keyEnd + 1 < value.Length)
                    keyEnd++;
                keyEnd++;
            }
            var valueStart = SkipPropertyWhitespace(value, keyEnd);
            if (valueStart < value.Length && value[valueStart] is '=' or ':')
                valueStart = SkipPropertyWhitespace(value, valueStart + 1);
            if (valueStart < value.Length)
                slices.Add(new(positions[valueStart], rawEnd, Decode(value[valueStart..], "properties"),
                    Decode(value[..keyEnd], "properties"), "properties"));
        }
        return slices;
    }

    private static int SkipPropertyWhitespace(string text, int index)
    {
        while (index < text.Length && text[index] is ' ' or '\t' or '\f')
            index++;
        return index;
    }

    private static List<Slice> ReadIni(string text, CancellationToken token)
    {
        var slices = new List<Slice>();
        var offset = 0;
        var section = "";
        foreach (var (line, ending) in TextCodecSupport.SplitRawLines(text, token))
        {
            var lineStart = offset;
            offset += line.Length + ending.Length;
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] is '#' or ';')
                continue;

            if (trimmed[0] == '[' && trimmed.IndexOf(']') is > 0 and var close)
            {
                section = trimmed[1..close].Trim();
                continue;
            }

            var equals = line.IndexOf('=');
            if (equals < 0)
                continue;
            var key = line[..equals].Trim();
            var start = SkipPropertyWhitespace(line, equals + 1);
            var value = line[start..];
            var quoted = IniLiteral().Match(value);
            string style;
            if (quoted.Success)
            {
                value = quoted.Value;
                style = value[0] == '"' ? "ini-double" : "ini-single";
            }
            else
            {
                var comment = 0;
                while (comment < value.Length && !(value[comment] is ';' or '#'
                    && (comment == 0 ? start > equals + 1 : char.IsWhiteSpace(value[comment - 1]))))
                    comment++;
                value = value[..comment].TrimEnd();
                style = "ini";
            }

            if (key.Length > 0 && value.Length > 0)
                slices.Add(new(lineStart + start, lineStart + start + value.Length,
                    quoted.Success ? Decode(value[1..^1], "ini", value[0]) : value,
                    section.Length == 0 ? key : $"{section}.{key}", style));
        }
        return slices;
    }

    private static List<Slice> ReadApple(string text, CancellationToken token)
    {
        var slices = new List<Slice>();
        var offset = 0;

        void SkipTrivia() => offset += AppleTrivia().Match(text, offset).Length;

        Match TakeLiteral()
        {
            var match = AppleLiteral().Match(text, offset);
            if (!match.Success)
                throw new CommandException("invalid_strings", "Expected a quoted Apple strings literal.");
            offset += match.Length;
            return match;
        }

        void Take(char symbol)
        {
            SkipTrivia();
            if (offset == text.Length || text[offset++] != symbol)
                throw new CommandException("invalid_strings", $"Expected '{symbol}' in an Apple strings entry.");
            SkipTrivia();
        }

        SkipTrivia();
        while (offset < text.Length)
        {
            token.ThrowIfCancellationRequested();
            var key = TakeLiteral();
            Take('=');
            var value = TakeLiteral();
            Take(';');
            slices.Add(new(value.Index, value.Index + value.Length, Decode(value.Value[1..^1], "apple"),
                Decode(key.Value[1..^1], "apple"), "apple"));
        }
        return slices;
    }

    private static string Decode(string value, string dialect, char quote = '"')
    {
        var output = new StringBuilder();
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch != '\\' || i + 1 == value.Length)
            {
                output.Append(ch);
                continue;
            }
            ch = value[++i];
            if (dialect == "properties" && ch == 'u' || dialect == "apple" && ch is 'u' or 'U')
            {
                if (value.Length - i < 5 || !ushort.TryParse(value.AsSpan(i + 1, 4), NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out var code))
                    throw new CommandException("invalid_escape", "Expected four hexadecimal digits in a Unicode escape.");
                output.Append((char)code);
                i += 4;
                continue;
            }
            if (dialect == "ini" && ch != quote && ch is not ('\\' or 'n' or 'r' or 't'))
                output.Append('\\');
            output.Append(ch switch { 'n' => '\n', 'r' => '\r', 't' => '\t', 'f' when dialect != "ini" => '\f', _ => ch });
        }
        return output.ToString();
    }

    protected override string Render(string text, string raw, string style)
    {
        if (style == "ini" && text.Length > 0 && text == text.Trim() && !text.Any(char.IsControl) && text[0] is not ('#' or ';' or '"' or '\'')
            && !text.Contains(" #", StringComparison.Ordinal) && !text.Contains(" ;", StringComparison.Ordinal))
            return text;

        var properties = style == "properties";
        var lines = properties ? TextCodecSupport.SplitRawLines(raw, CancellationToken.None) : [];
        var line = 0;
        var lineStart = 0;
        var capacity = lines.Count > 1 ? lines[0].Content.Length - 1 : int.MaxValue;
        var quote = style == "ini-single" ? '\'' : '"';
        var output = new StringBuilder();
        if (!properties)
            output.Append(quote);
        for (var i = 0; i < text.Length; i++)
        {
            if (properties && line + 1 < lines.Count && i - lineStart >= capacity)
            {
                output.Append('\\').Append(lines[line++].Ending);
                var indentation = SkipPropertyWhitespace(lines[line].Content, 0);
                output.Append(lines[line].Content.AsSpan(0, indentation));
                capacity = lines[line].Content.Length - indentation - 1;
                lineStart = i;
            }
            var ch = text[i];
            switch (ch)
            {
                case '\n': output.Append("\\n"); break;
                case '\r': output.Append("\\r"); break;
                case '\t': output.Append("\\t"); break;
                case '\\': output.Append("\\\\"); break;
                case ' ' when properties && i == lineStart: output.Append("\\ "); break;
                case < ' ' or > '~' when properties:
                    output.Append("\\u").Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
                    break;
                default:
                    if (!properties && ch == quote)
                        output.Append('\\');
                    output.Append(ch);
                    break;
            }
        }
        while (properties && line + 1 < lines.Count)
        {
            output.Append('\\').Append(lines[line++].Ending);
            var indentation = SkipPropertyWhitespace(lines[line].Content, 0);
            output.Append(lines[line].Content.AsSpan(0, indentation));
        }
        if (!properties)
            output.Append(quote);
        return output.ToString();
    }
}
