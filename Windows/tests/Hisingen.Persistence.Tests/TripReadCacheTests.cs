using Hisingen.Domain.Trips;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class TripReadCacheTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp()
    {
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-trip-cache-test-{Guid.NewGuid():N}.sqlite3");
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
    public void SecondReadWithoutWritesReturnsSameTripsWithoutResegmenting()
    {
        var store = new TripHistoryStore(filePath);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(10), OdometerKm: 1_020));

        var first = store.ReadTrips(Vehicle);
        Assert.AreEqual(1, store.SegmentedTripReadCount);
        var second = store.ReadTrips(Vehicle);

        Assert.AreEqual(1, store.SegmentedTripReadCount);
        Assert.AreEqual(first.Single(), second.Single());
        Assert.IsFalse(ReferenceEquals(first, second));
    }

    [TestMethod]
    public void ReturnedTripsAreCopyThatCannotPoisonTheCache()
    {
        var store = new TripHistoryStore(filePath);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010));

        var first = store.ReadTrips(Vehicle);
        ((DetectedTrip[])first)[0] = first[0] with { DistanceKm = 999 };
        var second = store.ReadTrips(Vehicle);

        Assert.AreEqual(1, store.SegmentedTripReadCount);
        Assert.AreEqual(10d, second.Single().DistanceKm);
    }

    [TestMethod]
    public void RecordAfterReadIsReflectedOnNextRead()
    {
        var store = new TripHistoryStore(filePath);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010));
        Assert.AreEqual(10d, store.ReadTrips(Vehicle).Single().DistanceKm);
        Assert.AreEqual(1, store.SegmentedTripReadCount);

        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(10), OdometerKm: 1_020));

        Assert.AreEqual(20d, store.ReadTrips(Vehicle).Single().DistanceKm);
        Assert.AreEqual(2, store.SegmentedTripReadCount);
        Assert.AreEqual(20d, store.ReadTrips(Vehicle).Single().DistanceKm);
        Assert.AreEqual(2, store.SegmentedTripReadCount);
    }

    [TestMethod]
    public void WriteThroughAnotherInstanceOnTheSameFileIsVisibleToACachedReader()
    {
        var store = new TripHistoryStore(filePath);
        var other = new TripHistoryStore(filePath);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010));
        Assert.AreEqual(10d, store.ReadTrips(Vehicle).Single().DistanceKm);

        Record(other, Vehicle, new TripSample(Epoch.AddMinutes(10), OdometerKm: 1_020));

        Assert.AreEqual(20d, store.ReadTrips(Vehicle).Single().DistanceKm);
        Assert.AreEqual(2, store.SegmentedTripReadCount);
    }

    [TestMethod]
    public void EraseThroughAnotherInstanceInvalidatesCachedTrips()
    {
        var store = new TripHistoryStore(filePath);
        var settings = new TripHistoryStore(filePath);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010));
        Assert.AreEqual(10d, store.ReadTrips(Vehicle).Single().DistanceKm);

        Assert.AreEqual(2, settings.Erase(Vehicle));

        Assert.IsEmpty(store.ReadTrips(Vehicle));
        Assert.AreEqual(2, store.SegmentedTripReadCount);
    }

    [TestMethod]
    public void LocationOptOutThroughAnotherInstanceInvalidatesCachedTrips()
    {
        var store = new TripHistoryStore(filePath);
        var settings = new TripHistoryStore(filePath);
        settings.SetLocationHistory(Vehicle, enabled: true);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000, Latitude: 45, Longitude: 25));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010, Latitude: 46, Longitude: 26));
        var located = store.ReadTrips(Vehicle).Single();
        Assert.AreEqual(45d, located.StartLatitude);
        Assert.AreEqual(46d, located.EndLatitude);

        settings.SetLocationHistory(Vehicle, enabled: false);

        var cleared = store.ReadTrips(Vehicle).Single();
        Assert.AreEqual(2, store.SegmentedTripReadCount);
        Assert.IsNull(cleared.StartLatitude);
        Assert.IsNull(cleared.EndLatitude);
        Assert.AreEqual(10d, cleared.DistanceKm);
    }

    [TestMethod]
    public void PruneInvalidatesCachedTrips()
    {
        var store = new TripHistoryStore(filePath);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(10), OdometerKm: 1_020));
        Assert.AreEqual(20d, store.ReadTrips(Vehicle).Single().DistanceKm);

        Assert.AreEqual(1, store.Prune(Vehicle, Epoch.AddMinutes(5)));

        Assert.AreEqual(10d, store.ReadTrips(Vehicle).Single().DistanceKm);
        Assert.AreEqual(2, store.SegmentedTripReadCount);
    }

    [TestMethod]
    public void ScopeLimitAndSinceKeysDoNotCollide()
    {
        var store = new TripHistoryStore(filePath);
        var otherAccount = new TripHistoryScope("example", "account-2", Vehicle.Vin);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010));
        Record(store, Vehicle, new TripSample(Epoch.AddHours(2), OdometerKm: 1_020));
        Record(store, Vehicle, new TripSample(Epoch.AddHours(2).AddMinutes(5), OdometerKm: 1_030));
        Record(store, otherAccount, new TripSample(Epoch, OdometerKm: 2_000));
        Record(store, otherAccount, new TripSample(Epoch.AddMinutes(5), OdometerKm: 2_030));

        var all = store.ReadTrips(Vehicle);
        Assert.HasCount(3, all);
        Assert.AreEqual(1, store.SegmentedTripReadCount);

        var newestOnly = store.ReadTrips(Vehicle, limit: 1);
        Assert.AreEqual(all[0], newestOnly.Single());
        Assert.AreEqual(2, store.SegmentedTripReadCount);

        var sinceSecond = store.ReadTrips(Vehicle, since: Epoch.AddMinutes(5));
        Assert.HasCount(2, sinceSecond);
        Assert.AreNotEqual(all[^1].Id, sinceSecond[^1].Id);
        Assert.AreEqual(3, store.SegmentedTripReadCount);

        Assert.AreEqual(30d, store.ReadTrips(otherAccount).Single().DistanceKm);
        Assert.AreEqual(4, store.SegmentedTripReadCount);

        Assert.AreEqual(all[0], store.ReadTrips(Vehicle)[0]);
        Assert.AreEqual(4, store.SegmentedTripReadCount);
    }

    // Evidence for the agent-28 residual-10 deferral: growing the sample count does not
    // prove appends-only. This interior insert moves COUNT and MAX(id) and leaves the tick
    // extremes and privacy components exactly where a same-tick append at the newest sample
    // would leave them, yet it rewrites an already-emitted reconciled gap into an ordinary
    // trip, so no checkpoint may trust the cached prefix on fingerprint shape alone.
    [TestMethod]
    public void AnInteriorInsertChangesSegmentationWhileTheTickExtremesStandStill()
    {
        var store = new TripHistoryStore(filePath);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(50), OdometerKm: 1_010));

        var gapTrip = store.ReadTrips(Vehicle).Single();
        Assert.IsTrue(gapTrip.IsReconciledGap);
        Assert.AreEqual(1, store.SegmentedTripReadCount);

        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(25), OdometerKm: 1_005));

        var ordinary = store.ReadTrips(Vehicle).Single();
        Assert.IsFalse(ordinary.IsReconciledGap);
        Assert.AreEqual(10d, ordinary.DistanceKm);
        Assert.AreEqual(2, store.SegmentedTripReadCount);
    }

    [TestMethod]
    public void BackdatedRecordAfterCacheIsReflectedOnNextRead()
    {
        var store = new TripHistoryStore(filePath);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(10), OdometerKm: 1_020));
        Assert.AreEqual(20d, store.ReadTrips(Vehicle).Single().DistanceKm);
        Assert.AreEqual(1, store.SegmentedTripReadCount);

        // A sample landing before the watermark the cached read was built from still moves
        // the DB-side write revision, so the next read re-segments instead of serving the
        // cached prefix.
        Assert.IsTrue(Record(store, Vehicle,
            new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010)));

        Assert.AreEqual(20d, store.ReadTrips(Vehicle).Single().DistanceKm);
        Assert.AreEqual(2, store.SegmentedTripReadCount);
    }

    [TestMethod]
    public void PruneThroughAnotherInstanceInvalidatesCachedTrips()
    {
        var store = new TripHistoryStore(filePath);
        var other = new TripHistoryStore(filePath);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(10), OdometerKm: 1_020));
        Assert.AreEqual(20d, store.ReadTrips(Vehicle).Single().DistanceKm);
        Assert.AreEqual(1, store.SegmentedTripReadCount);

        Assert.AreEqual(1, other.Prune(Vehicle, Epoch.AddMinutes(5)));

        Assert.AreEqual(10d, store.ReadTrips(Vehicle).Single().DistanceKm);
        Assert.AreEqual(2, store.SegmentedTripReadCount);
    }

    private static TripHistoryStore.Refresh BeginRefresh(TripHistoryStore store, TripHistoryScope scope) =>
        store.BeginRefresh(scope) ?? throw new InvalidOperationException("The test scope is being erased.");

    private static bool Record(TripHistoryStore store, TripHistoryScope scope, TripSample sample) =>
        store.Record(BeginRefresh(store, scope), sample);
}
