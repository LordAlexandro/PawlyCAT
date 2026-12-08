using System.Text;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed record SourceTextRun(
    int Start,
    int Length,
    string Text,
    bool IsHighlighted,
    IReadOnlyList<TbEntryDto> Entries,
    string? TooltipText)
{
    public int End => Start + Length;
}

public static class TbSpanHelper
{
    public static IReadOnlyList<SourceTextRun> BuildVisibleSourceRuns(
        string? sourceText,
        IReadOnlyList<TbMatchDto>? matches,
        bool hideOfficeTags,
        bool showWhitespaceMarkers)
    {
        if (string.IsNullOrEmpty(sourceText))
            return [];

        if (!hideOfficeTags)
        {
            var rawRuns = BuildSourceRuns(sourceText, matches);
            if (!showWhitespaceMarkers)
                return rawRuns;

            return rawRuns
                .Select(r => r with { Text = OfficeTagMapper.FormatWhitespaceMarkers(r.Text) })
                .ToArray();
        }

        var projection = OfficeTagMapper.ExtractVisibleTextWithSourceMap(sourceText);
        var visibleText = projection.VisibleText;
        if (string.IsNullOrEmpty(visibleText))
            return [];

        IReadOnlyList<TbMatchDto>? mappedMatches = null;
        if (matches is { Count: > 0 } && projection.RawToVisibleStart.Length == sourceText.Length)
        {
            var projectedList = new List<TbMatchDto>(matches.Count);
            foreach (var match in matches)
            {
                if (match.Spans is null || match.Spans.Count == 0)
                    continue;

                var projectedSpans = new List<TbTermSpanDto>(match.Spans.Count);
                foreach (var span in match.Spans)
                {
                    if (span.Length <= 0 || span.Start < 0 || span.Start >= sourceText.Length)
                        continue;

                    var rawEnd = Math.Min(sourceText.Length, span.Start + span.Length);
                    if (rawEnd <= span.Start)
                        continue;

                    var visStart = projection.RawToVisibleStart[span.Start];
                    var visEnd = projection.RawToVisibleEnd[rawEnd - 1];
                    if (visEnd > visStart && visStart >= 0 && visEnd <= visibleText.Length)
                        projectedSpans.Add(new TbTermSpanDto(visStart, visEnd - visStart));
                }

                if (projectedSpans.Count > 0)
                    projectedList.Add(match with { Spans = projectedSpans });
            }

            if (projectedList.Count > 0)
                mappedMatches = projectedList;
        }

        var visibleRuns = BuildSourceRuns(visibleText, mappedMatches);
        if (!showWhitespaceMarkers)
            return visibleRuns;

        return visibleRuns
            .Select(r => r with { Text = OfficeTagMapper.FormatWhitespaceMarkers(r.Text) })
            .ToArray();
    }

    public static IReadOnlyList<SourceTextRun> BuildSourceRuns(
        string? sourceText,
        IReadOnlyList<TbMatchDto>? matches)
    {
        if (string.IsNullOrEmpty(sourceText))
        {
            return [];
        }

        if (matches is null || matches.Count == 0)
        {
            return [new SourceTextRun(0, sourceText.Length, sourceText, false, [], null)];
        }

        var rawSpans = new List<(int Start, int End, TbEntryDto Entry)>();
        foreach (var match in matches)
        {
            if (match.Spans is null || match.Spans.Count == 0)
            {
                continue;
            }

            foreach (var span in match.Spans)
            {
                if (span.Length <= 0 || span.Start < 0 || span.Start >= sourceText.Length)
                {
                    continue;
                }

                var end = Math.Min(sourceText.Length, span.Start + span.Length);
                if (end > span.Start)
                {
                    rawSpans.Add((span.Start, end, match.Entry));
                }
            }
        }

        if (rawSpans.Count == 0)
        {
            return [new SourceTextRun(0, sourceText.Length, sourceText, false, [], null)];
        }

        rawSpans.Sort((a, b) =>
        {
            var startCompare = a.Start.CompareTo(b.Start);
            return startCompare != 0 ? startCompare : b.End.CompareTo(a.End);
        });

        var merged = new List<(int Start, int End, List<TbEntryDto> Entries)>();
        var currentStart = rawSpans[0].Start;
        var currentEnd = rawSpans[0].End;
        var currentEntries = new List<TbEntryDto> { rawSpans[0].Entry };

        for (var i = 1; i < rawSpans.Count; i++)
        {
            var next = rawSpans[i];
            if (next.Start <= currentEnd)
            {
                if (next.End > currentEnd)
                {
                    currentEnd = next.End;
                }

                if (currentEntries.All(e => e.Id != next.Entry.Id))
                {
                    currentEntries.Add(next.Entry);
                }
            }
            else
            {
                merged.Add((currentStart, currentEnd, currentEntries));
                currentStart = next.Start;
                currentEnd = next.End;
                currentEntries = [next.Entry];
            }
        }

        merged.Add((currentStart, currentEnd, currentEntries));

        var runs = new List<SourceTextRun>(merged.Count * 2 + 1);
        var cursor = 0;

        foreach (var item in merged)
        {
            if (item.Start > cursor)
            {
                var plainLength = item.Start - cursor;
                runs.Add(new SourceTextRun(
                    cursor,
                    plainLength,
                    sourceText.Substring(cursor, plainLength),
                    false,
                    [],
                    null));
            }

            var highlightLength = item.End - item.Start;
            var entries = item.Entries.ToArray();
            runs.Add(new SourceTextRun(
                item.Start,
                highlightLength,
                sourceText.Substring(item.Start, highlightLength),
                true,
                entries,
                FormatEntriesTooltip(entries)));
            cursor = item.End;
        }

        if (cursor < sourceText.Length)
        {
            runs.Add(new SourceTextRun(
                cursor,
                sourceText.Length - cursor,
                sourceText.Substring(cursor),
                false,
                [],
                null));
        }

        return runs;
    }

    public static string FormatEntryTooltip(TbEntryDto entry)
    {
        var sb = new StringBuilder();
        sb.Append(entry.SourceTerm).Append(" → ").Append(entry.TargetTerm);

        var tags = new List<string>();
        if (!string.IsNullOrWhiteSpace(entry.Domain))
        {
            tags.Add(entry.Domain.Trim());
        }
        if (entry.CaseSensitive)
        {
            tags.Add(Loc.T("Loc.TbPanel.CaseSensitiveBadge"));
        }
        if (tags.Count > 0)
        {
            sb.Append("  [").Append(string.Join(" · ", tags)).Append(']');
        }

        if (!string.IsNullOrWhiteSpace(entry.Note))
        {
            sb.AppendLine().Append(Loc.F("Loc.TbPanel.NotePrefixFormat", entry.Note.Trim()));
        }

        return sb.ToString();
    }

    public static string FormatEntriesTooltip(IReadOnlyList<TbEntryDto> entries)
    {
        if (entries.Count == 0)
        {
            return string.Empty;
        }

        if (entries.Count == 1)
        {
            return FormatEntryTooltip(entries[0]);
        }

        return string.Join(Environment.NewLine + "────────" + Environment.NewLine, entries.Select(FormatEntryTooltip));
    }
}
