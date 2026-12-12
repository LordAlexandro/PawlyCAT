using PawlyCAT.Core.Analytics;

namespace PawlyCAT.Core.Accounts;

public static class CloudWorkloadActivity
{
    private const int MaximumDays = 53 * 7;

    public static CloudWorkloadSnapshot FromDevice(TranslationActivitySummaryDto summary) =>
        new(DateTimeOffset.UtcNow, summary.TotalWords, summary.TotalSegments, summary.Days
            .Where(day => !day.IsFuture && (day.WordCount > 0 || day.SegmentCount > 0))
            .TakeLast(MaximumDays)
            .Select(day => new TranslationActivityDailyCount(day.Date, day.WordCount, day.SegmentCount))
            .ToArray());

    public static bool Matches(CloudWorkloadSnapshot left, CloudWorkloadSnapshot? right) =>
        right is not null && left.WordCount == right.WordCount && left.SegmentCount == right.SegmentCount &&
        (left.Days is null ? right.Days is null : right.Days is not null && left.Days.SequenceEqual(right.Days));

    public static CloudWorkloadSnapshot Combine(CloudWorkloadSnapshot restored, CloudWorkloadSnapshot baseline,
        CloudWorkloadSnapshot device)
    {
        EnsureValid(restored);
        EnsureValid(baseline);
        EnsureValid(device);

        var addedWords = Math.Max(0, device.WordCount - baseline.WordCount);
        var addedSegments = Math.Max(0, device.SegmentCount - baseline.SegmentCount);
        if (restored.Days is null)
        {
            // Legacy backups have no dates to restore. Retain only dates we can verify on this device.
            var combined = new CloudWorkloadSnapshot(addedWords > 0 || addedSegments > 0 ? device.CapturedAt : restored.CapturedAt,
                checked(restored.WordCount + addedWords), checked(restored.SegmentCount + addedSegments));
            return device.Days is { Count: > 0 } days && days.Sum(day => day.WordCount) <= combined.WordCount &&
                days.Sum(day => (long)day.SegmentCount) <= combined.SegmentCount
                ? combined with { Days = days }
                : combined;
        }

        var localBaseline = (baseline.Days ?? device.Days ?? []).ToDictionary(day => day.Date);
        var daily = restored.Days.ToDictionary(day => day.Date);
        long datedWords = 0;
        long datedSegments = 0;
        foreach (var current in device.Days ?? [])
        {
            var original = localBaseline.GetValueOrDefault(current.Date);
            var words = Math.Max(0, current.WordCount - (original?.WordCount ?? 0));
            var segments = Math.Max(0, current.SegmentCount - (original?.SegmentCount ?? 0));
            if (words == 0 && segments == 0)
                continue;

            var previous = daily.GetValueOrDefault(current.Date);
            daily[current.Date] = new(current.Date, checked((previous?.WordCount ?? 0) + words),
                checked((previous?.SegmentCount ?? 0) + segments));
            datedWords = checked(datedWords + words);
            datedSegments = checked(datedSegments + segments);
        }

        // Totals also cover earlier activity outside the date window.
        addedWords = Math.Max(addedWords, datedWords);
        addedSegments = Math.Max(addedSegments, datedSegments);
        if (addedWords == 0 && addedSegments == 0)
            return restored;

        var result = new CloudWorkloadSnapshot(device.CapturedAt, checked(restored.WordCount + addedWords),
            checked(restored.SegmentCount + addedSegments), daily.Values.OrderBy(day => day.Date).TakeLast(MaximumDays).ToArray());
        EnsureValid(result);
        return result;
    }

    public static TranslationActivitySummaryDto Render(CloudWorkloadSnapshot effective, TranslationActivitySummaryDto device)
    {
        EnsureValid(effective);
        return effective.Days is { } days
            ? TranslationActivityAggregator.BuildFromDailyCounts(days, effective.WordCount, effective.SegmentCount,
                device.Weeks.Count, device.WindowEnd)
            : device with { TotalWords = effective.WordCount, TotalSegments = effective.SegmentCount };
    }

    private static void EnsureValid(CloudWorkloadSnapshot snapshot)
    {
        if (snapshot.WordCount < 0 || snapshot.SegmentCount < 0 || snapshot.Days is { Count: > MaximumDays })
            throw new InvalidDataException("The workload totals or daily history are invalid.");

        var remainingWords = snapshot.WordCount;
        var remainingSegments = snapshot.SegmentCount;
        DateOnly? previous = null;
        foreach (var day in snapshot.Days ?? [])
        {
            if (day is null || day.WordCount < 0 || day.WordCount > remainingWords ||
                day.SegmentCount < 0 || day.SegmentCount > remainingSegments || day.SegmentCount > int.MaxValue / 7 ||
                (day.WordCount == 0 && day.SegmentCount == 0) || day.Date <= previous)
                throw new InvalidDataException("The workload totals or daily history are invalid.");

            previous = day.Date;
            remainingWords -= day.WordCount;
            remainingSegments -= day.SegmentCount;
        }
    }
}
