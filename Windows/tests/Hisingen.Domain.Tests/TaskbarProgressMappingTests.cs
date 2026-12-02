using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// Tests the production battery-to-bar arithmetic used by the taskbar charging indicator. The
/// shell service calls TaskbarProgressMapping.MapPercent; the same domain class supplies the
/// higher-level projection so both the service and its tests share one implementation.
/// </summary>
[TestClass]
public sealed class TaskbarProgressMappingTests
{
    [TestMethod]
    public void ValueAgainstMaximumIsClampedAndRoundedToAWholePercent()
    {
        Assert.AreEqual(50, TaskbarProgressMapping.MapPercent(50, 100));
        Assert.AreEqual(33, TaskbarProgressMapping.MapPercent(33, 100));
        Assert.AreEqual(63, TaskbarProgressMapping.MapPercent(50, 80));
        Assert.AreEqual(0, TaskbarProgressMapping.MapPercent(0, 80));
        Assert.AreEqual(100, TaskbarProgressMapping.MapPercent(80, 80));
        Assert.AreEqual(100, TaskbarProgressMapping.MapPercent(120, 80));
        Assert.AreEqual(0, TaskbarProgressMapping.MapPercent(-5, 80));
        Assert.AreEqual(0, TaskbarProgressMapping.MapPercent(50, 0));
        Assert.AreEqual(0, TaskbarProgressMapping.MapPercent(50, -10));
    }

    [TestMethod]
    public void BatteryIsMappedTowardItsChargeTarget()
    {
        Assert.AreEqual(new ChargingProgress(50, true), TaskbarProgressMapping.FromReadings(40, 80));
        Assert.AreEqual(new ChargingProgress(0, true), TaskbarProgressMapping.FromReadings(0, 80));
        Assert.AreEqual(new ChargingProgress(100, true), TaskbarProgressMapping.FromReadings(80, 80));
        Assert.AreEqual(new ChargingProgress(100, true), TaskbarProgressMapping.FromReadings(90, 80));
        Assert.AreEqual(new ChargingProgress(38, true), TaskbarProgressMapping.FromReadings(30, 79));
    }

    [TestMethod]
    public void OutOfRangeReadingsAreClampedNotTreatedAsUnknown()
    {
        Assert.AreEqual(new ChargingProgress(100, true), TaskbarProgressMapping.FromReadings(120, 80));
        Assert.AreEqual(new ChargingProgress(0, true), TaskbarProgressMapping.FromReadings(-20, 80));
    }

    [TestMethod]
    public void MissingOrNonsenseTargetsAreInactive()
    {
        (double? Battery, double? Target)[] unknown =
        [
            (null, 80), (40, null), (null, null), (40, 0), (40, -1), (40, 101),
            (double.NaN, 80), (40, double.NaN),
            (double.PositiveInfinity, 80), (40, double.NegativeInfinity)
        ];

        foreach (var (battery, target) in unknown)
        {
            Assert.AreEqual(new ChargingProgress(0, false),
                TaskbarProgressMapping.FromReadings(battery, target));
        }
    }

    [TestMethod]
    public void MappingAlwaysStaysInsideZeroHundred()
    {
        for (var value = -100; value <= 200; value += 7)
        {
            for (var target = 1; target <= 100; target += 9)
            {
                var percent = TaskbarProgressMapping.MapPercent(value, target);
                Assert.IsTrue(percent is >= 0 and <= 100, $"{value}/{target} -> {percent}");
            }
        }
    }
}
