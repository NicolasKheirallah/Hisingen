using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// Home-zone formatting, plan schedules and report windows across daylight saving changes
/// (BUG-20, BUG-24), and Chinese and Norwegian locale resolution (BUG-36). Every expectation names
/// its zone, so the result never depends on the zone of the machine running the tests.
/// </summary>
[TestClass]
public sealed class HomeZoneFormattingTests
{
    private static readonly TimeZoneInfo Stockholm = GridTariffZones.ZoneFor(GridTariffRegion.Sweden);

    private static DateTimeOffset At(int year, int month, int day, int hour, int minute = 0) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    [TestMethod]
    public void StockholmZoneIsCentralEuropeanTimeWithSummerTime()
    {
        Assert.AreEqual(TimeSpan.FromHours(1), Stockholm.GetUtcOffset(At(2026, 1, 15, 12)));
        Assert.AreEqual(TimeSpan.FromHours(2), Stockholm.GetUtcOffset(At(2026, 7, 15, 12)));
    }

    [TestMethod]
    public void FormatTimeShowsTheHomeZoneClockNotUtc()
    {
        var sv = new FormatPolicy(LocaleCatalog.Resolve("sv"), HomeTimeZone: Stockholm);

        // 00:05 UTC is 01:05 CET in January and 12:00 UTC is 14:00 CEST in July.
        Assert.AreEqual("01:05", sv.FormatTime(At(2026, 1, 1, 0, 5)));
        Assert.AreEqual("14:00", sv.FormatTime(At(2026, 7, 1, 12)));
        Assert.AreEqual("12:00",
            new FormatPolicy(LocaleCatalog.Resolve("sv"), HomeTimeZone: TimeZoneInfo.Utc)
                .FormatTime(At(2026, 7, 1, 12)));
    }

    [TestMethod]
    public void TwelveHourFormatUsesTheHomeZone()
    {
        var en = new FormatPolicy(LocaleCatalog.Resolve("en-US"), HomeTimeZone: Stockholm);

        Assert.AreEqual("02:00 PM", en.FormatTime(At(2026, 7, 1, 12)));
    }

    [TestMethod]
    public void UnsetHomeZoneFollowsTheMachineZone()
    {
        Assert.AreEqual(TimeZoneInfo.Local, new FormatPolicy(LocaleCatalog.Resolve("sv")).HomeZone);
    }

    [TestMethod]
    public void DailyStartIsAWallClockTimeInTheHomeZone()
    {
        var daily = new PlanSchedule(ScheduleKind.GlobalCharging, StartHour: 7, StartMinute: 30);

        // 07:30 CET is 06:30 UTC in February.
        Assert.AreEqual(At(2026, 2, 11, 6, 30), PlanTimeline.NextStart(daily, At(2026, 2, 10, 12), Stockholm));
        // 07:30 CEST is 05:30 UTC in July.
        Assert.AreEqual(At(2026, 7, 2, 5, 30), PlanTimeline.NextStart(daily, At(2026, 7, 1, 12), Stockholm));
        // A request exactly at the start is for the following day.
        Assert.AreEqual(At(2026, 2, 11, 6, 30), PlanTimeline.NextStart(daily, At(2026, 2, 10, 6, 30), Stockholm));
    }

    [TestMethod]
    public void StartsAfterTheSpringJumpKeepTheirWallClockHour()
    {
        var threeAm = new PlanSchedule(ScheduleKind.GlobalCharging, StartHour: 3);

        // 03:00 CEST on 29 March is 01:00 UTC, not 03:00 UTC.
        Assert.AreEqual(At(2026, 3, 29, 1), PlanTimeline.NextStart(threeAm, At(2026, 3, 28, 12), Stockholm));
        Assert.AreEqual(At(2026, 3, 30, 1), PlanTimeline.NextStart(threeAm, At(2026, 3, 29, 1), Stockholm));
    }

    [TestMethod]
    public void WallClockTimeSkippedByTheSpringJumpResolvesAfterTheJump()
    {
        var twoThirty = new PlanSchedule(ScheduleKind.GlobalCharging, StartHour: 2, StartMinute: 30);

        // 02:30 does not exist on 29 March; the first moment after the jump is 03:30 CEST, 01:30 UTC.
        Assert.AreEqual(At(2026, 3, 29, 1, 30),
            PlanTimeline.NextStart(twoThirty, At(2026, 3, 28, 12), Stockholm));
    }

    [TestMethod]
    public void RepeatedWallClockTimeResolvesOnceToItsFirstOccurrence()
    {
        var twoThirty = new PlanSchedule(ScheduleKind.GlobalCharging, StartHour: 2, StartMinute: 30);

        // 02:30 happens twice on 25 October: 02:30 CEST (00:30 UTC) and then 02:30 CET (01:30 UTC).
        Assert.AreEqual(At(2026, 10, 25, 0, 30),
            PlanTimeline.NextStart(twoThirty, At(2026, 10, 24, 12), Stockholm));
        Assert.AreEqual(At(2026, 10, 25, 0, 30),
            PlanTimeline.NextStart(twoThirty, At(2026, 10, 25, 0, 15), Stockholm));
        Assert.AreEqual(At(2026, 10, 26, 1, 30),
            PlanTimeline.NextStart(twoThirty, At(2026, 10, 25, 0, 45), Stockholm));
    }

    [TestMethod]
    public void WeeklyStartUsesTheOffsetOfItsOwnDay()
    {
        var monday = new PlanSchedule(ScheduleKind.Climate, StartHour: 7, StartMinute: 30,
            Weekdays: [PlanWeekday.Monday]);

        // Friday 27 March is still CET, but Monday 30 March 07:30 is CEST, 05:30 UTC.
        Assert.AreEqual(At(2026, 3, 30, 5, 30), PlanTimeline.NextStart(monday, At(2026, 3, 27, 12), Stockholm));
    }

    [TestMethod]
    public void NextOccurrenceDateUsesTheSchedulesOwnWeekdayNotTheWholeWeek()
    {
        // Friday 27 March: the next Monday is after the spring jump. A time that is invalid on
        // Sunday 29 March (02:30) is valid on the schedule's actual Monday occurrence.
        var mondayEarly = new PlanSchedule(ScheduleKind.Climate, StartHour: 2, StartMinute: 30,
            Weekdays: [PlanWeekday.Monday]);

        Assert.AreEqual(new DateOnly(2026, 3, 30),
            PlanTimeline.NextOccurrenceDate(mondayEarly, At(2026, 3, 27, 12), Stockholm));
    }

    [TestMethod]
    public void NextOccurrenceDateMovesDailyChargingPastTodaysStart()
    {
        var daily = new PlanSchedule(ScheduleKind.GlobalCharging, StartHour: 7, StartMinute: 30);

        Assert.AreEqual(new DateOnly(2026, 2, 10),
            PlanTimeline.NextOccurrenceDate(daily, At(2026, 2, 10, 5), Stockholm));
        Assert.AreEqual(new DateOnly(2026, 2, 11),
            PlanTimeline.NextOccurrenceDate(daily, At(2026, 2, 10, 7), Stockholm));
    }

    [TestMethod]
    public void MonthlyWindowStartsAtHomeMidnightWithTheMonthsOwnOffset()
    {
        var july = ReportCadence.Monthly.PeriodContaining(At(2026, 7, 15, 12), zone: Stockholm);

        Assert.AreEqual(At(2026, 6, 30, 22), july.Start); // 00:00 CEST on 1 July
        Assert.AreEqual(At(2026, 7, 31, 22), july.End);   // 00:00 CEST on 1 August
        Assert.AreEqual(TimeSpan.FromHours(2), july.Start.Offset);
    }

    [TestMethod]
    public void MonthlyWindowAcrossTheSpringJump()
    {
        var march = ReportCadence.Monthly.PeriodContaining(At(2026, 3, 15, 12), zone: Stockholm);

        Assert.AreEqual(At(2026, 2, 28, 23), march.Start); // 00:00 CET on 1 March
        Assert.AreEqual(At(2026, 3, 31, 22), march.End);   // 00:00 CEST on 1 April
    }

    [TestMethod]
    public void WeeklyWindowKeepsItsWinterStartWhenTheInputIsInSummerTime()
    {
        // Sunday 29 March 12:00 CEST. The Monday window began at 00:00 CET on 23 March.
        var week = ReportCadence.Weekly.PeriodContaining(At(2026, 3, 29, 10), zone: Stockholm);

        Assert.AreEqual(At(2026, 3, 22, 23), week.Start);
        Assert.AreEqual(At(2026, 3, 29, 22), week.End);
        Assert.AreEqual(TimeSpan.FromHours(167), week.Duration);
    }

    [TestMethod]
    public void WeeklyWindowAcrossTheAutumnFallBack()
    {
        // Sunday 25 October 12:00 CET. The window runs from 00:00 CEST on Monday 19 October.
        // The clocks go back in that week, so it lasts one real hour longer than 168 hours.
        var week = ReportCadence.Weekly.PeriodContaining(At(2026, 10, 25, 11), zone: Stockholm);

        Assert.AreEqual(At(2026, 10, 18, 22), week.Start);
        Assert.AreEqual(At(2026, 10, 25, 23), week.End);
        Assert.AreEqual(TimeSpan.FromHours(169), week.Duration);
    }

    [TestMethod]
    public void CompletedMonthEndsOnTheHomeMidnightBoundary()
    {
        // 00:30 CET on 1 November: the completed window is October.
        var completed = ReportCadence.Monthly.CompletedPeriodEndingAt(At(2026, 10, 31, 23, 30), zone: Stockholm);

        Assert.AreEqual(At(2026, 9, 30, 22), completed.Start);
        Assert.AreEqual(At(2026, 10, 31, 23), completed.End);
        Assert.AreEqual("October 2026", completed.TitleText);
    }

    [TestMethod]
    public void MonthlyMileageBucketsByHomeMonth()
    {
        // The reading on 26 October is after the fall-back, so its distance is attributed to the
        // October window that started at 00:00 CEST on 1 October (22:00 UTC on 30 September).
        var points = new[]
        {
            new OdometerPoint(1, At(2026, 10, 24, 12), 1000),
            new OdometerPoint(2, At(2026, 10, 26, 12), 1010),
            new OdometerPoint(3, At(2026, 10, 31, 23, 30), 1025)
        };

        var months = HistoryInsights.MonthlyMileage(points, Stockholm);

        Assert.AreEqual(2, months.Count);
        Assert.AreEqual(At(2026, 9, 30, 22), months[0].Month);
        Assert.AreEqual(10, months[0].DistanceKm, 1e-9);
        // 00:00 CET on 1 November, which is 23:00 UTC on 31 October.
        Assert.AreEqual(At(2026, 10, 31, 23), months[1].Month);
        Assert.AreEqual(15, months[1].DistanceKm, 1e-9);
    }
}

[TestClass]
public sealed class ChineseAndNorwegianLocaleTests
{
    [TestMethod]
    [DataRow("zh-Hant")]
    [DataRow("zh-Hant-TW")]
    [DataRow("zh-TW")]
    [DataRow("zh_TW")]
    [DataRow("zh-HK")]
    [DataRow("zh-MO")]
    public void TraditionalChineseKeepsItsOwnIdentityNotSimplified(string tag)
    {
        // No zh-Hant resources ship, but the identity must stay distinct from zh-Hans so the
        // reader is never shown Simplified wording for a Traditional tag.
        var locale = LocaleCatalog.Resolve(tag);
        Assert.AreEqual("zh-Hant", locale.SourceCode);
        Assert.AreNotEqual(LocaleCatalog.Resolve("zh-Hans").SourceCode, locale.SourceCode);
    }

    [TestMethod]
    [DataRow("zh")]
    [DataRow("zh-Hans")]
    [DataRow("zh-CN")]
    [DataRow("zh-SG")]
    public void SimplifiedChineseStillResolvesToSimplified(string tag)
    {
        Assert.AreEqual("zh", LocaleCatalog.Resolve(tag).SourceCode);
    }

    [TestMethod]
    [DataRow("no")]
    [DataRow("no-NO")]
    [DataRow("nb")]
    [DataRow("nb-NO")]
    public void BareNorwegianResolvesToBokmal(string tag)
    {
        Assert.AreEqual("nb", LocaleCatalog.Resolve(tag).SourceCode);
    }

    [TestMethod]
    public void NynorskAndUnknownLanguagesKeepTheirExistingFallbacks()
    {
        Assert.AreEqual("nn", LocaleCatalog.Resolve("nn-NO").SourceCode);
        Assert.AreEqual("en", LocaleCatalog.Resolve("yue-HK").SourceCode);
        Assert.AreEqual("en", LocaleCatalog.Resolve("en-US").SourceCode);
    }
}
