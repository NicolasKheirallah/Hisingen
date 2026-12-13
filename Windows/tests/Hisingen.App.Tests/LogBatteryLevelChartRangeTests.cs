using Hisingen.App.Views;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Regression vectors for the live battery-chart crash: the All range is [MinValue, MaxValue),
/// so padding it by twelve hours with plain subtraction threw ArgumentOutOfRangeException.
/// The helpers here saturate instead, degenerate series never reach the chart, unsafe widths
/// skip the draw, and comparison sublabels omit the prior-period suffix when there is none.
/// </summary>
[TestClass]
public sealed class LogBatteryLevelChartRangeTests
{
    private static readonly TimeSpan Pad = TimeSpan.FromHours(12);

    [TestMethod]
    public void PaddedRangeAllRangeSaturatesInsteadOfThrowing()
    {
        var all = new HistoryRange(DateTimeOffset.MinValue, DateTimeOffset.MaxValue);

        var (start, end) = LogPage.PaddedRange(all, Pad);

        Assert.AreEqual(DateTimeOffset.MinValue, start);
        Assert.AreEqual(DateTimeOffset.MaxValue, end);
    }

    [TestMethod]
    public void PaddedRangeNormalRangePadsBothSides()
    {
        var start = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
        var end = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

        var (paddedStart, paddedEnd) = LogPage.PaddedRange(new HistoryRange(start, end), Pad);

        Assert.AreEqual(start - Pad, paddedStart);
        Assert.AreEqual(end + Pad, paddedEnd);
    }

    [TestMethod]
    public void PaddedRangeSaturatesNearTheBounds()
    {
        var range = new HistoryRange(
            DateTimeOffset.MinValue + TimeSpan.FromHours(1),
            DateTimeOffset.MaxValue - TimeSpan.FromHours(1));

        var (start, end) = LogPage.PaddedRange(range, Pad);

        Assert.AreEqual(DateTimeOffset.MinValue, start);
        Assert.AreEqual(DateTimeOffset.MaxValue, end);
    }

    [TestMethod]
    public void PaddedRangeNonPositivePadIsIdentity()
    {
        var start = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
        var end = start.AddDays(30);
        var range = new HistoryRange(start, end);

        Assert.AreEqual((start, end), LogPage.PaddedRange(range, TimeSpan.Zero));
        Assert.AreEqual((start, end), LogPage.PaddedRange(range, TimeSpan.FromHours(-1)));
    }

    [TestMethod]
    public void PaddedRangeHugePadSaturatesBothSides()
    {
        var range = new HistoryRange(
            new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));

        var (start, end) = LogPage.PaddedRange(range, TimeSpan.MaxValue);

        Assert.AreEqual(DateTimeOffset.MinValue, start);
        Assert.AreEqual(DateTimeOffset.MaxValue, end);
    }

    private static BatteryLevelPoint Point(int day, double percent) =>
        new(new DateTimeOffset(2026, 11, day, 8, 0, 0, TimeSpan.Zero), percent, false);

    [TestMethod]
    public void NullEmptyAndShortSeriesAreNotDrawable()
    {
        Assert.IsFalse(LogPage.BatteryLevelSeriesIsDrawable(null));
        Assert.IsFalse(LogPage.BatteryLevelSeriesIsDrawable(Array.Empty<BatteryLevelPoint>()));
        Assert.IsFalse(LogPage.BatteryLevelSeriesIsDrawable(new[] { Point(1, 80) }));
        Assert.IsFalse(LogPage.BatteryLevelSeriesIsDrawable(new[] { Point(1, 80), Point(2, 79) }));
    }

    [TestMethod]
    public void SingleInstantSeriesIsNotDrawable()
    {
        var at = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
        var points = new[]
        {
            new BatteryLevelPoint(at, 80, false),
            new BatteryLevelPoint(at, 79, false),
            new BatteryLevelPoint(at, 78, false)
        };

        Assert.IsFalse(LogPage.BatteryLevelSeriesIsDrawable(points));
    }

    [TestMethod]
    public void NonFinitePercentsAreNotDrawable()
    {
        Assert.IsFalse(LogPage.BatteryLevelSeriesIsDrawable(
            new[] { Point(1, 80), Point(2, double.NaN), Point(3, 78) }));
        Assert.IsFalse(LogPage.BatteryLevelSeriesIsDrawable(
            new[] { Point(1, 80), Point(2, double.PositiveInfinity), Point(3, 78) }));
    }

    [TestMethod]
    public void NormalSeriesIsDrawable()
    {
        Assert.IsTrue(LogPage.BatteryLevelSeriesIsDrawable(
            new[] { Point(1, 80), Point(2, 79), Point(3, 78) }));
    }

    [TestMethod]
    public void ChartWidthGateAllowsUnrealizedAndFullWidthsOnly()
    {
        Assert.IsTrue(LogPage.CanDrawAtWidth(0), "Zero stores the spec without drawing.");
        Assert.IsFalse(LogPage.CanDrawAtWidth(1));
        Assert.IsFalse(LogPage.CanDrawAtWidth(219.9));
        Assert.IsTrue(LogPage.CanDrawAtWidth(LogPage.MinimumDrawableChartWidth));
        Assert.IsTrue(LogPage.CanDrawAtWidth(800));
        Assert.IsFalse(LogPage.CanDrawAtWidth(-5));
        Assert.IsFalse(LogPage.CanDrawAtWidth(double.NaN));
    }

    [TestMethod]
    public void WidthSkippedBatteryDrawIsRetriedOnlyWhenPendingAndDrawable()
    {
        // A pass skipped at an unsafe width owes a retry; the retry fires only once a
        // layout pass reaches a drawable width, and never without a pending draw.
        Assert.IsTrue(LogPage.BatteryLevelDrawShouldRetry(pending: true, actualWidth: 0));
        Assert.IsTrue(LogPage.BatteryLevelDrawShouldRetry(
            pending: true, actualWidth: LogPage.MinimumDrawableChartWidth));
        Assert.IsFalse(LogPage.BatteryLevelDrawShouldRetry(pending: true, actualWidth: 100));
        Assert.IsFalse(LogPage.BatteryLevelDrawShouldRetry(pending: false, actualWidth: 800));
        Assert.IsFalse(LogPage.BatteryLevelDrawShouldRetry(pending: false, actualWidth: 0));
    }

    [TestMethod]
    public void ComparisonLabelShowsPriorFigureWhenComparable()
    {
        Assert.AreEqual(
            "Charging cost · 1 Nov – 30 Nov 2026: 42 kr",
            LogPage.BuildComparisonLabel(
                "{0} · {1}: {2}", "Charging cost", "1 Nov – 30 Nov 2026", "42 kr",
                "Unavailable", hasComparablePrior: true));
    }

    [TestMethod]
    public void ComparisonLabelShowsUnavailableWhenComparablePriorHasNoFigure()
    {
        Assert.AreEqual(
            "Charging cost · 1 Nov – 30 Nov 2026: Unavailable",
            LogPage.BuildComparisonLabel(
                "{0} · {1}: {2}", "Charging cost", "1 Nov – 30 Nov 2026", null,
                "Unavailable", hasComparablePrior: true));
    }

    [TestMethod]
    public void ComparisonLabelOmitsPriorSuffixWhenNoComparablePriorPeriod()
    {
        Assert.AreEqual(
            "Charging cost",
            LogPage.BuildComparisonLabel(
                "{0} · {1}: {2}", "Charging cost", "no earlier period", "42 kr",
                "Unavailable", hasComparablePrior: false));
        Assert.AreEqual(
            "Charging cost",
            LogPage.BuildComparisonLabel(
                "{0} · {1}: {2}", "Charging cost", "no earlier period", null,
                "Unavailable", hasComparablePrior: false));
    }
}
