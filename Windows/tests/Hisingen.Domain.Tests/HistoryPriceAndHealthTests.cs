using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class HistoryPriceAndHealthTests
{
    private static readonly DateTimeOffset Origin = new(2026, 2, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly ElectricityRatePolicy Fixed =
        new(ElectricityRateMode.Fixed, 0, 0, IncludesVAT: false);

    private static HistoryChargingSession Session(
        string id,
        double energy,
        double? storedCost = null,
        double? wallboxCost = null) =>
        new(id, Origin, EnergyKwh: energy, StoredCost: storedCost, WallboxCost: wallboxCost,
            HasWallbox: wallboxCost is not null);

    [TestMethod]
    public void PriceFilterUsesTheAverageOfPricedSessionsOnly()
    {
        var sessions = new[]
        {
            Session("low", 10, storedCost: 10),
            Session("average", 10, storedCost: 20),
            Session("high", 10, storedCost: 30),
            Session("unpriced", 10)
        };

        var below = HistoryInsights.FilterSessionsByPrice(
            sessions, Fixed, fallbackPricePerKwh: 0, "kr",
            HistoryInsights.SessionPriceSelection.AtOrBelowAverage);
        CollectionAssert.AreEquivalent(new[] { "low", "average" },
            below.Select(session => session.Id).ToArray());

        var above = HistoryInsights.FilterSessionsByPrice(
            sessions, Fixed, fallbackPricePerKwh: 0, "kr",
            HistoryInsights.SessionPriceSelection.AboveAverage);
        CollectionAssert.AreEqual(new[] { "high" }, above.Select(session => session.Id).ToArray());
    }

    [TestMethod]
    public void PriceFilterIsEmptyOnlyWhenNothingHasAPrice()
    {
        var unpriced = new[] { Session("one", 10), Session("two", 20) };
        Assert.IsEmpty(HistoryInsights.FilterSessionsByPrice(
            unpriced, Fixed, 0, "kr", HistoryInsights.SessionPriceSelection.AboveAverage));
        Assert.IsEmpty(HistoryInsights.FilterSessionsByPrice(
            unpriced, Fixed, 0, "kr", HistoryInsights.SessionPriceSelection.AtOrBelowAverage));

        // A configured fixed tariff prices every session, so both sides of the average exist.
        Assert.HasCount(2, HistoryInsights.FilterSessionsByPrice(
            unpriced, Fixed, 1.5, "kr", HistoryInsights.SessionPriceSelection.AtOrBelowAverage));
        Assert.IsEmpty(HistoryInsights.FilterSessionsByPrice(
            unpriced, Fixed, 1.5, "kr", HistoryInsights.SessionPriceSelection.AboveAverage));
    }

    [TestMethod]
    public void StateOfHealthComesFromUsableCapacityAgainstTheReference()
    {
        Assert.AreEqual(90.0, HistoryInsights.StateOfHealthPercent(67.5, 75) ?? -1, 1e-9);
        Assert.AreEqual(100.0, HistoryInsights.StateOfHealthPercent(80, 75) ?? -1, 1e-9);
        Assert.AreEqual(10.0, HistoryInsights.DegradationPercent(90) ?? -1, 1e-9);
        Assert.AreEqual(0.0, HistoryInsights.DegradationPercent(104) ?? -1, 1e-9);
        Assert.IsNull(HistoryInsights.StateOfHealthPercent(null, 75));
        Assert.IsNull(HistoryInsights.StateOfHealthPercent(70, 0));
        Assert.IsNull(HistoryInsights.StateOfHealthPercent(70, double.NaN));
    }

    [TestMethod]
    public void DrivingConsumptionUsesTripEnergyNotChargingEnergy()
    {
        var trips = new[]
        {
            new DetectedTrip("a", "vin", Origin, Origin.AddHours(1), 100,
                AverageConsumption: 20, AmbientTemperatureCelsius: null,
                StartLatitude: null, StartLongitude: null, EndLatitude: null, EndLongitude: null),
            new DetectedTrip("b", "vin", Origin.AddHours(2), Origin.AddHours(3), 50,
                AverageConsumption: 10, AmbientTemperatureCelsius: null,
                StartLatitude: null, StartLongitude: null, EndLatitude: null, EndLongitude: null),
            new DetectedTrip("c", "vin", Origin.AddHours(4), Origin.AddHours(5), 40,
                AverageConsumption: null, AmbientTemperatureCelsius: null,
                StartLatitude: null, StartLongitude: null, EndLatitude: null, EndLongitude: null)
        };

        // (100 km × 20 kWh/100 km + 50 km × 10 kWh/100 km) / 150 km × 100 = 16.67.
        Assert.AreEqual(16.666666, HistoryInsights.DrivingKwhPer100Km(trips) ?? -1, 1e-5);
        Assert.IsNull(HistoryInsights.DrivingKwhPer100Km(trips.Take(1).Skip(1)));
    }
}
