using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Documents;

namespace PawlyCAT.Core.Segments;

public static class SegmentSearch
{
    public static IReadOnlyList<SegmentSearchHit> Find(IEnumerable<SegmentDto> segments, SegmentSearchOptions options)
    {
        Validate(options.SearchText, options.StatusFilter);
        if (!Enum.IsDefined(options.Field))
            throw new CommandException("validation_error", "Unknown segment search field.");

        var hits = new List<SegmentSearchHit>();
        foreach (var segment in segments.OrderBy(segment => segment.Seq))
        {
            if (!MatchesStatus(segment.Status, options.StatusFilter)) continue;
            if (options.Field is SegmentSearchField.Source or SegmentSearchField.Both)
                AddHits(segment, SegmentSearchField.Source, segment.SourceText);
            if (options.Field is SegmentSearchField.Target or SegmentSearchField.Both)
                AddHits(segment, SegmentSearchField.Target, segment.TargetText);
        }
        return hits;

        void AddHits(SegmentDto segment, SegmentSearchField field, string value)
        {
            var text = segment.HasTags ? OfficeInlineText.VisibleText(value) : value;
            foreach (var start in MatchStarts(text, options.SearchText, options.MatchCase))
                hits.Add(new(segment.Id, field, start, options.SearchText.Length));
        }
    }

    internal static void Validate(string searchText, SegmentSearchStatusFilter statusFilter)
    {
        if (string.IsNullOrEmpty(searchText))
            throw new CommandException("validation_error", "SearchText must not be empty.");
        if (!Enum.IsDefined(statusFilter))
            throw new CommandException("validation_error", "Unknown segment status filter.");
    }

    internal static bool MatchesStatus(SegmentStatus status, SegmentSearchStatusFilter filter) =>
        filter == SegmentSearchStatusFilter.All
        || (status == SegmentStatus.Confirmed) == (filter == SegmentSearchStatusFilter.Confirmed);

    internal static IEnumerable<int> MatchStarts(string text, string search, bool matchCase)
    {
        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (var offset = 0; offset < text.Length;)
        {
            var start = text.IndexOf(search, offset, comparison);
            if (start < 0) yield break;
            yield return start;
            offset = start + search.Length;
        }
    }
}
