using System.Text.RegularExpressions;

namespace PawlyCAT.Core.Documents;

internal sealed partial class SrtDocumentCodec : SubtitleDocumentCodec
{
    private static readonly HashSet<string> Tags = new(StringComparer.OrdinalIgnoreCase) { "i", "b", "u", "font" };

    public override DocumentFormatInfo FormatInfo { get; } = new("srt", ["srt"], true, true);
    protected override IReadOnlySet<string> PairedTags => Tags;

    [GeneratedRegex(@"^[ \t]*(\d{2,}:\d{2}:\d{2},\d{3})[ \t]+-->[ \t]+(\d{2,}:\d{2}:\d{2},\d{3})(?:[ \t].*)?$")]
    private static partial Regex Timing();

    protected override IReadOnlyList<Slice> Read(string text, CancellationToken token)
    {
        var cues = new List<Slice>();
        foreach (var block in ReadBlocks(text, token))
        {
            var label = block[0].Text.Trim();
            var indexed = label.All(char.IsAsciiDigit);
            var timing = indexed ? 1 : 0;
            if (block.Length <= timing + 1 || Timing().Match(block[timing].Text) is not { Success: true } match)
                continue;
            var location = $"#{(indexed ? label : (cues.Count + 1).ToString())} \u00b7 {match.Groups[1].Value}\u2192{match.Groups[2].Value}";
            cues.Add(CreateCue(text, block[timing + 1].Start, block[^1].End, location, block[timing].Ending));
        }
        return cues;
    }
}
