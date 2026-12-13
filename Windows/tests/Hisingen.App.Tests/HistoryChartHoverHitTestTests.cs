using Hisingen.App.Views.History;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Chart hover hit-testing: pointer position -> nearest displayed point. Every position
/// inside the plot must resolve (no dead zones at edges or between samples), positions are
/// converted in the element's own DIP space so DPI scaling cannot shift the target, and
/// multiple series sharing one X must all stay addressable.
/// </summary>
[TestClass]
public sealed class HistoryChartHoverHitTestTests
{
    private static readonly double[] Samples = { 0, 10, 20, 30, 40 };

    [TestMethod]
    public void EmptyAndSinglePointSetsResolveSafely()
    {
        Assert.AreEqual(-1, HistoryChartRendering.NearestIndex(Array.Empty<double>(), 5));
        Assert.AreEqual(0, HistoryChartRendering.NearestIndex(new[] { 7.0 }, -100));
        Assert.AreEqual(0, HistoryChartRendering.NearestIndex(new[] { 7.0 }, 100));
        Assert.AreEqual(-1, HistoryChartRendering.NearestIndex(Samples, double.NaN));
        Assert.AreEqual(-1, HistoryChartRendering.NearestIndex(Samples, double.PositiveInfinity));
    }

    [TestMethod]
    public void PositionsOutsideTheRangeClampToTheEdgePoints()
    {
        Assert.AreEqual(0, HistoryChartRendering.NearestIndex(Samples, -50));
        Assert.AreEqual(4, HistoryChartRendering.NearestIndex(Samples, 500));
        Assert.AreEqual(0, HistoryChartRendering.NearestIndex(Samples, 0));
        Assert.AreEqual(4, HistoryChartRendering.NearestIndex(Samples, 40));
    }

    [TestMethod]
    public void NearestPointWinsAndTiesTakeTheLowerIndex()
    {
        Assert.AreEqual(2, HistoryChartRendering.NearestIndex(Samples, 22));
        Assert.AreEqual(2, HistoryChartRendering.NearestIndex(Samples, 24.9));
        Assert.AreEqual(3, HistoryChartRendering.NearestIndex(Samples, 25.1));
        Assert.AreEqual(2, HistoryChartRendering.NearestIndex(Samples, 25));
    }

    [TestMethod]
    public void PositionConversionClampsToThePlotAndInvertsTheAxis()
    {
        // Plot from x=58, width 400, data 0..40 (the HistoryChart geometry).
        Assert.AreEqual(0, HistoryChartRendering.DataValueForPosition(0, 58, 400, 0, 40));
        Assert.AreEqual(0, HistoryChartRendering.DataValueForPosition(58, 58, 400, 0, 40));
        Assert.AreEqual(20, HistoryChartRendering.DataValueForPosition(258, 58, 400, 0, 40), 1e-9);
        Assert.AreEqual(40, HistoryChartRendering.DataValueForPosition(458, 58, 400, 0, 40));
        Assert.AreEqual(40, HistoryChartRendering.DataValueForPosition(10000, 58, 400, 0, 40));
        Assert.AreEqual(258, HistoryChartRendering.PositionForDataValue(20, 58, 400, 0, 40), 1e-9);
        Assert.AreEqual(58, HistoryChartRendering.PositionForDataValue(-5, 58, 400, 0, 40));
    }

    [TestMethod]
    public void ScaledAllTheWayThroughTheElementStillTargetsTheSamePoint()
    {
        // A 150%-DPI display (and any ancestor render scale) is already folded into WinUI
        // pointer positions relative to the element: converting physical pixels to DIPs
        // first must land on the same sample as the on-paper position.
        const double dpiScale = 1.5;
        for (var data = 0d; data <= 40; data += 5)
        {
            var dipPosition = HistoryChartRendering.PositionForDataValue(data, 58, 400, 0, 40);
            var physicalPosition = dipPosition * dpiScale;
            var backToDip = physicalPosition / dpiScale;
            var resolved = HistoryChartRendering.DataValueForPosition(backToDip, 58, 400, 0, 40);

            Assert.AreEqual(data, resolved, 1e-9,
                $"data {data} drifted after a {dpiScale}x scale round-trip");
            Assert.AreEqual((int)(data / 10), HistoryChartRendering.NearestIndex(Samples, resolved));
        }
    }

    [TestMethod]
    public void DescendingAxisValuesStillConvertMonotonically()
    {
        // These helpers map the X axis: positions increase with value. (The Y axis is
        // inverted by the chart's own Y() helper, not by these pure conversions.)
        var left = HistoryChartRendering.PositionForDataValue(0, 52, 400, 0, 100);
        var middle = HistoryChartRendering.PositionForDataValue(50, 52, 400, 0, 100);
        var right = HistoryChartRendering.PositionForDataValue(100, 52, 400, 0, 100);

        Assert.IsTrue(left < middle && middle < right);
        Assert.AreEqual(75, HistoryChartRendering.DataValueForPosition(
            (middle + right) / 2, 52, 400, 0, 100), 1e-9);
    }

    [TestMethod]
    public void DegenerateAxesFallBackToTheMinimum()
    {
        Assert.AreEqual(3, HistoryChartRendering.DataValueForPosition(10, 5, 0, 3, 3));
        Assert.AreEqual(5, HistoryChartRendering.PositionForDataValue(9, 5, 0, 3, 3));
    }

    [TestMethod]
    public void EqualValueRangeGroupsSeriesSharingOneX()
    {
        var xs = new[] { 0d, 1, 1, 1, 2, 2, 3 };

        Assert.AreEqual((0, 1), HistoryChartRendering.EqualValueRange(xs, 0));
        Assert.AreEqual((1, 3), HistoryChartRendering.EqualValueRange(xs, 2));
        Assert.AreEqual((4, 2), HistoryChartRendering.EqualValueRange(xs, 5));
        Assert.AreEqual((6, 1), HistoryChartRendering.EqualValueRange(xs, 6));
        Assert.AreEqual((0, 0), HistoryChartRendering.EqualValueRange(xs, 99));
    }

    [TestMethod]
    public void SessionPowerInterpolatesOnTheLineButNotAcrossGaps()
    {
        var power = new[]
        {
            new SessionChartPoint(0, 10),
            new SessionChartPoint(10, 20),
            new SessionChartPoint(100, 50)
        };

        Assert.AreEqual(10, SessionPowerPriceChart.PowerValueAt(power, 0));
        Assert.AreEqual(15, SessionPowerPriceChart.PowerValueAt(power, 5));
        Assert.AreEqual(20, SessionPowerPriceChart.PowerValueAt(power, 10));
        Assert.IsNull(SessionPowerPriceChart.PowerValueAt(power, 50));
        Assert.IsNull(SessionPowerPriceChart.PowerValueAt(power, -1));
        Assert.IsNull(SessionPowerPriceChart.PowerValueAt(power, 101));
        Assert.IsNull(SessionPowerPriceChart.PowerValueAt(Array.Empty<SessionChartPoint>(), 0));
    }

    [TestMethod]
    public void SessionPriceStepsToTheNextSampleAndHoldsPastTheLast()
    {
        var price = new[]
        {
            new SessionChartPoint(10, 0.20),
            new SessionChartPoint(20, 0.30)
        };

        Assert.IsNull(SessionPowerPriceChart.PriceValueAt(price, 9, 120));
        Assert.AreEqual(0.20, SessionPowerPriceChart.PriceValueAt(price, 10, 120));
        Assert.AreEqual(0.20, SessionPowerPriceChart.PriceValueAt(price, 19.9, 120));
        Assert.AreEqual(0.30, SessionPowerPriceChart.PriceValueAt(price, 20, 120));
        Assert.AreEqual(0.30, SessionPowerPriceChart.PriceValueAt(price, 34, 120));
        Assert.IsNull(SessionPowerPriceChart.PriceValueAt(price, 36, 120));
        Assert.IsNull(SessionPowerPriceChart.PriceValueAt(price, 500, 120));
    }
}
