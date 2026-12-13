using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class HistoryPeriodTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void PresetDaysAndHalfOpenBounds()
    {
        Assert.AreEqual(7, HistoryPeriod.SevenDays.Days());
        Assert.AreEqual(30, HistoryPeriod.ThirtyDays.Days());
        Assert.AreEqual(90, HistoryPeriod.NinetyDays.Days());
        Assert.AreEqual(365, HistoryPeriod.OneYear.Days());
        Assert.IsNull(HistoryPeriod.All.Days());
        Assert.IsNull(HistoryPeriod.Custom.Days());

        var range = HistoryPeriod.SevenDays.Range(Now);
        Assert.AreEqual(Now.AddDays(-7), range.Start);
        Assert.AreEqual(Now, range.End);
        Assert.IsTrue(range.Contains(range.Start));
        Assert.IsFalse(range.Contains(range.End));
        Assert.IsFalse(range.Contains(range.Start.AddTicks(-1)));
    }

    [TestMethod]
    public void CustomRangeUsesWholeDaysAndNormalizesOrder()
    {
        var range = HistoryPeriod.Custom.Range(
            Now,
            new DateTimeOffset(2026, 11, 20, 23, 30, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 10, 8, 0, 0, TimeSpan.Zero));

        Assert.AreEqual(new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero), range.Start);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 21, 0, 0, 0, TimeSpan.Zero), range.End);
        Assert.IsTrue(range.Contains(new DateTimeOffset(2026, 11, 20, 23, 59, 59, TimeSpan.Zero)));
        Assert.IsFalse(range.Contains(range.End));
    }

    [TestMethod]
    public void PeriodKeysAreStableAndDistinct()
    {
        var key = HistoryPeriod.ThirtyDays.Key(Now);
        Assert.AreEqual(key, HistoryPeriod.ThirtyDays.Key(Now));
        Assert.AreEqual(
            $"30d|{Now.AddDays(-30).ToUnixTimeSeconds()}|{Now.ToUnixTimeSeconds()}", key);
        Assert.AreEqual("all", HistoryPeriod.All.Key(Now));
        Assert.AreEqual(
            new HistoryRange(Now.AddDays(-7), Now).Key,
            HistoryPeriod.SevenDays.Range(Now).Key);
        Assert.AreNotEqual(HistoryPeriod.SevenDays.Key(Now), HistoryPeriod.ThirtyDays.Key(Now));
    }

    [TestMethod]
    public void AllRangeContainsEveryStoredInstant()
    {
        var range = HistoryPeriod.All.Range(Now);
        Assert.IsTrue(range.Contains(DateTimeOffset.MinValue));
        Assert.IsTrue(range.Contains(Now));
        Assert.IsFalse(range.Contains(DateTimeOffset.MaxValue));
    }
}

[TestClass]
public sealed class ReportPeriodTests
{
    [TestMethod]
    public void MonthlyWindowIsHalfOpenAndCompletedWindowIsPreviousMonth()
    {
        var date = new DateTimeOffset(2026, 11, 29, 9, 30, 0, TimeSpan.Zero);
        var current = ReportCadence.Monthly.PeriodContaining(date, zone: TimeZoneInfo.Utc);

        Assert.AreEqual(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), current.Start);
        Assert.AreEqual(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), current.End);
        Assert.IsTrue(current.Contains(date));
        Assert.IsFalse(current.Contains(current.End));
        Assert.AreEqual("November 2026", current.TitleText);
        Assert.AreEqual("Monthly", ReportCadence.Monthly.Title());

        var completed = ReportCadence.Monthly.CompletedPeriodEndingAt(
            new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), zone: TimeZoneInfo.Utc);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), completed.Start);
        Assert.AreEqual(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), completed.End);
        Assert.AreEqual(
            $"monthly|{new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds()}",
            completed.Key);
    }

    [TestMethod]
    public void WeeklyWindowStartsOnConfiguredFirstDay()
    {
        var sunday = new DateTimeOffset(2026, 11, 29, 18, 0, 0, TimeSpan.Zero);
        var mondayWindow = ReportCadence.Weekly.PeriodContaining(sunday, zone: TimeZoneInfo.Utc);

        Assert.AreEqual(new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero), mondayWindow.Start);
        Assert.AreEqual(mondayWindow.Start.AddDays(7), mondayWindow.End);
        Assert.IsTrue(mondayWindow.Contains(sunday));
        Assert.IsFalse(mondayWindow.Contains(mondayWindow.End));
        StringAssert.Contains(mondayWindow.TitleText, "Nov 23");

        var sundayWindow = ReportCadence.Weekly.PeriodContaining(sunday, DayOfWeek.Sunday, TimeZoneInfo.Utc);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 29, 0, 0, 0, TimeSpan.Zero), sundayWindow.Start);
        Assert.AreEqual("Weekly", ReportCadence.Weekly.Title());

        var completed = ReportCadence.Weekly.CompletedPeriodEndingAt(
            new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero), zone: TimeZoneInfo.Utc);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero), completed.Start);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero), completed.End);
    }
}

[TestClass]
public sealed class HistoryGroupTests
{
    [TestMethod]
    public void GroupsOwnTheirSectionsAndOverviewIsUniversal()
    {
        var mapping = new (string Id, HistoryGroup Group)[]
        {
            ("charging-curve", HistoryGroup.Charging),
            ("charge-locations", HistoryGroup.Charging),
            ("trips", HistoryGroup.Driving),
            ("monthly-mileage", HistoryGroup.Driving),
            ("fuel-economy", HistoryGroup.EnergyAndFuel),
            ("reports", HistoryGroup.EnergyAndFuel),
            ("air-quality", HistoryGroup.Cabin),
            ("warnings", HistoryGroup.Activity),
            ("tyre-pressure", HistoryGroup.Status)
        };

        foreach (var (id, group) in mapping)
        {
            Assert.AreEqual((HistoryGroup?)group, HistoryGroupExtensions.ForSection(id));
            foreach (var candidate in Enum.GetValues<HistoryGroup>())
            {
                Assert.AreEqual(
                    candidate is HistoryGroup.All || candidate == group,
                    candidate.Contains(id));
            }
        }
    }

    [TestMethod]
    public void MonthBelongsToChargingAndDrivingOnly()
    {
        foreach (var group in Enum.GetValues<HistoryGroup>())
        {
            var expected = group is HistoryGroup.All or HistoryGroup.Charging or HistoryGroup.Driving;
            Assert.AreEqual(expected, group.Contains("month"));
            Assert.IsTrue(group.Contains("overview"));
        }

        Assert.IsTrue(HistoryGroup.All.Contains("no-such-section"));
        Assert.IsFalse(HistoryGroup.Status.Contains("no-such-section"));
        Assert.AreEqual("Energy & Fuel", HistoryGroup.EnergyAndFuel.Title());
        Assert.AreEqual("Cabin", HistoryGroup.Cabin.Title());
    }
}

[TestClass]
public sealed class HistoryInsightsCalculationTests
{
    private static readonly DateTimeOffset Origin = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void ThresholdsAndBoundsMatchTheSource()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(900), HistoryInsights.ChargingCurveGapThreshold);
        Assert.AreEqual(TimeSpan.FromDays(3), HistoryInsights.DefaultChartGapThreshold);
        Assert.AreEqual(500.0, HistoryInsights.MaxPlausiblePowerKw);
        Assert.AreEqual(170.0, HistoryInsights.PetrolCarGramsCO2PerKm);
        Assert.AreEqual(2.0, HistoryInsights.MinEfficiencyKwhPer100Km);
        Assert.AreEqual(60.0, HistoryInsights.MaxEfficiencyKwhPer100Km);
        Assert.AreEqual(1.0, HistoryInsights.FuelMinLitersPer100Km);
        Assert.AreEqual(30.0, HistoryInsights.FuelMaxLitersPer100Km);
        Assert.AreEqual((2.0, 60.0), HistoryInsights.EfficiencyBounds);
        Assert.AreEqual((1.0, 30.0), HistoryInsights.FuelConsumptionBounds);
    }

    [TestMethod]
    public void SegmentsBreakOnlyBeyondTheThreshold()
    {
        var samples = new[]
        {
            new OdometerPoint(1, Origin, 100),
            new OdometerPoint(2, Origin.AddMinutes(15), 101),
            new OdometerPoint(3, Origin.AddMinutes(30).AddSeconds(1), 102),
            new OdometerPoint(4, Origin.AddMinutes(31), 103)
        };
        Func<OdometerPoint, DateTimeOffset> stamp = point => point.Timestamp;

        var curveRuns = HistoryInsights.Segments(samples, HistoryInsights.ChargingCurveGapThreshold, stamp);
        Assert.AreEqual(2, curveRuns.Count);
        CollectionAssert.AreEqual(new long[] { 1, 2 }, curveRuns[0].Select(point => point.Id).ToArray());
        CollectionAssert.AreEqual(new long[] { 3, 4 }, curveRuns[1].Select(point => point.Id).ToArray());

        // A gap exactly equal to the threshold stays in the same run; only a longer one breaks.
        var atThreshold = new[] { samples[0], new OdometerPoint(5, Origin.AddDays(3), 102) };
        Assert.AreEqual(1, HistoryInsights.Segments(
            atThreshold, HistoryInsights.DefaultChartGapThreshold, stamp).Count);

        var daily = new[]
        {
            samples[0],
            new OdometerPoint(6, Origin.AddDays(3).AddSeconds(1), 102),
            new OdometerPoint(7, Origin.AddDays(3).AddMinutes(1), 103)
        };
        var chartRuns = HistoryInsights.Segments(daily, HistoryInsights.DefaultChartGapThreshold, stamp);
        Assert.AreEqual(2, chartRuns.Count);
        Assert.AreEqual(1, chartRuns[0].Count);
        Assert.AreEqual(2, chartRuns[1].Count);
        Assert.AreEqual(0, HistoryInsights.Segments(Array.Empty<OdometerPoint>(), TimeSpan.Zero, stamp).Count);
    }

    [TestMethod]
    public void EfficiencyTrendDropsBadRowsAndCollapsesShortPlateaus()
    {
        var records = new[]
        {
            new TelemetrySample(1, Origin, 12.0, "kwh"),
            new TelemetrySample(2, Origin.AddHours(1), 12.02, "kwh"),
            new TelemetrySample(3, Origin.AddHours(7), 12.02, "kwh"),
            new TelemetrySample(4, Origin.AddHours(8), 1.9, "kwh"),
            new TelemetrySample(5, Origin.AddHours(9), 61.0, "kwh"),
            new TelemetrySample(6, Origin.AddHours(10), 20.0, "l"),
            new TelemetrySample(7, Origin.AddHours(11), 60.0, "kwh")
        };

        var points = HistoryInsights.EfficiencyTrend(records);
        CollectionAssert.AreEqual(new long[] { 1, 3, 7 }, points.Select(point => point.Id).ToArray());
        Assert.AreEqual(12.0, points[0].KwhPer100Km, 1e-9);
        Assert.AreEqual(60.0, points[2].KwhPer100Km, 1e-9);
    }

    [TestMethod]
    public void EfficiencySlopeUsesTheSharedLinearFit()
    {
        var points = Enumerable.Range(0, 5)
            .Select(day => new EfficiencyPoint(day + 1, Origin.AddDays(day), 10 + day))
            .ToArray();

        Assert.AreEqual(1.0, HistoryInsights.EfficiencyTrendSlopePerDay(points)!.Value, 1e-9);
        Assert.IsNull(HistoryInsights.EfficiencyTrendSlopePerDay(points.Take(4).ToArray()));
    }

    [TestMethod]
    public void MonthlyMileageAttributesPositiveDeltasToTheLaterMonth()
    {
        var points = new[]
        {
            new OdometerPoint(1, new DateTimeOffset(2026, 1, 5, 8, 0, 0, TimeSpan.Zero), 100),
            new OdometerPoint(2, new DateTimeOffset(2026, 1, 20, 8, 0, 0, TimeSpan.Zero), 150),
            new OdometerPoint(3, new DateTimeOffset(2026, 2, 5, 8, 0, 0, TimeSpan.Zero), 170),
            new OdometerPoint(4, new DateTimeOffset(2026, 2, 6, 8, 0, 0, TimeSpan.Zero), 165),
            new OdometerPoint(5, new DateTimeOffset(2026, 3, 1, 8, 0, 0, TimeSpan.Zero), 195)
        };

        var rows = HistoryInsights.MonthlyMileage(points, TimeZoneInfo.Utc);
        Assert.AreEqual(3, rows.Count);
        Assert.AreEqual(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), rows[0].Month);
        Assert.AreEqual(50.0, rows[0].DistanceKm, 1e-9);
        Assert.AreEqual(new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero), rows[1].Month);
        Assert.AreEqual(20.0, rows[1].DistanceKm, 1e-9);
        Assert.AreEqual(new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), rows[2].Month);
        Assert.AreEqual(30.0, rows[2].DistanceKm, 1e-9);
        Assert.AreEqual(95.0, HistoryInsights.DistanceCovered(points)!.Value, 1e-9);
    }

    [TestMethod]
    public void FuelEconomyUsesLitresSinceThePreviousFillAndOldestFirstOrder()
    {
        var fills = new[]
        {
            new FuelFill(5, Origin.AddDays(4), 40, 16, 1300),
            new FuelFill(4, Origin.AddDays(3), 40, 16, 1200),
            new FuelFill(3, Origin.AddDays(2), 30, 15.5, 1100),
            new FuelFill(2, Origin.AddDays(1), 20, 16, 1000),
            new FuelFill(1, Origin, 80, 15, 900)
        };

        var points = HistoryInsights.FuelEconomyBetweenFills(fills);
        CollectionAssert.AreEqual(new long[] { 2, 3 }, points.Select(point => point.Id).ToArray());
        Assert.AreEqual(20.0, points[0].LitersPer100Km, 1e-9);
        Assert.AreEqual(15.5, points[1].PricePerLiter, 1e-9);
        // 30 L/100 km is the band's inclusive upper bound; the 40 L fills are dropped.
        Assert.AreEqual(30.0, points[1].LitersPer100Km, 1e-9);
    }

    [TestMethod]
    public void EmissionsComparisonUsesThePetrolBaselineAndClampsSavings()
    {
        var comparison = HistoryInsights.EmissionsComparison(100, 20, 100)!;
        Assert.AreEqual(2.0, comparison.ElectricKgCO2, 1e-9);
        Assert.AreEqual(17.0, comparison.PetrolKgCO2, 1e-9);
        Assert.AreEqual(15.0, comparison.AvoidedKgCO2, 1e-9);

        var dirtierGrid = HistoryInsights.EmissionsComparison(100, 20, 1_000)!;
        Assert.AreEqual(0.0, dirtierGrid.AvoidedKgCO2, 1e-9);
        Assert.IsNull(HistoryInsights.EmissionsComparison(0, 20, 100));
        Assert.IsNull(HistoryInsights.EmissionsComparison(100, 20, -1));
    }
}

[TestClass]
public sealed class HistoryCostAttributionTests
{
    private static readonly DateTimeOffset StartedAt = new(2026, 11, 23, 22, 0, 0, TimeSpan.Zero);
    private static readonly ElectricityRatePolicy Fixed = new(ElectricityRateMode.Fixed, 0, 0, true);
    private static readonly ElectricityRatePolicy Automatic = new(ElectricityRateMode.Automatic, 0, 0, true);

    private static HistoryChargingSession Session(double energy = 10, string? currency = "kr") =>
        new("s1", StartedAt, "Home", energy, CurrencySymbol: currency);

    [TestMethod]
    public void MeasuredChargerCostKeepsItsLabelAndAmount()
    {
        var session = Session(20) with
        {
            WallboxEnergyKwh = 19.5,
            WallboxCost = -12.5,
            HasWallbox = true,
            CurrencySymbol = " kr "
        };

        var cost = HistoryInsights.SessionCost(session, Fixed, 2, "kr")!.Value;
        Assert.AreEqual(-12.5, cost.Amount, 1e-9);
        Assert.AreEqual("SEK", cost.Currency);
        Assert.AreEqual(Attribution.Measured, cost.Source);
        Assert.AreEqual("Total Price", cost.Label);
        Assert.IsFalse(cost.IsEstimated);
        Assert.IsNull(cost.Note);

        var energy = HistoryInsights.SessionEnergy(session);
        Assert.AreEqual(19.5, energy.Kwh, 1e-9);
        Assert.AreEqual(Attribution.Measured, energy.Source);
        Assert.AreEqual("Measured Energy", energy.Label);
    }

    [TestMethod]
    public void UnknownIntegratedEnergyNeverBecomesAnEstimatedCostOrLocationTotal()
    {
        var session = Session(0) with { EnergyKnown = false };

        Assert.IsNull(HistoryInsights.SessionCost(
            session, Fixed, fallbackPricePerKwh: 1.25, defaultCurrency: "kr"));
        Assert.IsEmpty(HistoryInsights.LocationCostRows(
            [session], Fixed, fallbackPricePerKwh: 1.25, fallbackCurrency: "kr", unknownLabel: "Unknown"));

        var meteredEnergy = session with { WallboxEnergyKwh = 10, HasWallbox = true };
        var meteredCost = HistoryInsights.SessionCost(
            meteredEnergy, Fixed, fallbackPricePerKwh: 1.25, defaultCurrency: "kr")!.Value;
        Assert.AreEqual(12.5, meteredCost.Amount, 1e-9);
    }

    [TestMethod]
    public void EstimatedCostLabelsCoverStoredPricesAndTheFixedRateFallback()
    {
        var stored = HistoryInsights.SessionCost(Session() with { StoredCost = 25 }, Fixed, 2, "kr")!.Value;
        Assert.AreEqual(25.0, stored.Amount, 1e-9);
        Assert.AreEqual(Attribution.Estimated, stored.Source);
        Assert.AreEqual("Estimated Cost", stored.Label);
        Assert.IsTrue(stored.IsEstimated);
        Assert.IsNull(stored.Note);

        var missingPrice = Session() with { CurrencySymbol = "" };
        var fallback = HistoryInsights.SessionCost(missingPrice, Fixed, 2, "kr")!.Value;
        Assert.AreEqual(20.0, fallback.Amount, 1e-9);
        Assert.AreEqual("SEK", fallback.Currency);
        Assert.AreEqual(Attribution.Estimated, fallback.Source);
        StringAssert.Contains(fallback.Note!, "fixed rate");

        var energy = HistoryInsights.SessionEnergy(missingPrice);
        Assert.AreEqual(10.0, energy.Kwh, 1e-9);
        Assert.AreEqual(Attribution.Estimated, energy.Source);
        Assert.AreEqual("Estimated Energy", energy.Label);
        Assert.IsTrue(energy.IsEstimated);
    }

    [TestMethod]
    public void NegativeSpotPriceIsResolvedAsACostNotAFallback()
    {
        var session = Session() with { SpotCost = -20 };
        var cost = HistoryInsights.SessionCost(session, Automatic, 2, "kr")!.Value;

        Assert.AreEqual(-25.0, cost.Amount, 1e-9);
        Assert.AreEqual(-2.5, cost.Amount / session.EnergyKwh, 1e-9);
        Assert.AreEqual(Attribution.Estimated, cost.Source);
        Assert.IsNull(cost.Note);
    }

    [TestMethod]
    public void TripCostFigureIsAlwaysEstimatedAndStaysNullWithoutInputs()
    {
        var cost = HistoryInsights.TripCostFigure(50, 20, 2, "kr")!.Value;
        Assert.AreEqual(20.0, cost.Amount, 1e-9);
        Assert.AreEqual(Attribution.Estimated, cost.Source);
        Assert.AreEqual("Estimated Cost", cost.Label);

        Assert.IsNull(HistoryInsights.TripCostFigure(50, 1, 2, "kr"));
        Assert.IsNull(HistoryInsights.TripCostFigure(50, 20, null, "kr"));
    }

    [TestMethod]
    public void LocationCostRowsGroupByPlaceAndCurrencySortedByCountThenName()
    {
        var sessions = new[]
        {
            Session(10) with { LocationName = " Home ", SpotCost = -20 },
            Session(10) with { LocationName = "Home", StoredCost = 30 },
            Session(10) with { LocationName = "Work", StoredCost = 30 },
            Session(10) with { LocationName = "Work", StoredCost = 30 },
            Session(5) with { LocationName = "Home", StoredCost = 15, CurrencySymbol = "€" },
            Session(5) with { LocationName = null, StoredCost = 10 }
        };

        var rows = HistoryInsights.LocationCostRows(sessions, Automatic, 2, "kr", "Unknown");
        CollectionAssert.AreEqual(new[] { "Home", "Work", "Home", "Unknown" },
            rows.Select(row => row.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "SEK", "SEK", "EUR", "SEK" },
            rows.Select(row => row.Currency).ToArray());
        Assert.AreEqual(2, rows[0].SessionCount);
        Assert.AreEqual(20.0, rows[0].EnergyKwh, 1e-9);
        Assert.AreEqual(5.0, rows[0].TotalCost, 1e-9, "The negative slot price is not discarded.");
        Assert.AreEqual(0.25, rows[0].AverageCostPerKwh!.Value, 1e-9);
        Assert.AreEqual("Home\u001FSEK", rows[0].Id);
        Assert.AreEqual("Unknown", rows[3].Name);
    }

    [TestMethod]
    public void A_fallback_price_uses_the_configured_currency_not_a_foreign_label()
    {
        var session = Session(10) with { CurrencySymbol = "EUR" };
        var cost = HistoryInsights.SessionCost(session, Fixed, 2, "SEK")!.Value;

        Assert.AreEqual(20.0, cost.Amount, 1e-9);
        Assert.AreEqual("SEK", cost.Currency,
            "The amount was computed from the configured SEK rate, so the EUR label is not honest.");
    }

    [TestMethod]
    public void PriceFilterComparesOnlyWithinOneCurrency()
    {
        var sessions = new[]
        {
            Session(10) with { Id = "sek-high", StoredCost = 100, CurrencySymbol = "SEK" },
            Session(10) with { Id = "sek-low", StoredCost = 10, CurrencySymbol = "kr" },
            Session(10) with { Id = "eur", StoredCost = 1_000, CurrencySymbol = "EUR" }
        };

        var below = HistoryInsights.FilterSessionsByPrice(
            sessions, Fixed, 2, "SEK", HistoryInsights.SessionPriceSelection.AtOrBelowAverage);
        Assert.AreEqual(2, below.Count,
            "Within EUR the only session is at its own average; actual: "
            + string.Join(",", below.Select(session => session.Id)));
        CollectionAssert.AreEquivalent(new[] { "sek-low", "eur" },
            below.Select(session => session.Id).ToArray());
        var above = HistoryInsights.FilterSessionsByPrice(
            sessions, Fixed, 2, "SEK", HistoryInsights.SessionPriceSelection.AboveAverage);
        CollectionAssert.AreEqual(new[] { "sek-high" },
            above.Select(session => session.Id).ToArray());
    }
}

[TestClass]
public sealed class VehiclePeriodReportTests
{
    private static readonly ReportPeriod Period = ReportCadence.Weekly.PeriodContaining(
        new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero), zone: TimeZoneInfo.Utc);

    private static PeriodReportInput Input(bool redacted = true) => new(
        "Polestar 2",
        "ABCDEFGH1234",
        Period,
        [new PeriodReportTrip(new DateTimeOffset(2026, 11, 24, 8, 0, 0, TimeSpan.Zero), 42.5, 8.4, 16.8)],
        [new PeriodReportCharge(new DateTimeOffset(2026, 11, 23, 22, 0, 0, TimeSpan.Zero), 30, 60)],
        [new MaintenanceEntry(
            new DateTimeOffset(2026, 11, 26, 9, 0, 0, TimeSpan.Zero), MaintenanceKind.Service,
            "Oil, filter", 12_345, 900)],
        12_000,
        12_100,
        new DepreciationFigure(300_000, 299_000, 2.5),
        "Assumes 12% a year from 350,000 kr.",
        "kr",
        DistanceUnit.Kilometers,
        new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero),
        redacted);

    [TestMethod]
    public void TextHasEverySectionAndMasksTheVinToItsLastFour()
    {
        var text = VehiclePeriodReport.Text(Input());
        StringAssert.StartsWith(text, "Period Report\n============================================");
        StringAssert.Contains(text, "VIN: ••••••••1234");
        StringAssert.Contains(text, "TOTALS");
        StringAssert.Contains(text, "Distance: 42.5 km");
        StringAssert.Contains(text, "Energy Used: 30.0 kWh");
        StringAssert.Contains(text, "Estimated Trip Cost: 16.80 kr");
        StringAssert.Contains(text, "Charging Cost: 60.00 kr");
        StringAssert.Contains(text, "Maintenance: 900.00 kr");
        StringAssert.Contains(text, "DEPRECIATION");
        StringAssert.Contains(text, "Loss in Period: 1000 kr");
        StringAssert.Contains(text, "Assumes 12% a year from 350,000 kr.");
        StringAssert.Contains(text, "• Nov 24 2026 · 42.5 km · 8.4 kWh · 16.80 kr");
        StringAssert.Contains(text, "• Nov 23 2026 · 30.0 kWh · 60.00 kr");
        StringAssert.Contains(text, "• Nov 26 2026 · Service · Oil, filter · 12,345 km · 900.00 kr");
        StringAssert.Contains(text, "Costs are estimates from your electricity rate");

        StringAssert.Contains(VehiclePeriodReport.Text(Input(false)), "VIN: ABCDEFGH1234");
        Assert.AreEqual("••••••••1234", VehiclePeriodReport.MaskedVin("ABCDEFGH1234"));
        Assert.AreEqual("ABC", VehiclePeriodReport.MaskedVin("ABC"));
        Assert.AreEqual(string.Empty, VehiclePeriodReport.MaskedVin(string.Empty));
    }

    [TestMethod]
    public void CsvUsesFixedHeaderAndTripChargeMaintenanceOrder()
    {
        var lines = VehiclePeriodReport.Csv(Input()).Split('\n');

        Assert.AreEqual(5, lines.Length);
        Assert.AreEqual(
            "Type,Date,Distance (km),Energy (kWh),Cost,Currency,Kind,Title,Odometer (km)",
            lines[0]);
        Assert.AreEqual("trip,2026-11-24T08:00:00Z,42.50,8.40,16.80,kr,,,", lines[1]);
        Assert.AreEqual("charging,2026-11-23T22:00:00Z,,30.00,60.00,kr,,,", lines[2]);
        Assert.AreEqual(
            "maintenance,2026-11-26T09:00:00Z,,,900.00,kr,service,\"Oil, filter\",12345",
            lines[3]);
        StringAssert.StartsWith(lines[4], "depreciation,");
    }

    [TestMethod]
    public void CsvKeepsNegativeCostsAndEmptyMeasurements()
    {
        var input = Input() with
        {
            Trips = [],
            Maintenance = [],
            Charges = [new PeriodReportCharge(new DateTimeOffset(2026, 11, 25, 2, 0, 0, TimeSpan.Zero), 10, -12.5)]
        };

        var lines = VehiclePeriodReport.Csv(input).Split('\n');
        Assert.AreEqual(3, lines.Length);
        Assert.AreEqual("charging,2026-11-25T02:00:00Z,,10.00,-12.50,kr,,,", lines[1]);
        StringAssert.StartsWith(lines[2], "depreciation,");
    }

    [TestMethod]
    public void SummaryTotalsAndEmptySectionsAreConsistent()
    {
        var input = Input();
        Assert.AreEqual(42.5, input.DistanceKm, 1e-9);
        Assert.AreEqual(8.4, input.TripEnergyKwh, 1e-9);
        Assert.AreEqual(16.8, input.TripCost, 1e-9);
        Assert.AreEqual(1, input.TripCostCoverage);
        Assert.AreEqual(30.0, input.ChargingEnergyKwh, 1e-9);
        Assert.AreEqual(60.0, input.ChargingCost, 1e-9);
        Assert.AreEqual(1, input.ChargingCostCoverage);
        Assert.AreEqual(900.0, input.MaintenanceCost, 1e-9);
        Assert.AreEqual(100, input.OdometerKm!.Value);
        Assert.IsFalse(input.IsEmpty);

        Assert.AreEqual(
            "42 km driven · 30.0 kWh energy used · 76.80 kr estimated cost",
            VehiclePeriodReport.SummaryText(input));
        Assert.AreEqual("hisingen-report-2026-11-23T00-00-00Z.txt", VehiclePeriodReport.FileName(input));

        var empty = input with { Trips = [], Charges = [], Maintenance = [] };
        Assert.IsTrue(empty.IsEmpty);
        var text = VehiclePeriodReport.Text(empty);
        StringAssert.Contains(text, "No trips in this period.");
        StringAssert.Contains(text, "No charging sessions in this period.");
        StringAssert.Contains(text, "No maintenance entries in this period.");

        // The start remains 12,000 km; an end below it cannot describe distance covered.
        var inconsistent = empty with { OdometerEndKm = 11_000 };
        Assert.IsNull(inconsistent.OdometerKm);
    }

    [TestMethod]
    public void DepreciationFigureComesFromTheReadersOwnAssumption()
    {
        var assumption = new DepreciationAssumption(
            350_000, new DateTimeOffset(2024, 11, 29, 0, 0, 0, TimeSpan.Zero), 12);
        var figure = Depreciation.Figure(assumption, Period);

        Assert.IsNotNull(figure);
        Assert.IsTrue(figure.ValueAtEnd < figure.ValueAtStart);
        Assert.IsTrue(figure.PeriodLoss > 0);
        Assert.IsTrue(figure.YearsOwned > 2);
        Assert.IsNull(Depreciation.Figure(assumption with { PurchasePrice = 0 }, Period));
        StringAssert.Contains(
            Depreciation.BasisText(assumption, "kr"),
            "Hisingen does not estimate a market value.");
    }
}
