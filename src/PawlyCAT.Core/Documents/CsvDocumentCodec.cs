using System.Globalization;
using System.Text;
using System.Text.Json;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Core.Documents;

internal sealed class CsvDocumentCodec : IDocumentCodec
{
    private sealed record CsvRow(string[] Cells, string Ending, int? Seq = null, string InitialTargetText = "");
    private sealed record CsvSkeleton(bool HasBom, char Delimiter, int OutputColumn, List<CsvRow> Rows);

    public DocumentFormatInfo FormatInfo { get; } = new("csv", ["csv", "tsv"], false, true);
    public bool RejectsNewlinesInSegmentTarget => false;

    public ParsedDocument Parse(byte[] bytes, string format, ImportDocumentInput input, CancellationToken token)
    {
        var delimiter = string.Equals(Path.GetExtension(input.FilePath), ".tsv", StringComparison.OrdinalIgnoreCase)
            || string.Equals(format, "tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : ',';
        var (hasBom, text, ending) = TextCodecSupport.DecodeUtf8(bytes, "CSV/TSV");
        var options = input.CsvOptions ?? new CsvImportOptions();
        var rows = ReadRows(text, delimiter, token);
        var hasHeader = options.HasHeaderRow && rows.Count > 0;
        var headers = hasHeader ? rows[0].Cells.Select(Decode).ToArray() : [];
        var width = rows.Count == 0 ? 0 : rows.Max(row => row.Cells.Length);
        var source = ResolveColumn(options.SourceColumn, headers, width)
            ?? FindHeader(headers, ["source", "src", "original", "en", "text"]) ?? 0;
        var target = ResolveColumn(options.TargetColumn, headers, width)
            ?? FindHeader(headers, ["target", "tgt", "translation", "translated", "zh", "zh-cn"], source);
        if (target == source)
            target = null;

        var contextColumn = FindHeader(headers, ["context", "comment", "note", "id"], source, target);
        var columnLabel = source < headers.Length && headers[source].Length > 0
            ? headers[source] : $"Column {(long)source + 1}";
        var segments = new List<ParsedDocumentSegment>();
        for (var i = hasHeader ? 1 : 0; i < rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            var value = ReadCell(row, source);
            if (string.IsNullOrWhiteSpace(value))
                continue;

            var initial = target is int destination ? ReadCell(row, destination) : "";
            var location = $"Row {i + 1} \u00b7 {columnLabel}";
            if (contextColumn is int column)
            {
                var preview = ReadCell(row, column).ReplaceLineEndings(" ").Trim();
                if (preview.Length > 0)
                    location += $" \u00b7 {string.Concat(preview.EnumerateRunes().Take(60))}";
            }

            var context = JsonSerializer.Serialize(new SegmentContextHeader(location, false));
            segments.Add(new(value, location, false, context, initial,
                initial.Length == 0 ? SegmentStatus.Draft : SegmentStatus.Translated));
            rows[i] = row with { Seq = segments.Count, InitialTargetText = initial };
        }

        return new(ending, JsonSerializer.Serialize(new CsvSkeleton(hasBom, delimiter, target ?? source, rows)), null, segments);
    }

    public ExportDocumentPreflightResult Preflight(DocumentExportContext context, CancellationToken token) => new(0, 0);

    public byte[] Export(DocumentExportContext context, CancellationToken token)
    {
        var skeleton = JsonSerializer.Deserialize<CsvSkeleton>(context.SkeletonJson)
            ?? throw new CommandException("invalid_document", "The CSV document skeleton is missing or invalid.");
        var bySeq = context.Segments.ToDictionary(segment => segment.Seq);
        var output = new StringBuilder();
        foreach (var row in skeleton.Rows)
        {
            token.ThrowIfCancellationRequested();
            var cells = row.Cells;
            if (row.Seq is int seq && bySeq.TryGetValue(seq, out var segment)
                && segment.TargetText.Length > 0 && segment.TargetText != row.InitialTargetText)
            {
                cells = new string[Math.Max(cells.Length, skeleton.OutputColumn + 1)];
                row.Cells.CopyTo(cells, 0);
                cells[skeleton.OutputColumn] = Encode(segment.TargetText, skeleton.Delimiter);
            }
            output.AppendJoin(skeleton.Delimiter, cells).Append(row.Ending);
        }
        return TextCodecSupport.EncodeUtf8(output.ToString(), skeleton.HasBom);
    }

    private static int? ResolveColumn(string? value, string[] headers, int width)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var match = Array.FindIndex(headers, header => string.Equals(header, value, StringComparison.OrdinalIgnoreCase));
        if (match >= 0)
            return match;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < width)
            return index;
        throw new CommandException("invalid_csv_column", $"CSV column '{value}' was not found.");
    }

    private static int? FindHeader(string[] headers, string[] names, int? source = null, int? target = null)
    {
        for (var i = 0; i < headers.Length; i++)
        {
            if (i != source && i != target && names.Contains(headers[i], StringComparer.OrdinalIgnoreCase))
                return i;
        }
        return null;
    }

    private static string ReadCell(CsvRow row, int column) => column < row.Cells.Length ? Decode(row.Cells[column]) : "";

    private static string Decode(string cell) =>
        cell.StartsWith('"') ? cell[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal) : cell;

    private static string Encode(string value, char delimiter) =>
        value.IndexOfAny([delimiter, '"', '\r', '\n']) >= 0
        || (value.Length > 0 && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1])))
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;

    private static List<CsvRow> ReadRows(string text, char delimiter, CancellationToken token)
    {
        var rows = new List<CsvRow>();
        var position = 0;
        while (position < text.Length)
        {
            token.ThrowIfCancellationRequested();
            var cells = new List<string>();
            while (true)
            {
                var start = position;
                if (position < text.Length && text[position] == '"')
                {
                    position++;
                    while (true)
                    {
                        var quote = text.IndexOf('"', position);
                        if (quote < 0)
                            throw new CommandException("invalid_csv", "A quoted CSV cell is missing its closing quote.");
                        position = quote + 1;
                        if (position == text.Length || text[position] != '"')
                            break;
                        position++;
                    }
                    if (position < text.Length && text[position] != delimiter && text[position] is not ('\r' or '\n'))
                        throw new CommandException("invalid_csv", "Unexpected text after a quoted CSV cell.");
                }
                else
                {
                    while (position < text.Length && text[position] != delimiter && text[position] is not ('\r' or '\n'))
                        position++;
                }

                cells.Add(text[start..position]);
                if (position == text.Length || text[position] != delimiter)
                    break;
                position++;
            }

            var end = position;
            if (position < text.Length && text[position++] == '\r' && position < text.Length && text[position] == '\n')
                position++;
            rows.Add(new(cells.ToArray(), text[end..position]));
        }
        return rows;
    }
}
