using Hisingen.Persistence.History;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class SnapshotCacheTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");
    private string root = null!;
    private VehicleHistoryStore store = null!;

    [TestInitialize]
    public void SetUp()
    {
        root = Path.Combine(Path.GetTempPath(), $"hisingen-snapshot-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        store = new VehicleHistoryStore(Path.Combine(root, "history.sqlite3"));
    }

    [TestCleanup]
    public void CleanUp()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [TestMethod]
    public void AReadingRoundTripsWithItsMissingKeysAndRetryWindow()
    {
        var cache = new HistorySnapshotCache(store);
        var snapshot = new ReadingSnapshot(Now,
            new Dictionary<string, double?> { ["battery"] = 72.5, ["temperature"] = null },
            ["temperature"])
        {
            Acquisition = ReadingAcquisition.Degraded,
            RetryAfter = TimeSpan.FromSeconds(90)
        };

        cache.Write(Vehicle, snapshot);
        var restored = cache.Read(Vehicle);

        Assert.IsNotNull(restored);
        Assert.AreEqual(Now, restored.Value.FetchedAt);
        Assert.AreEqual(72.5d, restored.Value.Values["battery"]);
        Assert.IsNull(restored.Value.Values["temperature"]);
        CollectionAssert.AreEqual(new[] { "temperature" }, restored.Value.Missing.ToArray());
        Assert.AreEqual(ReadingAcquisition.Degraded, restored.Value.Acquisition);
        Assert.AreEqual(TimeSpan.FromSeconds(90), restored.Value.RetryAfter);
        Assert.AreEqual(0, restored.Value.Reasons.Count);

        cache.Write(Vehicle, new ReadingSnapshot(Now,
            new Dictionary<string, double?> { ["battery"] = null },
            ["battery"])
        {
            Reasons = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["batteryChargeLevel"] = "PROPERTY_NOT_FOUND",
                ["availabilityStatus"] = "POWER_SAVING_MODE"
            }
        });
        var withReasons = cache.Read(Vehicle);
        Assert.IsNotNull(withReasons);
        Assert.AreEqual("PROPERTY_NOT_FOUND", withReasons.Value.Reasons["batteryChargeLevel"]);
        Assert.AreEqual("POWER_SAVING_MODE", withReasons.Value.Reasons["availabilityStatus"]);
    }

    [TestMethod]
    public async Task ANewCoordinatorRestoresTheLastReadingAsStale()
    {
        var cache = new HistorySnapshotCache(store);
        var first = new VehicleRefreshCoordinator(now: () => Now, snapshotCache: cache);
        first.Select("volvo", "account-1", "VIN-1");
        await first.RefreshAsync(Vehicle, _ => Task.FromResult(
            new ReadingSnapshot(Now, new Dictionary<string, double?> { ["battery"] = 64 }, [])));

        var restarted = new VehicleRefreshCoordinator(now: () => Now, snapshotCache: cache);
        restarted.Select("volvo", "account-1", "VIN-1");
        var restored = restarted.Read(Vehicle);

        Assert.IsNotNull(restored);
        Assert.AreEqual(RefreshStatus.Stale, restored.Value.Status);
        Assert.AreEqual(64d, restored.Value.Snapshot?.Values["battery"]);
    }

    [TestMethod]
    public async Task AFirstRefreshFailureStillRestoresTheDurableReading()
    {
        var cache = new HistorySnapshotCache(store);
        cache.Write(Vehicle, new ReadingSnapshot(
            Now, new Dictionary<string, double?> { ["battery"] = 51 }, []));
        var coordinator = new VehicleRefreshCoordinator(now: () => Now, snapshotCache: cache);
        coordinator.Select("volvo", "account-1", "VIN-1");

        var result = await coordinator.RefreshAsync(Vehicle, _ => throw new HttpRequestException("offline"));

        Assert.AreEqual(RefreshStatus.Stale, result.Status);
        Assert.AreEqual(51d, result.Snapshot?.Values["battery"]);
    }

    [TestMethod]
    public async Task PrivacyInvalidationRemovesTheDurableReading()
    {
        var cache = new HistorySnapshotCache(store);
        var coordinator = new VehicleRefreshCoordinator(now: () => Now, snapshotCache: cache);
        coordinator.Select("volvo", "account-1", "VIN-1");
        await coordinator.RefreshAsync(Vehicle, _ => Task.FromResult(
            new ReadingSnapshot(Now, new Dictionary<string, double?> { ["latitude"] = 57.7 }, [])));

        coordinator.InvalidatePrivacy(Vehicle);

        var stripped = coordinator.Read(Vehicle);
        Assert.IsNotNull(stripped);
        Assert.IsFalse(stripped.Value.Snapshot!.Value.Values.ContainsKey("latitude"),
            "The in-memory reading loses its coordinates immediately.");
        Assert.IsNull(cache.Read(Vehicle), "The durable copy is removed, not just hidden.");
    }
}
