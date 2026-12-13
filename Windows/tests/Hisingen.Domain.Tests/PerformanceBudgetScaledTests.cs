using System.Diagnostics;
using Hisingen.Domain.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// Agent 51 budget-measurement tests. <see cref="PerformanceBudget.Shipped"/> declares the
/// history-query surface at 100 ms, but wall-clock assertions flake on a shared machine, so
/// these tests pin the deterministic half of that budget instead: exact output counts and
/// aggregates at full-retention scale (365 days) through the pure domain seams the Log page
/// recomputes from. Elapsed times are reported through TestContext for the measurement table;
/// the only time assertion is a generous 60 s anti-quadratic bound per seam. Cold-start,
/// warm-panel, idle CPU/memory and soak surfaces are physical-host measurements and stay
/// NotMeasured here by design (see PerformanceBudgetsTests). ParkedDrain and
/// SessionPeakAnomalies already have scaled tests in ScaledHistoryInsightsTests; they are
/// verified by running that class, not duplicated here.
/// </summary>
[TestClass]
public sealed class PerformanceBudgetScaledTests
{
    private static readonly DateTimeOffset Origin = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private const int Days = 365;

    public TestContext TestContext { get; set; } = null!;

    private void Log(string message)
    {
        if (TestContext is not null)
        {
            TestContext.WriteLine(message);
        }
    }

    private T Measure<T>(string label, Func<T> run)
    {
        var watch = Stopwatch.StartNew();
        var result = run();
        watch.Stop();
        Log($"PERF {label}: {watch.ElapsedMilliseconds} ms");
        Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(60),
            $"{label} exceeded the generous 60 s anti-quadratic bound ({watch.Elapsed}).");
        return result;
    }

    [TestMethod]
    public void TripSegmentation_365DaysAt5MinuteSampling_ExactTripCountAndDistance()
    {
        // One year at 5-minute sampling = 105,120 readings. Two 15 km trips per day
        // (08:00 and 17:00, 2.5 km per 5-minute step); every other reading is parked with an
        // unchanged odometer, which is what a real recorder writes between drives.
        var readings = new List<TripReading>(Days * 288);
        var id = 0;
        for (var day = 0; day < Days; day++)
        {
            var baseOdometer = 10_000d + day * 30;
            for (var slot = 0; slot < 288; slot++)
            {
                var odometer = slot switch
                {
                    < 96 => baseOdometer,
                    <= 102 => baseOdometer + (slot - 96) * 2.5,
                    < 204 => baseOdometer + 15,
                    <= 210 => baseOdometer + 15 + (slot - 204) * 2.5,
                    _ => baseOdometer + 30
                };
                readings.Add(new TripReading(
                    ++id, Origin.AddDays(day).AddMinutes(slot * 5), OdometerKm: odometer));
            }
        }

        Assert.AreEqual(105_120, readings.Count);

        var trips = Measure("TripSegmentation.Detect 105120 readings (limit int.MaxValue)",
            () => TripSegmentation.Detect(readings, "VIN", int.MaxValue));

        Assert.AreEqual(730, trips.Count);
        Assert.AreEqual(10_950d, trips.Sum(trip => trip.DistanceKm), 1e-9);
        // Newest first: day 365 evening trip, readings at slots 204..210.
        Assert.AreEqual($"{364 * 288 + 204 + 1}-{364 * 288 + 210 + 1}", trips[0].Id);
        Assert.AreEqual(Origin.AddDays(364).AddHours(17), trips[0].StartedAt);
        Assert.AreEqual("97-103", trips[^1].Id);

        var newest100 = Measure("TripSegmentation.Detect 105120 readings (limit 100)",
            () => TripSegmentation.Detect(readings, "VIN", 100));

        Assert.AreEqual(100, newest100.Count);
        Assert.AreEqual(trips[0].Id, newest100[0].Id);
        // Trip index 630 of 730 = day 315 morning trip.
        Assert.AreEqual($"{315 * 288 + 96 + 1}-{315 * 288 + 102 + 1}", newest100[^1].Id);
    }

    [TestMethod]
    public void TripSegmentation_Sparse2HourSamples_ReconciledGapsAreExact()
    {
        // Sparse telemetry (the parked-car poll): every interval is a 2-hour gap, so no
        // ordinary segment can form; with reconciled gaps each advancing interval is one
        // 15 km gap trip. Six advancing intervals per day over 365 days.
        var readings = new List<TripReading>(Days * 12);
        var id = 0;
        for (var day = 0; day < Days; day++)
        {
            var baseOdometer = 10_000d + day * 90;
            for (var slot = 0; slot < 12; slot++)
            {
                var odometer = slot == 0 ? baseOdometer
                    : slot <= 6 ? baseOdometer + slot * 15
                    : baseOdometer + 90;
                readings.Add(new TripReading(
                    ++id, Origin.AddDays(day).AddHours(slot * 2), OdometerKm: odometer));
            }
        }

        var ordinary = Measure("TripSegmentation.Detect 4380 sparse readings (no reconciled gaps)",
            () => TripSegmentation.Detect(readings, "VIN", int.MaxValue));
        Assert.AreEqual(0, ordinary.Count);

        var reconciled = Measure("TripSegmentation.Detect 4380 sparse readings (reconciled gaps)",
            () => TripSegmentation.Detect(readings, "VIN", int.MaxValue, includeReconciledGaps: true));

        Assert.AreEqual(Days * 6, reconciled.Count);
        Assert.AreEqual(Days * 6 * 15d, reconciled.Sum(trip => trip.DistanceKm), 1e-9);
        Assert.IsTrue(reconciled.All(trip => trip.IsReconciledGap));
        Assert.AreEqual("1-2-gap", reconciled[^1].Id);
        Assert.AreEqual($"{364 * 12 + 5 + 1}-{364 * 12 + 6 + 1}-gap", reconciled[0].Id);
    }

    [TestMethod]
    public void TripSegmentation_Detect_AllocationsReportedAndResultExact()
    {
        // Agent 67 (#5): detection used to allocate a List<(source, distance)> per reading
        // pair. The allocation figure is reported through TestContext (agent 51 style) rather
        // than asserted — byte counts vary by runtime/JIT tier, so the binding assertions are
        // the exact result; the reported delta is the measurement a reviewer compares.
        var readings = new List<TripReading>(10_000);
        for (var index = 0; index < 10_000; index++)
        {
            var odometer = 10_000d + Math.Min(index, 100) * 0.5;
            readings.Add(new TripReading(
                index + 1, Origin.AddMinutes(index), OdometerKm: odometer));
        }

        var expected = TripSegmentation.Detect(readings, "VIN", int.MaxValue);
        Assert.AreEqual(1, expected.Count);
        Assert.AreEqual(50d, expected[0].DistanceKm, 1e-9);

        _ = TripSegmentation.Detect(readings, "VIN", int.MaxValue);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var measured = TripSegmentation.Detect(readings, "VIN", int.MaxValue);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Log($"PERF TripSegmentation.Detect 10000 readings allocated bytes: {allocated} " +
            $"({allocated / (double)readings.Count:F1} bytes/reading)");

        CollectionAssert.AreEqual(expected.ToArray(), measured.ToArray());
    }

    [TestMethod]
    public void ChargingCurve_FullRetentionSessions_ExactDownsampleAndTenToEighty()
    {
        // 1,825 sessions (five a day for a year), 240 one-minute samples each: the shape the
        // Log detail panel integrates. SoC rises linearly 10 -> 90 % over 239 minutes, so the
        // interpolated 10->80 % duration is exactly 209.125 minutes whatever the downsampling.
        var accounted = 0;
        var samplesProcessed = 0;
        for (var session = 0; session < 1825; session++)
        {
            var start = Origin.AddDays(session / 5).AddHours(session % 5 * 3);
            var samples = new List<SessionSamplePoint>(240);
            for (var index = 0; index < 240; index++)
            {
                samples.Add(new SessionSamplePoint(
                    start.AddMinutes(index), 10 + index * (80d / 239), PowerKw: 50));
            }

            samplesProcessed += samples.Count;
            var curve = HistoryInsights.ChargingCurve(samples);
            Assert.AreEqual(160, curve.Count);
            Assert.AreEqual(10d, curve[0].Soc, 1e-9);
            Assert.AreEqual(90d, curve[^1].Soc, 1e-9);

            var duration = HistoryInsights.TenToEightyDuration(curve);
            Assert.IsTrue(duration is { } value
                && Math.Abs((value - TimeSpan.FromMinutes(209.125)).TotalSeconds) < 2,
                $"Session {session} 10-to-80 duration was {duration}.");
            accounted++;
        }

        Log($"PERF ChargingCurve sessions=1825 samples={samplesProcessed} accounted={accounted}");
        Assert.AreEqual(1825, accounted);

        // One pathological 100,000-sample session: sort + filter + downsample stays linear.
        var stressStart = Origin;
        var stress = new List<SessionSamplePoint>(100_000);
        for (var index = 0; index < 100_000; index++)
        {
            stress.Add(new SessionSamplePoint(
                stressStart.AddSeconds(index), 10 + index * (80d / 99_999), PowerKw: 50));
        }

        var stressCurve = Measure("ChargingCurve 100000 samples (single session)",
            () => HistoryInsights.ChargingCurve(stress));
        Assert.AreEqual(160, stressCurve.Count);
        Assert.AreEqual(10d, stressCurve[0].Soc, 1e-9);
        Assert.AreEqual(90d, stressCurve[^1].Soc, 1e-6);
    }

    [TestMethod]
    public void LogRecomputeTripBundle_FullYear_ExactAggregates()
    {
        // The driving half of the Log summary cards (LogPage.SummaryCards): 7,300 trips over
        // 365 days, 12.5 km each, consumption an exact linear function of temperature.
        var trips = new List<DetectedTrip>(Days * 20);
        for (var day = 0; day < Days; day++)
        {
            for (var slot = 0; slot < 20; slot++)
            {
                var index = day * 20 + slot;
                var temperature = -5 + index % 25;
                trips.Add(new DetectedTrip(
                    $"t{index}", "VIN",
                    Origin.AddDays(day).AddHours(6 + slot / 2).AddMinutes(slot % 2 * 30),
                    Origin.AddDays(day).AddHours(6 + slot / 2).AddMinutes(slot % 2 * 30 + 20),
                    12.5, 18 - temperature * 0.2, temperature,
                    null, null, null, null));
            }
        }

        var daily = Measure("DailyDistance 7300 trips", () => HistoryInsights.DailyDistance(trips, TimeZoneInfo.Utc));
        Assert.HasCount(365, daily);
        Assert.AreEqual(91_250d, daily.Sum(bucket => bucket.DistanceKm), 1e-9);
        Assert.AreEqual(Origin, daily[0].Start);
        Assert.AreEqual(250d, daily[0].DistanceKm, 1e-9);

        var weekly = Measure("WeeklyDistance 7300 trips", () => HistoryInsights.WeeklyDistance(trips, TimeZoneInfo.Utc));
        Assert.HasCount(53, weekly);
        Assert.AreEqual(91_250d, weekly.Sum(bucket => bucket.DistanceKm), 1e-9);
        Assert.AreEqual(Origin.AddDays(-3), weekly[0].Start);

        var byHour = Measure("TripsByHourOfDay 7300 trips", () => HistoryInsights.TripsByHourOfDay(trips, TimeZoneInfo.Utc));
        Assert.AreEqual(7300, byHour.Sum(bucket => bucket.TripCount));
        Assert.AreEqual(730, byHour[6].TripCount);

        var split = Measure("WeekdayWeekendDistance 7300 trips",
            () => HistoryInsights.WeekdayWeekendDistance(trips, TimeZoneInfo.Utc));
        Assert.AreEqual(65_250d, split.WeekdayKm, 1e-9);
        Assert.AreEqual(26_000d, split.WeekendKm, 1e-9);
        Assert.AreEqual(5220, split.WeekdayTripCount);
        Assert.AreEqual(2080, split.WeekendTripCount);
        Assert.AreEqual(261, split.WeekdayDayCount);
        Assert.AreEqual(104, split.WeekendDayCount);

        var correlation = Measure("TemperatureConsumptionCorrelation 7300 trips",
            () => HistoryInsights.TemperatureConsumptionCorrelation(trips));
        Assert.IsTrue(correlation is { } value && Math.Abs(value + 1) < 1e-6,
            $"Correlation was {correlation}.");

        var slope = Measure("TemperatureConsumptionSlope 7300 trips",
            () => HistoryInsights.TemperatureConsumptionSlope(trips));
        Assert.IsTrue(slope is { ObservationCount: 7300 });
        Assert.AreEqual(200d / 16.6, slope!.PercentPer10DegreesColder, 1e-4);

        var normalised = Measure("MonthlyNormalisedConsumption 7300 trips",
            () => HistoryInsights.MonthlyNormalisedConsumption(trips, zone: TimeZoneInfo.Utc));
        Assert.HasCount(12, normalised);
        // Consumption is exactly linear in temperature, so normalising to 15 C yields 15.0
        // for every month.
        Assert.IsTrue(normalised.All(month => Math.Abs(month.Normalised - 15) < 1e-6),
            "Normalised consumption must be 15.0 for every month.");
    }

    [TestMethod]
    public void LogRecomputeSessionBundle_FullYear_ExactAggregates()
    {
        // The charging half of the Log summary cards: 1,460 sessions (four a day for a year),
        // 40 kWh and 8 SEK each, split between label-matched and coordinate-matched locations.
        var sessions = new List<HistoryChargingSession>(Days * 4);
        for (var day = 0; day < Days; day++)
        {
            for (var slot = 0; slot < 4; slot++)
            {
                var index = day * 4 + slot;
                var labelled = index % 2 == 0;
                sessions.Add(new HistoryChargingSession(
                    $"s{index}",
                    Origin.AddDays(day).AddHours(slot * 5),
                    LocationName: labelled ? "Home" : null,
                    EnergyKwh: 40, StoredCost: 8, CurrencySymbol: "SEK",
                    PeakPowerKw: 50 + index % 5 * 25,
                    Latitude: labelled ? null : 59.33, Longitude: labelled ? null : 18.06));
            }
        }

        var policy = new ElectricityRatePolicy(ElectricityRateMode.Fixed, 0, 0, IncludesVAT: false);
        var monthly = Measure("MonthlyChargingEnergyByMonth 1460 sessions",
            () => HistoryInsights.MonthlyChargingEnergyByMonth(sessions, policy, 1, "SEK", TimeZoneInfo.Utc));
        Assert.HasCount(12, monthly);
        Assert.AreEqual(58_400d, monthly.Sum(month => month.EnergyKwh), 1e-9);
        Assert.AreEqual(11_680d, monthly.Sum(month => month.Cost ?? 0), 1e-9);
        Assert.AreEqual(Origin, monthly[0].Month);
        Assert.AreEqual(4960d, monthly[0].EnergyKwh, 1e-9);

        var byTime = Measure("EnergyByTimeOfDay 1460 sessions",
            () => HistoryInsights.EnergyByTimeOfDay(sessions, TimeZoneInfo.Utc));
        Assert.AreEqual(29_200d, byTime[TimeOfDayBucket.Night], 1e-9);
        Assert.AreEqual(14_600d, byTime[TimeOfDayBucket.Morning], 1e-9);
        Assert.AreEqual(14_600d, byTime[TimeOfDayBucket.Afternoon], 1e-9);
        Assert.IsFalse(byTime.ContainsKey(TimeOfDayBucket.Evening));

        var saved = new List<HistoryInsights.SavedChargingLocation>
        {
            new("Home", 59.33, 18.06, "House")
        };
        for (var extra = 0; extra < 19; extra++)
        {
            saved.Add(new HistoryInsights.SavedChargingLocation(
                $"Far{extra}", 40 + extra, 0 - extra * 10));
        }

        var names = Measure("GroupedChargingLocationNames 1460 sessions x 20 places",
            () => HistoryInsights.GroupedChargingLocationNames(sessions, saved));
        Assert.AreEqual(1460, names.Count);
        Assert.IsTrue(names.Values.All(name => name == "House"));

        var stats = Measure("LocationStats 1460 sessions",
            () => HistoryInsights.LocationStats(sessions, policy, 1, "SEK", "Unknown", saved));
        var home = stats.Single();
        Assert.AreEqual("House", home.Name);
        Assert.AreEqual(1460, home.SessionCount);
        Assert.AreEqual(58_400d, home.EnergyKwh, 1e-9);
        Assert.AreEqual(100d, home.AveragePeakKw, 1e-9);
        Assert.AreEqual(11_680d, home.Cost ?? -1, 1e-9);
        Assert.AreEqual("SEK", home.Currency);

        // Percentile sorts its input: 50,000 values, each digit block repeated 50 times, so
        // the interpolated 90th percentile is exactly 899.1.
        var peaks = new List<double>(50_000);
        for (var index = 0; index < 50_000; index++)
        {
            peaks.Add(index % 1000);
        }

        var p90 = Measure("Percentile 50000 values", () => HistoryInsights.Percentile(peaks, 90));
        Assert.AreEqual(899.1, p90!.Value, 1e-6);
    }

    [TestMethod]
    public void LogRecomputeSeriesBundle_FullYear_ExactAggregates()
    {
        // The remaining Log inputs at one year of 5/10-minute sampling: odometer trend,
        // monthly mileage, efficiency trend, monthly energy split and recording coverage.
        var odometerSamples = new List<OdometerSample>(Days * 288);
        for (var index = 0; index < Days * 288; index++)
        {
            odometerSamples.Add(new OdometerSample(
                index + 1, Origin.AddMinutes(index * 5), 10_000 + index * 0.05));
        }

        var trend = Measure("OdometerTrend 105120 samples", () => HistoryInsights.OdometerTrend(odometerSamples));
        Assert.AreEqual(105_120, trend.Count);
        var covered = HistoryInsights.DistanceCovered(trend);
        Assert.AreEqual(105_119 * 0.05, covered!.Value, 1e-6);

        var mileage = Measure("MonthlyMileage 105120 points",
            () => HistoryInsights.MonthlyMileage(trend, TimeZoneInfo.Utc));
        Assert.HasCount(12, mileage);
        Assert.IsTrue(Math.Abs(mileage.Sum(month => month.DistanceKm) - covered!.Value) < 0.01,
            "Monthly mileage must telescope to the covered distance.");

        var telemetry = new List<TelemetrySample>(Days * 144);
        for (var index = 0; index < Days * 144; index++)
        {
            telemetry.Add(new TelemetrySample(
                index + 1, Origin.AddMinutes(index * 10), index % 2 == 0 ? 15.0 : 16.0));
        }

        var efficiency = Measure("EfficiencyTrend 52560 samples", () => HistoryInsights.EfficiencyTrend(telemetry));
        Assert.AreEqual(52_560, efficiency.Count);
        var slope = HistoryInsights.EfficiencyTrendSlopePerDay(efficiency);
        Assert.IsTrue(slope is { } value && Math.Abs(value) < 0.05, $"Slope was {slope}.");

        // "Energy used since last charge" cycles: rises 1..144 within each day, resets next day.
        var splitSamples = new List<(DateTimeOffset Timestamp, double Driving, double Climate, double Battery, double Other)>(
            Days * 144);
        for (var day = 0; day < Days; day++)
        {
            for (var slot = 0; slot < 144; slot++)
            {
                var total = slot + 1;
                splitSamples.Add((Origin.AddDays(day).AddMinutes(slot * 10),
                    total * 0.7, total * 0.1, total * 0.1, total * 0.1));
            }
        }

        var energySplit = Measure("MonthlyEnergySplit 52560 samples",
            () => HistoryInsights.MonthlyEnergySplit(splitSamples, TimeZoneInfo.Utc));
        Assert.HasCount(12, energySplit);
        Assert.IsTrue(Math.Abs(energySplit.Sum(month => month.Total) - Days * 144) < 0.01,
            "Monthly energy split totals must cover every daily cycle exactly once.");
        Assert.IsTrue(Math.Abs(energySplit.Sum(month => month.Driving) - Days * 144 * 0.7) < 0.01);

        var coverage = Measure("RecordingCoverage 105120 timestamps",
            () => HistoryInsights.RecordingCoverage(
                odometerSamples.Select(sample => sample.Timestamp), TimeZoneInfo.Utc));
        Assert.HasCount(365, coverage);
        Assert.IsTrue(coverage.All(day => day.Hours == 24),
            "5-minute sampling for a year covers all 24 hours of every day.");
    }
}
