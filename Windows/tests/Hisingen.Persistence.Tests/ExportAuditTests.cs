using Hisingen.Domain;
using Hisingen.Persistence.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>Audits documents built by the real exporters and rejects injected privacy leaks.</summary>
[TestClass]
public sealed class ExportAuditTests
{
    private const string RawVin = "WVWZZZ1JZXW000001";
    private static readonly DateTimeOffset Start = new(2026, 2, 10, 8, 0, 0, TimeSpan.Zero);
    private static readonly ShareLocation Place = new(57.7089, 11.9746);

    private static readonly IReadOnlySet<string> HistoryFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "schema", "version", "scope", "includePreciseLocation", "generatedAt", "rows", "id", "vin",
        "startedAt", "endedAt", "distanceKm", "averageConsumption", "ambientTemperatureCelsius",
        "source", "measurement", "startLatitude", "startLongitude", "endLatitude", "endLongitude", "address"
    };

    private static readonly IReadOnlySet<string> SettingsFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "distance_unit", "history_page_sizes", "notify_charge_complete", "electricity_price_per_kwh"
    };

    private static ExportAuditResult Inspect(
        string name, string content, bool allowLocation = false, IReadOnlySet<string>? allowed = null) =>
        ExportAudit.Inspect(
            [new ExportDocument(name, content)], new ExportAuditOptions(allowLocation, allowed));

    private static HistoryExportRow Row() => new(
        "t1", RawVin, Start, endedAt: Start.AddMinutes(95.5), distanceKm: 42.25,
        ambientTemperatureCelsius: 12.5, startLatitude: Place.Latitude, startLongitude: Place.Longitude,
        endLatitude: 57.7, endLongitude: 11.98, address: "Home, Garage");

    private static HistoryExporter Exporter(bool includePreciseLocation) => new(
        new HistoryExportRequest(HistoryExportScope.FullHistory, null, includePreciseLocation,
            HistoryExportFormat.Json));

    private static PeriodReportInput Report() => new(
        VehicleName: "Hisingen test car",
        Vin: RawVin,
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
        Redacted: true);

    [TestMethod]
    public void HistoryFormatsWithoutLocationConsentAreClean()
    {
        var exporter = Exporter(includePreciseLocation: false);
        (string, string)[] produced =
        [
            ("history.json", exporter.Json([Row()])),
            ("history.csv", exporter.Csv([Row()])),
            ("history.tsv", exporter.TabSeparated([Row()])),
            ("history.gpx", exporter.Gpx([Row()])),
            ("history.txt", exporter.Text([Row()]))
        ];

        foreach (var (name, content) in produced)
        {
            var result = Inspect(name, content, allowed: HistoryFields);
            Assert.IsTrue(result.IsClean, name + ": " + string.Join("; ", result.Findings));
        }
    }

    [TestMethod]
    public void LocatedExportsPassOnlyWhenConsentIsExplicit()
    {
        var exporter = Exporter(includePreciseLocation: true);
        (string, string)[] produced =
        [
            ("history.json", exporter.Json([Row()])),
            ("history.csv", exporter.Csv([Row()])),
            ("history.gpx", exporter.Gpx([Row()]))
        ];

        foreach (var (name, content) in produced)
        {
            Assert.IsTrue(
                Inspect(name, content, allowLocation: true, allowed: HistoryFields).IsClean,
                name + " should pass with consent: " + string.Join("; ",
                    Inspect(name, content, allowLocation: true, allowed: HistoryFields).Findings));

            var denied = Inspect(name, content, allowed: HistoryFields);
            Assert.IsFalse(denied.IsClean, name + " should fail without consent.");
            Assert.IsTrue(denied.Findings.Any(finding => finding.Rule == ExportAudit.LocationRule));
        }
    }

    [TestMethod]
    public void SettingsArchiveAndSharePayloadAreClean()
    {
        var prefs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["distance_unit"] = "miles",
            ["history_page_sizes"] = "[20,50]",
            ["notify_charge_complete"] = "true",
            ["electricity_price_per_kwh"] = "3.5",
            ["session_token"] = "not-transferable"
        };
        var settings = Inspect("settings.json", SettingsTransfer.Export(prefs), allowed: SettingsFields);
        Assert.IsTrue(settings.IsClean, string.Join("; ", settings.Findings));

        var share = Inspect("share.txt", SharePayloadBuilder.BuildPeriodReport(Report(), false, null).Text);
        Assert.IsTrue(share.IsClean, string.Join("; ", share.Findings));
    }

    [TestMethod]
    public void AProducerBundleIsCleanUnderOneAudit()
    {
        var exporter = Exporter(includePreciseLocation: false);
        var allowed = new HashSet<string>(HistoryFields, StringComparer.Ordinal);
        allowed.UnionWith(SettingsFields);
        var documents = new[]
        {
            new ExportDocument("history.json", exporter.Json([Row()])),
            new ExportDocument("history.gpx", exporter.Gpx([Row()])),
            new ExportDocument("settings.json", SettingsTransfer.Export(new Dictionary<string, string>
            {
                ["distance_unit"] = "miles"
            })),
            new ExportDocument("share.txt", SharePayloadBuilder.BuildPeriodReport(Report(), false, null).Text)
        };

        var result = ExportAudit.Inspect(documents, new ExportAuditOptions(false, allowed));
        Assert.IsTrue(result.IsClean, string.Join("; ", result.Findings));
    }

    [TestMethod]
    public void RawVinIsReportedWithoutEchoingIt()
    {
        var result = Inspect("note.txt", "Owner note: " + RawVin + "\n");

        var finding = result.Findings.Single(candidate => candidate.Rule == ExportAudit.VinRule);
        Assert.AreEqual("note.txt", finding.Document);
        Assert.IsFalse(finding.Evidence.Contains(RawVin, StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void CoordinatePairIsReportedUnlessExplicitlyAllowed()
    {
        const string content = "Precise location: 57.70890, 11.97460\n";

        var denied = Inspect("share.txt", content);
        Assert.IsTrue(denied.Findings.Any(finding => finding.Rule == ExportAudit.LocationRule));
        Assert.IsTrue(Inspect("share.txt", content, allowLocation: true).IsClean);
    }

    [TestMethod]
    public void TokenAssignmentIsReportedAndMaskedFormsStayClean()
    {
        const string content = "access_token = \"abcdefghijklmnopqrstuvwxyz012345\"\n";

        var result = Inspect("diagnostics.txt", content);
        Assert.IsTrue(result.Findings.Any(finding => finding.Rule == ExportAudit.TokenRule));
        Assert.IsFalse(result.Findings.Any(finding =>
            finding.Evidence.Contains("abcdefghijklmnopqrstuvwxyz012345", StringComparison.Ordinal)));
        Assert.IsTrue(Inspect("diagnostics.txt", "access_token=<redacted>\n").IsClean);
        Assert.IsTrue(Inspect("diagnostics.txt", "access_token=[redacted]\n").IsClean);
    }

    [TestMethod]
    public void AnUnkeyedOpaqueTokenIsReported()
    {
        const string token = "abcdefghijklmnopqrstuvwxyz0123456789";
        var result = Inspect("note.txt", "recovery phrase: " + token + "\n");

        Assert.IsTrue(result.Findings.Any(finding => finding.Rule == ExportAudit.TokenRule));
        Assert.IsFalse(result.Findings.Any(finding =>
            finding.Evidence.Contains(token, StringComparison.Ordinal)));
        Assert.IsTrue(Inspect("note.txt", "https://example.invalid/" + token + "\n").IsClean);
    }

    [TestMethod]
    public void JsonPropertiesOutsideTheAllowlistAreReported()
    {
        const string clean = "{\"schema\":\"hisingen-history-export-v1\",\"version\":1}";
        Assert.IsTrue(Inspect("history.json", clean, allowed: HistoryFields).IsClean);

        const string leaked = "{\"schema\":\"hisingen-history-export-v1\",\"session_token\":\"abc\"}";
        var result = Inspect("history.json", leaked, allowed: HistoryFields);
        Assert.IsTrue(result.Findings.Any(finding =>
            finding.Rule == ExportAudit.AllowlistRule && finding.Evidence.Contains("session_token")));
    }

    [TestMethod]
    public void EmptyAuditAndEmptyDocumentsAreClean()
    {
        Assert.IsTrue(ExportAudit.Inspect([]).IsClean);
        Assert.IsTrue(Inspect("empty.txt", string.Empty).IsClean);
    }
}
