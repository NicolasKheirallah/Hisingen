using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>Offline adapter checks: a provider is a real instance backed by a canned transport,
/// so nothing here opens a socket, reads a secret or invents a vehicle or reading.</summary>
[TestClass]
public sealed class ProviderAdapterTests
{
    private const string Account = "account-1";
    private const string VolvoVin = "YV1FIXTURE0000001";
    private const string VolvoVin2 = "YV1FIXTURE0000002";
    private const string PolestarVin = "YSMVSEDE6PL147228";
    private const string PolestarVin2 = "YSMTEST0000000001";

    private static readonly DateTimeOffset Now = new(2026, 8, 15, 10, 0, 0, TimeSpan.Zero);

    private static readonly string[] VolvoKeys =
    [
        VolvoProvider.BatteryChargeLevelKey,
        VolvoProvider.ElectricRangeKey,
        VolvoProvider.ChargingPowerKey,
        VolvoProvider.ChargingCurrentLimitKey,
        VolvoProvider.TargetChargeLevelKey,
        VolvoProvider.EstimatedChargingTimeKey,
        VolvoProvider.OdometerKey,
        VolvoProvider.FuelLevelKey,
        VolvoProvider.SpeedKey
    ];

    private static readonly string[] PolestarKeys =
    [
        VolvoProvider.BatteryChargeLevelKey, VolvoProvider.ElectricRangeKey, VolvoProvider.OdometerKey,
        VolvoProvider.ChargingPowerKey, VolvoProvider.TargetChargeLevelKey
    ];

    [TestMethod]
    public async Task VolvoWithoutASessionDiscoversNothingAndEveryReadingIsMissing()
    {
        var adapter = new VolvoProviderAdapter(null);
        Assert.AreEqual(ProviderRegistry.VolvoProviderName, adapter.Name);

        var vehicles = await adapter.DiscoverAsync(Account, CancellationToken.None);
        Assert.AreEqual(0, vehicles.Count);

        var snapshot = await adapter.ReadTelemetryAsync(VolvoScope(), CancellationToken.None);
        Assert.AreEqual(0, snapshot.Values.Count);
        CollectionAssert.AreEquivalent(VolvoKeys, snapshot.Missing.ToArray());
        // A sessionless snapshot is stamped, not fabricated: its time lies within the test run.
        var elapsed = DateTimeOffset.UtcNow - snapshot.FetchedAt;
        Assert.IsTrue(elapsed >= TimeSpan.Zero && elapsed < TimeSpan.FromMinutes(1));

        // No session means sign-out is a no-op, not a throw.
        adapter.SignOut(Account);
    }

    [TestMethod]
    public async Task PolestarWithoutASessionDiscoversNothingAndEveryReadingIsMissing()
    {
        var adapter = new PolestarProviderAdapter(null);
        Assert.AreEqual(ProviderRegistry.PolestarProviderName, adapter.Name);

        Assert.AreEqual(0, (await adapter.DiscoverAsync(Account, CancellationToken.None)).Count);

        var snapshot = await adapter.ReadTelemetryAsync(PolestarScope(), CancellationToken.None);
        Assert.AreEqual(0, snapshot.Values.Count);
        CollectionAssert.AreEquivalent(PolestarKeys, snapshot.Missing.ToArray());

        adapter.SignOut(Account);
    }

    [TestMethod]
    public async Task VolvoMapsOnlyReportedVinsAndReturnsTheProvidersTelemetry()
    {
        var store = new InMemoryCredentialStore();
        var transport = new VolvoFakeTransport();
        var provider = new VolvoProvider(
            transport, store, AdoptedTokens(), () => Now, fixtureMode: true);
        var adapter = new VolvoProviderAdapter(provider);

        var vehicles = await adapter.DiscoverAsync(Account, CancellationToken.None);

        CollectionAssert.Contains(transport.Paths, VolvoProvider.VehiclesPath);
        Assert.AreEqual(2, vehicles.Count);
        CollectionAssert.AreEqual(new[] { VolvoVin, VolvoVin2 }, vehicles.Select(v => v.Vin).ToArray());
        Assert.IsTrue(vehicles.All(v =>
            v.Provider == ProviderRegistry.VolvoProviderName && v.AccountId == Account));
        Assert.AreEqual("EX30", vehicles[0].Label);
        Assert.IsNull(vehicles[1].Label);

        var snapshot = await adapter.ReadTelemetryAsync(VolvoScope(), CancellationToken.None);
        Assert.AreEqual<double?>(68d, snapshot.Values[VolvoProvider.BatteryChargeLevelKey]);
        Assert.AreEqual<double?>(210d, snapshot.Values[VolvoProvider.ElectricRangeKey]);
        Assert.AreEqual<double?>(42_317d, snapshot.Values[VolvoProvider.OdometerKey]);
        CollectionAssert.DoesNotContain(snapshot.Missing.ToArray(), VolvoProvider.BatteryChargeLevelKey);
        CollectionAssert.Contains(snapshot.Missing.ToArray(), VolvoProvider.ChargingPowerKey);
        Assert.IsTrue(snapshot.Values.Values.All(value => value is null || value > 0));

        var slot = new CredentialScope(ProviderRegistry.VolvoProviderName, Account, CredentialGrant.Read);
        store.Write(slot, "fixture-only-not-a-real-secret");
        adapter.SignOut(Account);
        Assert.IsNull(store.Read(slot));
    }

    [TestMethod]
    public async Task VolvoReadWithNoAnswerPublishesNoValuesAndNoFabricatedZero()
    {
        var provider = new VolvoProvider(
            new VolvoFakeTransport(failing: true), new InMemoryCredentialStore(),
            AdoptedTokens(), () => Now, fixtureMode: true);
        var adapter = new VolvoProviderAdapter(provider);

        var snapshot = await adapter.ReadTelemetryAsync(VolvoScope(), CancellationToken.None);

        Assert.AreEqual(0, snapshot.Values.Count(value => value.Value is not null));
        CollectionAssert.AreEquivalent(VolvoKeys, snapshot.Missing.ToArray());
    }

    [TestMethod]
    public async Task PolestarDiscoversAnAccountsCarsWithoutASavedVin()
    {
        var provider = new PolestarProvider(
            new PolestarFakeTransport(), new InMemoryCredentialStore(), AdoptedTokens(),
            () => Now, PolestarMode.Consumer);
        var adapter = new PolestarProviderAdapter(provider);

        var vehicles = await adapter.DiscoverAsync(Account, CancellationToken.None);

        Assert.AreEqual(2, vehicles.Count);
        CollectionAssert.AreEqual(new[] { PolestarVin, PolestarVin2 }, vehicles.Select(v => v.Vin).ToArray());
        Assert.IsTrue(vehicles.All(v =>
            v.Provider == ProviderRegistry.PolestarProviderName && v.AccountId == Account));
        Assert.AreEqual("Polestar 2 Consumer", vehicles[0].Label);
        Assert.AreEqual("Polestar 3 Consumer", vehicles[1].Label);
    }

    [TestMethod]
    public async Task PolestarReturnsTheProvidersSnapshotAndKeepsItsProvenance()
    {
        var store = new InMemoryCredentialStore();
        var provider = new PolestarProvider(
            new PolestarFakeTransport(), store, AdoptedTokens(), () => Now, PolestarMode.DataPortal);
        var adapter = new PolestarProviderAdapter(provider);
        var scope = PolestarScope();

        var detailed = await provider.ReadTelemetryAsync(scope, CancellationToken.None);
        var snapshot = await adapter.ReadTelemetryAsync(scope, CancellationToken.None);

        Assert.AreEqual(ReadingProvenance.Observed, detailed.Provenance["battery"]);
        Assert.AreEqual(detailed.FetchedAt, snapshot.FetchedAt);
        Assert.AreEqual(detailed.Missing.Count, snapshot.Missing.Count);
        // The pages read one set of names for both providers.
        Assert.AreEqual<double?>(78.5d, snapshot.Values[VolvoProvider.BatteryChargeLevelKey]);
        Assert.AreEqual<double?>(42_150.8d, snapshot.Values[VolvoProvider.OdometerKey]);
        Assert.IsTrue(snapshot.Values.Values.Any(value => value is not null));

        var slot = new CredentialScope(ProviderRegistry.PolestarProviderName, Account, CredentialGrant.Read);
        store.Write(slot, "fixture-only-not-a-real-secret");
        adapter.SignOut(Account);
        Assert.IsNull(store.Read(slot));
    }

    [TestMethod]
    public async Task PolestarQuotaExhaustedReadPublishesNoValues()
    {
        var provider = new PolestarProvider(
            new PolestarFakeTransport(quotaExhausted: true), new InMemoryCredentialStore(),
            AdoptedTokens(), () => Now, PolestarMode.DataPortal);
        var adapter = new PolestarProviderAdapter(provider);

        var snapshot = await adapter.ReadTelemetryAsync(PolestarScope(), CancellationToken.None);

        Assert.AreEqual(0, snapshot.Values.Count(value => value.Value is not null));
        CollectionAssert.AreEquivalent(PolestarKeys, snapshot.Missing.ToArray());
    }

    private static TripHistoryScope VolvoScope() =>
        new(ProviderRegistry.VolvoProviderName, Account, VolvoVin);

    private static TripHistoryScope PolestarScope() =>
        new(ProviderRegistry.PolestarProviderName, Account, PolestarVin);

    private static TokenLifecycle AdoptedTokens()
    {
        var tokens = new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero));
        tokens.Adopt(new TokenLifecycle.Grant("fixture-access-token", null, 3600), Now);
        return tokens;
    }

    private const string VehicleListJson = """
        {"data":[{"vin":"YV1FIXTURE0000001"},{"vin":"YV1FIXTURE0000002"},{"vin":null}]}
        """;

    private const string BevDetailsJson = """
        {"data":{"vin":"YV1FIXTURE0000001","descriptions":{"model":"EX30"},
                 "capabilities":{"batteryChargeLevel":{"isSupported":true}}}}
        """;

    private const string PhevDetailsJson = """
        {"data":{"vin":"YV1FIXTURE0000002","modelYear":2023}}
        """;

    private const string EnergyJson = """
        {"data":{"batteryChargeLevel":{"value":68,"unit":"percentage","status":"OK"},
                 "electricRange":{"value":210,"unit":"km","status":"OK"}}}
        """;

    private const string StatusJson = """
        {"data":{"odometer":{"value":42317,"unit":"km","status":"OK"}}}
        """;

    private const string ConsumerCarsJson = """
        {"data":{"getConsumerCarsV2":[
          {"vin":"YSMVSEDE6PL147228","modelName":"Polestar 2 Consumer"},
          {"vin":"YSMTEST0000000001","modelName":"Polestar 3 Consumer"}
        ]}}
        """;

    private const string PortalBatteryJson = """
        {"data":{"vin":"YSMVSEDE6PL147228","batteryChargeLevelPercentage":78.5,
                 "estimatedDistanceToEmptyKm":340,"chargingPowerWatts":48500}}
        """;

    private const string PortalOdometerJson = """
        {"data":{"vin":"YSMVSEDE6PL147228","odometerMeters":42150800}}
        """;

    private sealed class VolvoFakeTransport(bool failing = false) : IVolvoTransport
    {
        public List<string> Paths { get; } = [];

        public Task<VolvoHttpResponse> SendAsync(
            string path, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Paths.Add(path);
            if (failing)
            {
                return Task.FromResult(new VolvoHttpResponse(404, null));
            }

            var response = path switch
            {
                VolvoProvider.VehiclesPath => new VolvoHttpResponse(200, VehicleListJson),
                "/vehicles/YV1FIXTURE0000001" => new VolvoHttpResponse(200, BevDetailsJson),
                "/vehicles/YV1FIXTURE0000002" => new VolvoHttpResponse(200, PhevDetailsJson),
                VolvoProvider.EnergyPath => new VolvoHttpResponse(200, EnergyJson),
                VolvoProvider.StatusPath => new VolvoHttpResponse(200, StatusJson),
                _ => new VolvoHttpResponse(404, null)
            };
            return Task.FromResult(response);
        }
    }

    private sealed class PolestarFakeTransport(bool quotaExhausted = false) : IPolestarTransport
    {
        public Task<PolestarHttpResponse> SendAsync(
            Uri uri, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (quotaExhausted)
            {
                return Task.FromResult(PolestarHttpResponse.Json(429, """{"error":"quota"}"""));
            }

            var path = uri.AbsolutePath;
            if (path.Contains("mystar-v2", StringComparison.Ordinal))
            {
                return Task.FromResult(PolestarHttpResponse.Json(200,
                    body?.Contains("getConsumerCarsV2", StringComparison.Ordinal) == true
                        ? ConsumerCarsJson
                        : "{}"));
            }

            if (path.EndsWith("/telemetry/battery", StringComparison.Ordinal))
            {
                return Task.FromResult(PolestarHttpResponse.Json(200, PortalBatteryJson));
            }

            if (path.EndsWith("/telemetry/odometer", StringComparison.Ordinal))
            {
                return Task.FromResult(PolestarHttpResponse.Json(200, PortalOdometerJson));
            }

            throw new InvalidOperationException("Unmapped URI; live calls are disabled.");
        }
    }
}
