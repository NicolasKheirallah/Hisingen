using Hisingen.App.Views.History;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Y-axis label thinning for the history charts: at small plot heights neighbouring tick labels
/// step closer than a text line, so interior labels drop while both ends always survive.
/// </summary>
[TestClass]
public sealed class HistoryChartLabelThinningTests
{
    [TestMethod]
    public void WellSpacedLabelsAreAllShown()
    {
        var shown = HistoryChartRendering.LabelIndexesToShow(new double[] { 0, 20, 40, 60 });

        CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, shown.ToArray());
    }

    [TestMethod]
    public void CloseLabelsThinToTheMinimumGapKeepingBothEnds()
    {
        var shown = HistoryChartRendering.LabelIndexesToShow(new double[] { 0, 8, 16, 24, 32 });

        CollectionAssert.AreEqual(new[] { 0, 2, 4 }, shown.ToArray());
    }

    [TestMethod]
    public void DescendingPositionsThinTheSameWay()
    {
        var shown = HistoryChartRendering.LabelIndexesToShow(new double[] { 32, 24, 16, 8, 0 });

        CollectionAssert.AreEqual(new[] { 0, 2, 4 }, shown.ToArray());
    }

    [TestMethod]
    public void LastLabelReplacesAnInteriorLabelTooCloseToIt()
    {
        var shown = HistoryChartRendering.LabelIndexesToShow(new double[] { 0, 18, 24 });

        CollectionAssert.AreEqual(new[] { 0, 2 }, shown.ToArray());
    }

    [TestMethod]
    public void EmptyAndSingleLabelSetsPassThrough()
    {
        CollectionAssert.AreEqual(
            Array.Empty<int>(),
            HistoryChartRendering.LabelIndexesToShow(Array.Empty<double>()).ToArray());
        CollectionAssert.AreEqual(
            new[] { 0 },
            HistoryChartRendering.LabelIndexesToShow(new double[] { 5 }).ToArray());
    }

    [TestMethod]
    public void NonPositiveGapShowsEveryLabel()
    {
        var shown = HistoryChartRendering.LabelIndexesToShow(new double[] { 0, 1, 2 }, minimumGap: 0);

        CollectionAssert.AreEqual(new[] { 0, 1, 2 }, shown.ToArray());
    }
}
