using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Focused coverage for the Log page's pure presentation and ownership helpers.</summary>
[TestClass]
public sealed class WindowsLogParityTests
{
    private static readonly DateTimeOffset Origin = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void HistoryPageSizeUsesTheStoredCardValue()
    {
        const string pageSizes = """{"history-trips":20,"history-charging-sessions":12}""";

        Assert.AreEqual(20, HistoryPageSizePolicy.Resolve(
            TabComposition.Default, pageSizes, TabItemId.HistoryTrips, fallback: 5));
        Assert.AreEqual(12, HistoryPageSizePolicy.Resolve(
            TabComposition.Default, pageSizes, TabItemId.HistoryChargingSessions, fallback: 8));
    }

    [TestMethod]
    public void HistoryPageSizeFallsBackToTheCardDefault()
    {
        Assert.AreEqual(5, HistoryPageSizePolicy.Resolve(
            TabComposition.Default, null, TabItemId.HistoryTrips, fallback: 5));
        Assert.AreEqual(8, HistoryPageSizePolicy.Resolve(
            TabComposition.Default, """{"history-charging-sessions":7}""",
            TabItemId.HistoryChargingSessions, fallback: 8));
        Assert.AreEqual(5, HistoryPageSizePolicy.Resolve(
            TabComposition.Default, """[20,50]""", TabItemId.HistoryTrips, fallback: 5));
        Assert.AreEqual(5, HistoryPageSizePolicy.Resolve(
            TabComposition.Default, "not-json", TabItemId.HistoryTrips, fallback: 5));
    }

    [TestMethod]
    public void ObservationSeriesReadsTheDisplayedNumber()
    {
        var points = HistoryObservationCharts.LeadingNumberSeries(new[]
        {
            new ObservationChartRow(Origin, "front-left", "240 kPa"),
            new ObservationChartRow(Origin.AddDays(1), "front-left", "2.4 bar"),
            new ObservationChartRow(Origin.AddDays(2), "front-left", "—")
        });

        Assert.HasCount(2, points);
        Assert.AreEqual("front-left", points[0].Series);
        Assert.AreEqual(240, points[0].Value, 1e-9);
        Assert.AreEqual(2.4, points[1].Value, 1e-9);
        Assert.IsNull(HistoryObservationCharts.LeadingNumber("Not reported"));
    }

    [TestMethod]
    public void AirQualityMetricsSplitACombinedObservation()
    {
        var metrics = HistoryObservationCharts.AirQualityMetrics(
            "AQI 23 · PM2.5 5.2 · PM10 9.4 · Filter 80 %");
        CollectionAssert.AreEqual(new[] { "AQI", "PM2.5", "PM10", "Filter" },
            metrics.Select(metric => metric.Metric).ToArray());
        Assert.AreEqual(5.2, metrics[1].Value, 1e-9);

        var series = HistoryObservationCharts.AirQualitySeries(new[]
        {
            new ObservationChartRow(Origin, "Air quality", "AQI 23 · PM2.5 5.2"),
            new ObservationChartRow(Origin.AddHours(1), "Air quality", "AQI 31 · PM2.5 6.1"),
            new ObservationChartRow(Origin.AddHours(2), "Air quality", "PM10 9.4")
        });
        Assert.IsNotNull(series);
        Assert.AreEqual("AQI", series!.Series);
        Assert.HasCount(2, series.Points);
        Assert.AreEqual(31, series.Points[1].Value, 1e-9);
    }

    [TestMethod]
    public void SessionSummaryReadsSocAndObservedCoverage()
    {
        var session = new HistoryChargingSession(
            "session", Origin, EndedAt: Origin.AddHours(1), EnergyKwh: 30);
        var samples = Enumerable.Range(0, 5)
            .Select(index => new SessionSamplePoint(
                Origin.AddMinutes(index * 15),
                StateOfChargePercent: 20 + index * 15,
                PowerKw: index == 4 ? 0 : 10))
            .ToArray();

        var summary = HistorySessionDetails.Summarize(session, samples);

        Assert.AreEqual(20, summary.StartSocPercent ?? -1, 1e-9);
        Assert.AreEqual(80, summary.EndSocPercent ?? -1, 1e-9);
        Assert.AreEqual(1, summary.SampleCoverage ?? -1, 1e-9);
        Assert.AreEqual(ChargingSessionConfidence.High, summary.Confidence);
        Assert.AreEqual(Attribution.Estimated, summary.EnergySource);
    }

    [TestMethod]
    public void SessionSummaryKeepsUnknownReadingsUnknown()
    {
        var session = new HistoryChargingSession("session", Origin, EndedAt: Origin.AddHours(1));

        var summary = HistorySessionDetails.Summarize(session, null);

        Assert.IsNull(summary.StartSocPercent);
        Assert.IsNull(summary.EndSocPercent);
        Assert.IsNull(summary.SampleCoverage);
        Assert.IsNull(summary.Confidence);
    }

    [TestMethod]
    public void SessionSummaryDoesNotShowAnEndBelowTheStart()
    {
        var session = new HistoryChargingSession("session", Origin, EndedAt: Origin.AddHours(1));
        var samples = new[]
        {
            new SessionSamplePoint(Origin, 80, 10),
            new SessionSamplePoint(Origin.AddMinutes(15), 40, 10)
        };

        var summary = HistorySessionDetails.Summarize(session, samples);

        Assert.AreEqual(80, summary.StartSocPercent ?? -1, 1e-9);
        Assert.IsNull(summary.EndSocPercent);
    }

    [TestMethod]
    public void DepreciationNeedsEveryOwnershipInput()
    {
        var period = new ReportPeriod(ReportCadence.Monthly, Origin, Origin.AddMonths(1));

        Assert.IsFalse(VehicleOwnership.Report(
            new DepreciationAssumption(300_000, Origin, 0), period, "kr").HasFigures);
        Assert.IsFalse(VehicleOwnership.Report(
            new DepreciationAssumption(0, Origin, 15), period, "kr").HasFigures);

        var report = VehicleOwnership.Report(
            new DepreciationAssumption(300_000, Origin, 15), period, "kr");
        Assert.IsTrue(report.HasFigures);
        Assert.IsNotNull(report.Depreciation);
        var figure = report.Depreciation!;
        Assert.IsTrue(figure.ValueAtStart > 0);
        Assert.IsTrue(figure.PeriodLoss > 0);
        Assert.IsFalse(string.IsNullOrEmpty(report.Basis));
    }

    [TestMethod]
    public void PeriodReportPrintsAndExportsDepreciationOnlyWithAFigure()
    {
        var period = new ReportPeriod(ReportCadence.Monthly, Origin, Origin.AddMonths(1));
        var assumption = new DepreciationAssumption(300_000, Origin, 15);
        var baseInput = new PeriodReportInput(
            "Hisingen", "VIN", period, [], [], [], null, null, null, null,
            "kr", DistanceUnit.Kilometers, Origin, Redacted: true);

        var unknown = VehicleOwnership.Apply(baseInput, null);
        Assert.IsNull(unknown.Depreciation);
        Assert.IsFalse(VehiclePeriodReport.Text(unknown).Contains("Loss in Period", StringComparison.Ordinal));
        Assert.IsFalse(VehiclePeriodReport.Csv(unknown).Contains("depreciation", StringComparison.Ordinal));

        var known = VehicleOwnership.Apply(baseInput, assumption);
        Assert.IsNotNull(known.Depreciation);
        StringAssert.Contains(VehiclePeriodReport.Text(known), "Loss in Period");
        StringAssert.Contains(VehiclePeriodReport.Csv(known), "depreciation");
    }
}
