using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The summary cards' shared-trend memoization: each trend computes once per applied list
/// (reference identity plus count), a new list or in-place growth recomputes, and the four
/// trends memoize independently. No page is constructed.
/// </summary>
[TestClass]
public sealed class LogTrendMemoTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static OdometerSample[] Odometers() =>
    [
        new(1, Start, 1000),
        new(2, Start.AddDays(1), 1100),
        new(3, Start.AddDays(2), 1250)
    ];

    private static TelemetrySample[] Samples() =>
    [
        new(1, Start, 16, "kWh/100km", 2),
        new(2, Start.AddDays(1), 15, "kWh/100km", 12),
        new(3, Start.AddDays(2), 6.5, "l", 20)
    ];

    private static DetectedTrip[] Trips() =>
    [
        new("1-2", "VIN", Start, Start.AddHours(1), 100, 16, null, null, null, null, null),
        new("3-4", "VIN", Start.AddDays(1), Start.AddDays(1).AddHours(1), 50, 14, null, null, null, null, null)
    ];

    private sealed class CountingMemo
    {
        public int OdometerComputations;
        public int CombustionComputations;
        public int SeasonalComputations;
        public int DrivingComputations;

        public LogTrendMemo Memo { get; }

        public CountingMemo()
        {
            Memo = new LogTrendMemo(
                samples =>
                {
                    OdometerComputations++;
                    return HistoryInsights.OdometerTrend(samples);
                },
                samples =>
                {
                    CombustionComputations++;
                    return HistoryInsights.CombustionConsumptionTrend(samples);
                },
                samples =>
                {
                    SeasonalComputations++;
                    return HistoryInsights.SeasonalEfficiencyFrom(samples);
                },
                trips =>
                {
                    DrivingComputations++;
                    return HistoryInsights.DrivingKwhPer100Km(trips);
                });
        }
    }

    [TestMethod]
    public void OdometerTrendComputesOncePerAppliedList()
    {
        var counting = new CountingMemo();
        var samples = Odometers();

        var first = counting.Memo.OdometerTrend(samples);
        var second = counting.Memo.OdometerTrend(samples);

        Assert.AreEqual(1, counting.OdometerComputations);
        Assert.AreSame(first, second);

        counting.Memo.OdometerTrend(samples.ToArray());
        Assert.AreEqual(2, counting.OdometerComputations);
    }

    [TestMethod]
    public void OdometerListThatGrowsInPlaceRecomputes()
    {
        var counting = new CountingMemo();
        var samples = Odometers().ToList();

        counting.Memo.OdometerTrend(samples);
        samples.Add(new OdometerSample(4, Start.AddDays(3), 1400));
        counting.Memo.OdometerTrend(samples);

        Assert.AreEqual(2, counting.OdometerComputations);
    }

    [TestMethod]
    public void CombustionAndSeasonalMemoizeIndependentlyOnTheSameSamples()
    {
        var counting = new CountingMemo();
        var samples = Samples();

        counting.Memo.CombustionTrend(samples);
        counting.Memo.CombustionTrend(samples);
        counting.Memo.SeasonalEfficiency(samples);
        counting.Memo.SeasonalEfficiency(samples);

        Assert.AreEqual(1, counting.CombustionComputations);
        Assert.AreEqual(1, counting.SeasonalComputations);
        Assert.AreEqual(0, counting.OdometerComputations);
        Assert.AreEqual(0, counting.DrivingComputations);
    }

    [TestMethod]
    public void DrivingConsumptionIsSharedAcrossCardConsumers()
    {
        var counting = new CountingMemo();
        var trips = Trips();

        var emissions = counting.Memo.DrivingKwhPer100Km(trips);
        var consumptionCard = counting.Memo.DrivingKwhPer100Km(trips);

        Assert.AreEqual(1, counting.DrivingComputations);
        Assert.AreEqual(emissions, consumptionCard);
        Assert.AreEqual(HistoryInsights.DrivingKwhPer100Km(trips), emissions);

        counting.Memo.DrivingKwhPer100Km(Trips());
        Assert.AreEqual(2, counting.DrivingComputations);
    }

    [TestMethod]
    public void DefaultMemoMatchesTheDomainComputations()
    {
        var memo = new LogTrendMemo();

        CollectionAssert.AreEqual(
            HistoryInsights.OdometerTrend(Odometers()).ToArray(),
            memo.OdometerTrend(Odometers()).ToArray());
        CollectionAssert.AreEqual(
            HistoryInsights.CombustionConsumptionTrend(Samples()).ToArray(),
            memo.CombustionTrend(Samples()).ToArray());
        Assert.AreEqual(
            HistoryInsights.SeasonalEfficiencyFrom(Samples()),
            memo.SeasonalEfficiency(Samples()));
        Assert.AreEqual(
            HistoryInsights.DrivingKwhPer100Km(Trips()),
            memo.DrivingKwhPer100Km(Trips()));
    }

    [TestMethod]
    public void NullListsMemoizeAsEmpty()
    {
        var counting = new CountingMemo();

        Assert.AreEqual(0, counting.Memo.OdometerTrend(null).Count);
        Assert.AreEqual(0, counting.Memo.OdometerTrend(null).Count);
        Assert.AreEqual(1, counting.OdometerComputations);
        Assert.IsNull(counting.Memo.DrivingKwhPer100Km(null));
        Assert.IsNull(counting.Memo.DrivingKwhPer100Km(null));
        Assert.AreEqual(1, counting.DrivingComputations);
    }
}
