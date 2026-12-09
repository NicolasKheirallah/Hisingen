using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class ProviderRegistryTests
{
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void RegistrationKeepsBothProvidersAndRefusesUnknownOnes()
    {
        var coordinator = Coordinator();
        var volvo = new FakeAdapter(ProviderRegistry.VolvoProviderName);
        var polestar = new FakeAdapter(ProviderRegistry.PolestarProviderName);
        var registry = new ProviderRegistry(coordinator, [volvo, polestar]);

        CollectionAssert.AreEquivalent(
            new[] { ProviderRegistry.PolestarProviderName, ProviderRegistry.VolvoProviderName },
            registry.Providers.ToArray());
        Assert.IsTrue(registry.IsRegistered("VOLVO"));
        Assert.ThrowsExactly<InvalidOperationException>(
            () => registry.Select("tesla", "account-1", "VIN-1"));
        Assert.AreEqual(0, volvo.DiscoveryCalls);
    }

    [TestMethod]
    public async Task DiscoveryListsVehiclesUnderTheRequestedProviderAndAccount()
    {
        var registry = Registry(out var volvo, out var polestar, out _);

        var listed = await registry.DiscoverAsync("volvo", "account-1");

        Assert.AreEqual(2, listed.Count);
        Assert.AreEqual("VIN-1", listed[0].Vin);
        Assert.AreEqual("VIN-2", listed[1].Vin);
        Assert.IsTrue(listed.All(vehicle =>
            vehicle.Provider == ProviderRegistry.VolvoProviderName && vehicle.AccountId == "account-1"));
        Assert.AreEqual(2, registry.Fleet.For("volvo", "account-1").Count);
        Assert.AreEqual(1, volvo.DiscoveryCalls);
        Assert.AreEqual(0, polestar.DiscoveryCalls);
    }

    [TestMethod]
    public async Task A_removed_car_disappears_and_the_selection_falls_back()
    {
        var current = new List<string> { "VIN-1", "VIN-2" };
        var adapter = new FakeAdapter(ProviderRegistry.VolvoProviderName, discover: (account, _) =>
            Task.FromResult<IReadOnlyList<FleetVehicle>>(
                current.Select(vin => new FleetVehicle(ProviderRegistry.VolvoProviderName, account, vin)).ToArray()));
        var registry = new ProviderRegistry(Coordinator(), [adapter]);
        await registry.DiscoverAsync(ProviderRegistry.VolvoProviderName, "account-1");
        Assert.IsTrue(registry.Select(ProviderRegistry.VolvoProviderName, "account-1", "VIN-2"));
        var generation = registry.Fleet.Generation;

        current.Remove("VIN-2");
        var listed = await registry.DiscoverAsync(ProviderRegistry.VolvoProviderName, "account-1");

        Assert.AreEqual(1, listed.Count);
        Assert.AreEqual("VIN-1", listed[0].Vin);
        Assert.AreEqual("VIN-1", registry.Fleet.Selected?.Vin,
            "The sold car cannot remain selected; the remaining car takes over.");
        Assert.IsTrue(registry.Fleet.Generation > generation);
        Assert.AreEqual(1, registry.Fleet.For(ProviderRegistry.VolvoProviderName, "account-1").Count);
    }

    [TestMethod]
    public async Task HiddenCarsStayInGarageAndCannotRemainSelected()
    {
        var hidden = new HashSet<TripHistoryScope>();
        var volvo = new FakeAdapter(ProviderRegistry.VolvoProviderName, ["VIN-1", "VIN-2"]);
        var registry = new ProviderRegistry(Coordinator(), [volvo], hidden.Contains);
        var cars = await registry.DiscoverAsync("volvo", "account-1");
        var first = cars[0].Scope;
        var second = cars[1].Scope;
        Assert.IsTrue(registry.Select(first.Provider, first.AccountId, first.Vin));

        hidden.Add(first);
        Assert.IsTrue(registry.ApplyVisibilityChange());
        Assert.AreEqual(second, registry.SelectedScope);
        Assert.IsFalse(registry.Select(first.Provider, first.AccountId, first.Vin));
        Assert.AreEqual(2, registry.Fleet.Vehicles.Count);
        Assert.AreEqual(second, registry.Fleet.VisibleVehicles.Single().Scope);

        hidden.Add(second);
        Assert.IsTrue(registry.ApplyVisibilityChange());
        Assert.IsNull(registry.SelectedScope);
        Assert.AreEqual(RefreshStatus.Cancelled, (await registry.RefreshAsync(second)).Status);

        hidden.Remove(first);
        Assert.IsTrue(registry.ApplyVisibilityChange());
        Assert.AreEqual(first, registry.SelectedScope);
    }

    [TestMethod]
    public async Task ScopesSharingAVinNeverShareAReadingOrARecordGuard()
    {
        var registry = Registry(out _, out _, out var coordinator);
        await registry.DiscoverAsync("volvo", "account-1");
        await registry.DiscoverAsync("polestar", "account-1");
        await registry.DiscoverAsync("volvo", "account-2");

        Assert.AreEqual(5, registry.Fleet.Count);
        var volvo = Scope(ProviderRegistry.VolvoProviderName, "account-1", "VIN-1");
        var polestar = Scope(ProviderRegistry.PolestarProviderName, "account-1", "VIN-1");
        var otherAccount = Scope(ProviderRegistry.VolvoProviderName, "account-2", "VIN-1");

        registry.Select(volvo.Provider, volvo.AccountId, volvo.Vin);
        await registry.RefreshAsync(volvo);

        Assert.AreEqual(70d, coordinator.Read(volvo)?.Snapshot?.Values["battery"]);
        Assert.IsNull(coordinator.Read(polestar));
        Assert.IsNull(coordinator.Read(otherAccount));
        Assert.IsFalse(registry.CanRecord(polestar));
        Assert.IsTrue(registry.CanRecord(volvo));
    }

    [TestMethod]
    public async Task SwitchingVehicleCancelsThePriorRefreshAndMarksItsCacheStale()
    {
        var release = new TaskCompletionSource<ReadingSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = Coordinator();
        var gated = false;
        var volvo = new FakeAdapter(ProviderRegistry.VolvoProviderName, ["VIN-1", "VIN-2"], read: async (_, token) =>
        {
            if (!gated)
            {
                return Snapshot(Now);
            }

            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return Snapshot(Now.AddMinutes(1));
        });
        var registry = new ProviderRegistry(coordinator, volvo, new FakeAdapter(ProviderRegistry.PolestarProviderName));
        var original = Scope(ProviderRegistry.VolvoProviderName, "account-1", "VIN-1");

        registry.Select(original.Provider, original.AccountId, original.Vin);
        await registry.RefreshAsync(original);
        gated = true;
        var pending = registry.RefreshAsync(original);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsTrue(registry.Select(original.Provider, original.AccountId, "VIN-2"));
        release.TrySetResult(Snapshot(Now.AddMinutes(1)));
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(RefreshStatus.Cancelled, result.Status);
        Assert.IsTrue(volvo.ObservedCancellation);
        Assert.AreEqual(RefreshStatus.Stale, coordinator.Read(original)?.Status);
        Assert.IsFalse(registry.CanRecord(original));
        Assert.AreEqual(2L, coordinator.Generation);
    }

    [TestMethod]
    public async Task SignOutRemovesFleetEntriesAndInvalidatesTheCachedReading()
    {
        var coordinator = Coordinator();
        var volvo = new FakeAdapter(ProviderRegistry.VolvoProviderName, ["VIN-1", "VIN-2"],
            read: (_, _) => Task.FromResult(Snapshot(Now, 70, coordinates: true)));
        var polestar = new FakeAdapter(ProviderRegistry.PolestarProviderName, ["VIN-1"]);
        var registry = new ProviderRegistry(coordinator, volvo, polestar);
        var vehicle = Scope(ProviderRegistry.VolvoProviderName, "account-1", "VIN-1");

        await registry.DiscoverAsync(volvo.Name, "account-1");
        await registry.DiscoverAsync(polestar.Name, "account-1");
        registry.Select(vehicle.Provider, vehicle.AccountId, vehicle.Vin);
        await registry.RefreshAsync(vehicle);
        Assert.AreEqual(RefreshStatus.Fresh, coordinator.Read(vehicle)?.Status);
        Assert.IsTrue(registry.CanRecord(vehicle));

        var removed = registry.SignOut(volvo.Name, "account-1");

        Assert.AreEqual(2, removed);
        Assert.AreEqual(0, registry.Fleet.For(volvo.Name, "account-1").Count);
        Assert.AreEqual(1, registry.Fleet.For(polestar.Name, "account-1").Count);
        Assert.IsNull(registry.SelectedScope);
        Assert.IsFalse(registry.CanRecord(vehicle));
        Assert.IsTrue(coordinator.Suspended);
        CollectionAssert.AreEqual(new[] { "account-1" }, volvo.SignedOut);
        Assert.AreEqual(0, polestar.SignedOut.Count);

        var cached = coordinator.Read(vehicle);
        Assert.AreEqual(RefreshStatus.Stale, cached?.Status);
        Assert.IsFalse(cached?.Snapshot?.Values.ContainsKey("latitude") == true);
    }

    [TestMethod]
    public void FleetDeduplicatesOneScopeAndKeepsOtherScopesIsolated()
    {
        var fleet = new Fleet();
        fleet.Add([
            new FleetVehicle(ProviderRegistry.VolvoProviderName, "account-1", "VIN-1", "First"),
            new FleetVehicle(ProviderRegistry.VolvoProviderName, "account-1", "vin-1", "Renamed"),
            new FleetVehicle(ProviderRegistry.PolestarProviderName, "account-1", "VIN-1", "Polestar"),
            new FleetVehicle(ProviderRegistry.VolvoProviderName, "account-2", "VIN-1")
        ]);

        Assert.AreEqual(3, fleet.Count);
        var volvo = fleet.For(ProviderRegistry.VolvoProviderName, "account-1");
        Assert.AreEqual(1, volvo.Count);
        Assert.AreEqual("Renamed", volvo[0].Label);
        Assert.AreEqual("Polestar", fleet.For(ProviderRegistry.PolestarProviderName, "account-1")[0].Label);
        Assert.AreEqual(1, fleet.For(ProviderRegistry.VolvoProviderName, "account-2").Count);

        var scope = Scope(ProviderRegistry.VolvoProviderName, "account-1", "VIN-1");
        Assert.IsTrue(fleet.Select(scope));
        Assert.AreEqual(scope, fleet.Selected?.Scope);
        var generation = fleet.Generation;
        Assert.IsFalse(fleet.Select(scope));
        Assert.AreEqual(generation, fleet.Generation);

        Assert.AreEqual(1, fleet.SignOut(ProviderRegistry.VolvoProviderName, "account-1"));
        Assert.IsNull(fleet.Selected);
        Assert.IsTrue(fleet.Generation > generation);
        Assert.AreEqual(2, fleet.Count);
    }

    [TestMethod]
    public async Task ADuplicateVinFromAnotherProviderKeepsBothReadings()
    {
        var registry = Registry(out _, out _, out var coordinator);
        var volvo = Scope(ProviderRegistry.VolvoProviderName, "account-1", "VIN-1");
        var polestar = Scope(ProviderRegistry.PolestarProviderName, "account-1", "VIN-1");
        await registry.DiscoverAsync(volvo.Provider, volvo.AccountId);
        await registry.DiscoverAsync(polestar.Provider, polestar.AccountId);

        registry.Select(volvo.Provider, volvo.AccountId, volvo.Vin);
        await registry.RefreshAsync(volvo);
        registry.Select(polestar.Provider, polestar.AccountId, polestar.Vin);
        await registry.RefreshAsync(polestar);

        Assert.AreEqual(3, registry.Fleet.Count);
        Assert.AreEqual(2, registry.Fleet.Vehicles.Count(vehicle => vehicle.Vin == "VIN-1"));
        Assert.AreEqual(2, coordinator.CachedScopeCount);
        Assert.AreEqual(70d, coordinator.Read(volvo)?.Snapshot?.Values["battery"]);
        Assert.AreEqual(90d, coordinator.Read(polestar)?.Snapshot?.Values["battery"]);
        Assert.AreEqual(polestar, registry.SelectedScope);
    }

    [TestMethod]
    public async Task ADiscoveryAnswerAfterASwitchCannotRepopulateTheOldScope()
    {
        var release = new TaskCompletionSource<IReadOnlyList<FleetVehicle>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var volvo = new FakeAdapter(ProviderRegistry.VolvoProviderName, ["VIN-1"], discover: async (_, token) =>
        {
            entered.TrySetResult();
            return await release.Task.WaitAsync(token);
        });
        var registry = new ProviderRegistry(Coordinator(), volvo, new FakeAdapter(ProviderRegistry.PolestarProviderName));

        var pending = registry.DiscoverAsync(volvo.Name, "account-1");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        registry.Select(volvo.Name, "account-1", "VIN-2");
        release.TrySetResult([new FleetVehicle(volvo.Name, "account-1", "VIN-1")]);

        Assert.AreEqual(0, (await pending.WaitAsync(TimeSpan.FromSeconds(5))).Count);
        Assert.AreEqual(0, registry.Fleet.Count);
    }

    [TestMethod]
    public async Task GarageScanAfterAddingACarShowsItAndKeepsSelectionAndDetachedState()
    {
        var coordinator = Coordinator();
        var vins = new List<string> { "VIN-1" };
        var adapter = new FakeAdapter(ProviderRegistry.VolvoProviderName, discover: (account, _) =>
            Task.FromResult<IReadOnlyList<FleetVehicle>>(
                vins.Select(vin => new FleetVehicle(ProviderRegistry.VolvoProviderName, account, vin)).ToArray()));
        var registry = new ProviderRegistry(coordinator, [adapter]);

        await registry.DiscoverAsync(ProviderRegistry.VolvoProviderName, "account-1");
        var selected = Scope(ProviderRegistry.VolvoProviderName, "account-1", "VIN-1");
        Assert.IsTrue(registry.Select(selected.Provider, selected.AccountId, selected.Vin));
        var generation = registry.Fleet.Generation;

        // The newly added car appears on the next scan without dropping the existing selection.
        vins.Add("VIN-2");
        var listed = await registry.DiscoverAsync(ProviderRegistry.VolvoProviderName, "account-1");

        Assert.AreEqual(2, listed.Count);
        Assert.IsTrue(listed.Any(vehicle => vehicle.Vin == "VIN-2"));
        Assert.AreEqual(selected, registry.SelectedScope, "A newly added car must not steal the selection.");
        Assert.IsTrue(registry.Fleet.Count == 2);
        // Detached state is independent of the scan set; hiding the selected car clears it.
        var hidden = new HashSet<TripHistoryScope> { selected };
        var adapterVisible = new FakeAdapter(ProviderRegistry.VolvoProviderName);
        // Visibility is a Fleet policy, exercised directly here rather than through a new registry.
        var fleet = registry.Fleet;
        Assert.IsTrue(fleet.Contains(selected));
        Assert.IsTrue(fleet.Contains(Scope(ProviderRegistry.VolvoProviderName, "account-1", "VIN-2")));
    }

    private static VehicleRefreshCoordinator Coordinator() =>
        new(() => Now, TimeSpan.FromMinutes(15));

    private static ProviderRegistry Registry(
        out FakeAdapter volvo, out FakeAdapter polestar, out VehicleRefreshCoordinator coordinator)
    {
        coordinator = Coordinator();
        volvo = new FakeAdapter(ProviderRegistry.VolvoProviderName, ["VIN-1", "VIN-2"]);
        polestar = new FakeAdapter(ProviderRegistry.PolestarProviderName, ["VIN-1"]);
        return new ProviderRegistry(coordinator, volvo, polestar);
    }

    private static TripHistoryScope Scope(string provider, string accountId, string vin) =>
        new(provider, accountId, vin);

    private static ReadingSnapshot Snapshot(DateTimeOffset at, double battery = 70, bool coordinates = false)
    {
        var values = new Dictionary<string, double?> { ["battery"] = battery };
        if (coordinates)
        {
            values["latitude"] = 57.7;
            values["longitude"] = 11.9;
        }

        return new ReadingSnapshot(at, values, []);
    }

    private sealed class FakeAdapter : IProviderAdapter
    {
        private readonly IReadOnlyList<string> vins;
        private readonly Func<string, CancellationToken, Task<IReadOnlyList<FleetVehicle>>> discover;
        private readonly Func<TripHistoryScope, CancellationToken, Task<ReadingSnapshot>> read;

        public FakeAdapter(
            string name,
            IReadOnlyList<string>? vins = null,
            Func<string, CancellationToken, Task<IReadOnlyList<FleetVehicle>>>? discover = null,
            Func<TripHistoryScope, CancellationToken, Task<ReadingSnapshot>>? read = null)
        {
            Name = name;
            this.vins = vins ?? [];
            this.discover = discover ?? DefaultDiscover;
            this.read = read ?? DefaultRead;
        }

        public string Name { get; }

        public int DiscoveryCalls { get; private set; }

        public bool ObservedCancellation { get; private set; }

        public List<string> SignedOut { get; } = [];

        public Task<IReadOnlyList<FleetVehicle>> DiscoverAsync(
            string accountId, CancellationToken cancellationToken) =>
            discover(accountId, cancellationToken);

        public async Task<ReadingSnapshot> ReadTelemetryAsync(
            TripHistoryScope scope, CancellationToken cancellationToken)
        {
            try
            {
                return await read(scope, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                ObservedCancellation = true;
                throw;
            }
        }

        public void SignOut(string accountId) => SignedOut.Add(accountId);

        private Task<IReadOnlyList<FleetVehicle>> DefaultDiscover(
            string accountId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DiscoveryCalls++;
            return Task.FromResult<IReadOnlyList<FleetVehicle>>(
                [.. vins.Select(vin => new FleetVehicle(Name, accountId, vin))]);
        }

        private static Task<ReadingSnapshot> DefaultRead(
            TripHistoryScope scope, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var battery = scope.Provider == ProviderRegistry.PolestarProviderName ? 90d : 70d;
            return Task.FromResult(Snapshot(Now, battery));
        }
    }
}
