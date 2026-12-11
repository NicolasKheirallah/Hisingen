using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// Regression tests for the Theil-Sen hardening: a dense series must not allocate the
/// quadratic pair list, while small inputs keep their exact all-pairs result.
/// </summary>
[TestClass]
public sealed class StatisticsThinningRegressionTests
{
    [TestMethod]
    public void BatteryHealthTrendSlopeWith20kLinearPointsReturnsTheCorrectSlope()
    {
        // One reading per 10 km of driving, losing exactly 1 % per 10,000 km.
        var points = Enumerable.Range(0, 20_000)
            .Select(index => (
                OdometerKm: index * 10.0,
                StateOfHealthPct: 97.0 - index * 0.001))
            .ToArray();

        var slope = HistoryInsights.BatteryHealthTrendSlope(points);

        Assert.IsNotNull(slope);
        Assert.AreEqual(-1.0, slope.Value, 1e-9);
    }

    [TestMethod]
    public void TheilSenSlopeIsUnchangedForSmallInputs()
    {
        (double X, double Y)[] points = [(0.0, 0.0), (1.0, 1.0), (2.0, 2.0), (3.0, 10.0)];

        // Pairwise slopes are 1, 1, 10/3, 1, 4.5 and 8; the median is (1 + 10/3) / 2.
        var slope = Statistics.TheilSenSlope(points);

        Assert.IsNotNull(slope);
        Assert.AreEqual((1.0 + 10.0 / 3) / 2, slope.Value, 1e-12);
        Assert.IsNull(Statistics.TheilSenSlope([(1.0, 2.0)]));
        Assert.IsNull(Statistics.TheilSenSlope([(1.0, 2.0), (1.0, 5.0)]));
    }

    [TestMethod]
    public void TheilSenSlopeWithALargeLinearInputDoesNotOverflow()
    {
        // Past 46,340 points the old int pair-count capacity overflowed before allocating.
        var points = Enumerable.Range(0, 60_000)
            .Select(index => (X: (double)index, Y: 1.0 + 2.0 * index))
            .ToArray();

        var slope = Statistics.TheilSenSlope(points);

        Assert.IsNotNull(slope);
        Assert.AreEqual(2.0, slope.Value, 1e-9);
    }
}
