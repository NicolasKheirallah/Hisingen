using System.Net;
using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>Regression tests for the provider audit rows BUG-10 and BUG-25.</summary>
[TestClass]
public sealed class ProvBugFixTests
{
    private const string Token = "fixture-token-do-not-echo";

    // BUG-10: a plain http base outside loopback would send the bearer token unencrypted.

    [TestMethod]
    public void HomeAssistantRefusesPlainHttpForNonLoopbackHosts()
    {
        var error = Assert.ThrowsExactly<HomeAssistantException>(() =>
            new HomeAssistantHttpTransport(new Uri("http://ha.lan.example.invalid:8123/"), Token));

        Assert.AreEqual(HomeAssistantFailure.Rejected, error.Error.Kind);
        StringAssert.Contains(error.Message, "https");
        Assert.IsFalse(error.Message.Contains(Token, StringComparison.Ordinal));
    }

    [TestMethod]
    public void HomeAssistantRefusesPlainHttpSocketDerivationForNonLoopbackHosts()
    {
        Assert.ThrowsExactly<HomeAssistantException>(() =>
            HomeAssistantHttpTransport.WebSocketUri(new Uri("http://192.168.1.20:8123/")));
    }

    [TestMethod]
    public void HomeAssistantStillAllowsPlainHttpOnLoopback()
    {
        using var named = new HomeAssistantHttpTransport(new Uri("http://localhost:8123/"), Token);
        using var ipv4 = new HomeAssistantHttpTransport(new Uri("http://127.0.0.1:8123/"), Token);
        using var ipv6 = new HomeAssistantHttpTransport(new Uri("http://[::1]:8123/"), Token);

        Assert.AreEqual("ws", HomeAssistantHttpTransport.WebSocketUri(new Uri("http://127.0.0.1:8123/")).Scheme);
        Assert.AreEqual("ws", HomeAssistantHttpTransport.WebSocketUri(new Uri("http://[::1]:8123/")).Scheme);
    }

    [TestMethod]
    public void HomeAssistantStillAllowsHttpsForRemoteHosts()
    {
        using var transport = new HomeAssistantHttpTransport(new Uri("https://ha.lan.example.invalid:8123/"), Token);
        Assert.AreEqual("wss", HomeAssistantHttpTransport.WebSocketUri(
            new Uri("https://ha.lan.example.invalid:8123/")).Scheme);
    }

    // BUG-25: discovery must not turn an auth or transport failure into an empty garage.

    [TestMethod]
    public async Task VolvoDiscoveryThrowsTypedFailureForAuthAndServerErrors()
    {
        foreach (var status in new[] { 401, 403, 429, 500, 503 })
        {
            var provider = NewVolvoProvider(new ScriptedVolvoTransport(
                new VolvoHttpResponse(status, "{\"error\":\"nope\"}")));

            var error = await Assert.ThrowsExactlyAsync<VolvoDiscoveryException>(
                async () => await provider.DiscoverAsync(new VolvoRequestScope("account-1")));
            Assert.AreEqual(status, error.StatusCode, $"status {status}");
        }
    }

    [TestMethod]
    public async Task VolvoDiscoveryThrowsTypedFailureWhenTheNetworkFails()
    {
        var provider = NewVolvoProvider(new ScriptedVolvoTransport(
            null, new HttpRequestException("unreachable")));

        var error = await Assert.ThrowsExactlyAsync<VolvoDiscoveryException>(
            async () => await provider.DiscoverAsync(new VolvoRequestScope("account-1")));
        Assert.AreEqual(0, error.StatusCode);
    }

    [TestMethod]
    public async Task VolvoDiscoveryThrowsTypedFailureForUnreadableSuccessBody()
    {
        var provider = NewVolvoProvider(new ScriptedVolvoTransport(
            new VolvoHttpResponse(200, "not json")));

        await Assert.ThrowsExactlyAsync<VolvoDiscoveryException>(
            async () => await provider.DiscoverAsync(new VolvoRequestScope("account-1")));
    }

    [TestMethod]
    public async Task VolvoDiscoveryStillReturnsAnEmptyGarageOnSuccess()
    {
        var provider = NewVolvoProvider(new ScriptedVolvoTransport(
            new VolvoHttpResponse(200, "{\"data\":[]}")));

        var vehicles = await provider.DiscoverAsync(new VolvoRequestScope("account-1"));
        Assert.AreEqual(0, vehicles.Count);
    }

    // BUG-18 remainder: discovered drivetrains must reach the domain powertrain, not Unknown.

    [TestMethod]
    public void VolvoDrivetrainKindsMapToDomainPowertrain()
    {
        Assert.AreEqual(VehiclePowertrain.BatteryElectric, PowertrainOf(VolvoDrivetrainKind.Bev));
        Assert.AreEqual(VehiclePowertrain.PlugInHybrid, PowertrainOf(VolvoDrivetrainKind.Phev));
        Assert.AreEqual(VehiclePowertrain.MildHybrid, PowertrainOf(VolvoDrivetrainKind.MildHybrid));
        Assert.AreEqual(VehiclePowertrain.Combustion, PowertrainOf(VolvoDrivetrainKind.Ice));
        Assert.AreEqual(VehiclePowertrain.Unknown, PowertrainOf(VolvoDrivetrainKind.Unknown));
    }

    [TestMethod]
    public async Task VolvoDiscoveryCarriesTheReportedPowertrainToTheVehicle()
    {
        var transport = new PathVolvoTransport(new Dictionary<string, VolvoHttpResponse>
        {
            ["/vehicles"] = new(200, "{\"data\":[{\"vin\":\"YV1BEV0000000001\"}]}"),
            ["/vehicles/YV1BEV0000000001"] = new(200,
                "{\"data\":{\"vin\":\"YV1BEV0000000001\",\"fuelType\":\"ELECTRIC\"}}")
        });
        var provider = NewVolvoProvider(transport);

        var vehicles = await provider.DiscoverAsync(new VolvoRequestScope("account-1"));

        Assert.AreEqual(1, vehicles.Count);
        Assert.AreEqual(VehiclePowertrain.BatteryElectric, vehicles[0].Powertrain);
    }

    private static VehiclePowertrain PowertrainOf(VolvoDrivetrainKind kind) =>
        new VolvoDiscoveredVehicle(
            "YV1TEST0000000001", null, null, null, null, null, null,
            new VolvoDrivetrain(kind, null),
            new Dictionary<string, VolvoCapabilityFlag>()).Powertrain;

    private sealed class PathVolvoTransport(Dictionary<string, VolvoHttpResponse> responses) : IVolvoTransport
    {
        public Task<VolvoHttpResponse> SendAsync(
            string path, IReadOnlyDictionary<string, string> headers, string? body, CancellationToken cancellationToken) =>
            Task.FromResult(responses.TryGetValue(path, out var response)
                ? response
                : new VolvoHttpResponse(404, null));
    }

    private static VolvoProvider NewVolvoProvider(IVolvoTransport transport) =>
        new(transport,
            new ProvBugFixCredentialStore(),
            new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero)),
            () => DateTimeOffset.UtcNow);

    private sealed class ScriptedVolvoTransport(VolvoHttpResponse? response, Exception? fault = null)
        : IVolvoTransport
    {
        public Task<VolvoHttpResponse> SendAsync(
            string path, IReadOnlyDictionary<string, string> headers, string? body, CancellationToken cancellationToken)
        {
            if (fault is not null)
            {
                throw fault;
            }

            return Task.FromResult(response ?? throw new InvalidOperationException("No scripted response."));
        }
    }

    private sealed class ProvBugFixCredentialStore : IProtectedCredentialStore
    {
        private readonly Dictionary<CredentialScope, string> secrets = [];

        public void Write(CredentialScope scope, string secret) => secrets[scope] = secret;

        public string? Read(CredentialScope scope) => secrets.GetValueOrDefault(scope);

        public bool Delete(CredentialScope scope) => secrets.Remove(scope);

        public int DeleteAccount(string provider, string accountId) =>
            secrets.Keys.Where(scope => scope.Provider == provider && scope.AccountId == accountId).ToArray()
                .Count(scope => secrets.Remove(scope));
    }
}
