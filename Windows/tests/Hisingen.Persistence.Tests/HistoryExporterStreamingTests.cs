using System.Text.Json;
using Hisingen.Persistence.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>The streaming delimited writers must stay byte-identical to the string exporters.</summary>
[TestClass]
public sealed class HistoryExporterStreamingTests
{
    private static readonly DateTimeOffset Start = new(2026, 2, 10, 8, 0, 0, TimeSpan.Zero);

    private static HistoryDataset Dataset() => new(
        "Charging sessions",
        ["Session", "Started", "Energy (kWh)", "Cost"],
        [
            ["s1", "2026-02-10T08:00:00Z", "42.5", "=SUM(A1)"],
            ["s2, north", "2026-02-11T08:00:00Z", "10", ""]
        ]);

    private static HistoryExportRow Row(string id, string vin = "VIN1234", DateTimeOffset? startedAt = null) => new(
        id, vin, startedAt ?? Start,
        endedAt: (startedAt ?? Start).AddMinutes(95.5),
        distanceKm: 42.25,
        ambientTemperatureCelsius: 12.5,
        startLatitude: 57.7089,
        startLongitude: 11.9746,
        endLatitude: 57.7,
        endLongitude: 11.98,
        address: "Home, Garage");

    private static HistoryExportRequest DatasetRequest(HistoryExportFormat format) =>
        new(HistoryExportScope.SelectedPeriod,
            new HistoryExportPeriod(Start, Start.AddDays(2)),
            includePreciseLocation: false,
            format,
            generatedAt: Start);

    [TestMethod]
    public void DatasetDelimitedStreamingMatchesStringExport()
    {
        foreach (var (format, separator) in new[]
                 {
                     (HistoryExportFormat.Csv, ','),
                     (HistoryExportFormat.TabSeparated, '\t')
                 })
        {
            var exporter = new HistoryExporter(DatasetRequest(format));
            using var writer = new StringWriter();
            exporter.WriteDelimitedAudited(writer, Dataset(), separator);
            Assert.AreEqual(exporter.Export(Dataset()), writer.ToString(), format.ToString());
        }
    }

    [TestMethod]
    public void TripDelimitedStreamingMatchesStringExport()
    {
        var rows = new[]
        {
            Row("t1"),
            Row("t2", startedAt: Start.AddDays(1)),
            new HistoryExportRow("diag-x", "VIN1234", Start.AddDays(2), isDiagnostic: true)
        };
        var period = new HistoryExportPeriod(Start.AddMinutes(-1), Start.AddDays(3));
        foreach (var (format, separator) in new[]
                 {
                     (HistoryExportFormat.Csv, ','),
                     (HistoryExportFormat.TabSeparated, '\t')
                 })
        {
            var exporter = new HistoryExporter(new HistoryExportRequest(
                HistoryExportScope.SelectedPeriod, period,
                includePreciseLocation: true, format, generatedAt: Start));
            using var auditedWriter = new StringWriter();
            exporter.WriteDelimitedAudited(auditedWriter, rows, separator);
            Assert.AreEqual(exporter.Export(rows), auditedWriter.ToString(), format.ToString());

            using var plainWriter = new StringWriter();
            exporter.WriteDelimited(plainWriter, rows, separator);
            Assert.AreEqual(exporter.Export(rows), plainWriter.ToString(), format.ToString());
        }
    }

    [TestMethod]
    public void AuditedDatasetStreamingWritesNothingWhenALaterLineIsBlocked()
    {
        var dataset = new HistoryDataset(
            "Charging sessions",
            ["Session", "Note"],
            [
                ["s1", "clean"],
                ["s2", "WVWZZZ1JZXW000001"]
            ]);
        var exporter = new HistoryExporter(DatasetRequest(HistoryExportFormat.Csv));
        using var writer = new StringWriter();
        Assert.ThrowsExactly<ExportAuditException>(
            () => exporter.WriteDelimitedAudited(writer, dataset, ','));
        Assert.AreEqual(string.Empty, writer.ToString(),
            "The audit completes before the first character is written.");
        Assert.ThrowsExactly<ExportAuditException>(() => exporter.Export(dataset));
    }

    [TestMethod]
    public void AuditedTripStreamingWritesNothingWhenARowIsBlocked()
    {
        var rows = new[]
        {
            Row("t1"),
            Row("t2", vin: "WVWZZZ1JZXW000001", startedAt: Start.AddDays(1))
        };
        var exporter = new HistoryExporter(new HistoryExportRequest(
            HistoryExportScope.FullHistory, null,
            includePreciseLocation: false, HistoryExportFormat.Csv,
            redactVin: false, generatedAt: Start));
        using var writer = new StringWriter();
        Assert.ThrowsExactly<ExportAuditException>(
            () => exporter.WriteDelimitedAudited(writer, rows, ','));
        Assert.AreEqual(string.Empty, writer.ToString());
        Assert.ThrowsExactly<ExportAuditException>(() => exporter.Export(rows));
    }

    [TestMethod]
    public void AuditDelimitedPassesCleanLinesAndBlocksCleanOnesBeforeAnyFileOpens()
    {
        var exporter = new HistoryExporter(DatasetRequest(HistoryExportFormat.Csv));
        exporter.AuditDelimited(Dataset(), ',');

        var blockedDataset = new HistoryDataset(
            "Charging sessions",
            ["Session", "Note"],
            [["s1", "WVWZZZ1JZXW000001"]]);
        Assert.ThrowsExactly<ExportAuditException>(() => exporter.AuditDelimited(blockedDataset, ','));

        var blockedRows = new[] { Row("t1", vin: "WVWZZZ1JZXW000001") };
        var tripExporter = new HistoryExporter(new HistoryExportRequest(
            HistoryExportScope.FullHistory, null,
            includePreciseLocation: false, HistoryExportFormat.Csv,
            redactVin: false, generatedAt: Start));
        Assert.ThrowsExactly<ExportAuditException>(() => tripExporter.AuditDelimited(blockedRows, ','));
    }

    [TestMethod]
    public void StreamingWritersRejectNullArguments()
    {
        var exporter = new HistoryExporter(DatasetRequest(HistoryExportFormat.Csv));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => exporter.WriteDelimitedAudited(null!, Dataset(), ','));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => exporter.WriteDelimitedAudited(new StringWriter(), (HistoryDataset)null!, ','));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => exporter.WriteDelimited(new StringWriter(), (IEnumerable<HistoryExportRow>)null!, ','));
    }

    private static HistoryExportRow UnicodeRow(string id, DateTimeOffset startedAt) => new(
        id, "VIN1234", startedAt,
        endedAt: startedAt.AddMinutes(95.5),
        distanceKm: 42.25,
        ambientTemperatureCelsius: 12.5,
        startLatitude: 57.7089,
        startLongitude: 11.9746,
        endLatitude: 57.7,
        endLongitude: 11.98,
        address: "Göteborg • garage\nnorth bay",
        provenance: "vehicle",
        isEstimate: true);

    [TestMethod]
    public void TripJsonTextGpxStreamingMatchesStringExport()
    {
        var rows = new[]
        {
            UnicodeRow("t1", Start),
            UnicodeRow("t2", Start.AddDays(1)),
            new HistoryExportRow("diag-x", "VIN1234", Start.AddDays(2), isDiagnostic: true)
        };
        var period = new HistoryExportPeriod(Start.AddMinutes(-1), Start.AddDays(3));
        foreach (var format in new[]
                 {
                     HistoryExportFormat.Json,
                     HistoryExportFormat.Text,
                     HistoryExportFormat.Gpx
                 })
        {
            var exporter = new HistoryExporter(new HistoryExportRequest(
                HistoryExportScope.SelectedPeriod, period,
                includePreciseLocation: true, format,
                generatedAt: Start, vehicleName: "Göteborg car"));

            using var auditedWriter = new StringWriter();
            using var plainWriter = new StringWriter();
            using var genericWriter = new StringWriter();
            switch (format)
            {
                case HistoryExportFormat.Json:
                    exporter.WriteJsonAudited(auditedWriter, rows);
                    exporter.WriteJson(plainWriter, rows);
                    break;
                case HistoryExportFormat.Text:
                    exporter.WriteTextAudited(auditedWriter, rows);
                    exporter.WriteText(plainWriter, rows);
                    break;
                default:
                    exporter.WriteGpxAudited(auditedWriter, rows);
                    exporter.WriteGpx(plainWriter, rows);
                    break;
            }

            exporter.WriteAudited(genericWriter, rows);
            var expected = exporter.Export(rows);
            Assert.AreEqual(expected, auditedWriter.ToString(), format.ToString());
            Assert.AreEqual(expected, plainWriter.ToString(), format.ToString());
            Assert.AreEqual(expected, genericWriter.ToString(), format.ToString());
            if (format == HistoryExportFormat.Json)
            {
                // Pin the writer's indentation and property order, not just self-consistency.
                StringAssert.Contains(expected,
                    "\"schema\": \"hisingen-history-export-v1\",\n  \"version\": 1,");
                StringAssert.Contains(expected, "\"rows\": [\n    {\n      \"id\": \"t2\",");
                using var document = JsonDocument.Parse(expected);
                Assert.AreEqual("Göteborg • garage\nnorth bay",
                    document.RootElement.GetProperty("rows")[0].GetProperty("address").GetString());
            }
        }
    }

    [TestMethod]
    public void DatasetJsonTextGpxStreamingMatchesStringExport()
    {
        var dataset = new HistoryDataset(
            "Charging sessions",
            ["Session", "Note • place"],
            [
                ["s1", "Göteborg\nnorth"],
                ["s2, x", "clean"]
            ]);
        foreach (var format in new[]
                 {
                     HistoryExportFormat.Json,
                     HistoryExportFormat.Text,
                     HistoryExportFormat.Gpx
                 })
        {
            var exporter = new HistoryExporter(DatasetRequest(format));
            using var auditedWriter = new StringWriter();
            using var plainWriter = new StringWriter();
            using var genericWriter = new StringWriter();
            switch (format)
            {
                case HistoryExportFormat.Json:
                    exporter.WriteDatasetJsonAudited(auditedWriter, dataset);
                    exporter.WriteDatasetJson(plainWriter, dataset);
                    break;
                case HistoryExportFormat.Text:
                    exporter.WriteDatasetTextAudited(auditedWriter, dataset);
                    exporter.WriteDatasetText(plainWriter, dataset);
                    break;
                default:
                    exporter.WriteDatasetGpxAudited(auditedWriter, dataset);
                    exporter.WriteDatasetGpx(plainWriter, dataset);
                    break;
            }

            exporter.WriteAudited(genericWriter, dataset);
            var expected = exporter.Export(dataset);
            Assert.AreEqual(expected, auditedWriter.ToString(), format.ToString());
            Assert.AreEqual(expected, plainWriter.ToString(), format.ToString());
            Assert.AreEqual(expected, genericWriter.ToString(), format.ToString());
        }
    }

    [TestMethod]
    public void AuditedTripJsonTextGpxWritesNothingWhenALaterRowIsBlocked()
    {
        var rows = new[]
        {
            Row("t1"),
            new HistoryExportRow(
                "t2", "VIN1234", Start.AddDays(1),
                provenance: "WVWZZZ1JZXW000001",
                startLatitude: 57.7089, startLongitude: 11.9746)
        };
        foreach (var format in new[]
                 {
                     HistoryExportFormat.Json,
                     HistoryExportFormat.Text,
                     HistoryExportFormat.Gpx
                 })
        {
            var exporter = new HistoryExporter(new HistoryExportRequest(
                HistoryExportScope.FullHistory, null,
                includePreciseLocation: false, format, generatedAt: Start));
            using var writer = new StringWriter();
            Assert.ThrowsExactly<ExportAuditException>(() =>
            {
                switch (format)
                {
                    case HistoryExportFormat.Json:
                        exporter.WriteJsonAudited(writer, rows);
                        break;
                    case HistoryExportFormat.Text:
                        exporter.WriteTextAudited(writer, rows);
                        break;
                    default:
                        exporter.WriteGpxAudited(writer, rows);
                        break;
                }
            }, format.ToString());
            Assert.AreEqual(string.Empty, writer.ToString(),
                format + ": the audit completes before the first character is written.");
            Assert.ThrowsExactly<ExportAuditException>(() => exporter.Export(rows));
            Assert.ThrowsExactly<ExportAuditException>(() =>
            {
                switch (format)
                {
                    case HistoryExportFormat.Json:
                        exporter.AuditJson(rows);
                        break;
                    case HistoryExportFormat.Text:
                        exporter.AuditText(rows);
                        break;
                    default:
                        exporter.AuditGpx(rows);
                        break;
                }
            });
        }
    }

    [TestMethod]
    public void AuditedDatasetJsonTextGpxWritesNothingWhenALaterRowIsBlocked()
    {
        var dataset = new HistoryDataset(
            "Charging sessions",
            ["Session", "Note"],
            [
                ["s1", "clean"],
                ["s2", "WVWZZZ1JZXW000001"]
            ]);
        foreach (var format in new[]
                 {
                     HistoryExportFormat.Json,
                     HistoryExportFormat.Text,
                     HistoryExportFormat.Gpx
                 })
        {
            var exporter = new HistoryExporter(DatasetRequest(format));
            using var writer = new StringWriter();
            Assert.ThrowsExactly<ExportAuditException>(() =>
            {
                switch (format)
                {
                    case HistoryExportFormat.Json:
                        exporter.WriteDatasetJsonAudited(writer, dataset);
                        break;
                    case HistoryExportFormat.Text:
                        exporter.WriteDatasetTextAudited(writer, dataset);
                        break;
                    default:
                        exporter.WriteDatasetGpxAudited(writer, dataset);
                        break;
                }
            }, format.ToString());
            Assert.AreEqual(string.Empty, writer.ToString(), format.ToString());
            Assert.ThrowsExactly<ExportAuditException>(() => exporter.Export(dataset));
        }
    }

    [TestMethod]
    public void StreamingAuditReproducesWholeDocumentFindings()
    {
        const string content =
            "clean\n" +
            "access_token = \"abcdefghijklmnopqrstuvwxyz012345\"\n" +
            "note WVWZZZ1JZXW000001 here\n" +
            "Precise location: 57.70890, 11.97460\n";
        var whole = ExportAudit.Inspect([new ExportDocument("doc.txt", content)]);
        var streamed = ExportAudit.InspectLines("doc.txt", content.Split('\n'));
        Assert.AreEqual(whole.Findings.Count, streamed.Findings.Count);
        // Same findings, same VIN/location/token order, same 1-based line numbers.
        foreach (var (expected, actual) in whole.Findings.Zip(streamed.Findings))
        {
            Assert.AreEqual(expected, actual);
        }

        // A chunk carrying an embedded newline audits as the physical lines it splits into.
        var chunked = ExportAudit.InspectLines("doc.txt",
            ["clean\naccess_token = \"abcdefghijklmnopqrstuvwxyz012345\""]);
        Assert.IsTrue(chunked.Findings.Any(finding =>
            finding.Rule == ExportAudit.TokenRule && finding.Evidence.Contains("Line 2")));

        // The allowlist rule keeps its whole-document meaning on the streaming path.
        const string json = "{\"schema\":1,\"session_token\":\"x\"}\n";
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "schema" };
        var wholeJson = ExportAudit.Inspect(
            [new ExportDocument("h.json", json)], new ExportAuditOptions(false, allowed));
        var streamedJson = ExportAudit.InspectLines(
            "h.json", json.Split('\n'), new ExportAuditOptions(false, allowed));
        Assert.AreEqual(wholeJson.Findings.Count, streamedJson.Findings.Count);
        foreach (var (expected, actual) in wholeJson.Findings.Zip(streamedJson.Findings))
        {
            Assert.AreEqual(expected, actual);
        }
    }

    [TestMethod]
    public void AuditPassLeavesThePickedFileUntouchedWhenBlocked()
    {
        var path = Path.Combine(Path.GetTempPath(), "hisingen-streaming-audit-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            File.WriteAllText(path, "sentinel");
            var blocked = new[] { Row("t1", vin: "WVWZZZ1JZXW000001") };
            var exporter = new HistoryExporter(new HistoryExportRequest(
                HistoryExportScope.FullHistory, null,
                includePreciseLocation: false, HistoryExportFormat.Text,
                redactVin: false, generatedAt: Start));
            Assert.ThrowsExactly<ExportAuditException>(() => exporter.AuditText(blocked));
            Assert.AreEqual("sentinel", File.ReadAllText(path),
                "Auditing before the caller opens the picked file cannot truncate it.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void StreamingJsonTextGpxWritersRejectNullArguments()
    {
        var exporter = new HistoryExporter(DatasetRequest(HistoryExportFormat.Json));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => exporter.WriteJsonAudited(null!, [Row("t1")]));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => exporter.WriteText(new StringWriter(), (IEnumerable<HistoryExportRow>)null!));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => exporter.WriteGpxAudited(new StringWriter(), (IEnumerable<HistoryExportRow>)null!));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => exporter.WriteDatasetJson(new StringWriter(), null!));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => exporter.WriteDatasetTextAudited(null!, Dataset()));
        Assert.ThrowsExactly<ArgumentNullException>(() => exporter.AuditDatasetGpx(null!));
    }
}
