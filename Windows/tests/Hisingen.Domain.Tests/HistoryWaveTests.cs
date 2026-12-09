using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class ChargingCurveTests
{
    private static readonly DateTimeOffset Start = new(2026, 3, 1, 20, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void CurveFiltersImpossibleReadingsAndKeepsEndpoints()
    {
        var samples = new[]
        {
            new SessionSamplePoint(Start, 0, 10),
            new SessionSamplePoint(Start.AddMinutes(1), 10, 10),
            new SessionSamplePoint(Start.AddMinutes(2), 20, 600),
            new SessionSamplePoint(Start.AddMinutes(3), 30, 20),
            new SessionSamplePoint(Start.AddMinutes(4), 101, 20),
            new SessionSamplePoint(Start.AddMinutes(5), 40, 30),
            new SessionSamplePoint(Start.AddMinutes(6), 80, 50)
        };

        var curve = HistoryInsights.ChargingCurve(samples);

        CollectionAssert.AreEqual(new[] { 10d, 30d, 40d, 80d }, curve.Select(point => point.Soc).ToArray());
        Assert.AreEqual(Start.AddMinutes(1), curve[0].Timestamp);
        Assert.AreEqual(Start.AddMinutes(6), curve[^1].Timestamp);
    }

    [TestMethod]
    public void LongCurveDownsamplesWhileKeepingFirstAndLast()
    {
        var samples = Enumerable.Range(1, 400)
            .Select(index => new SessionSamplePoint(
                Start.AddMinutes(index), Math.Min(100, index / 4.0), 50))
            .ToArray();

        var curve = HistoryInsights.ChargingCurve(samples, maximumPoints: 40);

        Assert.AreEqual(40, curve.Count);
        Assert.AreEqual(samples[0].StateOfChargePercent, curve[0].Soc);
        Assert.AreEqual(samples[^1].StateOfChargePercent, curve[^1].Soc);
    }

    [TestMethod]
    public void TenToEightyInterpolatesBetweenSamples()
    {
        var curve = HistoryInsights.ChargingCurve(new[]
        {
            new SessionSamplePoint(Start, 5, 50),
            new SessionSamplePoint(Start.AddMinutes(20), 60, 50),
            new SessionSamplePoint(Start.AddMinutes(40), 90, 5)
        });

        var duration = HistoryInsights.TenToEightyDuration(curve);

        Assert.IsNotNull(duration);
        // 10 % is 5/55 into the 20-min segment; 80 % is 20/30 into the 20-min segment.
        Assert.AreEqual(31.515, duration.Value.TotalMinutes, 0.01);
    }

    [TestMethod]
    public void IdleTailCountsOnlyTrailingLowPowerAboveThreshold()
    {
        var curve = HistoryInsights.ChargingCurve(new[]
        {
            new SessionSamplePoint(Start, 90, 50),
            new SessionSamplePoint(Start.AddMinutes(20), 96, 0.4),
            new SessionSamplePoint(Start.AddMinutes(40), 99, 0.2)
        });

        var tail = HistoryInsights.IdleTailDuration(curve);

        Assert.IsNotNull(tail);
        Assert.AreEqual(20, tail.Value.TotalMinutes, 0.01);
    }

    [TestMethod]
    public void ChargingTypePrefersReportedMajorityThenPeakFallback()
    {
        var reported = new[]
        {
            new SessionSamplePoint(Start, 10, 10, "ac"),
            new SessionSamplePoint(Start.AddMinutes(1), 11, 10, "ac"),
            new SessionSamplePoint(Start.AddMinutes(2), 12, 10, "dc")
        };
        Assert.AreEqual(ChargingType.AlternatingCurrent, HistoryInsights.ChargingTypeOf(reported, 150));
        Assert.AreEqual(ChargingType.DirectCurrent, HistoryInsights.ChargingTypeOf([], 150));
        Assert.AreEqual(ChargingType.AlternatingCurrent, HistoryInsights.ChargingTypeOf([], 11));
        Assert.AreEqual(ChargingType.Unknown, HistoryInsights.ChargingTypeOf([], null));
    }

    [TestMethod]
    public void AcLossNeedsChargerAndBatteryEnergy()
    {
        Assert.AreEqual(4, HistoryInsights.AcLossKwh(50, 46));
        Assert.AreEqual(8, HistoryInsights.AcLossPercent(50, 46));
        Assert.IsNull(HistoryInsights.AcLossKwh(40, 46));
        Assert.IsNull(HistoryInsights.AcLossKwh(null, 46));
    }

    [TestMethod]
    public void TariffSplitUsesTheLocalNightWindow()
    {
        var session = new HistoryChargingSession(
            "s1", Start, EnergyKwh: 30, EndedAt: Start.AddHours(8),
            TariffPricePerKwh: 1.0, NightTariffPricePerKwh: 0.5);
        var split = HistoryInsights.TariffSplit(
            session, 1.0, 0.5, 20, 24, "SEK", TimeZoneInfo.Utc);

        Assert.IsNotNull(split);
        Assert.AreEqual(15, split.NightKwh, 0.001);
        Assert.AreEqual(15, split.DayKwh, 0.001);
        Assert.AreEqual(7.5, split.NightCost, 0.001);
        Assert.AreEqual(15, split.DayCost, 0.001);
    }

    [TestMethod]
    public void PeakAnomalyNeedsThreeComparableSessionsAndSixtyPercent()
    {
        Assert.IsFalse(HistoryInsights.SessionPeakAnomaly(10, [50, 50]));
        Assert.IsTrue(HistoryInsights.SessionPeakAnomaly(10, [50, 50, 50]));
        Assert.IsFalse(HistoryInsights.SessionPeakAnomaly(35, [50, 50, 50]));

        var sessions = new[]
        {
            new HistoryChargingSession("a", Start, LocationName: "Home", PeakPowerKw: 50),
            new HistoryChargingSession("b", Start.AddDays(1), LocationName: "Home", PeakPowerKw: 50),
            new HistoryChargingSession("c", Start.AddDays(2), LocationName: "Home", PeakPowerKw: 50),
            new HistoryChargingSession("d", Start.AddDays(3), LocationName: "Home", PeakPowerKw: 12)
        };
        CollectionAssert.Contains(HistoryInsights.SessionPeakAnomalies(sessions).ToArray(), "d");
    }

    [TestMethod]
    public void CheapestSlotSavingUsesTheCoveredHourlyPrices()
    {
        var session = new HistoryChargingSession(
            "s1", Start, EnergyKwh: 10, EndedAt: Start.AddHours(2));
        var slots = new[]
        {
            new PlannerPriceSlot(Start, Start.AddHours(1), 0.5),
            new PlannerPriceSlot(Start.AddHours(1), Start.AddHours(2), 1.5)
        };

        var saving = HistoryInsights.CheapestSlotSaving(session, slots);

        Assert.IsNotNull(saving);
        Assert.AreEqual(5, saving.Value, 0.001);
    }
}

[TestClass]
public sealed class ChargingAggregateTests
{
    private static readonly DateTimeOffset Start = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void SessionsPerWeekNeedsTwoSessions()
    {
        var one = new[] { new HistoryChargingSession("a", Start) };
        Assert.IsNull(HistoryInsights.SessionsPerWeek(one));
        var two = new[]
        {
            new HistoryChargingSession("a", Start),
            new HistoryChargingSession("b", Start.AddDays(7))
        };
        Assert.AreEqual(2, HistoryInsights.SessionsPerWeek(two)!.Value, 0.001);
    }

    [TestMethod]
    public void PercentileUsesLinearInterpolation()
    {
        Assert.AreEqual(5, HistoryInsights.Percentile([1, 5, 9], 50));
        Assert.AreEqual(8.2, HistoryInsights.Percentile([1, 5, 9], 90)!.Value, 0.001);
    }

    [TestMethod]
    public void MonthlyEnergyReportsNoCostWhenACurrencyIsMissingOrMixed()
    {
        var sessions = new[]
        {
            new HistoryChargingSession("a", Start, EnergyKwh: 10, StoredCost: 20, CurrencySymbol: "SEK"),
            new HistoryChargingSession("b", Start.AddDays(1), EnergyKwh: 10, StoredCost: 30,
                CurrencySymbol: "EUR")
        };
        var policy = new ElectricityRatePolicy(ElectricityRateMode.Fixed, 0, 0, IncludesVAT: false);
        var months = HistoryInsights.MonthlyChargingEnergyByMonth(
            sessions, policy, 1, "SEK", TimeZoneInfo.Utc);

        Assert.HasCount(1, months);
        Assert.AreEqual(20, months[0].EnergyKwh);
        Assert.IsNull(months[0].Cost);
        Assert.IsNull(months[0].Currency);
    }

    [TestMethod]
    public void LocationStatsUseAliasAndCoordinateAnchors()
    {
        var saved = new[]
        {
            new HistoryInsights.SavedChargingLocation("Home", 59.33, 18.06, "House")
        };
        var sessions = new[]
        {
            new HistoryChargingSession("a", Start, LocationName: "Home", EnergyKwh: 10, PeakPowerKw: 11),
            new HistoryChargingSession("b", Start.AddDays(1), EnergyKwh: 20, PeakPowerKw: 22,
                Latitude: 59.3301, Longitude: 18.0601)
        };
        var policy = new ElectricityRatePolicy(ElectricityRateMode.Fixed, 0.5, 0, IncludesVAT: false);
        var stats = HistoryInsights.LocationStats(
            sessions, policy, 1, "SEK", "Unknown", saved);

        Assert.HasCount(1, stats);
        Assert.AreEqual("House", stats[0].Name);
        Assert.AreEqual(30, stats[0].EnergyKwh);
        Assert.AreEqual(16.5, stats[0].AveragePeakKw, 0.001);
    }

    [TestMethod]
    public void SpotSavingsOnlyCountMarketEstimatedSessions()
    {
        var sessions = new[]
        {
            new HistoryChargingSession("a", Start, EnergyKwh: 10, SpotEstimatedCost: 5),
            new HistoryChargingSession("b", Start.AddDays(1), EnergyKwh: 10)
        };
        var savings = HistoryInsights.SpotSavingsForSessions(sessions, 1);

        Assert.IsNotNull(savings);
        Assert.AreEqual(5, savings.Saved, 0.001);
        Assert.AreEqual(50, savings.Percent!.Value, 0.001);
    }

    [TestMethod]
    public void HouseLoadShareUsesHomeEnergyOnly()
    {
        var sessions = new[]
        {
            new HistoryChargingSession("a", Start, EnergyKwh: 30, Place: ChargingSessionPlace.Home),
            new HistoryChargingSession("b", Start.AddDays(1), EnergyKwh: 10,
                Place: ChargingSessionPlace.PublicCharging)
        };
        Assert.AreEqual(75, HistoryInsights.HouseLoadShare(sessions)!.Value, 0.001);
    }

    [TestMethod]
    public void PeakPowerBucketsMatchTheirRangesAndNeverUnknown()
    {
        Assert.IsTrue(HistoryInsights.MatchesPeakPower(7, "low"));
        Assert.IsTrue(HistoryInsights.MatchesPeakPower(11, "mid"));
        Assert.IsTrue(HistoryInsights.MatchesPeakPower(50, "mid"));
        Assert.IsTrue(HistoryInsights.MatchesPeakPower(51, "high"));
        Assert.IsFalse(HistoryInsights.MatchesPeakPower(11, "low"));
        Assert.IsFalse(HistoryInsights.MatchesPeakPower(null, "low"));
        Assert.IsFalse(HistoryInsights.MatchesPeakPower(0, "mid"));
        Assert.IsTrue(HistoryInsights.MatchesPeakPower(null, "all"));
    }

    [TestMethod]
    public void SessionPeakAnomalyUsesTheAliasGroupedLocation()
    {
        var saved = new[]
        {
            new HistoryInsights.SavedChargingLocation("Home", Alias: "House")
        };
        var sessions = new[]
        {
            new HistoryChargingSession("a", Start, LocationName: "Home", PeakPowerKw: 50),
            new HistoryChargingSession("b", Start.AddDays(1), LocationName: "Home", PeakPowerKw: 50),
            new HistoryChargingSession("c", Start.AddDays(2), LocationName: "Home", PeakPowerKw: 50),
            new HistoryChargingSession("d", Start.AddDays(3), LocationName: "House", PeakPowerKw: 12)
        };

        CollectionAssert.Contains(
            HistoryInsights.SessionPeakAnomalies(sessions, saved).ToArray(), "d");
    }
}

[TestClass]
public sealed class DrivingInsightTests
{
    private static readonly DateTimeOffset Monday = new(2026, 3, 2, 8, 0, 0, TimeSpan.Zero);

    private static DetectedTrip Trip(
        DateTimeOffset start, double km, double minutes = 30, double? consumption = 18,
        double? temperature = 12) =>
        new("t", "VIN", start, start.AddMinutes(minutes), km, consumption, temperature,
            null, null, null, null);

    [TestMethod]
    public void AverageSpeedRejectsShortAndImpossiblyFastTrips()
    {
        Assert.IsNull(HistoryInsights.AverageSpeedKmh(Trip(Monday, 30, minutes: 0)));
        Assert.IsNull(HistoryInsights.AverageSpeedKmh(Trip(Monday, 300, minutes: 30)));
        Assert.AreEqual(60, HistoryInsights.AverageSpeedKmh(Trip(Monday, 30, minutes: 30))!.Value, 0.001);
    }

    [TestMethod]
    public void WeekdayWeekendUsesCalendarDaysIncludingIdleDays()
    {
        var trips = new[]
        {
            Trip(Monday, 20),
            Trip(Monday.AddDays(5), 10),
            Trip(Monday.AddDays(6), 10)
        };
        var split = HistoryInsights.WeekdayWeekendDistance(trips, TimeZoneInfo.Utc);

        Assert.AreEqual(20, split.WeekdayKm);
        Assert.AreEqual(20, split.WeekendKm);
        Assert.AreEqual(5, split.WeekdayDayCount);
        Assert.AreEqual(2, split.WeekendDayCount);
        Assert.AreEqual(4, split.WeekdayKmPerDay, 0.001);
        Assert.AreEqual(10, split.WeekendKmPerDay, 0.001);
    }

    [TestMethod]
    public void HourHistogramAlwaysHasTwentyFourBuckets()
    {
        var trips = new[] { Trip(Monday, 10), Trip(Monday.AddHours(3), 5) };
        var buckets = HistoryInsights.TripsByHourOfDay(trips, TimeZoneInfo.Utc);

        Assert.HasCount(24, buckets);
        Assert.AreEqual(1, buckets[8].TripCount);
        Assert.AreEqual(1, buckets[11].TripCount);
    }

    [TestMethod]
    public void TemperatureFitNeedsFivePlausiblePairs()
    {
        var trips = Enumerable.Range(0, 6)
            .Select(index => Trip(Monday.AddDays(index), 20,
                temperature: 20 - index * 3, consumption: 15 + index * 1.2))
            .ToArray();
        Assert.AreEqual(-0.98, HistoryInsights.TemperatureConsumptionCorrelation(trips)!.Value, 0.05);
        Assert.IsNotNull(HistoryInsights.TemperatureConsumptionSlope(trips));
    }
}

[TestClass]
public sealed class PeriodComparisonTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 20, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void MonthToDateUsesAnEqualElapsedSlice()
    {
        var windows = HistoryInsights.MonthToDateWindows(Now, TimeZoneInfo.Utc);

        Assert.AreEqual(new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), windows.Current.Start);
        Assert.AreEqual(Now, windows.Current.End);
        Assert.AreEqual(new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero), windows.Previous.Start);
        Assert.AreEqual(windows.Current.Duration, windows.Previous.Duration);
    }

    [TestMethod]
    public void YearToDateComparesTheSameCalendarSlice()
    {
        var windows = HistoryInsights.YearToDateWindows(Now, TimeZoneInfo.Utc);

        Assert.AreEqual(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), windows.Current.Start);
        Assert.AreEqual(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), windows.Previous.Start);
        Assert.AreEqual(new DateTimeOffset(2025, 3, 20, 12, 0, 0, TimeSpan.Zero), windows.Previous.End);
    }

    [TestMethod]
    public void MonthEndProjectionNeedsThreeElapsedDays()
    {
        Assert.IsNull(HistoryInsights.MonthEndProjection(10,
            new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc));
        Assert.AreEqual(34.44, HistoryInsights.MonthEndProjection(10,
            new DateTimeOffset(2026, 3, 10, 0, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc)!.Value, 0.1);
    }

    [TestMethod]
    public void CustomRangeCoversWholeLocalDaysInEitherOrder()
    {
        var start = new DateTimeOffset(2026, 3, 10, 14, 0, 0, TimeSpan.FromHours(2));
        var end = new DateTimeOffset(2026, 3, 8, 9, 0, 0, TimeSpan.FromHours(2));

        var range = HistoryPeriod.Custom.Range(Now, start, end);

        Assert.AreEqual(new DateTimeOffset(2026, 3, 8, 0, 0, 0, TimeSpan.FromHours(2)), range.Start);
        Assert.AreEqual(new DateTimeOffset(2026, 3, 11, 0, 0, 0, TimeSpan.FromHours(2)), range.End);
        Assert.IsTrue(range.Contains(start));
        Assert.IsTrue(range.Contains(end));
    }
}

[TestClass]
public sealed class EmissionsAndExtrasTests
{
    private static readonly DateTimeOffset Start = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void EmissionsRejectNegativeIntensityAndNonBev()
    {
        Assert.IsNull(HistoryInsights.EmissionsComparison(100, 18, -1));
        Assert.IsNotNull(HistoryInsights.EmissionsComparison(100, 18, 0));
        Assert.IsTrue(HistoryInsights.CanCompareEmissions(VehiclePowertrain.BatteryElectric));
        Assert.IsFalse(HistoryInsights.CanCompareEmissions(VehiclePowertrain.PlugInHybrid));
        Assert.IsFalse(HistoryInsights.CanCompareEmissions(VehiclePowertrain.Combustion));
    }

    [TestMethod]
    public void SeasonalEfficiencyUsesTheReportedBuckets()
    {
        var samples = new[]
        {
            new TelemetrySample(1, Start, 30, "kwh", 0),
            new TelemetrySample(2, Start.AddDays(1), 20, "kwh", 10),
            new TelemetrySample(3, Start.AddDays(2), 10, "kwh", 25)
        };
        var seasonal = HistoryInsights.SeasonalEfficiencyFrom(samples);

        Assert.AreEqual(30, seasonal.ColdAverage);
        Assert.AreEqual(20, seasonal.MildAverage);
        Assert.AreEqual(10, seasonal.WarmAverage);
    }

    [TestMethod]
    public void LifetimeCostPerKmNeedsCompletePricingAndDistance()
    {
        var odometer = new[]
        {
            new OdometerPoint(1, Start, 1000),
            new OdometerPoint(2, Start.AddDays(10), 1200)
        };
        var sessions = new[]
        {
            new HistoryChargingSession("a", Start, EnergyKwh: 100, StoredCost: 200,
                CurrencySymbol: "SEK", CostManuallyEdited: true)
        };
        var policy = new ElectricityRatePolicy(ElectricityRateMode.Fixed, 0, 0, IncludesVAT: false);
        var perKm = HistoryInsights.LifetimeCostPerKm(
            sessions, policy, 1, "SEK", odometer);

        Assert.AreEqual(1, perKm!.Value, 0.001);
    }

    [TestMethod]
    public void CoverageCountsDistinctHoursPerDay()
    {
        var days = HistoryInsights.RecordingCoverage(new[]
        {
            Start, Start.AddMinutes(30), Start.AddHours(1), Start.AddDays(1)
        }, TimeZoneInfo.Utc);

        Assert.HasCount(2, days);
        Assert.AreEqual(2, days[0].Hours);
        Assert.AreEqual(1, days[1].Hours);
    }

    [TestMethod]
    public void SoftwareChangesIgnoreTheStartingVersion()
    {
        var changes = HistoryInsights.SoftwareChanges(new[]
        {
            (Start, "3.0.0"),
            (Start.AddDays(1), "3.0.0"),
            (Start.AddDays(2), "3.1.0"),
            (Start.AddDays(3), (string?)null)
        });

        Assert.HasCount(1, changes);
        Assert.AreEqual("3.1.0", changes[0].Version);
    }

    [TestMethod]
    public void ServiceProjectionUsesTheEarlierOfDistanceAndDays()
    {
        var odometer = new[]
        {
            new OdometerPoint(1, Start, 1000),
            new OdometerPoint(2, Start.AddDays(10), 1200)
        };
        var projection = HistoryInsights.ProjectService(
            1200, 400, 20, odometer, Start.AddDays(10));

        Assert.IsNotNull(projection);
        Assert.AreEqual(Start.AddDays(30), projection.ProjectedDate);
        Assert.AreEqual(1600, projection.ProjectedOdometerKm!.Value, 0.001);
    }

    [TestMethod]
    public void WarrantyOutlookReportsDistanceRemaining()
    {
        var outlook = HistoryInsights.BatteryWarrantyOutlook(
            12_000, 16_000, Start.AddYears(2), 40, Start);

        Assert.IsNotNull(outlook);
        Assert.AreEqual(4000, outlook.KilometresLeft);
        Assert.AreEqual(Start.AddDays(100), outlook.ReachesLimitOn);
    }
}

[TestClass]
public sealed class AirQualityAndTyreTests
{
    private static readonly DateTimeOffset Start = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void StructuredAirQualitySeriesDoNotParseDisplayText()
    {
        var readings = new[]
        {
            new AirQualityReading(Start, AirQualityIndex: 20, ParticulateMatter10: 18),
            new AirQualityReading(Start.AddDays(1), AirQualityIndex: 60, ParticulateMatter10: 30)
        };
        var aqi = HistoryInsights.AirQualitySeries(readings, AirQualityMetric.AirQualityIndex);
        var pm10 = HistoryInsights.AirQualitySeries(readings, AirQualityMetric.ParticulateMatter10);

        Assert.AreEqual(2, aqi.Count);
        Assert.AreEqual(60, aqi[1].Value);
        Assert.AreEqual(30, pm10[1].Value);
        Assert.AreEqual(AirQualityMetric.AirQualityIndex,
            HistoryInsights.FirstReportedAirQualityMetric(readings));
    }

    [TestMethod]
    public void FilterLifeNeedsSevenDaysAndHalfAPoint()
    {
        var readings = new[]
        {
            new AirQualityReading(Start, FilterRemainingPercent: 80),
            new AirQualityReading(Start.AddDays(8), FilterRemainingPercent: 78)
        };
        var life = HistoryInsights.FilterLifeEstimate(readings);

        Assert.IsNotNull(life);
        Assert.AreEqual(0.25, life.PercentPerDay, 0.001);
        Assert.AreEqual(312, life.DaysRemaining, 0.001);
    }

    [TestMethod]
    public void Pm10SeriesSurvivesAnAqiOnlyReading()
    {
        var readings = new[]
        {
            new AirQualityReading(Start, AirQualityIndex: 20, ParticulateMatter10: 18),
            new AirQualityReading(Start.AddDays(1), AirQualityIndex: 60)
        };

        var aqi = HistoryInsights.AirQualitySeries(readings, AirQualityMetric.AirQualityIndex);
        var pm10 = HistoryInsights.AirQualitySeries(readings, AirQualityMetric.ParticulateMatter10);

        Assert.HasCount(2, aqi);
        Assert.HasCount(1, pm10);
        Assert.AreEqual(18, pm10[0].Value);
    }

    [TestMethod]
    public void PressureUnitsRoundTrip()
    {
        Assert.AreEqual(34.809, PressureUnit.Psi.FromKilopascals(240), 0.001);
        Assert.AreEqual(2.4, PressureUnit.Bar.FromKilopascals(240), 0.001);
        Assert.AreEqual(240, PressureUnit.Psi.ToKilopascals(
            PressureUnit.Psi.FromKilopascals(240)), 0.001);
        Assert.AreEqual("psi", PressureUnit.Psi.Suffix());
        Assert.AreEqual(PressureUnit.Bar, PressureUnitExtensions.Parse("bar"));
    }

    [TestMethod]
    public void FormatPolicyConvertsPressureSpeedFuelAndConsumption()
    {
        var metric = new FormatPolicy(LocaleCatalog.Resolve("en-US"),
            Pressure: PressureUnit.Kilopascals);
        var imperial = new FormatPolicy(LocaleCatalog.Resolve("en-US"),
            DistanceUnit: DistanceUnit.Miles,
            Pressure: PressureUnit.Psi,
            FuelEconomy: FuelEconomyUnit.MilesPerGallonUs,
            Consumption: EnergyConsumptionUnit.MilesPerKwh);

        Assert.AreEqual("240.0 kPa", metric.FormatPressure(240));
        Assert.AreEqual("34.8 psi", imperial.FormatPressure(240));
        Assert.AreEqual("62 mph", imperial.FormatSpeed(100));
        Assert.AreEqual("47.0 mpg (US)", imperial.FormatFuelEconomy(5));
        Assert.AreEqual("1.61 mi/kWh", imperial.FormatConsumption(38.6));
    }

    [TestMethod]
    public void TyreSeriesKeepPositionsAndConvertValues()
    {
        var readings = new[]
        {
            new TyrePressureReading(Start, TyrePosition.FrontLeft, 240),
            new TyrePressureReading(Start.AddDays(1), TyrePosition.FrontLeft, 238),
            new TyrePressureReading(Start, TyrePosition.RearRight, 250)
        };
        var series = HistoryInsights.TyreSeries(readings, PressureUnit.Bar);

        Assert.HasCount(2, series);
        Assert.AreEqual(2.4, series[0].Points[0].Value, 0.001);
        Assert.AreEqual("Front left", series[0].Points[0].Series);
    }

    [TestMethod]
    public void SlowLeakRequiresAStableWindowInTheOtherTyres()
    {
        var readings = new List<TyrePressureReading>();
        for (var day = 0; day < 7; day++)
        {
            readings.Add(new TyrePressureReading(Start.AddDays(day), TyrePosition.FrontLeft, 240 - day * 3));
            readings.Add(new TyrePressureReading(Start.AddDays(day), TyrePosition.FrontRight, 240));
            readings.Add(new TyrePressureReading(Start.AddDays(day), TyrePosition.RearLeft, 240));
            readings.Add(new TyrePressureReading(Start.AddDays(day), TyrePosition.RearRight, 240));
        }

        var leak = HistoryInsights.SlowLeak(readings);

        Assert.IsNotNull(leak);
        Assert.AreEqual(TyrePosition.FrontLeft, leak.Position);
        Assert.AreEqual(18, leak.DropKilopascals, 0.001);
    }

    [TestMethod]
    public void SlowLeakDoesNotFlagACommonColdSnap()
    {
        var readings = new List<TyrePressureReading>();
        for (var day = 0; day < 7; day++)
        {
            foreach (var position in Enum.GetValues<TyrePosition>())
            {
                readings.Add(new TyrePressureReading(Start.AddDays(day), position, 240 - day * 3));
            }
        }

        Assert.IsNull(HistoryInsights.SlowLeak(readings));
    }
}

[TestClass]
public sealed class ConsumptionTrendTests
{
    private static readonly DateTimeOffset Start = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void SmoothingUsesEightPointsAndKeepsTheSeriesLength()
    {
        var points = Enumerable.Range(0, 20)
            .Select(index => new EfficiencyPoint(index, Start.AddDays(index), 10 + index))
            .ToArray();
        var smoothed = HistoryInsights.SmoothedConsumption(points, 8);

        Assert.HasCount(20, smoothed);
        Assert.AreEqual(13.5,
            HistoryInsights.SmoothedConsumption(points, 8)[7].KwhPer100Km, 0.001);
        Assert.AreEqual(10, smoothed[0].KwhPer100Km);
    }

    [TestMethod]
    public void CombustionTrendOnlyReadsLitreRows()
    {
        var samples = new[]
        {
            new TelemetrySample(1, Start, 6.5, "l"),
            new TelemetrySample(2, Start.AddDays(1), 18, "kwh"),
            new TelemetrySample(3, Start.AddDays(2), 0.5, "l")
        };
        var trend = HistoryInsights.CombustionConsumptionTrend(samples);

        Assert.HasCount(1, trend);
        Assert.AreEqual(6.5, trend[0].KwhPer100Km);
    }

    [TestMethod]
    public void RangeAndCostPerHundredUseRecordedConsumption()
    {
        Assert.AreEqual(400, HistoryInsights.RangeFromConsumption(72, 18));
        Assert.AreEqual(90, HistoryInsights.CostPer100Km(18, 5));
        Assert.IsNull(HistoryInsights.CostPer100Km(0, 5));
    }

    [TestMethod]
    public void MonthlyNormalisationNeedsTwoTripsAndAPositiveFit()
    {
        var trips = Enumerable.Range(0, 3)
            .Select(index => new DetectedTrip("t" + index, "VIN",
                Start.AddDays(index * 31), Start.AddDays(index * 31).AddMinutes(30),
                20, 18 + index * 2, 10 - index * 5, null, null, null, null))
            .ToArray();
        var months = HistoryInsights.MonthlyNormalisedConsumption(trips, 15, TimeZoneInfo.Utc);

        Assert.AreEqual(0, months.Count, "Two trips are needed in one month before a normalised row exists.");
    }

    [TestMethod]
    public void ReportRowsKeepTheirOwnCurrency()
    {
        var period = new ReportPeriod(ReportCadence.Monthly, Start, Start.AddMonths(1));
        var input = new PeriodReportInput(
            "Hisingen", "VIN", period,
            [new PeriodReportTrip(Start.AddHours(1), 20, 4, 12, Currency: "EUR")],
            [new PeriodReportCharge(Start.AddHours(2), 4, 9, Currency: "EUR")],
            [], null, null, null, null, "SEK", DistanceUnit.Kilometers, Start, Redacted: true);

        var csv = VehiclePeriodReport.Csv(input);

        StringAssert.Contains(csv, "trip,2026-03-01T09:00:00Z,20.00,4.00,12.00,EUR");
        StringAssert.Contains(csv, "charging,2026-03-01T10:00:00Z,,4.00,9.00,EUR");
        StringAssert.Contains(VehiclePeriodReport.Text(input), "EUR");
    }

    [TestMethod]
    public void ReportTextUsesTheSuppliedLanguageLabels()
    {
        var period = new ReportPeriod(ReportCadence.Monthly, Start, Start.AddMonths(1));
        var input = new PeriodReportInput(
            "Hisingen", "VIN", period, [], [], [], null, null, null, null,
            "SEK", DistanceUnit.Kilometers, Start, Redacted: false);
        var labels = new PeriodReportLabels
        {
            PeriodReport = "Periodrapport",
            Vehicle = "Fordon",
            NoTrips = "Inga resor i den här perioden.",
            NoCharges = "Inga laddsessioner i den här perioden.",
            NoMaintenance = "Inga underhållsposter i den här perioden.",
            CostsNote = "Kostnaderna är uppskattningar."
        };

        var text = VehiclePeriodReport.Text(input, labels);

        StringAssert.Contains(text, "Periodrapport");
        StringAssert.Contains(text, "Fordon:");
        StringAssert.Contains(text, "Inga resor i den här perioden.");
        StringAssert.Contains(text, "Inga laddsessioner i den här perioden.");
        StringAssert.Contains(text, "Inga underhållsposter i den här perioden.");
        StringAssert.Contains(text, "Kostnaderna är uppskattningar.");
    }
}

[TestClass]
public sealed class LogCompositionTests
{
    [TestMethod]
    public void HidingOneHistoryCardLeavesEveryOtherCardInOrder()
    {
        var composition = TabComposition.Default;
        var before = composition.VisibleCards(TabRef.History).ToArray();

        foreach (var card in before.Where(TabCatalog.IsCard))
        {
            composition.SetItem(card, false);
            var after = composition.VisibleCards(TabRef.History).ToArray();
            CollectionAssert.DoesNotContain(after, card);
            CollectionAssert.AreEqual(
                before.Where(item => item != card).ToArray(), after);
            composition.SetItem(card, true);
        }
    }
}
