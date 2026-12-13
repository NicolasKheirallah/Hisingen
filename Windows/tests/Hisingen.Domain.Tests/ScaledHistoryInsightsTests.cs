using Hisingen.Domain.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// Scaled-input regressions for the two analytics that were quadratic: ParkedDrain scanned
/// every trip for every level pair, and SessionPeakAnomalies re-sorted all prior peaks for
/// every session. Assertions are on exact values/counts, never wall-clock.
/// </summary>
[TestClass]
public sealed class ScaledHistoryInsightsTests
{
    private static readonly DateTimeOffset Origin = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void ParkedDrainAtScaleExcludesOnlyTheCoveredIntervals()
    {
        const int levelCount = 50_000;
        const int tripCount = 10_000;
        var levels = new List<BatteryLevelPoint>(levelCount);
        for (var index = 0; index < levelCount; index++)
        {
            levels.Add(new BatteryLevelPoint(
                Origin.AddMinutes(index * 10), 100 - index * 0.001, Plugged: false));
        }

        // Trips in reverse order, each strictly inside one level interval (every fifth).
        var trips = new List<DetectedTrip>(tripCount);
        for (var trip = tripCount - 1; trip >= 0; trip--)
        {
            var start = Origin.AddMinutes(trip * 50 + 1);
            trips.Add(new DetectedTrip(
                $"trip-{trip}", "TEST-VIN", start, start.AddMinutes(8), 5,
                null, null, null, null, null, null));
        }

        var drain = HistoryInsights.ParkedDrain(levels, trips, zone: TimeZoneInfo.Utc);

        var expectedIntervals = (levelCount - 1) - tripCount;
        var expectedHours = expectedIntervals * (600d / 3600d);
        var expectedLost = expectedIntervals * 0.001;
        Assert.AreEqual(expectedHours, drain.ObservedHours, 1e-6);
        Assert.AreEqual(expectedLost / expectedHours * 24, drain.PercentPerDay ?? -1, 1e-9);
        Assert.AreEqual(348, drain.Days.Count);
    }

    [TestMethod]
    public void SessionPeakAnomaliesMatchesTheBruteForceMedianPerPrefix()
    {
        var random = new Random(42);
        var peaks = new double[] { 10, 35, 50, 80, 150 };
        var sessions = new List<HistoryChargingSession>();
        for (var index = 0; index < 300; index++)
        {
            sessions.Add(new HistoryChargingSession(
                $"s{index}", Origin.AddDays(index),
                LocationName: index % 7 == 0 ? "Work" : "Home",
                PeakPowerKw: peaks[random.Next(peaks.Length)]));
        }

        // Reference: the original per-session rule over the growing prior list.
        var expected = new HashSet<string>(StringComparer.Ordinal);
        var priorsByLocation = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in sessions.OrderBy(session => session.StartedAt))
        {
            var priors = priorsByLocation.TryGetValue(session.LocationName!, out var list)
                ? list : [];
            if (HistoryInsights.SessionPeakAnomaly(session.PeakPowerKw!.Value, priors))
            {
                expected.Add(session.Id);
            }

            priors.Add(session.PeakPowerKw.Value);
            priorsByLocation[session.LocationName!] = priors;
        }

        var actual = HistoryInsights.SessionPeakAnomalies(sessions);
        CollectionAssert.AreEquivalent(expected.ToArray(), actual.ToArray());
    }

    [TestMethod]
    public void SessionPeakAnomaliesAtScaleFlagsExactlyTheDeratedSessions()
    {
        const int sessionCount = 50_000;
        var sessions = new List<HistoryChargingSession>(sessionCount);
        for (var index = 0; index < sessionCount; index++)
        {
            sessions.Add(new HistoryChargingSession(
                $"s{index}", Origin.AddHours(index),
                LocationName: "Home", PeakPowerKw: index % 10 == 9 ? 10 : 100));
        }

        var flagged = HistoryInsights.SessionPeakAnomalies(sessions);

        // Priors are 90% at 100 kW, so the median stays 100 and only the 10 kW sessions flag.
        Assert.AreEqual(5_000, flagged.Count);
        Assert.Contains("s9", flagged);
        Assert.Contains("s49999", flagged);
        Assert.DoesNotContain("s10", flagged);
    }
}
