using System.Text;
using System.Xml;
using PawlyCAT.Core.Documents;

namespace PawlyCAT.Core.Segments;

internal static class SegmentReplacementText
{
    public static SegmentReplacePreviewRow? Preview(string format, SegmentDto segment, SegmentReplacePreviewInput input)
    {
        var target = segment.TargetText;
        List<string?>? runs = null;
        if (segment.HasTags && OfficeInlineText.TryParse(target, out var parsedRuns)) runs = parsedRuns;
        var visible = segment.HasTags
            ? runs is null ? OfficeDocumentCodec.StripTags(target) : string.Concat(runs)
            : target;
        var matches = SegmentSearch.MatchStarts(visible, input.SearchText, input.MatchCase).ToArray();
        if (matches.Length == 0) return null;

        var after = target;
        var code = Validate(format, segment, target);
        if (code is null)
        {
            if (runs is null)
            {
                after = visible.Replace(input.SearchText, input.ReplacementText,
                    input.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
            }
            else if (HasValidXmlCharacters(input.ReplacementText))
            {
                code = ReplaceRuns(runs, matches, input.SearchText.Length, input.ReplacementText);
                if (code is null && string.Concat(runs) != visible)
                    after = OfficeInlineText.Serialize(runs);
            }
            else
            {
                code = "invalid_xml_characters";
            }
            code ??= Validate(format, segment, after);
        }

        return new(segment.Id, segment.Seq, segment.Location, target, segment.Status, segment.UpdatedAt, after, code);
    }

    public static string? Validate(string format, SegmentDto segment, string target)
    {
        if (!HasValidXmlCharacters(target)) return "invalid_xml_characters";
        if (format == "txt") return target.IndexOfAny(['\r', '\n']) >= 0 ? "txt_multiline" : null;
        if (segment.HasTags && target.Length > 0
            && (!OfficeInlineText.TryParse(segment.SourceText, out var source)
                || !OfficeInlineText.TryParse(target, out var translation)
                || !OfficeInlineText.HasSchema(source, translation)))
            return "office_invalid_tags";
        return null;
    }

    private static bool HasValidXmlCharacters(string text)
    {
        try { XmlConvert.VerifyXmlChars(text); return true; }
        catch (XmlException) { return false; }
    }

    private static string? ReplaceRuns(List<string?> runs, int[] matches, int length, string replacement)
    {
        var start = 0;
        var matchIndex = 0;
        for (var index = 0; index < runs.Count; index++)
        {
            if (runs[index] is not { } run) continue;
            var end = start + run.Length;
            if (matchIndex < matches.Length && matches[matchIndex] < end)
            {
                var result = new StringBuilder();
                var copied = 0;
                while (matchIndex < matches.Length && matches[matchIndex] < end)
                {
                    var offset = matches[matchIndex++] - start;
                    if (offset + length > run.Length)
                    {
                        var boundary = end;
                        for (var next = index + 1; next < runs.Count && boundary < start + offset + length; next++)
                        {
                            if (runs[next] is not { } following) return "office_protected_boundary";
                            boundary += following.Length;
                        }
                        return "office_tag_boundary";
                    }
                    result.Append(run, copied, offset - copied).Append(replacement);
                    copied = offset + length;
                }
                var translated = result.Append(run, copied, run.Length - copied).ToString();
                if (!HasValidXmlCharacters(translated)) return "invalid_xml_characters";
                runs[index] = translated;
            }
            start = end;
        }
        return null;
    }
}
