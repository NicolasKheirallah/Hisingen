using System;
using System.Linq;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class ChargingCostAttributionTests
{
    private static readonly DateTimeOffset Started = new(2026, 3, 1, 17, 0, 0, TimeSpan.Zero);
    private static readonly ElectricityRatePolicy Automatic =
        new(ElectricityRateMode.Automatic, 50, 0, true);
    private static readonly ElectricityRatePolicy Fixed = default;

    private static HistoryChargingSession Session(
        string id,
        ChargingSessionPlace place,
        double energy = 10,
        double? wallboxCost = null,
        double? spot = null,
        double? stored = null,
        double? tariff = null,
        bool manuallyEdited = false,
        string? currency = "kr") =>
        new(id, Started,
            LocationName: "Home",
            EnergyKwh: energy,
            WallboxCost: wallboxCost,
            HasWallbox: wallboxCost is not null,
            SpotCost: spot,
            StoredCost: stored,
            TariffPricePerKwh: tariff,
            CurrencySymbol: currency,
            EndedAt: Started.AddHours(1),
            Place: place,
            CostManuallyEdited: manuallyEdited);

    [TestMethod]
    public void HomeChargingUsesTheAutomaticSpotPrice()
    {
        var cost = HistoryInsights.SessionCost(
            Session("home", ChargingSessionPlace.Home, spot: 100), Automatic, 2, "kr");

        Assert.IsNotNull(cost);
        Assert.AreEqual(131.25, cost!.Value.Amount, 1e-9);
        Assert.AreEqual(Attribution.Estimated, cost!.Value.Source);
    }

    [TestMethod]
    public void PublicChargingKeepsItsStoredPriceInsteadOfTheHomeSpotPrice()
    {
        var cost = HistoryInsights.SessionCost(
            Session("public", ChargingSessionPlace.PublicCharging, spot: 100, stored: 88),
            Automatic, 2, "kr");

        Assert.IsNotNull(cost);
        Assert.AreEqual(88, cost!.Value.Amount, 1e-9);
    }

    [TestMethod]
    public void ManualCostOutranksTheChargerAndTheSpotSeries()
    {
        var session = Session("edited", ChargingSessionPlace.Home,
            wallboxCost: 40, spot: 100, stored: 55, manuallyEdited: true);

        var cost = HistoryInsights.SessionCost(session, Automatic, 2, "kr");

        Assert.IsNotNull(cost);
        Assert.AreEqual(55, cost!.Value.Amount, 1e-9);
        Assert.AreEqual("Entered by hand", cost!.Value.Note);
        var resolved = EnergyPricing.ResolveCost(
            Automatic, 40, true, 100, 10, 55, null, 2,
            ChargingSessionPlace.Home, costManuallyEdited: true);
        Assert.AreEqual(55, resolved.Amount, 1e-9);
        Assert.IsFalse(resolved.UsedFallback);
    }

    [TestMethod]
    public void ManualTariffIsHonouredWhenNoStoredTotalExists()
    {
        var resolved = EnergyPricing.ResolveCost(
            Automatic, 40, true, 100, 10, null, 3, 2,
            ChargingSessionPlace.Home, costManuallyEdited: true);

        Assert.AreEqual(30, resolved.Amount, 1e-9);
        Assert.IsFalse(resolved.UsedFallback);
    }

    [TestMethod]
    public void HomePublicSplitDistinguishesTheTwoPlacesAndSumsToItsBuckets()
    {
        var split = HistoryInsights.HomePublicCostSplit(
            [
                Session("home", ChargingSessionPlace.Home, energy: 10,
                    wallboxCost: 40, spot: 100, stored: 20, manuallyEdited: true),
                Session("public", ChargingSessionPlace.PublicCharging, energy: 30, stored: 120),
                Session("public-2", ChargingSessionPlace.PublicCharging, energy: 5, tariff: 2)
            ],
            Fixed,
            1.5,
            "kr");

        Assert.IsNotNull(split);
        Assert.AreEqual(1, split.Home.SessionCount);
        Assert.AreEqual(10, split.Home.EnergyKwh, 1e-9);
        Assert.AreEqual(20, split.Home.Amount, 1e-9);
        Assert.AreEqual(2, split.PublicCharging.SessionCount);
        Assert.AreEqual(35, split.PublicCharging.EnergyKwh, 1e-9);
        Assert.AreEqual(130, split.PublicCharging.Amount, 1e-9);
        Assert.AreEqual(split.Home.Amount + split.PublicCharging.Amount, split.TotalAmount, 1e-9);
        Assert.AreEqual(3, split.TotalSessionCount);
    }

    [TestMethod]
    public void TheSplitRefusesToAddDifferentCurrencies()
    {
        Assert.IsNull(HistoryInsights.HomePublicCostSplit(
            [
                Session("home", ChargingSessionPlace.Home, stored: 20, currency: "kr"),
                Session("public", ChargingSessionPlace.PublicCharging, stored: 3, currency: "€")
            ],
            Fixed, 1.5, "kr"));
    }

    [TestMethod]
    public void LocationCostRowsUseTheSamePlaceAndManualAttribution()
    {
        var rows = HistoryInsights.LocationCostRows(
            [
                Session("home", ChargingSessionPlace.Home, spot: 100, stored: 55, manuallyEdited: true),
                Session("public", ChargingSessionPlace.PublicCharging, spot: 100, stored: 88)
            ],
            Automatic, 2, "kr", "Unknown");

        Assert.AreEqual(1, rows.Count);
        Assert.AreEqual(143, rows[0].TotalCost, 1e-9);
    }
}
