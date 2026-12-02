using System.Text.Json;
using System.Xml.Linq;
using Hisingen.Persistence.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HistoryExportBoundaryTests
{
    private static readonly DateTimeOffset PeriodStart =
        new(2026, 5, 10, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PeriodEnd = PeriodStart.AddHours(1);
    private static readonly HistoryExportPeriod Period = new(PeriodStart, PeriodEnd);

    [TestMethod]
    public void SelectedPeriodUsesInclusiveIntervalOverlapAndKeepsMetadataInDocumentFormats()
    {
        var rows = new[]
        {
            Row("spans-start", PeriodStart.AddMinutes(-30), PeriodStart),
            Row("spans-end", PeriodEnd, PeriodEnd.AddMinutes(30)),
            Row("inside-point", PeriodStart.AddMinutes(30), null),
            Row("before", PeriodStart.AddHours(-2), PeriodStart.AddTicks(-1)),
            Row("after", PeriodEnd.AddTicks(1), null)
        };
        var request = new HistoryExportRequest(
            HistoryExportScope.SelectedPeriod, Period, false, HistoryExportFormat.Json);
        var exporter = new HistoryExporter(request);

        var json = exporter.Json(rows);
        using (var document = JsonDocument.Parse(json))
        {
            var root = document.RootElement;
            Assert.AreEqual(PeriodStart.ToString("O"),
                root.GetProperty("period").GetProperty("start").GetString());
            Assert.AreEqual(PeriodEnd.ToString("O"),
                root.GetProperty("period").GetProperty("end").GetString());
            CollectionAssert.AreEquivalent(
                new[] { "spans-start", "spans-end", "inside-point" },
                root.GetProperty("rows").EnumerateArray()
                    .Select(row => row.GetProperty("id").GetString()!)
                    .ToArray());
        }

        var text = new HistoryExporter(new HistoryExportRequest(
            HistoryExportScope.SelectedPeriod, Period, false, HistoryExportFormat.Text)).Text(rows);
        StringAssert.Contains(text, PeriodStart.ToString("O"));
        StringAssert.Contains(text, PeriodEnd.ToString("O"));

        var gpx = new HistoryExporter(new HistoryExportRequest(
            HistoryExportScope.SelectedPeriod, Period, false, HistoryExportFormat.Gpx)).Gpx(rows);
        var description = XDocument.Parse(gpx)
            .Descendants(XName.Get("{http://www.topografix.com/GPX/1/1}desc"))
            .First().Value;
        StringAssert.Contains(description, PeriodStart.ToString("O"));
        StringAssert.Contains(description, PeriodEnd.ToString("O"));

        var csv = new HistoryExporter(new HistoryExportRequest(
            HistoryExportScope.SelectedPeriod, Period, false, HistoryExportFormat.Csv)).Csv(rows);
        StringAssert.Contains(csv, "Selected Period Start,Selected Period End");
        StringAssert.Contains(csv, PeriodStart.ToString("O"));
        StringAssert.Contains(csv, PeriodEnd.ToString("O"));
    }

    [TestMethod]
    public void PeriodOverlapTreatsAnUnendedRecordAsAStartPoint()
    {
        Assert.IsTrue(Period.Overlaps(PeriodStart.AddMinutes(-1), PeriodEnd));
        Assert.IsTrue(Period.Overlaps(PeriodStart, null));
        Assert.IsFalse(Period.Overlaps(PeriodStart.AddTicks(-1), null));
        Assert.IsFalse(Period.Overlaps(PeriodEnd.AddTicks(1), null));
    }

    private static HistoryExportRow Row(string id, DateTimeOffset startedAt, DateTimeOffset? endedAt) =>
        new(id, "TEST-VIN", startedAt, endedAt, distanceKm: 1);
}
