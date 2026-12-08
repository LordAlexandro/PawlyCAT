using System.Text.RegularExpressions;

namespace PawlyCAT.Core.Documents;

internal sealed partial class WebVttDocumentCodec : SubtitleDocumentCodec
{
    private static readonly HashSet<string> Tags = new(StringComparer.OrdinalIgnoreCase) { "c", "i", "b", "u", "v", "lang", "ruby", "rt" };

    public override DocumentFormatInfo FormatInfo { get; } = new("vtt", ["vtt"], true, true);
    protected override IReadOnlySet<string> PairedTags => Tags;

    [GeneratedRegex(@"^[ \t]*((?:\d{2,}:)?\d{2}:\d{2}\.\d{3})[ \t]+-->[ \t]+((?:\d{2,}:)?\d{2}:\d{2}\.\d{3})(?:[ \t].*)?$")]
    private static partial Regex Timing();

    protected override IReadOnlyList<Slice> Read(string text, CancellationToken token)
    {
        var cues = new List<Slice>();
        foreach (var block in ReadBlocks(text, token))
        {
            var first = block[0].Text;
            if (first is "WEBVTT" or "NOTE" or "STYLE" or "REGION"
                || first.StartsWith("WEBVTT ", StringComparison.Ordinal) || first.StartsWith("WEBVTT\t", StringComparison.Ordinal)
                || first.StartsWith("NOTE ", StringComparison.Ordinal) || first.StartsWith("NOTE\t", StringComparison.Ordinal))
                continue;

            var timing = 0;
            var match = Timing().Match(first);
            if (!match.Success && block.Length > 1)
                match = Timing().Match(block[++timing].Text);
            if (!match.Success || block.Length <= timing + 1)
                continue;
            var label = timing == 0 ? $"#{cues.Count + 1}" : first;
            var location = $"{label} \u00b7 {match.Groups[1].Value}\u2192{match.Groups[2].Value}";
            cues.Add(CreateCue(text, block[timing + 1].Start, block[^1].End, location, block[timing].Ending));
        }
        return cues;
    }
}
