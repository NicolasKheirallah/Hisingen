using System.Text.Json;
using Hisingen.Persistence.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HistoryDatasetExporterTests
{
    private static readonly DateTimeOffset Start = new(2026, 2, 10, 8, 0, 0, TimeSpan.Zero);

    private static HistoryDataset Dataset() => new(
        "Charging sessions",
        ["Session", "Started", "Energy (kWh)", "Cost"],
        [
            ["s1", "2026-02-10T08:00:00Z", "42.5", "=SUM(A1)"],
            ["s2", "2026-02-11T08:00:00Z", "10", ""]
        ]);

    private static HistoryExportRequest Request(HistoryExportFormat format) =>
        new(HistoryExportScope.SelectedPeriod,
            new HistoryExportPeriod(Start, Start.AddDays(2)),
            includePreciseLocation: false,
            format,
            generatedAt: Start);

    [TestMethod]
    public void CsvWritesTheDatasetHeaderAndNeutralizesFormulas()
    {
        var csv = new HistoryExporter(Request(HistoryExportFormat.Csv)).Export(Dataset());
        StringAssert.StartsWith(csv, "Session,Started,Energy (kWh),Cost\n");
        StringAssert.Contains(csv, "s1,2026-02-10T08:00:00Z,42.5,'=SUM(A1)\n");
        StringAssert.Contains(csv, "s2,2026-02-11T08:00:00Z,10,\n");
    }

    [TestMethod]
    public void JsonCarriesColumnsRowsAndTheSelectedPeriod()
    {
        var json = new HistoryExporter(Request(HistoryExportFormat.Json)).Export(Dataset());
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.AreEqual("hisingen-history-dataset-v1", root.GetProperty("schema").GetString());
        Assert.AreEqual("Charging sessions", root.GetProperty("title").GetString());
        Assert.AreEqual(4, root.GetProperty("columns").GetArrayLength());
        Assert.AreEqual(2, root.GetProperty("rows").GetArrayLength());
        Assert.AreEqual(Start, DateTimeOffset.Parse(
            root.GetProperty("period").GetProperty("start").GetString()!));
    }

    [TestMethod]
    public void GpxFallsBackToPrintableTextForATable()
    {
        var text = new HistoryExporter(Request(HistoryExportFormat.Gpx)).Export(Dataset());
        StringAssert.StartsWith(text, "Charging sessions\n");
        StringAssert.Contains(text, "Session | Started | Energy (kWh) | Cost");
        Assert.IsFalse(text.Contains("<gpx", StringComparison.Ordinal));
    }
}
