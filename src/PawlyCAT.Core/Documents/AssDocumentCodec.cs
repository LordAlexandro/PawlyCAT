namespace PawlyCAT.Core.Documents;

internal sealed class AssDocumentCodec : SubtitleDocumentCodec
{
    public override DocumentFormatInfo FormatInfo { get; } = new("ass", ["ass", "ssa"], true, true);
    protected override bool IsAss => true;

    protected override IReadOnlyList<Slice> Read(string text, CancellationToken token)
    {
        var cues = new List<Slice>();
        var inEvents = false;
        string[] columns = [];
        var start = -1;
        var end = -1;
        var style = -1;
        var name = -1;
        foreach (var line in ReadLines(text, token))
        {
            var value = line.Text.TrimStart();
            if (value.StartsWith('['))
            {
                inEvents = value.TrimEnd().Equals("[Events]", StringComparison.OrdinalIgnoreCase);
                columns = [];
                continue;
            }
            if (!inEvents)
                continue;

            if (value.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
            {
                columns = value[7..].Split(',', StringSplitOptions.TrimEntries);
                start = FindColumn(columns, "Start");
                end = FindColumn(columns, "End");
                style = FindColumn(columns, "Style");
                name = FindColumn(columns, "Name");
                if (name < 0)
                    name = FindColumn(columns, "Actor");
                continue;
            }
            if (columns.Length == 0 || start < 0 || end < 0 || !columns[^1].Equals("Text", StringComparison.OrdinalIgnoreCase)
                || !value.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
                continue;

            const int prefixLength = 9;
            var fields = value[prefixLength..].Split(',', columns.Length);
            if (fields.Length != columns.Length || string.IsNullOrWhiteSpace(fields[^1]))
                continue;

            var who = style < 0 ? "" : fields[style].Trim();
            if (name >= 0 && fields[name].Trim() is { Length: > 0 } actor)
                who = who.Length == 0 ? actor : $"{who}/{actor}";
            var timing = $"{fields[start].Trim()}\u2192{fields[end].Trim()}";
            var location = who.Length == 0 ? timing : $"{who} \u00b7 {timing}";
            cues.Add(CreateCue(text, line.End - fields[^1].Length, line.End, location, ""));
        }
        return cues;
    }

    private static int FindColumn(string[] columns, string field) =>
        Array.FindIndex(columns, column => column.Equals(field, StringComparison.OrdinalIgnoreCase));
}
