using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using Microsoft.Data.Sqlite;
using PawlyCAT.Core;
using PawlyCAT.Core.Analytics;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace PawlyCAT.Tests.Analytics;

public sealed class TranslationActivityTests : IDisposable
{
    private readonly string _tempDir;

    public TranslationActivityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "pawlycat-activity-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void TextUnitCounter_CountsMixedCjkAndLatinAndIgnoresInlineTags()
    {
        Assert.Equal(19, TextUnitCounter.CountUnits("● ROS支持：我们的SDK全面支持ROS（机器人操作系统）"));
        Assert.Equal(3, TextUnitCounter.CountUnits("""<x id="1"/><g id="2">● ROS</g><g id="3">支持</g>"""));
        Assert.Equal(5, TextUnitCounter.CountUnits("Open-source SDK v2.0 doesn't fail."));
        Assert.Equal(0, TextUnitCounter.CountUnits(null));
        Assert.Equal(0, TextUnitCounter.CountUnits("   \t\r\n  "));
        Assert.Equal(0, TextUnitCounter.CountUnits("""<x id="1"/><g id="2"></g>"""));
        Assert.Equal(0, TextUnitCounter.CountUnits("... --- !!! ，。？！"));
    }

    [Fact]
    public void Aggregator_Builds53WeekGridStreaksAndCumulativeTotals()
    {
        var tz = TimeZoneInfo.Utc;
        var today = new DateOnly(2026, 11, 30); // Monday
        var records = new[]
        {
            // Outside window (> 53 weeks ago) -> included in TotalWords & initial CumulativeWords
            new TranslationActivityRecord(new DateTimeOffset(2025, 10, 1, 12, 0, 0, TimeSpan.Zero), 40, "Confirmed"),
            // 3-day streak in Nov
            new TranslationActivityRecord(new DateTimeOffset(2026, 11, 10, 10, 0, 0, TimeSpan.Zero), 10, "Translated"),
            new TranslationActivityRecord(new DateTimeOffset(2026, 11, 11, 10, 0, 0, TimeSpan.Zero), 30, "Confirmed"),
            new TranslationActivityRecord(new DateTimeOffset(2026, 11, 12, 10, 0, 0, TimeSpan.Zero), 20, "Confirmed"),
            // Peak day
            new TranslationActivityRecord(new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero), 80, "Confirmed"),
            new TranslationActivityRecord(new DateTimeOffset(2026, 11, 20, 14, 0, 0, TimeSpan.Zero), 20, "Draft"),
            // Current 2-day streak (yesterday + today)
            new TranslationActivityRecord(new DateTimeOffset(2026, 11, 29, 9, 0, 0, TimeSpan.Zero), 25, "Confirmed"),
            new TranslationActivityRecord(new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero), 50, "Confirmed"),
            // Zero-word record ignored
            new TranslationActivityRecord(new DateTimeOffset(2026, 11, 25, 8, 0, 0, TimeSpan.Zero), 0, "Draft")
        };

        var summary = TranslationActivityAggregator.Build(records, weeks: 53, todayLocal: today, timeZone: tz);

        Assert.Equal(53 * 7, summary.Days.Count);
        Assert.Equal(53, summary.Weeks.Count);
        Assert.Equal(275, summary.TotalWords);
        Assert.Equal(235, summary.WindowWords);
        Assert.Equal(100, summary.PeakDayWords);
        Assert.Equal(new DateOnly(2026, 11, 20), summary.PeakDayDate);
        Assert.Equal(7, summary.ActiveDays);
        Assert.Equal(3, summary.LongestStreakDays);
        Assert.Equal(2, summary.CurrentStreakDays);

        // Future days in the current week after Monday Nov 30 are marked IsFuture
        var futureDays = summary.Days.Where(d => d.IsFuture).ToArray();
        Assert.Equal(5, futureDays.Length);
        Assert.All(futureDays, d =>
        {
            Assert.True(d.Date > today);
            Assert.Equal(0, d.IntensityLevel);
        });

        var peakDay = summary.Days.Single(d => d.Date == new DateOnly(2026, 11, 20));
        Assert.Equal(1, peakDay.IntensityLevel); // 100 words falls in tier 1 (1–200)
        Assert.Equal(2, peakDay.SegmentCount);

        // Cumulative curve ends at lifetime TotalWords (including priorWords=40)
        Assert.Equal(summary.TotalWords, summary.Weeks[^1].CumulativeWords);
        for (var i = 1; i < summary.Weeks.Count; i++)
        {
            Assert.True(summary.Weeks[i].CumulativeWords >= summary.Weeks[i - 1].CumulativeWords);
        }

        // Daily cumulative fields start >= priorWords, grow monotonically, and reach TotalWords on today
        var activeNonFutureDays = summary.Days.Where(d => !d.IsFuture).ToArray();
        Assert.True(activeNonFutureDays[0].CumulativeWords >= 40);
        for (var i = 1; i < activeNonFutureDays.Length; i++)
        {
            Assert.True(activeNonFutureDays[i].CumulativeWords >= activeNonFutureDays[i - 1].CumulativeWords);
        }
        var todayDto = activeNonFutureDays.Single(d => d.Date == today);
        Assert.Equal(summary.TotalWords, todayDto.CumulativeWords);
        Assert.Equal(5, todayDto.CumulativeIntensityLevel);

        // Yesterday-only grace streak still counts 1 when today has 0 words
        var withoutToday = records.Where(r => r.ActivityAtUtc.Date != new DateTime(2026, 11, 30));
        var graceSummary = TranslationActivityAggregator.Build(withoutToday, weeks: 53, todayLocal: today, timeZone: tz);
        Assert.Equal(1, graceSummary.CurrentStreakDays);

        // Broken streak when neither today nor yesterday has activity
        var broken = withoutToday.Where(r => r.ActivityAtUtc.Date != new DateTime(2026, 11, 29));
        var brokenSummary = TranslationActivityAggregator.Build(broken, weeks: 53, todayLocal: today, timeZone: tz);
        Assert.Equal(0, brokenSummary.CurrentStreakDays);
    }

    [Fact]
    public void Aggregator_SingleLightDayUsesAbsoluteTier1InsteadOfMaxIntensity()
    {
        var today = new DateOnly(2026, 11, 30);
        var summary = TranslationActivityAggregator.Build(
            [new TranslationActivityRecord(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero), 12, "Confirmed")],
            weeks: 53,
            todayLocal: today,
            timeZone: TimeZoneInfo.Utc);

        var day = summary.Days.Single(d => d.Date == today);
        Assert.Equal(1, day.IntensityLevel);
        Assert.Equal(1, summary.ActiveDays);
        Assert.Equal(1, summary.CurrentStreakDays);
    }

    [Fact]
    public void Aggregator_MapsDailyAndWeeklyWorkloadToFixed5TierThresholds()
    {
        var today = new DateOnly(2026, 11, 30); // Monday
        var dayCases = new (int DaysAgo, int Words, int ExpectedLevel)[]
        {
            (0, 1, 1),
            (1, 200, 1),
            (2, 201, 2),
            (3, 700, 2),
            (4, 701, 3),
            (5, 1500, 3),
            (6, 1501, 4),
            (7, 3000, 4),
            (8, 3001, 5)
        };

        var dailyRecords = dayCases
            .Select(c => new TranslationActivityRecord(
                new DateTimeOffset(today.AddDays(-c.DaysAgo).ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero),
                c.Words,
                "Confirmed"))
            .ToArray();

        var dailySummary = TranslationActivityAggregator.Build(dailyRecords, weeks: 53, todayLocal: today, timeZone: TimeZoneInfo.Utc);

        var zeroDay = dailySummary.Days.Single(d => d.Date == today.AddDays(-9));
        Assert.Equal(0, zeroDay.IntensityLevel);

        foreach (var (daysAgo, _, expectedLevel) in dayCases)
        {
            var dto = dailySummary.Days.Single(d => d.Date == today.AddDays(-daysAgo));
            Assert.Equal(expectedLevel, dto.IntensityLevel);
        }

        // Weekly mode uses 7x daily thresholds (1–1400, 1401–4900, 4901–10500, 10501–21000, 21000+)
        var weekAnchorSaturday = today.AddDays(-2); // Saturday of previous week (week index ^2; Sun Nov 29 is start of Weeks[^1])
        var weekCases = new (int WeeksBack, int Words, int ExpectedLevel)[]
        {
            (0, 1400, 1),
            (1, 1401, 2),
            (2, 4900, 2),
            (3, 4901, 3),
            (4, 10500, 3),
            (5, 10501, 4),
            (6, 21000, 4),
            (7, 21001, 5)
        };

        var weeklyRecords = weekCases
            .Select(c =>
            {
                var targetDate = weekAnchorSaturday.AddDays(-7 * c.WeeksBack);
                return new TranslationActivityRecord(
                    new DateTimeOffset(targetDate.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero),
                    c.Words,
                    "Confirmed");
            })
            .ToArray();

        var weeklySummary = TranslationActivityAggregator.Build(weeklyRecords, weeks: 53, todayLocal: today, timeZone: TimeZoneInfo.Utc);
        Assert.Equal(0, weeklySummary.Weeks[^1].IntensityLevel); // Current week has 0 words
        foreach (var (weeksBack, _, expectedLevel) in weekCases)
        {
            var weekDto = weeklySummary.Weeks[^(2 + weeksBack)];
            Assert.Equal(expectedLevel, weekDto.IntensityLevel);
        }
    }

    [Fact]
    public async Task RuntimeActivity_TracksUpdatesClearsOfficeTagsAndPreservesHistoryOnDelete()
    {
        var dbPath = Path.Combine(_tempDir, "runtime.db");
        var runtime = new PawlyCATRuntime(dbPath);

        var projectRes = await runtime.Commands.ExecuteAsync<CreateProjectInput, ProjectDto>(
            ProjectCommandNames.Create, new("ActivityProj", "en-US", "zh-CN"));
        Assert.True(projectRes.Success, projectRes.Error?.Message);
        var projectId = projectRes.Data!.Id;

        var docxPath = Path.Combine(_tempDir, "sample.docx");
        using (var doc = WordprocessingDocument.Create(docxPath, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.Document = new W.Document(new W.Body(
                new W.Paragraph(
                    new W.Run(new W.TabChar()),
                    new W.Run(new W.Text("Hello ")),
                    new W.Run(new W.Text("World"))),
                new W.Paragraph(new W.Run(new W.Text("Second segment")))));
        }

        var importRes = await runtime.Commands.ExecuteAsync<ImportDocumentInput, ImportDocumentResult>(
            DocumentCommandNames.Import, new(projectId, docxPath));
        Assert.True(importRes.Success, importRes.Error?.Message);

        var segments = (await runtime.Commands.ExecuteAsync<ListSegmentsInput, IReadOnlyList<SegmentDto>>(
            SegmentCommandNames.List, new(importRes.Data!.Document.Id))).Data!;
        Assert.Equal(2, segments.Count);

        // Multiple updates on segment 0 must overwrite (not double-count)
        await runtime.Commands.ExecuteAsync<UpdateSegmentInput, SegmentDto>(
            SegmentCommandNames.Update, new(segments[0].Id, """<x id="1"/><g id="2">你好</g><g id="3"></g>"""));
        await runtime.Commands.ExecuteAsync<ConfirmSegmentInput, SegmentDto>(
            SegmentCommandNames.Confirm, new(segments[0].Id, """<x id="1"/><g id="2">你好世界</g><g id="3"></g>"""));
        await runtime.Commands.ExecuteAsync<UpdateSegmentInput, SegmentDto>(
            SegmentCommandNames.Update, new(segments[1].Id, "ROS支持"));

        var activityAfterEdit = await runtime.GetTranslationActivityAsync();
        Assert.Equal(7, activityAfterEdit.TotalWords); // "你好世界"(4) + "ROS支持"(3)

        // Clearing segment 1 removes its word count cleanly
        await runtime.Commands.ExecuteAsync<UpdateSegmentInput, SegmentDto>(
            SegmentCommandNames.Update, new(segments[1].Id, string.Empty));
        var activityAfterClear = await runtime.GetTranslationActivityAsync();
        Assert.Equal(4, activityAfterClear.TotalWords);

        // Deleting the project preserves historical activity totals
        var deleted = await runtime.Commands.ExecuteAsync<DeleteProjectInput, DeleteProjectResult>(
            ProjectCommandNames.Delete, new(projectId));
        Assert.True(deleted.Success, deleted.Error?.Message);
        var activityAfterDelete = await runtime.GetTranslationActivityAsync();
        Assert.Equal(4, activityAfterDelete.TotalWords);
    }

    [Fact]
    public async Task RuntimeActivity_BackfillsExistingTranslatedSegmentsOnMigration()
    {
        var dbPath = Path.Combine(_tempDir, "legacy.db");
        var initialRuntime = new PawlyCATRuntime(dbPath);
        var project = (await initialRuntime.Commands.ExecuteAsync<CreateProjectInput, ProjectDto>(
            ProjectCommandNames.Create, new("LegacyProj", "en", "zh"))).Data!;
        var txtPath = Path.Combine(_tempDir, "legacy.txt");
        await File.WriteAllTextAsync(txtPath, "Hello legacy\nSecond line");
        var imported = (await initialRuntime.Commands.ExecuteAsync<ImportDocumentInput, ImportDocumentResult>(
            DocumentCommandNames.Import, new(project.Id, txtPath))).Data!;
        var segments = (await initialRuntime.Commands.ExecuteAsync<ListSegmentsInput, IReadOnlyList<SegmentDto>>(
            SegmentCommandNames.List, new(imported.Document.Id))).Data!;
        await initialRuntime.Commands.ExecuteAsync<ConfirmSegmentInput, SegmentDto>(
            SegmentCommandNames.Confirm, new(segments[0].Id, "你好世界"));
        await initialRuntime.Commands.ExecuteAsync<UpdateSegmentInput, SegmentDto>(
            SegmentCommandNames.Update, new(segments[1].Id, "ROS SDK"));

        // Simulate an older DB before translation_activity existed by wiping the table
        var csb = new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString();
        using (var conn = new SqliteConnection(csb))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DROP TABLE translation_activity;";
            cmd.ExecuteNonQuery();
        }

        // Re-opening runtime creates table and backfills both historical rows
        var migratedRuntime = new PawlyCATRuntime(dbPath);
        var backfilled = await migratedRuntime.GetTranslationActivityAsync();
        Assert.Equal(6, backfilled.TotalWords); // "你好世界"(4) + "ROS SDK"(2)
    }
}
