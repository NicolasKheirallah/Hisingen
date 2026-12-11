using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// The boundary-run TariffSplit must reproduce the original fixed 60-second slice walk
/// exactly, including a slice that straddles a tariff boundary (counted for the side it
/// started on) and DST days where a boundary hour is skipped or repeated. The oracle below
/// is the original walk, kept verbatim as the reference.
/// </summary>
[TestClass]
public sealed class TariffSplitBoundaryTests
{
    private static readonly DateTimeOffset UtcOrigin = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static bool OracleIsNight(int hour, int start, int end)
    {
        var stop = end % 24;
        return start < stop
            ? hour >= start && hour < stop
            : hour >= start || hour < stop;
    }

    private static double OracleNightSeconds(
        DateTimeOffset start, DateTimeOffset end, TimeZoneInfo zone, int nightStart, int nightEnd)
    {
        var total = (end - start).TotalSeconds;
        var night = 0d;
        for (var offset = 0d; offset < total; offset += 60)
        {
            var local = TimeZoneInfo.ConvertTime(start.AddSeconds(offset), zone);
            if (OracleIsNight(local.Hour, nightStart, nightEnd))
            {
                night += Math.Min(60, total - offset);
            }
        }

        return night;
    }

    private static TimeZoneInfo Stockholm()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
        }
    }

    private static void AssertMatchesOracle(
        DateTimeOffset start, DateTimeOffset end, double energyKwh,
        TimeZoneInfo zone, int nightStart, int nightEnd, double tolerance)
    {
        var session = new HistoryChargingSession(
            "s", start, EnergyKwh: energyKwh, EndedAt: end);
        var split = HistoryInsights.TariffSplit(session, 2.0, 1.0, nightStart, nightEnd, "SEK", zone);
        Assert.IsNotNull(split);
        var total = (end - start).TotalSeconds;
        var nightKwh = energyKwh * OracleNightSeconds(start, end, zone, nightStart, nightEnd) / total;
        Assert.AreEqual(nightKwh, split.NightKwh, tolerance,
            $"start={start:o} end={end:o} zone={zone.Id} window={nightStart}-{nightEnd}");
        Assert.AreEqual(energyKwh - nightKwh, split.DayKwh, tolerance);
        Assert.AreEqual(nightKwh, split.NightCost, tolerance);
        Assert.AreEqual((energyKwh - nightKwh) * 2.0, split.DayCost, tolerance);
    }

    private static DateTimeOffset Local(int year, int month, int day, int hour, int minute, int second, double offsetHours) =>
        new(year, month, day, hour, minute, second, TimeSpan.FromHours(offsetHours));

    [TestMethod]
    public void BoundaryFixturesMatchTheSliceWalkInUtc()
    {
        var starts = new[]
        {
            new DateTimeOffset(2026, 1, 1, 21, 59, 30, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 1, 22, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 1, 21, 59, 37, TimeSpan.Zero).AddTicks(5_000_000),
            new DateTimeOffset(2026, 6, 15, 5, 59, 59, TimeSpan.Zero),
            new DateTimeOffset(2026, 6, 15, 0, 0, 1, TimeSpan.Zero),
        };
        var durations = new[] { 90, 8 * 60, 25 * 60 + 37 };
        var windows = new[] { (22, 6), (20, 24), (0, 6), (23, 5), (2, 4) };
        foreach (var start in starts)
            foreach (var minutes in durations)
                foreach (var (nightStart, nightEnd) in windows)
                {
                    AssertMatchesOracle(
                        start, start.AddMinutes(minutes).AddSeconds(17), 40,
                        TimeZoneInfo.Utc, nightStart, nightEnd, 1e-6);
                }
    }

    [TestMethod]
    public void DstFixturesMatchTheSliceWalk()
    {
        var zone = Stockholm();
        // Spring forward 2026-03-29: local 02:00 does not exist.
        var springStart = Local(2026, 3, 28, 23, 30, 37, 1);
        foreach (var window in new[] { (22, 6), (2, 5), (1, 3), (0, 6) })
        {
            AssertMatchesOracle(
                springStart, springStart.AddHours(9).AddSeconds(41), 30,
                zone, window.Item1, window.Item2, 1e-6);
        }

        // Fall back 2026-10-25: local 02:00 happens twice.
        var fallStart = Local(2026, 10, 24, 23, 30, 37, 2);
        foreach (var window in new[] { (22, 6), (2, 5), (1, 3), (0, 6), (2, 3) })
        {
            AssertMatchesOracle(
                fallStart, fallStart.AddHours(9).AddSeconds(41), 30,
                zone, window.Item1, window.Item2, 1e-6);
        }
    }

    [TestMethod]
    public void RandomizedSessionsMatchTheSliceWalk()
    {
        var random = new Random(20260201);
        var stockholm = Stockholm();
        for (var trial = 0; trial < 60; trial++)
        {
            var zone = trial % 2 == 0 ? TimeZoneInfo.Utc : stockholm;
            var start = UtcOrigin
                .AddDays(random.Next(0, 360))
                .AddHours(random.Next(0, 24))
                .AddMinutes(random.Next(0, 60))
                .AddSeconds(random.Next(0, 60))
                .AddTicks(random.Next(0, 10_000_000));
            var end = start.AddMinutes(random.Next(1, 9_000)).AddSeconds(random.Next(0, 60));
            var nightStart = random.Next(0, 24);
            var nightEnd = random.Next(0, 25);
            if (nightStart == nightEnd % 24)
            {
                continue;
            }

            AssertMatchesOracle(
                start, end, 5 + random.NextDouble() * 90, zone,
                nightStart, nightEnd, 1e-4);
        }
    }

    [TestMethod]
    public void ThirtyDayPlugMatchesTheSliceWalkAtScale()
    {
        var start = new DateTimeOffset(2026, 1, 1, 13, 14, 15, TimeSpan.Zero);
        AssertMatchesOracle(start, start.AddDays(30), 720, TimeZoneInfo.Utc, 22, 6, 1e-6);
        AssertMatchesOracle(start, start.AddDays(30).AddSeconds(37), 720,
            Stockholm(), 2, 5, 1e-6);
    }
}
