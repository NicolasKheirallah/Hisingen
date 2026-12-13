using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The fingerprint-gated families cache in <see cref="App"/>: a steady-state read with no new
/// history rows skips the decode, any new row (or erase) forces one, and the scope, reference
/// capacity and an explicit invalidation are all part of the key. The fingerprint components
/// mirror the trip cache's: per-kind count/max-id/tick extremes, recording revision, pending.
/// </summary>
[TestClass]
public sealed class HistoryFamiliesCacheTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp()
    {
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-families-cache-test-{Guid.NewGuid():N}.sqlite3");
    }

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
        for (var index = 0; index < 3; index++)
        {
            File.Delete(filePath + ".bak" + (index == 0 ? string.Empty : "." + index));
        }
    }

    [TestMethod]
    public void SecondReadWithUnchangedFingerprintSkipsTheDecode()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryFamiliesCache((_, _) => "v1");
        var reads = 0;
        StoredHistoryFamilies Read()
        {
            reads++;
            return StoredHistoryFamilies.Empty;
        }

        var first = cache.GetOrRead(store, Vehicle, null, Read);
        var second = cache.GetOrRead(store, Vehicle, null, Read);

        Assert.AreEqual(1, reads);
        Assert.AreEqual(first.FuelFills.Count, second.FuelFills.Count);
        Assert.IsFalse(ReferenceEquals(first, second));
    }

    [TestMethod]
    public void ChangedFingerprintAndInvalidationForceNewReads()
    {
        var store = new VehicleHistoryStore(filePath);
        var fingerprint = "v1";
        var cache = new HistoryFamiliesCache((_, _) => fingerprint);
        var reads = 0;
        StoredHistoryFamilies Read()
        {
            reads++;
            return StoredHistoryFamilies.Empty;
        }

        cache.GetOrRead(store, Vehicle, null, Read);
        fingerprint = "v2";
        cache.GetOrRead(store, Vehicle, null, Read);
        Assert.AreEqual(2, reads);

        cache.GetOrRead(store, Vehicle, null, Read);
        Assert.AreEqual(2, reads);

        cache.Invalidate();
        cache.GetOrRead(store, Vehicle, null, Read);
        Assert.AreEqual(3, reads);
    }

    [TestMethod]
    public void ScopeAndReferenceArePartOfTheKey()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryFamiliesCache((_, _) => "v1");
        var reads = 0;
        StoredHistoryFamilies Read()
        {
            reads++;
            return StoredHistoryFamilies.Empty;
        }

        cache.GetOrRead(store, Vehicle, 70, Read);
        cache.GetOrRead(store, new TripHistoryScope("example", "account-2", Vehicle.Vin), 70, Read);
        cache.GetOrRead(store, Vehicle, 80, Read);
        cache.GetOrRead(store, Vehicle, null, Read);

        Assert.AreEqual(4, reads);
    }

    [TestMethod]
    public void UnknownFingerprintAlwaysReadsFresh()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryFamiliesCache((_, _) => null);
        var reads = 0;
        StoredHistoryFamilies Read()
        {
            reads++;
            return StoredHistoryFamilies.Empty;
        }

        cache.GetOrRead(store, Vehicle, null, Read);
        cache.GetOrRead(store, Vehicle, null, Read);

        Assert.AreEqual(2, reads);
    }

    [TestMethod]
    public void CachedListsCannotPoisonLaterReads()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryFamiliesCache((_, _) => "v1");
        var fuel = new Hisingen.Domain.FuelFill(
            1, Epoch, 10, 1.5, 1000, "Station");
        StoredHistoryFamilies Read() => new(
            Array.Empty<HistoryFamilyObservation>(),
            new[] { fuel },
            Array.Empty<Hisingen.Domain.BatteryHealthRecord>(),
            Array.Empty<Hisingen.Domain.MaintenanceEntry>(),
            null);

        var first = cache.GetOrRead(store, Vehicle, null, Read);
        ((Hisingen.Domain.FuelFill[])first.FuelFills)[0] = first.FuelFills[0] with { Station = "Poisoned" };
        var second = cache.GetOrRead(store, Vehicle, null, Read);

        Assert.AreEqual("Station", second.FuelFills[0].Station);
    }

    [TestMethod]
    public void RealFingerprintMovesOnAppendAndOnEraseStart()
    {
        var store = new VehicleHistoryStore(filePath);
        var before = App.HistoryFamiliesFingerprint(store, Vehicle);
        Assert.IsNotNull(before);

        store.Append(Vehicle, HistoryKind.Fuel, Epoch,
            "{\"date\":\"2026-01-01T12:00:00Z\",\"liters\":10,\"pricePerLiter\":1.5}");
        var afterAppend = App.HistoryFamiliesFingerprint(store, Vehicle);
        Assert.IsNotNull(afterAppend);
        Assert.AreNotEqual(before, afterAppend);

        store.StartErase(Vehicle, HistoryEraseKind.Locations);
        var afterErase = App.HistoryFamiliesFingerprint(store, Vehicle);
        Assert.IsNotNull(afterErase);
        Assert.AreNotEqual(afterAppend, afterErase);
    }

    [TestMethod]
    public void RealCacheSkipsDecodeUntilANewRowLands()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryFamiliesCache(App.HistoryFamiliesFingerprint);
        var reads = 0;
        StoredHistoryFamilies Read()
        {
            reads++;
            return HistoryFamilies.Read(store, Vehicle);
        }

        var first = cache.GetOrRead(store, Vehicle, null, Read);
        Assert.AreEqual(0, first.FuelFills.Count);
        cache.GetOrRead(store, Vehicle, null, Read);
        Assert.AreEqual(1, reads);

        store.Append(Vehicle, HistoryKind.Fuel, Epoch,
            "{\"date\":\"2026-01-01T12:00:00Z\",\"liters\":10,\"pricePerLiter\":1.5,\"odometerKm\":1000}");
        var refreshed = cache.GetOrRead(store, Vehicle, null, Read);

        Assert.AreEqual(2, reads);
        Assert.AreEqual(1, refreshed.FuelFills.Count);
    }
}
