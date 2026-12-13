using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class ChargingStatOrderTests
{
    [TestMethod]
    public void SavedOrderKeepsKnownUniqueStatsAndAppendsTheDefaults()
    {
        var stored = ChargingStatOrder.Read("[\"target\",\"futureStat\",\"voltage\",\"target\"]");
        ChargingStat[] expected =
        [
            ChargingStat.Target, ChargingStat.Voltage, ChargingStat.Connection,
            ChargingStat.Type, ChargingStat.Draw, ChargingStat.Limit,
            ChargingStat.PowerModule, ChargingStat.TimeToTarget, ChargingStat.TimeToMinSoc,
            ChargingStat.AvgConsumption, ChargingStat.AvgSinceCharge, ChargingStat.EnergySinceCharge,
            ChargingStat.Power
        ];
        CollectionAssert.AreEqual(expected, stored);
        CollectionAssert.AreEqual(expected, ChargingStatOrder.Read(ChargingStatOrder.Write(stored)));
    }

    [TestMethod]
    public void InvalidOrEmptySettingsUseTheDefaultOrder()
    {
        var expected = Enum.GetValues<ChargingStat>();
        CollectionAssert.AreEqual(expected, ChargingStatOrder.Read(null));
        CollectionAssert.AreEqual(expected, ChargingStatOrder.Read("[]"));
        CollectionAssert.AreEqual(expected, ChargingStatOrder.Read("malformed"));
    }

    [TestMethod]
    public void TheCardAdvertisesEveryMacOSRowPlusLivePower()
    {
        Assert.HasCount(12, ChargingStatOrder.MacOSStats);
        Assert.HasCount(13, ChargingStatOrder.All);
        CollectionAssert.AreEqual(
            new[]
            {
                ChargingStat.Connection, ChargingStat.Type, ChargingStat.Draw,
                ChargingStat.Limit, ChargingStat.Voltage, ChargingStat.Target,
                ChargingStat.PowerModule, ChargingStat.TimeToTarget,
                ChargingStat.TimeToMinSoc, ChargingStat.AvgConsumption,
                ChargingStat.AvgSinceCharge, ChargingStat.EnergySinceCharge
            },
            ChargingStatOrder.MacOSStats.ToArray());
        Assert.AreEqual(ChargingStat.Power, ChargingStatOrder.All[^1]);
    }
}
