using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class StartupLandingTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 30, 6, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Older = new("volvo", "default", "YV1TESTVIN0000001");
    private static readonly TripHistoryScope Newer = new("volvo", "default", "YV1TESTVIN0000002");
    private static readonly ConnectedAccount Account = new("volvo", "default");

    private readonly string directory = Path.Combine(Path.GetTempPath(), "hisingen-tests-" + Guid.NewGuid().ToString("N"));

    [TestCleanup]
    public void Remove()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private (VehicleHistoryStore Store, HistorySnapshotCache Cache) Open()
    {
        Directory.CreateDirectory(directory);
        var store = new VehicleHistoryStore(Path.Combine(directory, "history.db"));
        return (store, new HistorySnapshotCache(store));
    }

    private static ReadingSnapshot Reading(DateTimeOffset at, double battery, double? fuel = null) =>
        new(at, new Dictionary<string, double?>
        {
            [VolvoProvider.BatteryChargeLevelKey] = battery,
            [VolvoProvider.FuelLevelKey] = fuel
        }, []);

    [TestMethod]
    public void ShowsTheMostRecentlyReadCarAsCachedNeverLive()
    {
        var (store, cache) = Open();
        cache.Write(Older, Reading(At, 40));
        cache.Write(Newer, Reading(At.AddHours(1), 61));

        var landing = StartupLanding.Find(store.LatestCachedScopes(), [Account], cache, _ => true)!;

        Assert.AreEqual(Newer, landing.Scope);
        Assert.IsTrue(landing.IsCached);
        Assert.AreEqual(RefreshStatus.Stale, landing.Status);
        Assert.AreEqual(At.AddHours(1), landing.Reading!.Value.FetchedAt);
        Assert.AreEqual(61d, VehicleReadouts.From(landing).BatteryPercentage);
        Assert.AreEqual(VehiclePowertrain.BatteryElectric, landing.Powertrain);
    }

    [TestMethod]
    public void SkipsHiddenCarsAndAccountsThatCannotBeRestored()
    {
        var (store, cache) = Open();
        cache.Write(Older, Reading(At, 40, fuel: 70));
        cache.Write(Newer, Reading(At.AddHours(1), 61));

        var landing = StartupLanding.Find(store.LatestCachedScopes(), [Account], cache, scope => scope != Newer)!;

        Assert.AreEqual(Older, landing.Scope);
        Assert.AreEqual(VehiclePowertrain.PlugInHybrid, landing.Powertrain);
        Assert.IsNull(StartupLanding.Find(store.LatestCachedScopes(), [], cache, _ => true));
    }

    [TestMethod]
    public void NothingCachedShowsNothing()
    {
        var (store, cache) = Open();

        Assert.IsNull(StartupLanding.Find(store.LatestCachedScopes(), [Account], cache, _ => true));
    }
}
