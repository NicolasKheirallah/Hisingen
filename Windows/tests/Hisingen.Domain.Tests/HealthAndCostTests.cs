using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class BatteryHealthEstimatorTests
{
    private static readonly DateTimeOffset FetchedAt = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly VehicleSpecificationOverride Specification = new(78, 400);

    private static VehicleHealthState Vehicle(
        VehiclePowertrain powertrain = VehiclePowertrain.BatteryElectric,
        VehicleHealthModel model = VehicleHealthModel.Polestar2,
        string? modelYear = null,
        double battery = 100,
        double range = 240,
        double? reportedCapacity = null) =>
        new(powertrain, model, battery, range, reportedCapacity, FetchedAt, modelYear);

    private static BatteryHealthSession Session(
        double startSoc = 20,
        double? endSoc = 80,
        double energy = 40,
        double peakKw = 11,
        ChargingSessionEnergySource source = ChargingSessionEnergySource.ObservedPowerIntegration,
        ChargingSessionConfidence confidence = ChargingSessionConfidence.High,
        ChargingSessionLifecycleState lifecycle = ChargingSessionLifecycleState.Completed,
        DateTimeOffset? endedAt = null) =>
        new(FetchedAt, endedAt ?? FetchedAt.AddHours(2), startSoc, endSoc, energy, peakKw,
            lifecycle, source, confidence);

    // Energy that yields a chosen raw SoH for a 60-point window against a 75 kWh pack on AC.
    private static double EnergyForRaw(double rawSoH, double deltaSoc = 60, double reference = 75)
    {
        var usable = rawSoH / 100 * reference;
        return usable * (deltaSoc / 100) / BatteryHealthEstimator.AcChargingEfficiency;
    }

    [TestMethod]
    public void UnknownYearPhevHasNoModelPackReferenceInsteadOfZeroKwh()
    {
        var unknown = Vehicle(
            powertrain: VehiclePowertrain.PlugInHybrid,
            model: VehicleHealthModel.VolvoXC60,
            modelYear: null,
            battery: 50,
            range: 40);

        Assert.AreEqual(0d, unknown.FactoryUsableBatteryCapacityKwh);
        Assert.AreEqual(0d, unknown.FactoryNominalBatteryCapacityKwh);
        Assert.IsNull(unknown.MeasuredCapacityReference(null));
        Assert.IsNull(BatteryHealthEstimator.Estimate(unknown));

        var reported = unknown with { ReportedBatteryCapacityKwh = 18.8 };
        Assert.AreEqual(18.8, reported.MeasuredCapacityReference(null)!.Value.Kwh, 1e-9);
        Assert.AreEqual(CapacityReferenceSource.ProviderReported,
            reported.MeasuredCapacityReference(null)!.Value.Source);

        var dated = unknown with { ModelYear = "2023" };
        Assert.AreEqual(14.9, dated.FactoryUsableBatteryCapacityKwh, 1e-9);
        Assert.AreEqual(18.8, dated.FactoryNominalBatteryCapacityKwh, 1e-9);
        Assert.IsNotNull(dated.MeasuredCapacityReference(null));
    }

    [TestMethod]
    public void FullChargeRangeDefinesStateOfHealth()
    {
        var estimate = BatteryHealthEstimator.Estimate(Vehicle(), Specification);

        Assert.IsNotNull(estimate);
        Assert.AreEqual(60.0, estimate.StateOfHealthPercent, 1e-9);
        Assert.AreEqual(60.0, estimate.RawStateOfHealthPercent, 1e-9);
        Assert.AreEqual(40.0, estimate.DegradationPercent, 1e-9);
        Assert.AreEqual(46.8, estimate.EstimatedUsableCapacityKwh, 1e-9);
        Assert.AreEqual(78.0, estimate.ReferenceUsableCapacityKwh, 1e-9);
        Assert.AreEqual(240.0, estimate.FullChargeRangeKm!.Value, 1e-9);
        Assert.AreEqual(400.0, estimate.WltpReferenceRangeKm!.Value, 1e-9);
        Assert.AreEqual(FetchedAt, estimate.RecordedAt);
        Assert.IsFalse(estimate.IsRemembered);
        Assert.AreEqual(BatteryHealthEstimator.FullChargeRangeMethod, estimate.Method);
        Assert.IsTrue(BatteryHealthEstimate.MethodologySummary.Contains(
            "not a battery-management-system measurement", StringComparison.Ordinal));
    }

    [TestMethod]
    public void StateOfHealthIsCappedWhileRawKeepsTheExcess()
    {
        var estimate = BatteryHealthEstimator.Estimate(Vehicle(range: 200), new VehicleSpecificationOverride(78, 150));

        Assert.IsNotNull(estimate);
        Assert.AreEqual(100.0, estimate.StateOfHealthPercent, 1e-9);
        Assert.AreEqual(133.3, estimate.RawStateOfHealthPercent, 1e-9);
        Assert.AreEqual(0.0, estimate.DegradationPercent, 1e-9);
        Assert.AreEqual(78.0, estimate.EstimatedUsableCapacityKwh, 1e-9);
    }

    [TestMethod]
    [DataRow(99.9)]
    [DataRow(99.4)]
    [DataRow(50.0)]
    public void PartialChargeIsRejected(double battery)
    {
        Assert.IsNull(BatteryHealthEstimator.Estimate(Vehicle(battery: battery), Specification));
    }

    [TestMethod]
    public void ModelTableIsTheWltpAndCapacityFallback()
    {
        var state = Vehicle();
        var estimate = BatteryHealthEstimator.Estimate(state);

        Assert.IsNotNull(estimate);
        Assert.AreEqual(50.0, estimate.StateOfHealthPercent, 1e-9);
        Assert.AreEqual(480.0, estimate.WltpReferenceRangeKm!.Value, 1e-9);
        Assert.AreEqual(75.0, estimate.ReferenceUsableCapacityKwh, 1e-9);
        Assert.AreEqual(37.5, estimate.EstimatedUsableCapacityKwh, 1e-9);
    }

    [TestMethod]
    public void PhevWithoutElectricWltpNeedsAnOverride()
    {
        var state = Vehicle(VehiclePowertrain.PlugInHybrid, VehicleHealthModel.VolvoV60,
            modelYear: "2021", range: 200);

        Assert.IsNull(BatteryHealthEstimator.Estimate(state));

        var estimate = BatteryHealthEstimator.Estimate(state, Specification);
        Assert.IsNotNull(estimate);
        Assert.AreEqual(50.0, estimate.StateOfHealthPercent, 1e-9);
        Assert.AreEqual(400.0, estimate.WltpReferenceRangeKm!.Value, 1e-9);
        Assert.AreEqual(78.0, estimate.ReferenceUsableCapacityKwh, 1e-9);
    }

    [TestMethod]
    public void Xc40TwinEngineUsesItsOwnElectricWltpAndPack()
    {
        var state = Vehicle(VehiclePowertrain.PlugInHybrid, VehicleHealthModel.VolvoXC40,
            modelYear: "2021", range: 36);
        var estimate = BatteryHealthEstimator.Estimate(state);

        Assert.IsNotNull(estimate);
        Assert.AreEqual(80.0, estimate.StateOfHealthPercent, 1e-9);
        Assert.AreEqual(45.0, estimate.WltpReferenceRangeKm!.Value, 1e-9);
        Assert.AreEqual(8.5, estimate.ReferenceUsableCapacityKwh, 1e-9);
        Assert.AreEqual(6.8, estimate.EstimatedUsableCapacityKwh, 1e-9);
        Assert.AreEqual(10.7, state.FactoryNominalBatteryCapacityKwh, 1e-9);

        var later = Vehicle(VehiclePowertrain.PlugInHybrid, VehicleHealthModel.VolvoXC40,
            modelYear: "2022", range: 45);
        var full = BatteryHealthEstimator.Estimate(later);
        Assert.IsNotNull(full);
        Assert.AreEqual(100.0, full.StateOfHealthPercent, 1e-9);
        Assert.AreEqual(8.5, full.ReferenceUsableCapacityKwh, 1e-9);
        Assert.IsNull(BatteryHealthEstimator.Estimate(later with { BatteryPercentage = 99.9 }));
    }

    [TestMethod]
    [DataRow("2021", 9.1)]
    [DataRow("2022", 14.9)]
    public void SpaPhevUsesTheYearSpecificPack(string modelYear, double expectedCapacity)
    {
        var state = Vehicle(VehiclePowertrain.PlugInHybrid, VehicleHealthModel.VolvoV60,
            modelYear: modelYear, range: 25);
        var estimate = BatteryHealthEstimator.Estimate(
            state, new VehicleSpecificationOverride(null, 50));

        Assert.IsNotNull(estimate);
        Assert.AreEqual(expectedCapacity, estimate.ReferenceUsableCapacityKwh, 1e-9);
        Assert.AreEqual(50.0, estimate.StateOfHealthPercent, 1e-9);
        Assert.AreEqual(CapacityReferenceSource.ModelReference,
            state.MeasuredCapacityReference(null)!.Value.Source);
    }

    [TestMethod]
    public void ConfiguredCapacityExcludesProviderReportWhileMeasuredPrefersIt()
    {
        var state = Vehicle(reportedCapacity: 90);
        var overrideCapacity = new VehicleSpecificationOverride(78, null);

        Assert.AreEqual(78.0, state.ConfiguredCapacityReference(overrideCapacity).Kwh, 1e-9);
        Assert.AreEqual(CapacityReferenceSource.UserEntered,
            state.ConfiguredCapacityReference(overrideCapacity).Source);
        Assert.AreEqual(78.0, state.MeasuredCapacityReference(overrideCapacity)!.Value.Kwh, 1e-9);

        Assert.AreEqual(75.0, state.ConfiguredCapacityReference(null).Kwh, 1e-9);
        Assert.AreEqual(CapacityReferenceSource.ModelReference,
            state.ConfiguredCapacityReference(null).Source);
        Assert.AreEqual(90.0, state.MeasuredCapacityReference(null)!.Value.Kwh, 1e-9);
        Assert.AreEqual(CapacityReferenceSource.ProviderReported,
            state.MeasuredCapacityReference(null)!.Value.Source);

        var noReport = Vehicle(reportedCapacity: 0);
        Assert.AreEqual(75.0, noReport.MeasuredCapacityReference(null)!.Value.Kwh, 1e-9);
        Assert.AreEqual(CapacityReferenceSource.ModelReference,
            noReport.MeasuredCapacityReference(null)!.Value.Source);
    }

    [TestMethod]
    public void UnknownModelUsesTheGenericReference()
    {
        var state = Vehicle(model: VehicleHealthModel.Unknown);

        var estimate = BatteryHealthEstimator.Estimate(state);
        Assert.IsNotNull(estimate);
        Assert.AreEqual(75.0, estimate.ReferenceUsableCapacityKwh, 1e-9);
        Assert.AreEqual(480.0, estimate.WltpReferenceRangeKm!.Value, 1e-9);
    }

    [TestMethod]
    public void FullChargeRangeIsNotAvailableWithoutAUsablePack()
    {
        var state = Vehicle(reportedCapacity: 4.9) with
        {
            Model = VehicleHealthModel.Unknown
        };

        Assert.IsNull(BatteryHealthEstimator.Estimate(state, new VehicleSpecificationOverride(null, 400)));
        Assert.IsNull(BatteryHealthEstimator.Estimate(Vehicle(range: 0), Specification));
        Assert.IsNull(BatteryHealthEstimator.Estimate(
            Vehicle(powertrain: VehiclePowertrain.Combustion), Specification));
    }

    [TestMethod]
    public void SessionEnergyDefinesStateOfHealth()
    {
        var endedAt = FetchedAt.AddHours(2);
        var estimate = BatteryHealthEstimator.EstimateFromChargingSession(
            Session(endedAt: endedAt), 75);

        Assert.IsNotNull(estimate);
        Assert.AreEqual(BatteryHealthEstimator.SessionEnergyMethod, estimate.Method);
        Assert.AreEqual(79.1, estimate.StateOfHealthPercent, 1e-9);
        Assert.AreEqual(79.1, estimate.RawStateOfHealthPercent, 1e-9);
        Assert.AreEqual(20.9, estimate.DegradationPercent, 1e-9);
        Assert.AreEqual(59.3, estimate.EstimatedUsableCapacityKwh, 1e-9);
        Assert.IsNull(estimate.FullChargeRangeKm);
        Assert.IsNull(estimate.WltpReferenceRangeKm);
        Assert.AreEqual(endedAt, estimate.RecordedAt);
    }

    [TestMethod]
    public void DcSessionUsesTheHigherEfficiency()
    {
        var estimate = BatteryHealthEstimator.EstimateFromChargingSession(
            Session(peakKw: 50, confidence: ChargingSessionConfidence.Medium), 75);

        Assert.IsNotNull(estimate);
        Assert.AreEqual(84.4, estimate.StateOfHealthPercent, 1e-9);
        Assert.AreEqual(63.3, estimate.EstimatedUsableCapacityKwh, 1e-9);
    }

    [TestMethod]
    [DataRow(22.0, 79.1)]
    [DataRow(22.1, 84.4)]
    public void DcThresholdUsesAcAtTheBoundaryAndDcAboveIt(double peakKw, double expectedSoH)
    {
        var estimate = BatteryHealthEstimator.EstimateFromChargingSession(Session(peakKw: peakKw), 75);

        Assert.IsNotNull(estimate);
        Assert.AreEqual(expectedSoH, estimate.StateOfHealthPercent, 1e-9);
    }

    [TestMethod]
    public void NarrowWeakOrLegacySessionsAreRejected()
    {
        Assert.IsNull(BatteryHealthEstimator.EstimateFromChargingSession(
            Session(startSoc: 50, endSoc: 79.9), 75), "A 29.9-point window is too narrow.");
        Assert.IsNull(BatteryHealthEstimator.EstimateFromChargingSession(
            Session(confidence: ChargingSessionConfidence.Low), 75));
        Assert.IsNull(BatteryHealthEstimator.EstimateFromChargingSession(
            Session(source: ChargingSessionEnergySource.SocCapacityEstimate), 75));
        Assert.IsNull(BatteryHealthEstimator.EstimateFromChargingSession(
            Session(energy: 200), 75), "The raw SoH is outside the accepted band.");
        Assert.IsNull(BatteryHealthEstimator.EstimateFromChargingSession(
            Session(lifecycle: ChargingSessionLifecycleState.Interrupted), 75));
        Assert.IsNull(BatteryHealthEstimator.EstimateFromChargingSession(Session(endSoc: null), 75));
        Assert.IsNull(BatteryHealthEstimator.EstimateFromChargingSession(
            Session(startSoc: 50, endSoc: 50), 75));
        Assert.IsNull(BatteryHealthEstimator.EstimateFromChargingSession(Session(energy: 0), 75));
        Assert.IsNull(BatteryHealthEstimator.EstimateFromChargingSession(Session(), 4.9));
        Assert.IsNull(BatteryHealthEstimator.EstimateFromChargingSession(
            Session(energy: double.PositiveInfinity), 75));
    }

    [TestMethod]
    public void SessionEnergyAcceptsBandAndWindowBoundaries()
    {
        var low = BatteryHealthEstimator.EstimateFromChargingSession(
            Session(energy: EnergyForRaw(50)), 75);
        Assert.IsNotNull(low);
        Assert.AreEqual(50.0, low.StateOfHealthPercent, 1e-9);
        Assert.AreEqual(37.5, low.EstimatedUsableCapacityKwh, 1e-9);

        var high = BatteryHealthEstimator.EstimateFromChargingSession(
            Session(energy: EnergyForRaw(110)), 75);
        Assert.IsNotNull(high);
        Assert.AreEqual(110.0, high.RawStateOfHealthPercent, 1e-9);
        Assert.AreEqual(100.0, high.StateOfHealthPercent, 1e-9, "The display value is capped.");
        Assert.AreEqual(75.0, high.EstimatedUsableCapacityKwh, 1e-9, "Usable capacity cannot exceed the pack.");

        var narrowest = BatteryHealthEstimator.EstimateFromChargingSession(
            Session(startSoc: 20, endSoc: 50, energy: EnergyForRaw(80, 30)), 75);
        Assert.IsNotNull(narrowest, "A 30-point window is the minimum.");
        Assert.AreEqual(80.0, narrowest.StateOfHealthPercent, 1e-9);
    }

    [TestMethod]
    public void SessionEnergyRejectsOutsideTheRawBand()
    {
        Assert.IsNull(BatteryHealthEstimator.EstimateFromChargingSession(
            Session(energy: EnergyForRaw(49.9)), 75));
        Assert.IsNull(BatteryHealthEstimator.EstimateFromChargingSession(
            Session(energy: EnergyForRaw(110.1)), 75));
    }

    [TestMethod]
    public void FusedSoHRequiresAgreement()
    {
        Assert.AreEqual(92.5, BatteryHealthEstimator.FusedSoH(92, 93)!.Value, 1e-9);
        Assert.IsNull(BatteryHealthEstimator.FusedSoH(92, 70));
        Assert.AreEqual(90.0, BatteryHealthEstimator.FusedSoH(null, 90)!.Value, 1e-9);
        Assert.AreEqual(92.0, BatteryHealthEstimator.FusedSoH(92, null)!.Value, 1e-9);
        Assert.IsNull(BatteryHealthEstimator.FusedSoH(null, null));
        Assert.AreEqual(92.5, BatteryHealthEstimator.FusedSoH(90, 95)!.Value, 1e-9,
            "A five-point difference is within tolerance.");
        Assert.IsNull(BatteryHealthEstimator.FusedSoH(90, 95.1),
            "A difference above five points hides a method conflict.");
    }

    [TestMethod]
    public void StableMedianIgnoresAnOutlierAndTheOldestRecord()
    {
        BatteryHealthRecord Record(int id, double soh, int day) => new(
            id, DateTimeOffset.FromUnixTimeSeconds(day * 86_400L), soh);

        var records = new[]
        {
            Record(1, 10, 0), // Oldest: outside the three-record window.
            Record(2, 92, 1),
            Record(3, 60, 2), // One bad reading cannot move a median of three.
            Record(4, 91, 3)
        };

        Assert.AreEqual(91.0, BatteryHealthEstimator.StableMedianSoH(records)!.Value, 1e-9);
        Assert.AreEqual(91.0, BatteryHealthEstimator.StableMedianSoH(records, limit: 1)!.Value, 1e-9);
        Assert.AreEqual(75.5, BatteryHealthEstimator.StableMedianSoH(records[^2..])!.Value, 1e-9,
            "An even window averages its two middle values.");
        Assert.IsNull(BatteryHealthEstimator.StableMedianSoH(Array.Empty<BatteryHealthRecord>()));
    }

    [TestMethod]
    public void RememberedEstimateRecoversItsReferenceCapacity()
    {
        var estimate = BatteryHealthEstimator.Remembered(
            92, 8, 71.76, FetchedAt, 75);

        Assert.AreEqual(92.0, estimate.StateOfHealthPercent, 1e-9);
        Assert.AreEqual(92.0, estimate.RawStateOfHealthPercent, 1e-9);
        Assert.AreEqual(8.0, estimate.DegradationPercent, 1e-9);
        Assert.AreEqual(78.0, estimate.ReferenceUsableCapacityKwh, 1e-9);
        Assert.AreEqual(FetchedAt, estimate.RecordedAt);
        Assert.IsNull(estimate.FullChargeRangeKm);
        Assert.IsTrue(estimate.IsRemembered);
        Assert.AreEqual(BatteryHealthEstimator.FullChargeRangeMethod, estimate.Method);

        var withoutFraction = BatteryHealthEstimator.Remembered(0, 100, 0, FetchedAt, 75);
        Assert.AreEqual(75.0, withoutFraction.ReferenceUsableCapacityKwh, 1e-9);
    }
}

[TestClass]
public sealed class ChargingCostSplitTests
{
    private static readonly ElectricityRatePolicy FixedPolicy =
        new(ElectricityRateMode.Fixed, 0, 0, true);

    private static PricedChargingSession Costed(
        string id,
        ChargingSessionPlace place,
        double energy,
        double? cost = null,
        double? tariff = null,
        string? currency = "kr",
        double? spot = null,
        double? wallboxCost = null,
        bool hasWallbox = false) =>
        new(id, place, energy, wallboxCost, hasWallbox, spot, cost, tariff, currency);

    [TestMethod]
    public void CurrencySymbolsAndCodesNormalizeBeforeComparison()
    {
        Assert.AreEqual("SEK", CurrencyCode.Normalize(" kr "));
        Assert.AreEqual("SEK", CurrencyCode.Normalize("SEK"));
        Assert.AreEqual("EUR", CurrencyCode.Normalize("€"));
        Assert.AreNotEqual(CurrencyCode.Normalize("SEK"), CurrencyCode.Normalize("EUR"));

        var split = ChargingCostSplit.Resolve(
        [
            Costed("home", ChargingSessionPlace.Home, 10, cost: 20, currency: "kr"),
            Costed("public", ChargingSessionPlace.PublicCharging, 10, cost: 30, currency: "SEK")
        ], FixedPolicy, fallbackPricePerKwh: 2, defaultCurrency: "kr");
        Assert.IsNotNull(split);
        Assert.AreEqual(50, split.TotalAmount, 1e-9);
    }

    [TestMethod]
    public void HomeAndPublicBucketsAddUpToTheTotal()
    {
        var split = ChargingCostSplit.Resolve(
        [
            Costed("home-1", ChargingSessionPlace.Home, 10, cost: 20),
            Costed("public-1", ChargingSessionPlace.PublicCharging, 30, cost: 120),
            Costed("home-2", ChargingSessionPlace.Home, 20, tariff: 1.5),
            Costed("public-2", ChargingSessionPlace.PublicCharging, 5)
        ], FixedPolicy, fallbackPricePerKwh: 2, defaultCurrency: "kr");

        Assert.IsNotNull(split);
        Assert.AreEqual("SEK", split.Currency);
        Assert.AreEqual(50.0, split.Home.Amount, 1e-9);
        Assert.AreEqual(30.0, split.Home.EnergyKwh, 1e-9);
        Assert.AreEqual(2, split.Home.SessionCount);
        Assert.AreEqual(130.0, split.PublicCharging.Amount, 1e-9);
        Assert.AreEqual(35.0, split.PublicCharging.EnergyKwh, 1e-9);
        Assert.AreEqual(2, split.PublicCharging.SessionCount);
        Assert.AreEqual(180.0, split.TotalAmount, 1e-9);
        Assert.AreEqual(65.0, split.TotalEnergyKwh, 1e-9);
        Assert.AreEqual(4, split.TotalSessionCount);
        Assert.AreEqual(1, split.FallbackSessions, "Only the unpriced public session used the fallback rate.");
    }

    [TestMethod]
    public void AutomaticPricingKeepsTheSplitConsistentWithTheSessionCost()
    {
        var policy = new ElectricityRatePolicy(ElectricityRateMode.Automatic, 0, 0, true);
        var split = ChargingCostSplit.Resolve(
        [
            Costed("home", ChargingSessionPlace.Home, 10, cost: 99, spot: 10),
            Costed("public", ChargingSessionPlace.PublicCharging, 10, cost: 99)
        ], policy, fallbackPricePerKwh: 2, defaultCurrency: "kr");

        Assert.IsNotNull(split);
        Assert.AreEqual(12.5, split.Home.Amount, 1e-9, "The covered session is priced from its market cost.");
        Assert.AreEqual(99.0, split.PublicCharging.Amount, 1e-9, "The uncovered session keeps its stored cost.");
        Assert.AreEqual(111.5, split.TotalAmount, 1e-9);
        Assert.AreEqual(0, split.FallbackSessions);
    }

    [TestMethod]
    public void WallboxCostOutranksEstimatesAndUnmeteredWallboxFallsBackToZero()
    {
        var split = ChargingCostSplit.Resolve(
        [
            Costed("measured", ChargingSessionPlace.Home, 10, cost: 5,
                wallboxCost: 42, hasWallbox: true),
            Costed("unmetered", ChargingSessionPlace.PublicCharging, 0,
                hasWallbox: true)
        ], FixedPolicy, fallbackPricePerKwh: 2, defaultCurrency: "kr");

        Assert.IsNotNull(split);
        Assert.AreEqual(42.0, split.Home.Amount, 1e-9);
        Assert.AreEqual(42.0, split.TotalAmount, 1e-9);
        Assert.AreEqual(1, split.FallbackSessions);
    }

    [TestMethod]
    public void BlankCurrenciesUseTheReadersDefault()
    {
        var split = ChargingCostSplit.Resolve(
        [
            Costed("padded", ChargingSessionPlace.Home, 10, cost: 20, currency: " kr "),
            Costed("blank", ChargingSessionPlace.PublicCharging, 10, cost: 20, currency: ""),
            Costed("absent", ChargingSessionPlace.PublicCharging, 10, cost: 20, currency: null)
        ], FixedPolicy, fallbackPricePerKwh: 2, defaultCurrency: "kr");

        Assert.IsNotNull(split);
        Assert.AreEqual("SEK", split.Currency);
        Assert.AreEqual(60.0, split.TotalAmount, 1e-9);
    }

    [TestMethod]
    public void MixedCurrenciesHaveNoCombinedSplit()
    {
        Assert.IsNull(ChargingCostSplit.Resolve(
        [
            Costed("home", ChargingSessionPlace.Home, 10, cost: 20, currency: "kr"),
            Costed("public", ChargingSessionPlace.PublicCharging, 10, cost: 3, currency: "€")
        ], FixedPolicy, fallbackPricePerKwh: 2, defaultCurrency: "kr"));

        var normalized = ChargingCostSplit.Resolve(
        [
            Costed("home", ChargingSessionPlace.Home, 10, cost: 20, currency: "kr"),
            Costed("public", ChargingSessionPlace.PublicCharging, 10, cost: 20, currency: "KR")
        ], FixedPolicy, fallbackPricePerKwh: 2, defaultCurrency: "kr");
        Assert.IsNotNull(normalized, "A symbol and its code are the same currency.");
        Assert.AreEqual("SEK", normalized.Currency);
    }

    [TestMethod]
    public void NoSessionsProducesAnEmptySplitInTheDefaultCurrency()
    {
        var split = ChargingCostSplit.Resolve(
            Array.Empty<PricedChargingSession>(), FixedPolicy, 2, "kr");

        Assert.IsNotNull(split);
        Assert.AreEqual("SEK", split.Currency);
        Assert.AreEqual(0.0, split.TotalAmount, 1e-9);
        Assert.AreEqual(0.0, split.TotalEnergyKwh, 1e-9);
        Assert.AreEqual(0, split.TotalSessionCount);
        Assert.AreEqual(0, split.FallbackSessions);
    }

    [TestMethod]
    public void EveryUnpricedSessionCountsAsFallback()
    {
        var split = ChargingCostSplit.Resolve(
        [
            Costed("home", ChargingSessionPlace.Home, 10),
            Costed("public", ChargingSessionPlace.PublicCharging, 20)
        ], FixedPolicy, fallbackPricePerKwh: 2, defaultCurrency: "kr");

        Assert.IsNotNull(split);
        Assert.AreEqual(2, split.FallbackSessions);
        Assert.AreEqual(20.0, split.Home.Amount, 1e-9);
        Assert.AreEqual(40.0, split.PublicCharging.Amount, 1e-9);
        Assert.AreEqual(60.0, split.TotalAmount, 1e-9);
    }
}
