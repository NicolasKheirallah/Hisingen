using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class EnergyPricingTests
{
    // Spot 0.80 SEK/kWh, 5 ore markup, 40 ore other charges, VAT included.
    private static readonly ElectricityRatePolicy SwedishPolicy =
        new(ElectricityRateMode.Automatic, 5, 40, true);

    [TestMethod]
    public void VatMultiplierIsSwedishRate()
    {
        Assert.AreEqual(1.25, ElectricityRatePolicy.VatMultiplier, 1e-9);
    }

    [TestMethod]
    public void PolicyReportsAutomaticMode()
    {
        Assert.IsTrue(SwedishPolicy.IsAutomatic);
        Assert.IsFalse(new ElectricityRatePolicy(ElectricityRateMode.Fixed, 0, 0, true).IsAutomatic);
    }

    [TestMethod]
    public void RetailPriceAppliesAddersBeforeVat()
    {
        // (0.80 + (5 + 40) / 100) * 1.25 == 1.5625.
        Assert.AreEqual(1.5625, SwedishPolicy.RetailPrice(0.80), 1e-9);
    }

    [TestMethod]
    public void RetailPriceOmitsVatWhenDisabled()
    {
        // (0.80 + 5 / 100) * 1 == 0.85.
        var policy = new ElectricityRatePolicy(ElectricityRateMode.Fixed, 5, 0, false);
        Assert.AreEqual(0.85, policy.RetailPrice(0.80), 1e-9);
    }

    [TestMethod]
    public void RetailCostScalesAddersByEnergy()
    {
        // (8.00 + 10 kWh * 0.45) * 1.25 == 15.625.
        Assert.AreEqual(15.625, SwedishPolicy.RetailCost(8.0, 10.0), 1e-9);
    }

    [TestMethod]
    public void ResolveCostPrefersWallboxMeteredCost()
    {
        var cost = EnergyPricing.ResolveCost(
            SwedishPolicy, wallboxCost: 12.34, hasWallbox: true, spotCost: 8.0,
            energyKwh: 10.0, storedCost: 99.0, tariffPricePerKwh: 2.0, fallbackPricePerKwh: 1.9);

        Assert.AreEqual(12.34, cost.Amount, 1e-9);
        Assert.IsFalse(cost.UsedFallback);
    }

    [TestMethod]
    public void ResolveCostUsesRetailForAutomaticSpotCost()
    {
        var cost = EnergyPricing.ResolveCost(
            SwedishPolicy, wallboxCost: null, hasWallbox: false, spotCost: 8.0,
            energyKwh: 10.0, storedCost: 99.0, tariffPricePerKwh: 2.0, fallbackPricePerKwh: 1.9);

        Assert.AreEqual(15.625, cost.Amount, 1e-9);
        Assert.IsFalse(cost.UsedFallback);
    }

    [TestMethod]
    public void ResolveCostPrefersTheTimeWeightedSpotTotalOverTheCapturedRate()
    {
        var cost = EnergyPricing.ResolveCost(
            SwedishPolicy, wallboxCost: null, hasWallbox: false, spotCost: 8.0,
            energyKwh: 10.0, storedCost: null, tariffPricePerKwh: null, fallbackPricePerKwh: 1.9,
            spotEstimatedCost: 25.0);

        // A raw Swedish spot total still receives the reader's adders and VAT once.
        Assert.AreEqual(36.875, cost.Amount, 1e-9);
        Assert.IsFalse(cost.UsedFallback);

        var allIn = EnergyPricing.ResolveCost(
            SwedishPolicy, wallboxCost: null, hasWallbox: false, spotCost: 8.0,
            energyKwh: 10.0, storedCost: null, tariffPricePerKwh: null, fallbackPricePerKwh: 1.9,
            spotEstimatedCost: 25.0, pricingBasis: "tibber-all-in");
        Assert.AreEqual(25.0, allIn.Amount, 1e-9,
            "Tibber's series already includes supplier fees and tax.");
    }

    [TestMethod]
    public void ResolveCostPrefersStoredCostOverTariff()
    {
        var fixedPolicy = new ElectricityRatePolicy(ElectricityRateMode.Fixed, 0, 0, true);
        var cost = EnergyPricing.ResolveCost(
            fixedPolicy, wallboxCost: null, hasWallbox: false, spotCost: 8.0,
            energyKwh: 10.0, storedCost: 99.0, tariffPricePerKwh: 2.0, fallbackPricePerKwh: 1.9);

        Assert.AreEqual(99.0, cost.Amount, 1e-9);
        Assert.IsFalse(cost.UsedFallback);
    }

    [TestMethod]
    public void ResolveCostUsesTariffWhenNoSpotOrStoredCost()
    {
        var fixedPolicy = new ElectricityRatePolicy(ElectricityRateMode.Fixed, 0, 0, true);
        var cost = EnergyPricing.ResolveCost(
            fixedPolicy, wallboxCost: null, hasWallbox: false, spotCost: null,
            energyKwh: 10.0, storedCost: null, tariffPricePerKwh: 2.0, fallbackPricePerKwh: 1.9);

        Assert.AreEqual(20.0, cost.Amount, 1e-9);
        Assert.IsFalse(cost.UsedFallback);
    }

    [TestMethod]
    public void ResolveCostFlagsFallbackPriceWhenNothingPriced()
    {
        var fixedPolicy = new ElectricityRatePolicy(ElectricityRateMode.Fixed, 0, 0, true);
        var cost = EnergyPricing.ResolveCost(
            fixedPolicy, wallboxCost: null, hasWallbox: false, spotCost: null,
            energyKwh: 10.0, storedCost: null, tariffPricePerKwh: null, fallbackPricePerKwh: 1.9);

        Assert.AreEqual(19.0, cost.Amount, 1e-9);
        Assert.IsTrue(cost.UsedFallback);
    }

    [TestMethod]
    public void ResolveCostMarksUnmeteredWallboxAsZeroFallback()
    {
        var cost = EnergyPricing.ResolveCost(
            SwedishPolicy, wallboxCost: null, hasWallbox: true, spotCost: 8.0,
            energyKwh: 0.0, storedCost: null, tariffPricePerKwh: 2.0, fallbackPricePerKwh: 1.9);

        Assert.AreEqual(0.0, cost.Amount, 1e-9);
        Assert.IsTrue(cost.UsedFallback);
    }

    [TestMethod]
    public void EnergyKwhUsesReportedConsumption()
    {
        Expect(30.0, TripCost.EnergyKwh(150.0, 20.0));
    }

    [TestMethod]
    public void EnergyKwhAcceptsPlausibilityBoundaries()
    {
        Expect(3.0, TripCost.EnergyKwh(150.0, 2.0));
        Expect(90.0, TripCost.EnergyKwh(150.0, 60.0));
    }

    [TestMethod]
    public void EnergyKwhRejectsImplausibleConsumption()
    {
        Assert.IsNull(TripCost.EnergyKwh(150.0, 1.9), "Below the 2.0 kWh/100 km band.");
        Assert.IsNull(TripCost.EnergyKwh(150.0, 60.1), "Above the 60.0 kWh/100 km band.");
    }

    [TestMethod]
    public void EnergyKwhRejectsNonPositiveDistanceAndNonFiniteConsumption()
    {
        Assert.IsNull(TripCost.EnergyKwh(0.0, 20.0));
        Assert.IsNull(TripCost.EnergyKwh(-150.0, 20.0));
        Assert.IsNull(TripCost.EnergyKwh(double.NaN, 20.0));
        Assert.IsNull(TripCost.EnergyKwh(150.0, null));
        Assert.IsNull(TripCost.EnergyKwh(150.0, double.NaN));
        Assert.IsNull(TripCost.EnergyKwh(150.0, double.PositiveInfinity));
    }

    [TestMethod]
    public void CostRejectsZeroNegativeAndMissingInputs()
    {
        Assert.IsNull(TripCost.Cost(30.0, 0.0), "Zero price is not a known cost.");
        Assert.IsNull(TripCost.Cost(30.0, -1.5));
        Assert.IsNull(TripCost.Cost(0.0, 1.5), "Zero energy is not a trip.");
        Assert.IsNull(TripCost.Cost(30.0, null));
        Assert.IsNull(TripCost.Cost(null, 1.5));
        Assert.IsNull(TripCost.Cost(double.NaN, 1.5));
        Assert.IsNull(TripCost.Cost(30.0, double.PositiveInfinity));
    }

    [TestMethod]
    public void CostMultipliesEnergyByPrice()
    {
        Expect(45.0, TripCost.Cost(30.0, 1.5));
    }

    private static void Expect(double expected, double? actual, string? message = null)
    {
        Assert.IsNotNull(actual, message);
        Assert.AreEqual(expected, actual.Value, 1e-9, message);
    }
}
