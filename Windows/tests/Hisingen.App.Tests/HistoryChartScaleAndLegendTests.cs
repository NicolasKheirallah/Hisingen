using Hisingen.App.Views.History;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Axis scale, legend layout, band merging and bucketing behind the history charts: sparse,
/// degenerate and huge data must give honest axes, and a chart with many bands must not drown
/// its plot in legend rows.
/// </summary>
[TestClass]
public sealed class HistoryChartScaleAndLegendTests
{
    [TestMethod]
    public void NonNegativeReadingsNeverGetANegativeAxis()
    {
        var scale = HistoryChartRendering.Scale(new[] { 0d, 40d, 100d }, includeZero: false);

        Assert.IsTrue(scale.Minimum >= 0, "A percent-like series must not invent a negative axis.");
    }

    [TestMethod]
    public void PercentBoundsKeepTheAxisInsideZeroToOneHundred()
    {
        var scale = HistoryChartRendering.Scale(
            new[] { 20d, 55d, 97d }, includeZero: false, floor: 0, ceiling: 100);

        Assert.AreEqual(0d, scale.Minimum);
        Assert.AreEqual(100d, scale.Maximum);
        Assert.AreEqual(100d, scale.Ticks[^1]);
    }

    [TestMethod]
    public void BoundThatIsNotAStepMultipleStillEndsTheAxisOnTheBound()
    {
        var scale = HistoryChartRendering.Scale(
            new[] { 5d, 99d }, includeZero: false, targetIntervals: 3, floor: 0, ceiling: 100);

        Assert.AreEqual(100d, scale.Maximum);
        Assert.AreEqual(100d, scale.Ticks[^1]);
        Assert.IsTrue(scale.Ticks.Zip(scale.Ticks.Skip(1), (low, high) => high > low).All(ordered => ordered));
    }

    [TestMethod]
    public void BoundIsIgnoredWhenAReadingFallsOutsideIt()
    {
        var scale = HistoryChartRendering.Scale(
            new[] { 20d, 130d }, includeZero: false, floor: 0, ceiling: 100);

        Assert.IsTrue(scale.Maximum >= 130d, "An out-of-range reading must still be inside the axis.");
    }

    [TestMethod]
    public void IntegerAxisTicksAreWholeNumbersWithoutDuplicateLabels()
    {
        var scale = HistoryChartRendering.Scale(
            new[] { 0d, 1d, 2d }, includeZero: true, integerSteps: true);

        Assert.IsTrue(scale.Ticks.All(tick => tick == Math.Round(tick)));
        var labels = scale.Ticks.Select(tick => tick.ToString("0", System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        CollectionAssert.AreEqual(labels.Distinct().ToArray(), labels);
    }

    [TestMethod]
    public void HugeAndNonFiniteValuesGiveABoundedFiniteScale()
    {
        var scale = HistoryChartRendering.Scale(
            new[] { double.MinValue, double.MaxValue, double.NaN, double.PositiveInfinity },
            includeZero: false);

        Assert.IsTrue(double.IsFinite(scale.Minimum) && double.IsFinite(scale.Maximum));
        Assert.IsTrue(scale.Ticks.Count is >= 2 and <= 66);
    }

    [TestMethod]
    public void SinglePointAndEmptySetsStillHaveAnAxis()
    {
        var single = HistoryChartRendering.Scale(new[] { 7d }, includeZero: false);
        var none = HistoryChartRendering.Scale(Array.Empty<double>(), includeZero: false);

        Assert.IsTrue(single.Minimum < 7d && single.Maximum > 7d);
        Assert.IsTrue(none.Ticks.Count >= 2);
    }

    [TestMethod]
    public void RepeatedLegendTitlesCollapseToOneEntry()
    {
        var entries = Enumerable.Range(0, 40)
            .Select(_ => new HistoryChartLegendItem("Plugged in", null!, HistoryChartLegendKind.Band))
            .ToArray();

        var (placements, omitted, rows) = HistoryChartRendering.LayoutLegend(entries, 400);

        Assert.AreEqual(1, placements.Count);
        Assert.AreEqual(0, omitted);
        Assert.AreEqual(1, rows);
    }

    [TestMethod]
    public void ManyDistinctEntriesStayWithinTwoRowsAndCountTheRest()
    {
        var entries = Enumerable.Range(0, 30)
            .Select(index => new HistoryChartLegendItem("Software 2024." + index, null!, HistoryChartLegendKind.Band))
            .ToArray();

        var (placements, omitted, rows) = HistoryChartRendering.LayoutLegend(entries, 300);

        Assert.IsTrue(rows <= HistoryChartRendering.MaximumLegendRows);
        Assert.IsTrue(omitted > 0);
        Assert.AreEqual(30, placements.Count + omitted);
        var last = placements[^1];
        Assert.IsTrue(last.X + last.Width + 34 <= 300 + 0.001, "The +N chip needs room on the last row.");
    }

    [TestMethod]
    public void ContiguousBandsMergeAndSeparateOnesStayApart()
    {
        var merged = HistoryChartRendering.MergeBands(new[]
        {
            new HistoryChartBand(2, 3, "Plugged in"),
            new HistoryChartBand(0, 1, "Plugged in"),
            new HistoryChartBand(1, 2, "Plugged in"),
            new HistoryChartBand(5, 6, "Plugged in"),
            new HistoryChartBand(1, 2, "Software 1")
        });

        Assert.AreEqual(3, merged.Count);
        Assert.IsTrue(merged.Contains(new HistoryChartBand(0, 3, "Plugged in")));
        Assert.IsTrue(merged.Contains(new HistoryChartBand(5, 6, "Plugged in")));
    }

    [TestMethod]
    public void UnitSuffixTakesTheTrailingUnitOrFallsBack()
    {
        Assert.AreEqual("kr/kWh", HistoryChartRendering.UnitSuffix("0,45 kr/kWh", "/kWh"));
        Assert.AreEqual("€/kWh", HistoryChartRendering.UnitSuffix("0,45 €/kWh", "/kWh"));
        Assert.AreEqual("/kWh", HistoryChartRendering.UnitSuffix("€0.45", "/kWh"));
        Assert.AreEqual("/kWh", HistoryChartRendering.UnitSuffix(null, "/kWh"));
    }

    [TestMethod]
    public void AccessibleTableTextIsCutAtALineBoundary()
    {
        var table = string.Join("\n", Enumerable.Range(0, 900).Select(index => "2026-01-01 · " + index + " kWh"));

        var cut = HistoryChartRendering.TruncateTable(table, 500);

        Assert.IsTrue(cut.Length <= 502);
        Assert.IsTrue(cut.EndsWith("kWh\n…", StringComparison.Ordinal));
        Assert.AreEqual("short", HistoryChartRendering.TruncateTable("short"));
    }

    [TestMethod]
    public void DayBucketsAcrossASpringForwardChangeStayOneBucket()
    {
        var zone = FindZone("Europe/Stockholm", "W. Europe Standard Time");
        var before = new DateTimeOffset(2026, 3, 29, 0, 30, 0, TimeSpan.FromHours(1));
        var after = new DateTimeOffset(2026, 3, 29, 23, 0, 0, TimeSpan.FromHours(2));

        var first = HistoryBucketing.BucketStart(before, weekly: false, zone);
        var second = HistoryBucketing.BucketStart(after, weekly: false, zone);

        Assert.AreEqual(first, second);
        Assert.AreEqual(TimeSpan.FromHours(1), first.Offset);
    }

    [TestMethod]
    public void WeeklyBucketsStartOnMondayMidnightWithThatDaysOffset()
    {
        var zone = FindZone("Europe/Stockholm", "W. Europe Standard Time");
        var sunday = new DateTimeOffset(2026, 3, 29, 12, 0, 0, TimeSpan.FromHours(2));

        var start = HistoryBucketing.BucketStart(sunday, weekly: true, zone);

        Assert.AreEqual(new DateTime(2026, 3, 23), start.DateTime);
        Assert.AreEqual(TimeSpan.FromHours(1), start.Offset);
    }

    private static TimeZoneInfo FindZone(params string[] ids)
    {
        foreach (var id in ids)
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
        }

        throw new AssertInconclusiveException("No Stockholm time zone on this machine.");
    }
}
