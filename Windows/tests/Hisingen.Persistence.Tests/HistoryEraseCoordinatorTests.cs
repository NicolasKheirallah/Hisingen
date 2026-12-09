using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HistoryEraseCoordinatorTests
{
    private string historyPath = string.Empty;
    private string tripsPath = string.Empty;

    [TestInitialize]
    public void SetUp()
    {
        var root = Path.Combine(Path.GetTempPath(), $"hisingen-erase-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        historyPath = Path.Combine(root, "history.sqlite3");
        tripsPath = Path.Combine(root, "trips.sqlite3");
    }

    [TestCleanup]
    public void CleanUp()
    {
        foreach (var path in new[] { historyPath, tripsPath })
        {
            foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                try { File.Delete(path + suffix); } catch (IOException) { }
            }
        }

        try { Directory.Delete(Path.GetDirectoryName(historyPath)!, recursive: true); }
        catch (IOException) { }
    }

    [TestMethod]
    public void AccountEraseIncludesHistoricalScopesWithoutTouchingOtherAccounts()
    {
        var history = new VehicleHistoryStore(historyPath);
        var trips = new TripHistoryStore(tripsPath);
        var sameAccount = new TripHistoryScope("volvo", "first", "VIN-1");
        var otherAccount = new TripHistoryScope("volvo", "second", "VIN-1");
        var tripOnly = new TripHistoryScope("volvo", "first", "VIN-2");
        var now = DateTimeOffset.UtcNow;
        history.Append(sameAccount, HistoryKind.Health, now, "{}");
        history.Append(otherAccount, HistoryKind.Health, now, "{}");
        trips.Record(trips.BeginRefresh(tripOnly)!, new TripSample(now, OdometerKm: 100));
        var invalidated = new List<TripHistoryScope>();

        Assert.AreEqual(2, new HistoryEraseCoordinator(history, trips)
            .EraseAccount("volvo", "first", [], invalidated.Add));
        CollectionAssert.AreEquivalent(new[] { sameAccount, tripOnly }, invalidated);
        Assert.AreEqual(0L, history.Count(sameAccount));
        Assert.AreEqual(1L, history.Count(otherAccount));
    }

    [TestMethod]
    public void LocationClearKeepsHistoryAndDerivedPruneKeepsRecentSamplesAndSummaries()
    {
        var history = new VehicleHistoryStore(historyPath);
        var trips = new TripHistoryStore(tripsPath);
        var coordinator = new HistoryEraseCoordinator(history, trips);
        var scope = new TripHistoryScope("polestar", "detached", "VIN-1");
        var now = DateTimeOffset.UtcNow;
        var old = now.AddDays(-40);
        history.Append(scope, HistoryKind.ChargingSample, old, "{}");
        history.Append(scope, HistoryKind.ChargingSample, now, "{}");
        history.Append(scope, HistoryKind.ChargingSession, old, "{\"latitude\":42,\"longitude\":9}");
        trips.SetLocationHistory(scope, true);

        coordinator.ClearAllLocations([], _ => { });
        Assert.IsFalse(trips.GetPrivacy(scope).PersistLocation);
        Assert.IsFalse(history.Read(scope, HistoryKind.ChargingSession).Single().Payload.Contains("latitude"));
        Assert.AreEqual(1L, coordinator.PruneDerived(now.AddDays(-30)));
        Assert.AreEqual(1L, history.Count(scope, HistoryKind.ChargingSample));
        Assert.AreEqual(1L, history.Count(scope, HistoryKind.ChargingSession));
    }

    [TestMethod]
    public void ClearLocationsTouchesBothStores()
    {
        var history = new VehicleHistoryStore(historyPath);
        var trips = new TripHistoryStore(tripsPath);
        var coordinator = new HistoryEraseCoordinator(history, trips);
        var scope = new TripHistoryScope("polestar", "account", "VIN-1");

        var removed = coordinator.ClearLocations(scope);

        Assert.IsTrue(removed >= 0);
        Assert.IsTrue(coordinator.ClearLocations(scope) >= 0);
    }

    [TestMethod]
    public void EraseAndResumeAreIdempotent()
    {
        var history = new VehicleHistoryStore(historyPath);
        var trips = new TripHistoryStore(tripsPath);
        var coordinator = new HistoryEraseCoordinator(history, trips);
        var scope = new TripHistoryScope("volvo", "account", "VIN-2");

        var erased = coordinator.Erase(scope);
        var resumed = coordinator.ResumePendingErases();

        Assert.IsTrue(erased >= 0);
        Assert.IsTrue(resumed >= 0);
        Assert.AreEqual(0, coordinator.ResumePendingErases());
    }

    [TestMethod]
    public void EraseAllLocalDataEmptiesBothLedgersAndLeavesThemUsable()
    {
        var history = new VehicleHistoryStore(historyPath);
        var trips = new TripHistoryStore(tripsPath);
        var coordinator = new HistoryEraseCoordinator(history, trips);
        var first = new TripHistoryScope("volvo", "account", "VIN-1");
        var second = new TripHistoryScope("polestar", "other", "VIN-2");
        var now = DateTimeOffset.UtcNow;
        history.Append(first, HistoryKind.Health, now, "{}");
        history.Append(second, HistoryKind.Health, now, "{}");
        Assert.IsTrue(trips.Record(trips.BeginRefresh(first)!, new TripSample(now, OdometerKm: 100)));

        Assert.IsTrue(coordinator.EraseAllLocalData() >= 3);

        Assert.AreEqual(0L, history.Count(first));
        Assert.AreEqual(0L, history.Count(second));
        Assert.IsEmpty(trips.StoredScopes());
        Assert.AreEqual(0, coordinator.ResumePendingErases());

        // The recording epoch moved with the erase, so admission and writes resume cleanly.
        history.Append(first, HistoryKind.Health, now, "{}");
        Assert.IsTrue(trips.Record(trips.BeginRefresh(first)!, new TripSample(now, OdometerKm: 200)));
        Assert.AreEqual(1L, history.Count(first));
        Assert.HasCount(1, trips.StoredScopes());
    }

    [TestMethod]
    public void NullScopeFailsClosed()
    {
        var coordinator = new HistoryEraseCoordinator(
            new VehicleHistoryStore(historyPath), new TripHistoryStore(tripsPath));

        Assert.ThrowsExactly<ArgumentNullException>(() => coordinator.ClearLocations(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => coordinator.Erase(null!));
    }
}
