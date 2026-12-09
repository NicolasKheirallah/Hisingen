using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class HistoryLifecycleTests
{
    private static readonly DateTimeOffset Origin = new(2026, 2, 1, 8, 0, 0, TimeSpan.Zero);

    private static BatteryHealthRecord Record(int index, double soh) => new(
        index,
        Origin.AddDays(index * 30),
        soh,
        OdometerKm: index * 1_000);

    [TestMethod]
    public void BatteryHealthTrendIgnoresOneOutlierAndProjectsTenThousandKilometres()
    {
        var records = Enumerable.Range(0, 41)
            .Select(index => Record(index, 96 - index * 0.1))
            .ToArray();
        var clean = HistoryInsights.BatteryHealthTrendSlope(records);
        Assert.IsNotNull(clean);
        Assert.AreEqual(-1.0, clean.Value, 1e-9);
        Assert.AreEqual(91.0, HistoryInsights.ProjectedStateOfHealth(records, 50_000) ?? -1,
            1e-9);

        // One implausible high reading must not swing a Theil-Sen slope.
        var noisy = records.ToArray();
        noisy[20] = noisy[20] with { StateOfHealthPct = 97 };
        var robust = HistoryInsights.BatteryHealthTrendSlope(noisy);
        Assert.IsNotNull(robust);
        Assert.AreEqual(-1.0, robust.Value, 1e-9);
    }

    [TestMethod]
    public void ProjectionOutsideAPhysicalStateOfHealthStaysUnavailable()
    {
        var records = new[]
        {
            Record(0, 100),
            Record(10, 0)
        };

        Assert.IsNull(HistoryInsights.ProjectedStateOfHealth(records, 50_000));
    }

    [TestMethod]
    public void ParkedDrainCountsOnlyUnpluggedStretchesWithoutATrip()
    {
        var levels = new[]
        {
            new BatteryLevelPoint(Origin, 80, Plugged: false),
            new BatteryLevelPoint(Origin.AddHours(4), 78, Plugged: false),
            new BatteryLevelPoint(Origin.AddHours(8), 77, Plugged: false),
            new BatteryLevelPoint(Origin.AddHours(9), 76, Plugged: true),
            new BatteryLevelPoint(Origin.AddHours(13), 50, Plugged: true),
            new BatteryLevelPoint(Origin.AddHours(14), 75, Plugged: false),
            new BatteryLevelPoint(Origin.AddHours(15), 74, Plugged: false)
        };
        var trips = new[]
        {
            new DetectedTrip("short-drive", "TEST-VIN",
                Origin.AddHours(14.5), Origin.AddHours(14.75), 12,
                AverageConsumption: null, AmbientTemperatureCelsius: null,
                StartLatitude: null, StartLongitude: null,
                EndLatitude: null, EndLongitude: null)
        };

        var drain = HistoryInsights.ParkedDrain(levels, trips, zone: TimeZoneInfo.Utc);

        Assert.HasCount(1, drain.Days);
        Assert.AreEqual(3.0, drain.Days[0].PercentLost, 1e-9);
        Assert.AreEqual(8.0, drain.Days[0].Hours, 1e-9);
        Assert.AreEqual(9.0, drain.PercentPerDay ?? -1, 1e-9);
        Assert.AreEqual(8.0, drain.ObservedHours, 1e-9);
        Assert.AreEqual(Origin.Date, drain.Days[0].Day.Date);
    }

    [TestMethod]
    public void ParkedDrainSkipsUnknownCableState()
    {
        var drain = HistoryInsights.ParkedDrain(
            new[]
            {
                new BatteryLevelPoint(Origin, 80, Plugged: null),
                new BatteryLevelPoint(Origin.AddHours(4), 78, Plugged: null),
                new BatteryLevelPoint(Origin.AddHours(8), 77, Plugged: true)
            },
            zone: TimeZoneInfo.Utc);

        Assert.IsEmpty(drain.Days);
        Assert.AreEqual(0.0, drain.ObservedHours, 1e-9);
        Assert.IsNull(drain.PercentPerDay);
    }

    [TestMethod]
    public void ParkedDrainNeedsSixObservedHoursForARate()
    {
        var drain = HistoryInsights.ParkedDrain(
            new[]
            {
                new BatteryLevelPoint(Origin, 80, Plugged: false),
                new BatteryLevelPoint(Origin.AddHours(2), 79, Plugged: false)
            },
            zone: TimeZoneInfo.Utc);

        Assert.AreEqual(1.0, drain.Days.Single().PercentLost, 1e-9);
        Assert.AreEqual(2.0, drain.ObservedHours, 1e-9);
        Assert.IsNull(drain.PercentPerDay);
    }
}
