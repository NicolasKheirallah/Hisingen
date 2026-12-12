using System.Globalization;
using Hisingen.App.Views.History;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 123 (live122 §4): the Log battery chart's hover readout repeated one identical entry
/// per duplicate point ("Charge level: 62 %" ×11) instead of one entry per series at the
/// hovered X, and its date axis printed the same day label at every tick for single-day data.
/// The readout now dedupes identical series+value entries (distinct series values stay), and a
/// sub-day span labels ticks by time of day while multi-day spans keep date labels.
/// </summary>
[TestClass]
public sealed class HistoryChartReadoutAxisTests
{
    [TestMethod]
    public void IdenticalSeriesAndValueEntriesCollapseToOne()
    {
        var entries = new[]
        {
            ("Charge level", "62 %"), ("Charge level", "62 %"), ("Charge level", "62 %"),
            ("Charge level", "62 %"), ("Charge level", "62 %"), ("Charge level", "62 %"),
            ("Charge level", "62 %"), ("Charge level", "62 %"), ("Charge level", "62 %"),
            ("Charge level", "62 %"), ("Charge level", "62 %")
        };

        var distinct = HistoryChartRendering.DistinctReadoutEntries(entries);

        Assert.AreEqual(1, distinct.Count);
        Assert.AreEqual(("Charge level", "62 %"), distinct[0]);
    }

    [TestMethod]
    public void DistinctSeriesValuesAndTitlesSurviveDedupe()
    {
        var entries = new[]
        {
            ("Charge level", "62 %"),
            ("Charge level", "62 %"),
            ("Charge level", "63 %"),
            ("Target", "62 %"),
            ("Target", "62 %"),
            ("Charge level", "62 %")
        };

        var distinct = HistoryChartRendering.DistinctReadoutEntries(entries);

        CollectionAssert.AreEqual(
            new[] { ("Charge level", "62 %"), ("Charge level", "63 %"), ("Target", "62 %") },
            distinct.ToArray());
    }

    [TestMethod]
    public void EmptyReadoutStaysEmpty()
    {
        Assert.AreEqual(0, HistoryChartRendering.DistinctReadoutEntries(
            Array.Empty<(string, string)>()).Count);
    }

    [TestMethod]
    public void SubDaySpanUsesTimeOfDayLabels()
    {
        var origin = new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);
        var culture = CultureInfo.GetCultureInfo("en-GB");

        Assert.IsTrue(HistoryChartRendering.UsesTimeOfDayAxisLabels(0.5));
        Assert.IsTrue(HistoryChartRendering.UsesTimeOfDayAxisLabels(0));
        Assert.AreEqual("08:00", HistoryChartRendering.DayAxisLabel(origin, 0, 0.5, culture));
        Assert.AreEqual("14:00", HistoryChartRendering.DayAxisLabel(origin, 0.25, 0.5, culture));
        Assert.AreEqual("20:00", HistoryChartRendering.DayAxisLabel(origin, 0.5, 0.5, culture));
    }

    [TestMethod]
    public void MultiDaySpanKeepsDateLabels()
    {
        var origin = new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);
        var culture = CultureInfo.GetCultureInfo("en-GB");

        Assert.IsFalse(HistoryChartRendering.UsesTimeOfDayAxisLabels(1));
        Assert.IsFalse(HistoryChartRendering.UsesTimeOfDayAxisLabels(7.25));
        Assert.AreEqual("11 Dec", HistoryChartRendering.DayAxisLabel(origin, 0, 7.25, culture));
        Assert.AreEqual("14 Dec", HistoryChartRendering.DayAxisLabel(origin, 3, 7.25, culture));
    }

    [TestMethod]
    public void DegenerateSpansFallBackToDateLabels()
    {
        var origin = new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);
        var culture = CultureInfo.GetCultureInfo("en-GB");

        Assert.IsFalse(HistoryChartRendering.UsesTimeOfDayAxisLabels(double.NaN));
        Assert.IsFalse(HistoryChartRendering.UsesTimeOfDayAxisLabels(double.PositiveInfinity));
        Assert.IsFalse(HistoryChartRendering.UsesTimeOfDayAxisLabels(-1));
        Assert.AreEqual("11 Dec", HistoryChartRendering.DayAxisLabel(origin, 0, double.NaN, culture));
    }

    [TestMethod]
    public void BatteryChartWiringUsesSharedSeams()
    {
        var chart = ReadLayoutSource();
        var readout = Slice(chart, "private string Readout((HistoryChartSeries Series, HistoryChartPoint Point) selected)", "private string ReadoutOne(");
        StringAssert.Contains(readout, "HistoryChartRendering.DistinctReadoutEntries(");
        StringAssert.Contains(readout, "entries[index].SeriesTitle");
        StringAssert.Contains(readout, "entries[index].ValueText");

        var charts = Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App", "Views", "LogPage.Charts.cs");
        var battery = File.ReadAllText(charts);
        var refresh = Slice(battery, "private void RefreshBatteryLevelChart()", "private void OnBatteryLevelCardSizeChanged");
        StringAssert.Contains(refresh, "var spanDays = (levels[levels.Count - 1].Timestamp - first).TotalDays;");
        StringAssert.Contains(refresh,
            "days => HistoryChartRendering.DayAxisLabel(first, days, spanDays, CultureInfo.CurrentCulture),");
    }

    [TestMethod]
    public void EveryTimestampAxisUsesTheSharedDayLabelHelper()
    {
        // Live136: only the battery chart labelled sub-day ticks by time of day; the other
        // timestamp axes repeated one date ("11 dec.") at every tick. Every builder whose
        // X is (timestamp - first).TotalDays now routes through DayAxisLabel behind a
        // spanDays captured from its own plotted range. The two remaining "d MMM" sites are
        // bucket axes whose ticks are distinct day/week starts (daily energy, distance),
        // where a sub-day span is a single bucket and a date label is the honest one.
        var charts = File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App", "Views", "LogPage.Charts.cs"));

        Assert.AreEqual(9, CountOccurrences(charts,
                "days => HistoryChartRendering.DayAxisLabel(first, days, spanDays, CultureInfo.CurrentCulture),"),
            "Battery level plus odometer, battery health, tyre, air quality, particulates, cabin temperature, fuel economy and fuel fills must share the helper.");
        Assert.AreEqual(0, CountOccurrences(charts,
                "days => first.AddDays(days).ToString(\"d MMM\", CultureInfo.CurrentCulture),"),
            "A timestamp axis still formats every tick as a bare date.");
    }

    private static int CountOccurrences(string source, string marker)
    {
        var count = 0;
        var index = 0;
        int match;
        while ((match = source.IndexOf(marker, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index = match + marker.Length;
        }

        return count;
    }

    private static string ReadLayoutSource()
    {
        var path = Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App", "Views", "History", "HistoryChart.cs");
        Assert.IsTrue(File.Exists(path), $"Expected source file at {path}.");
        return File.ReadAllText(path);
    }

    private static string Slice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Missing slice start: {startMarker}");
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"Missing slice end: {endMarker}");
        return source[start..end];
    }

    private static string RepositoryRoot()
    {
        var roots = new List<string?>
        {
            Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"),
            AppContext.BaseDirectory
        };
        foreach (var start in roots)
        {
            var directory = start is null ? null : new DirectoryInfo(start);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(
                        directory.FullName, "Windows", "src", "Hisingen.App")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root not found from the test assembly.");
    }
}
