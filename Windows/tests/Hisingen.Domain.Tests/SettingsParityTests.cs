using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// Settings parity codecs that do not need a window: the macOS charging-stat list, the per-card
/// History page-size map and the renamed preference keys.
/// </summary>
[TestClass]
public sealed class SettingsParityTests
{
    private static readonly string[] MacOSIds =
    [
        "connection", "type", "draw", "limit", "voltage", "target", "powerModule",
        "timeToTarget", "timeToMinSoc", "avgConsumption", "avgSinceCharge", "energySinceCharge"
    ];

    [TestMethod]
    public void ChargingStatOrderCoversTheTwelveMacOSRows()
    {
        CollectionAssert.AreEqual(MacOSIds, ChargingStatOrder.MacOSStats.Select(stat => stat.Id()).ToArray());
        CollectionAssert.IsSubsetOf(
            ChargingStatOrder.MacOSStats.ToArray(),
            ChargingStatOrder.All.ToArray());
        Assert.AreEqual(13, ChargingStatOrder.All.Count);
        Assert.AreEqual("power", ChargingStat.Power.Id());
    }

    [TestMethod]
    public void ChargingStatOrderRoundTripsAChosenOrderAndDropsUnknownRows()
    {
        var chosen = new[]
        {
            ChargingStat.EnergySinceCharge, ChargingStat.Target, ChargingStat.Connection,
            ChargingStat.AvgConsumption
        };
        var stored = ChargingStatOrder.Write(chosen);
        var read = ChargingStatOrder.Read(stored);
        CollectionAssert.AreEqual(
            chosen.Concat(ChargingStatOrder.All.Except(chosen)).ToArray(),
            read);

        var withUnknown = ChargingStatOrder.Read("[\"target\",\"not-a-row\",\"power\"]");
        Assert.AreEqual(ChargingStat.Target, withUnknown[0]);
        Assert.AreEqual(ChargingStat.Power, withUnknown[1]);
        Assert.AreEqual(ChargingStatOrder.All.Count, withUnknown.Length);
    }

    [TestMethod]
    public void ChargingStatOrderKeepsTheLegacyPowerSpelling()
    {
        var read = ChargingStatOrder.Read("[\"power\"]");
        Assert.AreEqual(ChargingStat.Power, read[0]);
        Assert.IsTrue(read.Contains(ChargingStat.Power));
    }

    [TestMethod]
    public void HistoryPageSizeMapAcceptsOnlyPublishedSizesAndKnownCards()
    {
        var json = "{\"history-trips\":8,\"history-activity\":3,\"history-warnings\":999,\"not-a-card\":5}";
        var map = HistoryPageSizeMap.Read(json);
        Assert.AreEqual(2, map.Count);
        Assert.AreEqual(8, map[TabItemId.HistoryTrips]);
        Assert.AreEqual(3, map[TabItemId.HistoryActivity]);
        Assert.IsFalse(map.ContainsKey(TabItemId.HistoryWarnings));
    }

    [TestMethod]
    public void HistoryPageSizeMapWritesOneCardWithoutLosingTheOthers()
    {
        var first = HistoryPageSizeMap.Write(null, TabItemId.HistoryTrips, 12);
        var second = HistoryPageSizeMap.Write(first, TabItemId.HistoryChargingSessions, 5);
        var map = HistoryPageSizeMap.Read(second);
        Assert.AreEqual(12, map[TabItemId.HistoryTrips]);
        Assert.AreEqual(5, map[TabItemId.HistoryChargingSessions]);

        var removed = HistoryPageSizeMap.Write(second, TabItemId.HistoryTrips, 0);
        Assert.IsFalse(HistoryPageSizeMap.Read(removed).ContainsKey(TabItemId.HistoryTrips));
    }

    [TestMethod]
    public void HistoryPageSizeFallsBackToTheShippedCardSize()
    {
        Assert.AreEqual(
            TabCatalog.DefaultHistoryPageSize(TabItemId.HistoryTrips),
            HistoryPageSizeMap.Size(null, TabItemId.HistoryTrips));
        Assert.AreEqual(
            TabCatalog.DefaultHistoryPageSize(TabItemId.HistoryChargingSessions),
            HistoryPageSizeMap.Size(null, TabItemId.HistoryChargingSessions));
    }

    [TestMethod]
    public void RenamedSettingsCarryTheMacOSSpelling()
    {
        Assert.AreEqual("erase_history_on_sign_out", RenamedSettings.EraseHistoryOnSignOutKey);
        Assert.AreEqual("erase_data_on_sign_out", RenamedSettings.EraseDataOnSignOutLegacyKey);
        Assert.AreEqual("garage_vehicle_order_v1", RenamedSettings.GarageVehicleOrderKey);
    }

    [TestMethod]
    public void DiagnosticsSharesTheUpdatesSectionAndHomeChargingStopsPromisingImport()
    {
        Assert.AreEqual("updates", SettingsCatalog.Find("diagnostics")!.Section);
        Assert.AreEqual("updates", SettingsCatalog.Find("updates")!.Section);
        Assert.IsFalse(SettingsCatalog.Find("homeCharging")!.SearchTerms
            .Any(term => term is "import" or "earlier" or "sessions"));
    }
}
