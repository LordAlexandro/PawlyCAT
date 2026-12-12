namespace PawlyCAT.Core.Analytics;

public sealed record TranslationActivityRecord(
    DateTimeOffset ActivityAtUtc,
    int WordCount,
    string Status);

public sealed record TranslationActivityDailyCount(DateOnly Date, long WordCount, int SegmentCount);

public sealed record TranslationActivityDayDto(
    DateOnly Date,
    long WordCount,
    int SegmentCount,
    int IntensityLevel,
    bool IsFuture,
    long CumulativeWords = 0,
    int CumulativeIntensityLevel = 0);

public sealed record TranslationActivityWeekDto(
    DateOnly WeekStart,
    DateOnly WeekEnd,
    long WordCount,
    int SegmentCount,
    long CumulativeWords,
    int IntensityLevel);

public sealed record TranslationActivitySummaryDto(
    DateOnly WindowStart,
    DateOnly WindowEnd,
    long TotalWords,
    long WindowWords,
    long PeakDayWords,
    DateOnly? PeakDayDate,
    int ActiveDays,
    int LongestStreakDays,
    int CurrentStreakDays,
    IReadOnlyList<TranslationActivityDayDto> Days,
    IReadOnlyList<TranslationActivityWeekDto> Weeks,
    long TotalSegments = 0);

public static class TranslationActivityAggregator
{
    public static TranslationActivitySummaryDto Build(
        IEnumerable<TranslationActivityRecord> records,
        int weeks = 53,
        DateOnly? todayLocal = null,
        TimeZoneInfo? timeZone = null)
    {
        ArgumentNullException.ThrowIfNull(records);

        var tz = timeZone ?? TimeZoneInfo.Local;
        var today = todayLocal ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz).DateTime);

        var dailyWords = new Dictionary<DateOnly, long>();
        var dailySegments = new Dictionary<DateOnly, int>();
        long totalWords = 0;
        long totalSegments = 0;

        foreach (var record in records)
        {
            if (record.WordCount <= 0)
                continue;

            var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(record.ActivityAtUtc, tz).DateTime);
            totalWords += record.WordCount;
            totalSegments++;
            dailyWords[localDate] = dailyWords.GetValueOrDefault(localDate) + record.WordCount;
            dailySegments[localDate] = dailySegments.GetValueOrDefault(localDate) + 1;
        }

        return BuildSummary(dailyWords, dailySegments, totalWords, totalSegments, weeks, today, undatedWords: 0);
    }

    public static TranslationActivitySummaryDto BuildFromDailyCounts(
        IReadOnlyList<TranslationActivityDailyCount> days, long totalWords, long totalSegments,
        int weeks, DateOnly today)
    {
        var dailyWords = days.ToDictionary(day => day.Date, day => day.WordCount);
        var dailySegments = days.ToDictionary(day => day.Date, day => day.SegmentCount);
        var undatedWords = checked(totalWords - dailyWords.Values.Sum());
        return BuildSummary(dailyWords, dailySegments, totalWords, totalSegments, weeks, today, undatedWords);
    }

    private static TranslationActivitySummaryDto BuildSummary(
        Dictionary<DateOnly, long> dailyWords, Dictionary<DateOnly, int> dailySegments,
        long totalWords, long totalSegments, int weeks, DateOnly today, long undatedWords)
    {
        var clampedWeeks = Math.Clamp(weeks, 4, 104);
        var endWeekStart = today.AddDays(-(int)today.DayOfWeek);
        var windowStart = endWeekStart.AddDays(-7 * (clampedWeeks - 1));
        long peakDayWords = 0;
        DateOnly? peakDayDate = null;
        var activeDates = dailyWords
            .Where(kv => kv.Value > 0)
            .OrderBy(kv => kv.Key)
            .Select(kv => kv.Key)
            .ToArray();

        foreach (var date in activeDates)
        {
            var words = dailyWords[date];
            if (words > peakDayWords)
            {
                peakDayWords = words;
                peakDayDate = date;
            }
        }

        var longestStreakDays = ComputeLongestStreak(activeDates);
        var currentStreakDays = ComputeCurrentStreak(dailyWords, today);

        long windowWords = 0;
        var priorWords = undatedWords;

        foreach (var (date, words) in dailyWords)
        {
            if (words <= 0)
                continue;

            if (date < windowStart)
            {
                priorWords += words;
            }
            else if (date <= today)
            {
                windowWords += words;
            }
        }

        var totalDays = clampedWeeks * 7;
        var days = new List<TranslationActivityDayDto>(totalDays);
        long runningDayCumulative = priorWords;
        for (var i = 0; i < totalDays; i++)
        {
            var date = windowStart.AddDays(i);
            if (date > today)
            {
                days.Add(new TranslationActivityDayDto(date, 0, 0, 0, IsFuture: true, CumulativeWords: 0, CumulativeIntensityLevel: 0));
                continue;
            }

            var words = dailyWords.GetValueOrDefault(date);
            var segs = dailySegments.GetValueOrDefault(date);
            runningDayCumulative += words;
            days.Add(new TranslationActivityDayDto(
                date,
                words,
                segs,
                ComputeDailyIntensity(words),
                IsFuture: false,
                CumulativeWords: runningDayCumulative,
                CumulativeIntensityLevel: ComputeRelativeIntensity(runningDayCumulative, totalWords)));
        }

        var rawWeeks = new List<(DateOnly WeekStart, DateOnly WeekEnd, long WordCount, int SegmentCount, long CumulativeWords)>(clampedWeeks);
        long runningCumulative = priorWords;

        for (var w = 0; w < clampedWeeks; w++)
        {
            var weekStart = windowStart.AddDays(w * 7);
            var rawEnd = weekStart.AddDays(6);
            var weekEnd = rawEnd > today ? today : rawEnd;
            if (weekEnd < weekStart)
                weekEnd = weekStart;

            long weekWords = 0;
            var weekSegments = 0;
            for (var d = 0; d < 7; d++)
            {
                var date = weekStart.AddDays(d);
                if (date > today)
                    break;

                weekWords += dailyWords.GetValueOrDefault(date);
                weekSegments += dailySegments.GetValueOrDefault(date);
            }

            runningCumulative += weekWords;
            rawWeeks.Add((weekStart, weekEnd, weekWords, weekSegments, runningCumulative));
        }

        var weeksList = rawWeeks
            .Select(w => new TranslationActivityWeekDto(
                w.WeekStart,
                w.WeekEnd,
                w.WordCount,
                w.SegmentCount,
                w.CumulativeWords,
                ComputeWeeklyIntensity(w.WordCount)))
            .ToArray();

        return new TranslationActivitySummaryDto(
            WindowStart: windowStart,
            WindowEnd: today,
            TotalWords: totalWords,
            WindowWords: windowWords,
            PeakDayWords: peakDayWords,
            PeakDayDate: peakDayDate,
            ActiveDays: activeDates.Length,
            LongestStreakDays: longestStreakDays,
            CurrentStreakDays: currentStreakDays,
            Days: days.AsReadOnly(),
            Weeks: weeksList,
            TotalSegments: totalSegments);
    }

    private static int ComputeLongestStreak(DateOnly[] sortedActiveDates)
    {
        if (sortedActiveDates.Length == 0)
            return 0;

        var longest = 1;
        var current = 1;
        for (var i = 1; i < sortedActiveDates.Length; i++)
        {
            if (sortedActiveDates[i] == sortedActiveDates[i - 1].AddDays(1))
            {
                current++;
                if (current > longest)
                    longest = current;
            }
            else
            {
                current = 1;
            }
        }

        return longest;
    }

    private static int ComputeCurrentStreak(Dictionary<DateOnly, long> dailyWords, DateOnly today)
    {
        var cursor = dailyWords.GetValueOrDefault(today) > 0
            ? today
            : today.AddDays(-1);

        var streak = 0;
        while (dailyWords.GetValueOrDefault(cursor) > 0)
        {
            streak++;
            cursor = cursor.AddDays(-1);
        }

        return streak;
    }

    private static int ComputeDailyIntensity(long words)
    {
        if (words <= 0) return 0;
        if (words <= 200) return 1;
        if (words <= 700) return 2;
        if (words <= 1500) return 3;
        if (words <= 3000) return 4;
        return 5;
    }

    private static int ComputeWeeklyIntensity(long weekWords)
    {
        if (weekWords <= 0) return 0;
        if (weekWords <= 1400) return 1;
        if (weekWords <= 4900) return 2;
        if (weekWords <= 10500) return 3;
        if (weekWords <= 21000) return 4;
        return 5;
    }

    private static int ComputeRelativeIntensity(long value, long maxValue)
    {
        if (value <= 0 || maxValue <= 0)
            return 0;

        var ratio = (double)value / maxValue;
        if (ratio <= 0.20) return 1;
        if (ratio <= 0.40) return 2;
        if (ratio <= 0.60) return 3;
        if (ratio <= 0.80) return 4;
        return 5;
    }
}
