using Hisingen.Domain;
using Hisingen.Persistence.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class SharePayloadTests
{
    private const string Vin = "WVWZZZ1JZXW000001";
    private static readonly DateTimeOffset Start = new(2026, 2, 10, 8, 0, 0, TimeSpan.Zero);
    private static readonly ShareLocation Place = new(57.7089, 11.9746);

    private static PeriodReportInput Report(bool redacted = true) => new(
        VehicleName: "Hisingen test car",
        Vin: Vin,
        Period: new ReportPeriod(ReportCadence.Weekly, Start, Start.AddDays(7)),
        Trips: [new PeriodReportTrip(Start.AddHours(1), 42.25, 8.5, 12)],
        Charges: [new PeriodReportCharge(Start.AddHours(2), 8.5)],
        Maintenance: [],
        OdometerStartKm: 12_000,
        OdometerEndKm: 12_042,
        Depreciation: null,
        DepreciationBasis: null,
        CurrencySymbol: "kr",
        DistanceUnit: DistanceUnit.Kilometers,
        GeneratedAt: Start.AddDays(7),
        Redacted: redacted);

    [TestMethod]
    public void ReportUsesTheExistingWriterAndWithholdsTheVin()
    {
        var payload = SharePayloadBuilder.BuildPeriodReport(Report(redacted: false), true, Place);

        Assert.AreEqual(SharePayloadBuilder.ReportTitle, payload.Title);
        StringAssert.StartsWith(payload.Text, "Period Report\n");
        StringAssert.Contains(payload.Text, "Hisingen test car");
        Assert.IsFalse(payload.Text.Contains(Vin, StringComparison.Ordinal));
        Assert.IsFalse(payload.Text.Contains("[vin]", StringComparison.Ordinal));
        Assert.IsFalse(payload.Text.Contains("VIN:", StringComparison.Ordinal));
    }

    [TestMethod]
    public void CoordinatesAreExcludedUnlessConfirmedForThisRequest()
    {
        var without = SharePayloadBuilder.BuildPeriodReport(Report(), false, Place);
        Assert.IsFalse(without.IncludesPreciseLocation);
        Assert.IsFalse(without.Text.Contains("Precise location", StringComparison.Ordinal));
        Assert.IsFalse(without.Text.Contains("57.70890", StringComparison.Ordinal));
        Assert.IsFalse(without.Text.Contains("11.97460", StringComparison.Ordinal));

        var with = SharePayloadBuilder.BuildPeriodReport(Report(), true, Place);
        Assert.IsTrue(with.IncludesPreciseLocation);
        StringAssert.Contains(with.Text, "Precise location: 57.70890, 11.97460");
    }

    [TestMethod]
    public void NoLocationMeansNoCoordinatesEvenWhenConfirmed()
    {
        var payload = SharePayloadBuilder.BuildPeriodReport(Report(), true, null);

        Assert.IsFalse(payload.IncludesPreciseLocation);
        Assert.IsFalse(payload.Text.Contains("Precise location", StringComparison.Ordinal));
    }

    [TestMethod]
    public void UnknownOrOutOfRangeCoordinatesAreTreatedAsAbsent()
    {
        ShareLocation[] unknown =
        [
            new(double.NaN, 11.9746),
            new(57.7089, double.PositiveInfinity),
            new(91, 11.9746),
            new(57.7089, 181),
            new(null, 11.9746)
        ];

        foreach (var location in unknown)
        {
            var payload = SharePayloadBuilder.BuildPeriodReport(Report(), true, location);
            Assert.IsFalse(payload.IncludesPreciseLocation);
            Assert.IsFalse(payload.Text.Contains("Precise location", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public void AVinInTheReportTextIsMasked()
    {
        const string vin = "YV1FAKE0000000001";
        var report = Report() with { VehicleName = "Car " + vin };
        var payload = SharePayloadBuilder.BuildPeriodReport(report, false, null);

        Assert.IsFalse(payload.Text.Contains(vin, StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(payload.Text, DiagnosticRedactor.VinMask);
    }

    [TestMethod]
    public void PayloadHoldsOnlyTheReportAndTheConfirmedCoordinates()
    {
        var report = Report();
        var expected = DiagnosticRedactor.RedactVins(
            VehiclePeriodReport.Text(report with { Vin = string.Empty, Redacted = true }));
        var payload = SharePayloadBuilder.BuildPeriodReport(report, true, Place);

        Assert.AreEqual(expected + "\n\nPrecise location: 57.70890, 11.97460", payload.Text);
        Assert.IsFalse(payload.Text.Contains("enabled_features", StringComparison.Ordinal));
        Assert.IsFalse(payload.Text.Contains("persist_location_history", StringComparison.Ordinal));
    }
}
