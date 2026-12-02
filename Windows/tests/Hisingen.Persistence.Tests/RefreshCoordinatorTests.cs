using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class RefreshCoordinatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");
    private DateTimeOffset now = Now;

    [TestInitialize]
    public void SetUp()
    {
        now = Now;
    }

    [TestMethod]
    public async Task ASelectedScopeRefreshesToFreshAndThenGoesStale()
    {
        var coordinator = Coordinator(out _);
        coordinator.Select("volvo", "account-1", "VIN-1");
        var result = await coordinator.RefreshAsync(Vehicle, _ => Task.FromResult(Snapshot(Now)));
        Assert.AreEqual(RefreshStatus.Fresh, result.Status);
        Assert.AreEqual(RefreshStatus.Fresh, coordinator.Read(Vehicle)?.Status);
        Assert.AreEqual(RefreshStatus.Stale, coordinator.Read(Vehicle, Now.AddMinutes(16))?.Status);
    }

    [TestMethod]
    public async Task MissingReadingsAreReportedAsPartial()
    {
        var coordinator = Coordinator(out _);
        coordinator.Select("volvo", "account-1", "VIN-1");
        var snapshot = new ReadingSnapshot(Now,
            new Dictionary<string, double?> { ["battery"] = 70, ["temperature"] = null }, ["temperature"]);
        var result = await coordinator.RefreshAsync(Vehicle, _ => Task.FromResult(snapshot));
        Assert.AreEqual(RefreshStatus.Partial, result.Status);
        Assert.AreEqual(70d, result.Snapshot?.Values["battery"]);
    }

    [TestMethod]
    public async Task SwitchingVehicleCancelsInFlightWorkAndMarksCachedValuesStale()
    {
        var coordinator = Coordinator(out _);
        coordinator.Select("volvo", "account-1", "VIN-1");
        await coordinator.RefreshAsync(Vehicle, _ => Task.FromResult(Snapshot(Now)));
        var release = new TaskCompletionSource<ReadingSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var generation = coordinator.Generation;
        var pending = coordinator.RefreshAsync(Vehicle, async token =>
        {
            await release.Task.WaitAsync(token);
            return Snapshot(Now.AddMinutes(1));
        });

        coordinator.Select("volvo", "account-1", "VIN-2");
        Assert.IsTrue(generation < coordinator.Generation);
        release.TrySetResult(Snapshot(Now.AddMinutes(1)));
        Assert.AreEqual(RefreshStatus.Cancelled, (await pending).Status);
        Assert.AreEqual(RefreshStatus.Stale, coordinator.Read(Vehicle)?.Status);
        Assert.IsNull(coordinator.Read(new TripHistoryScope("volvo", "account-1", "VIN-2")));
    }

    [TestMethod]
    public async Task SuspendAndResumeInvalidateAllCachedScopes()
    {
        var coordinator = Coordinator(out _);
        coordinator.Select("volvo", "account-1", "VIN-1");
        await coordinator.RefreshAsync(Vehicle, _ => Task.FromResult(Snapshot(Now)));
        coordinator.Suspend();
        Assert.IsTrue(coordinator.Suspended);
        Assert.AreEqual(RefreshStatus.Stale, coordinator.Read(Vehicle)?.Status);
        Assert.AreEqual(RefreshStatus.Cancelled,
            (await coordinator.RefreshAsync(Vehicle, _ => Task.FromResult(Snapshot(Now)))).Status);

        coordinator.Resume();
        Assert.IsFalse(coordinator.Suspended);
        Assert.AreEqual(RefreshStatus.Stale, coordinator.Read(Vehicle)?.Status);
    }

    [TestMethod]
    public async Task AFailedRefreshKeepsTheLastReadingButMarksItStale()
    {
        var coordinator = Coordinator(out _);
        coordinator.Select("volvo", "account-1", "VIN-1");
        await coordinator.RefreshAsync(Vehicle, _ => Task.FromResult(Snapshot(Now)));
        var failed = await coordinator.RefreshAsync(Vehicle,
            _ => Task.FromException<ReadingSnapshot>(new IOException("offline")));
        Assert.AreEqual(RefreshStatus.Stale, failed.Status);
        Assert.AreEqual(70d, failed.Snapshot?.Values["battery"]);
    }

    [TestMethod]
    public async Task AProviderMarkedUnavailableCannotReplaceItsLastUsableReading()
    {
        var coordinator = Coordinator(out _);
        coordinator.Select("volvo", "account-1", "VIN-1");
        await coordinator.RefreshAsync(Vehicle, _ => Task.FromResult(Snapshot(Now)));
        var outage = Snapshot(Now.AddMinutes(1), 0) with { Acquisition = ReadingAcquisition.Unavailable };

        var result = await coordinator.RefreshAsync(Vehicle, _ => Task.FromResult(outage));

        Assert.AreEqual(RefreshStatus.Stale, result.Status);
        Assert.AreEqual(Now, result.FetchedAt);
        Assert.AreEqual(70d, result.Snapshot?.Values["battery"]);
    }

    [TestMethod]
    public async Task PrivacyInvalidationRemovesOnlyCoordinatesInOneScope()
    {
        var coordinator = Coordinator(out _);
        coordinator.Select("volvo", "account-1", "VIN-1");
        var other = new TripHistoryScope("polestar", "account-1", "VIN-1");
        var values = new Dictionary<string, double?>
        {
            ["battery"] = 70,
            ["latitude"] = 57.7,
            ["longitude"] = 11.9
        };
        await coordinator.RefreshAsync(Vehicle, _ => Task.FromResult(new ReadingSnapshot(Now, values, [])));
        coordinator.Select("polestar", "account-1", "VIN-1");
        await coordinator.RefreshAsync(other, _ => Task.FromResult(new ReadingSnapshot(Now, values, [])));
        coordinator.Select("volvo", "account-1", "VIN-1");

        coordinator.InvalidatePrivacy(Vehicle);
        Assert.IsFalse(coordinator.Read(Vehicle)?.Snapshot?.Values.ContainsKey("latitude") == true);
        Assert.AreEqual(70d, coordinator.Read(Vehicle)?.Snapshot?.Values["battery"]);
        Assert.AreEqual(RefreshStatus.Partial, coordinator.Read(Vehicle)?.Status);
        Assert.IsTrue(coordinator.Read(other)?.Snapshot?.Values.ContainsKey("latitude") == true);
    }

    [TestMethod]
    public async Task PrivacyInvalidationRejectsAnInFlightResponseEvenBeforeThereIsACache()
    {
        var coordinator = Coordinator(out _);
        coordinator.Select("volvo", "account-1", "VIN-1");
        var response = new TaskCompletionSource<ReadingSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = coordinator.RefreshAsync(Vehicle, _ => response.Task);

        coordinator.InvalidatePrivacy(Vehicle);
        response.SetResult(new ReadingSnapshot(Now,
            new Dictionary<string, double?> { ["latitude"] = 57.7 }, []));

        Assert.AreEqual(RefreshStatus.Cancelled, (await pending).Status);
        Assert.IsNull(coordinator.Read(Vehicle));
    }

    [TestMethod]
    public async Task ScopesSharingAVinStayIsolated()
    {
        var coordinator = Coordinator(out _);
        coordinator.Select("volvo", "account-1", "VIN-1");
        var other = new TripHistoryScope("volvo", "account-2", "VIN-1");
        await coordinator.RefreshAsync(Vehicle, _ => Task.FromResult(Snapshot(Now)));
        Assert.IsNull(coordinator.Read(other));
        Assert.AreEqual(1, coordinator.CachedScopeCount);
        coordinator.Select("volvo", "account-2", "VIN-1");
        await coordinator.RefreshAsync(other, _ => Task.FromResult(Snapshot(Now, 90)));
        Assert.AreEqual(2, coordinator.CachedScopeCount);
        Assert.AreEqual(70d, coordinator.Read(Vehicle)?.Snapshot?.Values["battery"]);
        Assert.AreEqual(90d, coordinator.Read(other)?.Snapshot?.Values["battery"]);
    }

    private VehicleRefreshCoordinator Coordinator(out Func<DateTimeOffset> clock)
    {
        clock = () => now;
        return new VehicleRefreshCoordinator(clock, TimeSpan.FromMinutes(15));
    }

    private static ReadingSnapshot Snapshot(DateTimeOffset at, double battery = 70) =>
        new(at, new Dictionary<string, double?> { ["battery"] = battery }, []);
}
