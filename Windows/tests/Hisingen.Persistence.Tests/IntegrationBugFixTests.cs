using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class IntegrationBugFixTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

    private string root = null!;

    [TestInitialize]
    public void SetUp()
    {
        root = Path.Combine(Path.GetTempPath(), $"hisingen-integration-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
    }

    [TestCleanup]
    public void CleanUp()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // BUG-18: the powertrain the provider reported must reach the refresh result the Now surface reads,
    // instead of being replaced by Unknown.
    [TestMethod]
    public async Task SelectedVehiclePowertrainReachesSessionRefreshResult()
    {
        var adapter = new PowertrainAdapter(ProviderRegistry.VolvoProviderName, VehiclePowertrain.PlugInHybrid);
        var host = NewHost(adapter);

        var listed = await host.DiscoverAsync(adapter.Name, "account-1");
        Assert.HasCount(1, listed);
        Assert.AreEqual(VehiclePowertrain.PlugInHybrid, listed[0].Powertrain);
        Assert.IsTrue(host.Select(adapter.Name, "account-1", "VIN-1"));

        var result = await host.RefreshSelectedAsync();

        Assert.IsTrue(result.Selected);
        Assert.AreEqual(VehiclePowertrain.PlugInHybrid, result.Powertrain);
    }

    [TestMethod]
    public async Task UnreportedPowertrainStaysUnknownInRefreshResult()
    {
        var adapter = new PowertrainAdapter(ProviderRegistry.PolestarProviderName, VehiclePowertrain.Unknown);
        var host = NewHost(adapter);

        _ = await host.DiscoverAsync(adapter.Name, "account-1");
        Assert.IsTrue(host.Select(adapter.Name, "account-1", "VIN-1"));

        var result = await host.RefreshSelectedAsync();

        Assert.IsTrue(result.Selected);
        Assert.AreEqual(VehiclePowertrain.Unknown, result.Powertrain);
    }

    [TestMethod]
    public async Task NoSelectionReportsUnknownPowertrain()
    {
        var host = NewHost(new PowertrainAdapter(ProviderRegistry.VolvoProviderName, VehiclePowertrain.BatteryElectric));

        var result = await host.RefreshSelectedAsync();

        Assert.IsFalse(result.Selected);
        Assert.AreEqual(VehiclePowertrain.Unknown, result.Powertrain);
    }

    private VehicleSessionHost NewHost(PowertrainAdapter adapter)
    {
        var trips = new TripHistoryStore(Path.Combine(root, "trips.sqlite3"));
        var history = new VehicleHistoryStore(Path.Combine(root, "history.sqlite3"));
        var preferences = new PreferencesStore(Path.Combine(root, "preferences.sqlite3"));
        var receipts = new CommandReceiptStore(Path.Combine(root, "receipts.sqlite3"), () => Epoch);
        var registry = new ProviderRegistry(
            new VehicleRefreshCoordinator(() => Epoch),
            adapter,
            new PowertrainAdapter(ProviderRegistry.PolestarProviderName, VehiclePowertrain.Unknown));
        var recorder = new TelemetryRecorder(trips, history, preferences, now: () => Epoch);
        return new VehicleSessionHost(
            registry, recorder, history, trips, preferences,
            new HistoryRetentionPolicy(), receipts, () => Epoch);
    }

    /// <summary>A provider double that lists one car with a fixed powertrain and answers a fresh read.</summary>
    private sealed class PowertrainAdapter : IProviderAdapter
    {
        private readonly VehiclePowertrain powertrain;

        public PowertrainAdapter(string name, VehiclePowertrain powertrain)
        {
            Name = name;
            this.powertrain = powertrain;
        }

        public string Name { get; }

        public Task<IReadOnlyList<FleetVehicle>> DiscoverAsync(
            string accountId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<FleetVehicle> listed =
                [new FleetVehicle(Name, accountId, "VIN-1", "Model", powertrain)];
            return Task.FromResult(listed);
        }

        public Task<ReadingSnapshot> ReadTelemetryAsync(
            TripHistoryScope scope, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new ReadingSnapshot(
                Epoch,
                new Dictionary<string, double?>(StringComparer.Ordinal)
                {
                    ["odometerKm"] = 1_000,
                    ["batteryChargeLevelPercent"] = 70
                },
                []));
        }

        public void SignOut(string accountId)
        {
        }
    }
}
