using System.Text.Json;
using System.Xml.Linq;
using Hisingen.Persistence.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HistoryExporterTests
{
    private static readonly DateTimeOffset Start = new(2026, 2, 10, 8, 0, 0, TimeSpan.Zero);
    private const string Vin = "VIN1234";
    private const string RedactedVin = "•••1234";

    private static readonly string[] Header =
    [
        "Trip ID", "VIN", "Started At", "Ended At", "Duration (min)", "Distance (km)",
        "Average Consumption", "Ambient Temperature (C)", "Source", "Measurement"
    ];

    private static HistoryExportRow Row(
        string id = "t1",
        double? startLatitude = 57.7089,
        double? startLongitude = 11.9746,
        double? endLatitude = 57.7,
        double? endLongitude = 11.98,
        string? address = "Home, Garage",
        string provenance = "vehicle",
        bool isEstimate = false,
        bool isDiagnostic = false,
        DateTimeOffset? startedAt = null) =>
        new(
            id, Vin, startedAt ?? Start,
            endedAt: (startedAt ?? Start).AddMinutes(95.5),
            distanceKm: 42.25,
            ambientTemperatureCelsius: 12.5,
            startLatitude: startLatitude,
            startLongitude: startLongitude,
            endLatitude: endLatitude,
            endLongitude: endLongitude,
            address: address,
            provenance: provenance,
            isEstimate: isEstimate,
            isDiagnostic: isDiagnostic);

    private static HistoryExportRequest Request(
        HistoryExportFormat format = HistoryExportFormat.Csv,
        bool includePreciseLocation = false,
        HistoryExportScope scope = HistoryExportScope.FullHistory,
        HistoryExportPeriod? period = null,
        bool redactVin = true) =>
        new(scope, period, includePreciseLocation, format, redactVin);

    [TestMethod]
    public void CsvUsesFixedHeaderAndOmitsLocationWithoutConsent()
    {
        var exporter = new HistoryExporter(Request());
        var csv = exporter.Csv([Row()]);
        var expected = string.Join(',', Header) + "\n"
            + "t1," + RedactedVin + ",2026-02-10T08:00:00.0000000+00:00,"
            + "2026-02-10T09:35:30.0000000+00:00,95.5,42.25,,12.5,vehicle,measured\n";
        Assert.AreEqual(expected, csv);
        Assert.IsFalse(csv.Contains("Latitude", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(csv.Contains("Longitude", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(csv.Contains("Home", StringComparison.Ordinal));
    }

    [TestMethod]
    public void CsvAddsLocationColumnsOnlyWhenConsentIsOn()
    {
        var csv = new HistoryExporter(Request(includePreciseLocation: true)).Csv([Row()]);
        var expectedHeader = string.Join(',', Header.Concat(
            ["Start Latitude", "Start Longitude", "End Latitude", "End Longitude", "Address"]));
        StringAssert.StartsWith(csv, expectedHeader + "\n");
        StringAssert.Contains(csv, "vehicle,measured,57.7089,11.9746,57.7,11.98,\"Home, Garage\"\n");
        StringAssert.Contains(csv, "\"Home, Garage\"", "A comma in an address is quoted.");
    }

    [TestMethod]
    public void GpxHasNoTracksWithoutLocationConsent()
    {
        var gpx = new HistoryExporter(Request(HistoryExportFormat.Gpx)).Gpx([Row()]);
        var document = XDocument.Parse(gpx);
        XNamespace ns = "http://www.topografix.com/GPX/1/1";
        Assert.AreEqual("1.1", document.Root?.Attribute("version")?.Value);
        Assert.AreEqual(0, document.Descendants(ns + "trk").Count());
        Assert.AreEqual(0, document.Descendants(ns + "trkpt").Count());
        Assert.IsFalse(gpx.Contains("lat=\"", StringComparison.Ordinal));
        StringAssert.Contains(gpx, "Source: vehicle; Measurement: measured");
    }

    [TestMethod]
    public void GpxEmitsValidTrackPointsAndSkipsRowsWithoutACoordinatePair()
    {
        var exporter = new HistoryExporter(Request(HistoryExportFormat.Gpx, includePreciseLocation: true));
        var gpx = exporter.Gpx([
            Row(),
            Row("t2", startLatitude: null, startLongitude: null, endLatitude: null, endLongitude: null),
            Row("t3", startLatitude: 999, startLongitude: 11.9, endLatitude: double.NaN, endLongitude: 11.9),
            Row("diag-x", isDiagnostic: true)
        ]);
        var document = XDocument.Parse(gpx);
        XNamespace ns = "http://www.topografix.com/GPX/1/1";
        var tracks = document.Descendants(ns + "trk").ToArray();
        Assert.AreEqual(1, tracks.Length);
        var points = document.Descendants(ns + "trkpt").ToArray();
        Assert.AreEqual(2, points.Length);
        Assert.AreEqual("57.7089000", points[0].Attribute("lat")?.Value);
        Assert.AreEqual("11.9746000", points[0].Attribute("lon")?.Value);
        Assert.AreEqual("2026-02-10T08:00:00.0000000+00:00",
            points[0].Element(ns + "time")?.Value);
        Assert.AreEqual("57.7000000", points[1].Attribute("lat")?.Value);
        Assert.IsFalse(gpx.Contains("lat=\"0", StringComparison.Ordinal), "No placeholder point at zero.");
        StringAssert.Contains(tracks[0].Element(ns + "desc")?.Value ?? string.Empty,
            "Source: vehicle; Measurement: measured");
    }

    [TestMethod]
    public void JsonUsesStableSchemaAndOmitsLocationPropertiesWithoutConsent()
    {
        var exporter = new HistoryExporter(Request(HistoryExportFormat.Json));
        var json = exporter.Json([Row(isEstimate: true, provenance: "wallbox")]);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.AreEqual("hisingen-history-export-v1", root.GetProperty("schema").GetString());
        Assert.AreEqual(1, root.GetProperty("version").GetInt32());
        Assert.AreEqual("fullHistory", root.GetProperty("scope").GetString());
        Assert.IsFalse(root.GetProperty("includePreciseLocation").GetBoolean());
        Assert.AreEqual("1970-01-01T00:00:00.0000000+00:00", root.GetProperty("generatedAt").GetString());
        var rows = root.GetProperty("rows").EnumerateArray().ToArray();
        Assert.AreEqual(1, rows.Length);
        Assert.AreEqual(RedactedVin, rows[0].GetProperty("vin").GetString());
        Assert.AreEqual("wallbox", rows[0].GetProperty("source").GetString());
        Assert.AreEqual("estimate", rows[0].GetProperty("measurement").GetString());
        Assert.IsFalse(ContainsKey(root, "latitude"));
        Assert.IsFalse(ContainsKey(root, "longitude"));
        Assert.IsFalse(ContainsKey(root, "address"));
    }

    [TestMethod]
    public void JsonIncludesLocationPropertiesOnlyWithConsent()
    {
        var json = new HistoryExporter(Request(HistoryExportFormat.Json, includePreciseLocation: true))
            .Json([Row()]);
        using var document = JsonDocument.Parse(json);
        var row = document.RootElement.GetProperty("rows")[0];
        Assert.IsTrue(document.RootElement.GetProperty("includePreciseLocation").GetBoolean());
        Assert.AreEqual(57.7089, row.GetProperty("startLatitude").GetDouble(), 1e-9);
        Assert.AreEqual(11.9746, row.GetProperty("startLongitude").GetDouble(), 1e-9);
        Assert.AreEqual(57.7, row.GetProperty("endLatitude").GetDouble(), 1e-9);
        Assert.AreEqual(11.98, row.GetProperty("endLongitude").GetDouble(), 1e-9);
        Assert.AreEqual("Home, Garage", row.GetProperty("address").GetString());
        Assert.AreEqual("vehicle", row.GetProperty("source").GetString());
        Assert.AreEqual("measured", row.GetProperty("measurement").GetString());
    }

    [TestMethod]
    public void TextAlwaysCarriesProvenanceAndMeasurementLabels()
    {
        var exporter = new HistoryExporter(Request(HistoryExportFormat.Text));
        var text = exporter.Text([Row(provenance: "vehicle"), Row("t2", provenance: "wallbox", isEstimate: true)]);
        StringAssert.Contains(text, "Scope: Full history");
        StringAssert.Contains(text, "Source: vehicle|wallbox");
        StringAssert.Contains(text, "Measurement: estimate|measured");
        StringAssert.Contains(text, "Rows: 2");
        StringAssert.Contains(text, "42.25 km");
        StringAssert.Contains(text, RedactedVin);
        Assert.IsFalse(text.Contains("Latitude", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(text.Contains("Longitude", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(text.Contains("Address", StringComparison.OrdinalIgnoreCase));

        var withConsent = new HistoryExporter(Request(HistoryExportFormat.Text, includePreciseLocation: true))
            .Text([Row()]);
        StringAssert.Contains(withConsent, "Coordinates: 57.7089, 11.9746 -> 57.7, 11.98; Address: Home, Garage");
        StringAssert.Contains(withConsent, "Source: vehicle");
        StringAssert.Contains(withConsent, "Measurement: measured");
    }

    [TestMethod]
    public void TabSeparatedOutputHasAHeaderAndTheSameValuesAsCsv()
    {
        var tsv = new HistoryExporter(Request(HistoryExportFormat.TabSeparated)).TabSeparated([Row()]);
        var expected = string.Join('\t', Header) + "\n"
            + string.Join('\t', "t1", RedactedVin, "2026-02-10T08:00:00.0000000+00:00",
                "2026-02-10T09:35:30.0000000+00:00", "95.5", "42.25", "", "12.5", "vehicle", "measured") + "\n";
        Assert.AreEqual(expected, tsv);
        Assert.AreEqual(tsv, new HistoryExporter(Request(HistoryExportFormat.TabSeparated)).Export([Row()]));
        var withConsent = new HistoryExporter(Request(HistoryExportFormat.TabSeparated, includePreciseLocation: true))
            .TabSeparated([Row()]);
        StringAssert.Contains(withConsent, "\tStart Latitude\tStart Longitude\tEnd Latitude\tEnd Longitude\tAddress\n");
    }

    [TestMethod]
    public void EmptyHistoryProducesStableDocumentsInEveryFormat()
    {
        var csv = new HistoryExporter(Request()).Csv([]);
        Assert.AreEqual(string.Join(',', Header) + "\n", csv);

        var tsv = new HistoryExporter(Request(HistoryExportFormat.TabSeparated)).TabSeparated([]);
        Assert.AreEqual(string.Join('\t', Header) + "\n", tsv);

        var exporter = new HistoryExporter(Request(HistoryExportFormat.Json));
        var json = exporter.Json([]);
        Assert.AreEqual(json, exporter.Json([]));
        using (var document = JsonDocument.Parse(json))
        {
            Assert.AreEqual(0, document.RootElement.GetProperty("rows").GetArrayLength());
            Assert.AreEqual("hisingen-history-export-v1", document.RootElement.GetProperty("schema").GetString());
        }

        var gpxExporter = new HistoryExporter(Request(HistoryExportFormat.Gpx, includePreciseLocation: true));
        var gpx = gpxExporter.Gpx([]);
        Assert.AreEqual(gpx, gpxExporter.Gpx([]));
        XNamespace ns = "http://www.topografix.com/GPX/1/1";
        Assert.AreEqual(0, XDocument.Parse(gpx).Descendants(ns + "trk").Count());

        var text = new HistoryExporter(Request(HistoryExportFormat.Text)).Text([]);
        StringAssert.Contains(text, "Rows: 0");
        StringAssert.Contains(text, "Source: none");
        StringAssert.Contains(text, "Measurement: none");
    }

    [TestMethod]
    public void VinIsRedactedToLastFourByDefaultAndCanBeOptedOut()
    {
        var rows = new[] { Row() };
        var redacted = new HistoryExporter(Request()).Csv(rows);
        StringAssert.Contains(redacted, RedactedVin);
        Assert.IsFalse(redacted.Contains(Vin, StringComparison.Ordinal));
        // System.Text.Json escapes the bullet as \u2022; compare the decoded value, not the wire spelling.
        using var redactedJson = JsonDocument.Parse(
            new HistoryExporter(Request(HistoryExportFormat.Json)).Json(rows));
        Assert.AreEqual(RedactedVin,
            redactedJson.RootElement.GetProperty("rows")[0].GetProperty("vin").GetString());
        StringAssert.Contains(new HistoryExporter(Request(HistoryExportFormat.Text)).Text(rows), RedactedVin);

        var plain = new HistoryExporter(Request(redactVin: false)).Csv(rows);
        StringAssert.Contains(plain, Vin);
        using var plainJson = JsonDocument.Parse(
            new HistoryExporter(Request(HistoryExportFormat.Json, redactVin: false)).Json(rows));
        Assert.AreEqual(Vin, plainJson.RootElement.GetProperty("rows")[0].GetProperty("vin").GetString());
        StringAssert.Contains(new HistoryExporter(Request(HistoryExportFormat.Text, redactVin: false)).Text(rows), Vin);

        var shortVin = new HistoryExporter(Request()).Csv([new HistoryExportRow("s", "1234", Start)]);
        StringAssert.Contains(shortVin, ",1234,");
    }

    [TestMethod]
    public void InvalidRequestsAndRowsAreRejected()
    {
        Assert.ThrowsExactly<ArgumentException>(() =>
            new HistoryExportRequest(HistoryExportScope.SelectedPeriod, null, false, HistoryExportFormat.Csv));
        Assert.ThrowsExactly<ArgumentException>(() =>
            new HistoryExportRequest(HistoryExportScope.SelectedPeriod,
                new HistoryExportPeriod(Start.AddDays(1), Start), false, HistoryExportFormat.Csv));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new HistoryExportRequest((HistoryExportScope)99, null, false, HistoryExportFormat.Csv));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new HistoryExportRequest(HistoryExportScope.FullHistory, null, false, (HistoryExportFormat)99));
        Assert.ThrowsExactly<ArgumentException>(() => new HistoryExportRow(" ", Vin, Start));
        Assert.ThrowsExactly<ArgumentException>(() => new HistoryExportRow("t1", " ", Start));
        Assert.ThrowsExactly<ArgumentException>(() =>
            new HistoryExportRow("t1", Vin, Start, endedAt: Start.AddMinutes(-1)));
        Assert.ThrowsExactly<ArgumentNullException>(() => new HistoryExporter(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => new HistoryExporter(Request()).Csv(null!));
    }

    [TestMethod]
    public void ExportIsDeterministicAndFiltersByPeriodAndDropsDiagnostics()
    {
        var period = new HistoryExportPeriod(Start.AddMinutes(-1), Start.AddMinutes(1));
        var request = Request(scope: HistoryExportScope.SelectedPeriod, period: period);
        var rows = new[]
        {
            Row("b", startedAt: Start),
            Row("a", startedAt: Start),
            Row("old", startedAt: Start.AddDays(-1)),
            Row("diag-x", isDiagnostic: true, startedAt: Start)
        };
        var exporter = new HistoryExporter(request);
        var csv = exporter.Export(rows);
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.AreEqual(3, lines.Length);
        StringAssert.StartsWith(lines[1], "a,");
        StringAssert.StartsWith(lines[2], "b,");
        Assert.AreEqual(csv, exporter.Export(rows));

        foreach (var format in Enum.GetValues<HistoryExportFormat>())
        {
            var repeated = new HistoryExporter(Request(format, scope: HistoryExportScope.SelectedPeriod, period: period));
            var first = repeated.Export(rows);
            Assert.AreEqual(first, repeated.Export(rows), $"deterministic output for {format}");
            Assert.IsFalse(first.Contains(Vin, StringComparison.Ordinal), $"VIN redaction for {format}");
            Assert.IsFalse(first.Contains("old", StringComparison.Ordinal), $"out-of-period row for {format}");
            Assert.IsFalse(first.Contains("diag-x", StringComparison.Ordinal), $"diagnostic row for {format}");
        }
    }

    private static bool ContainsKey(JsonElement element, string key)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name.Equals(key, StringComparison.OrdinalIgnoreCase)
                        || ContainsKey(property.Value, key))
                    {
                        return true;
                    }
                }

                return false;
            case JsonValueKind.Array:
                return element.EnumerateArray().Any(item => ContainsKey(item, key));
            default:
                return false;
        }
    }
}
