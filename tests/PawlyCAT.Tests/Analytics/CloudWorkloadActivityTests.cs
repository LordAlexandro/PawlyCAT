using PawlyCAT.Core.Accounts;
using PawlyCAT.Core.Analytics;

namespace PawlyCAT.Tests.Analytics;

public sealed class CloudWorkloadActivityTests
{
    private static readonly DateOnly First = new(2026, 12, 6);
    private static readonly DateOnly Second = First.AddDays(1);
    private static readonly DateTimeOffset CapturedAt = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ComparisonRequiresTheSameDailyDistributionEvenWhenTotalsMatch()
    {
        var first = new CloudWorkloadSnapshot(CapturedAt, 20, 2, [new(First, 20, 2)]);
        var second = first with { Days = [new(Second, 20, 2)] };
        Assert.False(CloudWorkloadActivity.Matches(first, second));
        Assert.False(CloudWorkloadActivity.Matches(first, second with { Days = null }));
        Assert.True(CloudWorkloadActivity.Matches(first, first with { CapturedAt = CapturedAt.AddHours(1) }));
        Assert.False(CloudWorkloadActivity.Matches(first with { Days = [] }, first with { Days = null }));
    }

    [Fact]
    public void RestoreShowsCloudDatesAndAddsOnlySubsequentDeviceActivity()
    {
        var cloud = new CloudWorkloadSnapshot(CapturedAt, 80, 8, [new(First, 60, 6)]);
        var baseline = new CloudWorkloadSnapshot(CapturedAt, 30, 3, [new(Second, 30, 3)]);
        Assert.Same(cloud, CloudWorkloadActivity.Combine(cloud, baseline, baseline));

        var device = baseline with { WordCount = 40, SegmentCount = 4, Days = [new(Second, 40, 4)] };
        var effective = CloudWorkloadActivity.Combine(cloud, baseline, device);
        var summary = CloudWorkloadActivity.Render(effective,
            TranslationActivityAggregator.BuildFromDailyCounts(device.Days!, 40, 4, 53, Second));
        Assert.Equal(90, summary.TotalWords);
        Assert.Equal(9, summary.TotalSegments);
        Assert.Equal(70, summary.WindowWords);
        Assert.Equal(2, summary.ActiveDays);
        Assert.Equal(60, summary.Days.Single(day => day.Date == First).WordCount);
        Assert.Equal(10, summary.Days.Single(day => day.Date == Second).WordCount);
        Assert.Equal(90, summary.Days.Single(day => day.Date == Second).CumulativeWords);
        Assert.Equal(70, summary.Weeks[^1].WordCount);
        Assert.True(CloudWorkloadActivity.Matches(effective,
            CloudWorkloadActivity.Combine(effective, device, device)));
    }

    [Fact]
    public void LegacyTotalsCanBeRestoredWithoutAssigningThemToADate()
    {
        var legacy = new CloudWorkloadSnapshot(CapturedAt, 70, 7);
        var device = TranslationActivityAggregator.BuildFromDailyCounts([], 0, 0, 53, Second);
        var baseline = CloudWorkloadActivity.FromDevice(device);
        var effective = CloudWorkloadActivity.Combine(legacy, baseline, baseline);

        Assert.Null(effective.Days);
        var summary = CloudWorkloadActivity.Render(effective, device);
        Assert.Equal(70, summary.TotalWords);
        Assert.Equal(0, summary.WindowWords);
        Assert.All(summary.Days, day => Assert.Equal(0, day.WordCount));
    }

    [Fact]
    public void SnapshotCannotRenderDailyCountsLargerThanItsTotals()
    {
        var invalid = new CloudWorkloadSnapshot(CapturedAt, 5, 1, [new(First, 6, 1)]);
        var device = TranslationActivityAggregator.BuildFromDailyCounts([], 0, 0, 53, Second);
        Assert.Throws<InvalidDataException>(() => CloudWorkloadActivity.Render(invalid, device));
    }
}
