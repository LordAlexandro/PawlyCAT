using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PawlyCAT.Core.Commands;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using ScalarToken = YamlDotNet.Core.Tokens.Scalar;

namespace PawlyCAT.Core.Documents;

internal sealed partial class YamlDocumentCodec : LocalizationDocumentCodec
{
    public override DocumentFormatInfo FormatInfo { get; } = new("yaml", ["yaml", "yml"], true, true);

    [GeneratedRegex(@"^(?:null|~|true|false|yes|no|on|off|y|n|[-+]?\.(?:inf|nan)|[-+]?(?:0[xob][0-9a-f_]+|(?:[0-9][0-9_]*(?:\.[0-9_]*)?|\.[0-9_]+)(?:e[-+]?[0-9_]+)?|[0-9]+(?::[0-5]?[0-9])+(?:\.[0-9]+)?))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NonStringScalar();

    [GeneratedRegex(@"^[\p{L}\p{N}_][^\r\n\u0000-\u001f]*(?<!:)$")]
    private static partial Regex SafePlain();

    protected override IReadOnlyList<Slice> Read(string text, CancellationToken token)
    {
        var results = new List<Slice>();
        try
        {
            // Scanner marks exclude node properties such as anchors and explicit tags.
            var scanner = new Scanner(new StringReader(text));
            var tokens = new Dictionary<long, ScalarToken>();
            while (scanner.MoveNext())
            {
                token.ThrowIfCancellationRequested();
                if (scanner.Current is ScalarToken scalar)
                    tokens[scalar.End.Index] = scalar;
            }

            var parser = new Parser(new StringReader(text));
            parser.Consume<StreamStart>();
            while (parser.TryConsume<DocumentStart>(out _))
            {
                ReadNode(parser, "", false, results, tokens, token);
                parser.Consume<DocumentEnd>();
            }
        }
        catch (YamlException error)
        {
            throw new CommandException("invalid_yaml", error.Message);
        }
        return results;
    }

    private static void ReadNode(IParser parser, string path, bool flow, List<Slice> results,
        Dictionary<long, ScalarToken> tokens, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (parser.TryConsume<Scalar>(out var scalar))
        {
            var tag = scalar.Tag.IsEmpty ? "" : scalar.Tag.Value;
            if (scalar.Value.Length > 0 && (tag == "tag:yaml.org,2002:str" || (tag.Length == 0 || tag == "!")
                && (scalar.Style != ScalarStyle.Plain || !NonStringScalar().IsMatch(scalar.Value)))
                && tokens.TryGetValue(scalar.End.Index, out var lexical))
            {
                results.Add(new((int)lexical.Start.Index, (int)lexical.End.Index, scalar.Value,
                    path.Length == 0 ? "$" : path,
                    flow && scalar.Style == ScalarStyle.Plain ? "FlowPlain" : scalar.Style.ToString()));
            }
        }
        else if (parser.TryConsume<MappingStart>(out var mapping))
        {
            while (!parser.TryConsume<MappingEnd>(out _))
            {
                if (parser.TryConsume<Scalar>(out var key))
                {
                    var child = path.Length == 0 ? key.Value : $"{path}.{key.Value}";
                    ReadNode(parser, child, flow || mapping.Style == MappingStyle.Flow, results, tokens, token);
                }
                else
                {
                    parser.SkipThisAndNestedEvents();
                    parser.SkipThisAndNestedEvents();
                }
            }
        }
        else if (parser.TryConsume<SequenceStart>(out var sequence))
        {
            var index = 0;
            while (!parser.TryConsume<SequenceEnd>(out _))
                ReadNode(parser, $"{path}[{index++}]", flow || sequence.Style == SequenceStyle.Flow, results, tokens, token);
        }
        else
        {
            parser.Consume<AnchorAlias>();
        }
    }

    protected override string Render(string text, string raw, string style) => style switch
    {
        nameof(ScalarStyle.Literal) or nameof(ScalarStyle.Folded) => RenderBlock(text, raw),
        nameof(ScalarStyle.SingleQuoted) when !text.Any(char.IsControl) =>
            "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'",
        nameof(ScalarStyle.Plain) when CanKeepPlain(text) => text,
        "FlowPlain" when CanKeepPlain(text) && text.IndexOfAny([':', ',', '[', ']', '{', '}']) < 0 => text,
        _ => Quote(text)
    };

    private static bool CanKeepPlain(string text) =>
        SafePlain().IsMatch(text) && text == text.Trim() && !NonStringScalar().IsMatch(text)
        && !text.Contains(": ", StringComparison.Ordinal) && !text.Contains(" #", StringComparison.Ordinal);

    // JSON escapes are valid YAML double-quoted escapes, except surrogate pairs must be written as \U.
    private static string Quote(string text)
    {
        var output = new StringBuilder("\"");
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value > 0xffff)
                output.Append("\\U").Append(rune.Value.ToString("X8", System.Globalization.CultureInfo.InvariantCulture));
            else
                output.Append(JsonSerializer.Serialize(rune.ToString())[1..^1]);
        }
        return output.Append('"').ToString();
    }

    private static string RenderBlock(string text, string raw)
    {
        var lines = TextCodecSupport.SplitRawLines(raw, CancellationToken.None);
        var (header, headerEnding) = lines[0];
        var ending = headerEnding.Length == 0 ? "\n" : headerEnding;
        var body = lines.Skip(1).Select(line => line.Content).ToArray();
        var indent = body.Where(line => line.Trim(' ').Length > 0)
            .Select(line => line.Length - line.TrimStart(' ').Length).DefaultIfEmpty(1).Min();
        var normalized = text.ReplaceLineEndings("\n");
        var content = normalized.TrimEnd('\n');
        var trailing = normalized.Length - content.Length;
        var indicatorEnd = 1;
        while (indicatorEnd < header.Length && header[indicatorEnd] is '+' or '-' or >= '1' and <= '9')
            indicatorEnd++;
        var indicators = header[1..indicatorEnd];
        var originalChomp = indicators.Contains('+') ? '+' : indicators.Contains('-') ? '-' : '\0';
        var chomp = trailing switch
        {
            0 => "-",
            1 when originalChomp == '+' => "+",
            1 when content.Length > 0 => "",
            _ => "+"
        };

        // An explicit indentation indicator fixes leading spaces in the translated first line.
        var digits = new string(indicators.Where(char.IsAsciiDigit).ToArray());
        if ((digits.Length == 0 && content.TrimStart('\n').StartsWith(' '))
            || text.Any(ch => char.IsControl(ch) && ch is not ('\t' or '\n')))
        {
            return Quote(text) + header[indicatorEnd..] + ending;
        }

        var output = new StringBuilder().Append(header[0]).Append(digits).Append(chomp)
            .Append(header[indicatorEnd..]).Append(ending);
        var padding = new string(' ', indent);
        var paragraphs = content.Split('\n');
        for (var i = 0; i < paragraphs.Length; i++)
        {
            var line = paragraphs[i];
            if (line.Length > 0)
                output.Append(padding).Append(line);
            output.Append(ending);
            if (header[0] != '>' || line.Length == 0 || char.IsWhiteSpace(line[0]))
                continue;
            var next = i + 1;
            while (next < paragraphs.Length && paragraphs[next].Length == 0)
                next++;
            if (next < paragraphs.Length && !char.IsWhiteSpace(paragraphs[next][0]))
                output.Append(ending);
        }
        for (var i = 1; i < trailing; i++)
            output.Append(ending);
        return output.ToString();
    }
}
