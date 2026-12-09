using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HomeAssistantSessionHostTests
{
    private static readonly Uri BaseUri = new("https://ha.example.invalid/");
    private const string Token = "fixture-long-lived-token-not-real";
    private const string Provider = "home-assistant";
    private const string Account = "home-charging";

    private const string ConfigJson = """
        {"location_name":"Home","time_zone":"Europe/Stockholm","version":"2026.11.0",
         "components":["sensor","switch","tibber","nexblue","easee","zaptec"]}
        """;

    private const string DeviceStatesJson = """
        [
          {"entity_id":"sensor.nx1_charging_state","state":"idle","attributes":
            {"options":["idle","connected","charging","finished","error","lb_waiting","delay_waiting","ev_waiting"]},
           "last_reported":"2026-11-29T11:59:00Z"},
          {"entity_id":"sensor.nx1_power","state":"3.6","attributes":
            {"device_class":"power","unit_of_measurement":"kW"},"last_reported":"2026-11-29T11:59:00Z"},
          {"entity_id":"sensor.nx1_session_energy","state":"4.2","attributes":
            {"device_class":"energy","state_class":"total"},"last_reported":"2026-11-29T11:59:00Z"},
          {"entity_id":"switch.nx1_charge","state":"off","attributes":{},"last_reported":"2026-11-29T11:59:00Z"},
          {"entity_id":"sensor.easee_status","state":"charging","attributes":
            {"friendly_name":"Easee status"},"last_reported":"2026-11-29T11:59:00Z"},
          {"entity_id":"sensor.easee_power","state":"4100","attributes":
            {"device_class":"power","unit_of_measurement":"W"},"last_reported":"2026-11-29T11:59:00Z"},
          {"entity_id":"sensor.easee_energy","state":"12.5","attributes":
            {"device_class":"energy","state_class":"total","unit_of_measurement":"kWh"},
           "last_reported":"2026-11-29T11:59:00Z"},
          {"entity_id":"switch.easee_charge","state":"on","attributes":{},"last_reported":"2026-11-29T11:59:00Z"},
          {"entity_id":"sensor.car_battery","state":"63","attributes":
            {"device_class":"battery","unit_of_measurement":"%","friendly_name":"Car battery"},
           "last_reported":"2026-11-29T11:59:00Z"}
        ]
        """;

    private const string TemplateJson = """
        [
          {"entity_id":"sensor.easee_status","device_id":"easee-device","name":"Wallbox",
           "manufacturer":"Easee","model":"Home","serial":"EAS-1"},
          {"entity_id":"sensor.easee_power","device_id":"easee-device","name":"Wallbox",
           "manufacturer":"Easee","model":"Home","serial":"EAS-1"},
          {"entity_id":"sensor.easee_energy","device_id":"easee-device","name":"Wallbox",
           "manufacturer":"Easee","model":"Home","serial":"EAS-1"},
          {"entity_id":"switch.easee_charge","device_id":"easee-device","name":"Wallbox",
           "manufacturer":"Easee","model":"Home","serial":"EAS-1"}
        ]
        """;

    [TestMethod]
    public async Task ConnectAsyncSetsUpThenDiscoversAndPublishesChargers()
    {
        var (host, transport, credentials, events) = NewHost();

        var setup = await host.ConnectAsync(BaseUri, Token);

        Assert.AreEqual(Account, setup.AccountId);
        Assert.AreEqual("Europe/Stockholm", setup.TimeZone);
        Assert.IsTrue(setup.HasTibber);
        Assert.IsTrue(host.IsConfigured);
        Assert.IsNotNull(host.LastDiscovery);
        Assert.IsTrue(host.LastDiscovery!.UsedDeviceRegistry);
        Assert.HasCount(2, host.DiscoveredChargers);
        Assert.AreEqual("EAS-1", host.DiscoveredChargers.Single(charger => charger.Kind == ChargerKind.Easee).Id);
        Assert.AreEqual("/api/", transport.Requests[0].Uri.AbsolutePath);
        Assert.AreEqual("/api/config", transport.Requests[1].Uri.AbsolutePath);
        var states = transport.Requests.FindIndex(request => request.Uri.AbsolutePath == "/api/states");
        var template = transport.Requests.FindIndex(request => request.Uri.AbsolutePath == "/api/template");
        Assert.IsTrue(states > 1 && template > states);
        Assert.IsNotNull(credentials.Read(new CredentialScope(Provider, Account, CredentialGrant.ApiKey)));
        Assert.HasCount(1, events);
        Assert.AreSame(host, events[0].Sender);
    }

    [TestMethod]
    public async Task PairedChargerActionsUseTheChosenKnownSwitchAndSendOnce()
    {
        var (host, transport, _, _) = NewHost();
        transport.Set("POST", "/api/services/switch/turn_off", new HomeAssistantResponse(200, "[]"));
        await host.ConnectAsync(BaseUri, Token);
        var charger = host.DiscoveredChargers.Single(item => item.Kind == ChargerKind.Easee);
        var mapped = charger.Entities with { ChargingSwitch = "switch.easee_charge" };

        var snapshot = host.ReadPairedCharger(charger.Id, mapped);
        Assert.AreEqual(ChargerState.Charging, snapshot?.State);
        Assert.AreEqual(4.1d, snapshot?.PowerKw);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 29, 11, 59, 0, TimeSpan.Zero), snapshot?.PowerReportedAt);
        Assert.IsTrue(snapshot?.HasVerifiedControl);
        var receipt = await host.SendPairedChargerActionAsync(charger.Id, mapped, ChargerAction.Pause);
        Assert.AreEqual(charger.Id, receipt.ChargerId);
        Assert.AreEqual(SessionConfirmation.Unconfirmed, host.ConfirmChargerAction(receipt, snapshot!));
        var write = transport.Requests.Single(request => request.Uri.AbsolutePath == "/api/services/switch/turn_off");
        using var body = JsonDocument.Parse(write.Body!);
        Assert.AreEqual("switch.easee_charge", body.RootElement.GetProperty("entity_id").GetString());

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            host.SendPairedChargerActionAsync(charger.Id,
                mapped with { ChargingSwitch = "switch.nonexistent" }, ChargerAction.Pause));
        var otherSwitch = mapped with { ChargingSwitch = "switch.nx1_charge" };
        Assert.IsFalse(host.ReadPairedCharger(charger.Id, otherSwitch)?.HasVerifiedControl);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            host.SendPairedChargerActionAsync(charger.Id, otherSwitch, ChargerAction.Pause));
        Assert.HasCount(1, transport.Requests.Where(request => request.Uri.AbsolutePath.StartsWith("/api/services/", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task UndatedChargerStatesAreShownWithoutAReportedTime()
    {
        var (host, transport, _, _) = NewHost();
        transport.Set("GET", "/api/states", new HomeAssistantResponse(200,
            DeviceStatesJson.Replace("last_reported", "unreported", StringComparison.Ordinal)));
        await host.ConnectAsync(BaseUri, Token);
        var charger = host.DiscoveredChargers.Single(item => item.Kind == ChargerKind.Easee);

        var snapshot = host.ReadPairedCharger(charger.Id, charger.Entities);

        Assert.IsNotNull(snapshot);
        Assert.AreEqual(ChargerState.Charging, snapshot.State);
        Assert.IsFalse(snapshot.HasReportedTime);
        Assert.AreEqual(SessionConfirmation.Unconfirmed, host.ConfirmChargerAction(
            new ActionReceipt(charger.Id, ChargerAction.Start, DateTimeOffset.UtcNow.AddSeconds(-1)), snapshot));
    }

    [TestMethod]
    public async Task AnUnauthorizedSetupLeavesTheHostUnconfiguredAndSilent()
    {
        var (host, transport, credentials, events) = NewHost();
        transport.Set("GET", "/api/", new HomeAssistantResponse(401, """{"message":"unauthorized"}"""));

        var failure = await Assert.ThrowsExactlyAsync<HomeAssistantException>(
            () => host.ConnectAsync(BaseUri, Token));

        Assert.AreEqual(HomeAssistantFailure.Unauthorized, failure.Error.Kind);
        Assert.IsFalse(host.IsConfigured);
        Assert.IsNull(host.LastDiscovery);
        Assert.IsEmpty(host.DiscoveredChargers);
        Assert.IsTrue(transport.Disposed);
        Assert.IsNull(credentials.Read(new CredentialScope(Provider, Account, CredentialGrant.ApiKey)));
        Assert.IsEmpty(events);
    }

    [TestMethod]
    public async Task RefreshBeforeSetupReturnsNullWithoutFetchingOrPublishing()
    {
        var (host, transport, _, events) = NewHost();

        var discovery = await host.RefreshDiscoveryAsync();

        Assert.IsNull(discovery);
        Assert.IsFalse(host.IsConfigured);
        Assert.IsNull(host.LastDiscovery);
        Assert.IsEmpty(host.DiscoveredChargers);
        Assert.IsEmpty(transport.Requests);
        Assert.IsEmpty(events);
    }

    [TestMethod]
    public async Task SignOutClearsTheSessionAndDeletesTheCredentialGrant()
    {
        var (host, transport, credentials, events) = NewHost();
        await host.ConnectAsync(BaseUri, Token);
        var scope = new CredentialScope(Provider, Account, CredentialGrant.ApiKey);
        Assert.IsNotNull(credentials.Read(scope));

        host.SignOut();

        Assert.IsFalse(host.IsConfigured);
        Assert.IsNull(host.LastDiscovery);
        Assert.IsEmpty(host.DiscoveredChargers);
        Assert.IsNull(credentials.Read(scope));
        Assert.HasCount(1, credentials.AccountPurges);
        Assert.AreEqual(Provider, credentials.AccountPurges[0].Provider);
        Assert.AreEqual(Account, credentials.AccountPurges[0].Account);
        Assert.IsTrue(transport.Disposed);
        Assert.HasCount(2, events);

        host.SignOut();
        Assert.HasCount(2, events);
    }

    [TestMethod]
    public async Task ToStringAndStateChangedEventsNeverCarryTheTokenOrAddress()
    {
        var (host, _, _, events) = NewHost();
        Assert.IsFalse(host.ToString().Contains(Token, StringComparison.Ordinal));
        Assert.IsFalse(host.ToString().Contains(BaseUri.Host, StringComparison.Ordinal));

        await host.ConnectAsync(BaseUri, Token);

        Assert.IsFalse(host.ToString().Contains(Token, StringComparison.Ordinal));
        Assert.IsFalse(host.ToString().Contains(BaseUri.Host, StringComparison.Ordinal));
        Assert.IsNotEmpty(events);
        foreach (var (sender, args) in events)
        {
            Assert.IsNotNull(sender);
            Assert.IsFalse(sender!.ToString()!.Contains(Token, StringComparison.Ordinal));
            Assert.IsFalse(args.ToString()!.Contains(Token, StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public async Task RestoreOnlyUsesTheGrantForItsValidatedEndpoint()
    {
        var (host, transport, credentials, _) = NewHost();
        await host.ConnectAsync(BaseUri, Token);
        var attempted = new List<(Uri Address, string Token)>();
        var restored = new HomeAssistantSessionHost(credentials, (address, token) =>
        {
            attempted.Add((address, token));
            return transport;
        });

        Assert.IsFalse(await restored.RestoreAsync(new Uri("http://other.home:8123")));
        Assert.IsEmpty(attempted);
        Assert.IsTrue(await restored.RestoreAsync(BaseUri));
        Assert.AreEqual((BaseUri, Token), attempted.Single());
    }

    [TestMethod]
    public async Task AFailedReplacementPreservesTheValidatedConnectionAndGrant()
    {
        var (original, transport, credentials, _) = NewHost();
        await original.ConnectAsync(BaseUri, Token);
        var replacement = new FakeTransport();
        replacement.Set("GET", "/api/", new HomeAssistantResponse(401, "{}"));
        var other = new Uri("http://other.home:8123");
        var host = new HomeAssistantSessionHost(credentials, (address, _) => address == BaseUri ? transport : replacement);
        Assert.IsTrue(await host.RestoreAsync(BaseUri));

        await Assert.ThrowsExactlyAsync<HomeAssistantException>(() => host.ConnectAsync(other, "different-token"));

        Assert.IsTrue(host.IsConfigured);
        Assert.IsFalse(transport.Disposed);
        Assert.IsTrue(replacement.Disposed);
        Assert.IsFalse(await host.RestoreAsync(other));
    }

    [TestMethod]
    public async Task RefreshAfterSetupPublishesTheNewDiscovery()
    {
        var (host, transport, _, events) = NewHost();
        transport.Set("GET", "/api/states",
            new HomeAssistantResponse(200, DeviceStatesJson),
            new HomeAssistantResponse(200, "[]"));
        await host.ConnectAsync(BaseUri, Token);
        var previous = host.LastDiscovery;
        Assert.HasCount(2, host.DiscoveredChargers);

        var refreshed = await host.RefreshDiscoveryAsync();

        Assert.IsNotNull(refreshed);
        Assert.AreNotSame(previous, refreshed);
        Assert.IsEmpty(refreshed!.Chargers);
        Assert.AreSame(refreshed, host.LastDiscovery);
        Assert.IsEmpty(host.DiscoveredChargers);
        Assert.HasCount(2, events);
    }

    [TestMethod]
    public async Task AFailedDiscoveryDropsTheTransportAndTheStoredGrant()
    {
        var (host, transport, credentials, events) = NewHost();
        transport.Set("GET", "/api/states", new HomeAssistantResponse(200, "not-json"));

        // ParseStates throws a JsonException subtype for the scripted "not-json" body.
        var threw = false;
        try
        {
            await host.ConnectAsync(BaseUri, Token);
        }
        catch (JsonException)
        {
            threw = true;
        }

        Assert.IsTrue(threw, "A malformed states payload must fail the connection.");

        Assert.IsFalse(host.IsConfigured);
        Assert.IsNull(host.LastDiscovery);
        Assert.IsEmpty(host.DiscoveredChargers);
        Assert.IsTrue(transport.Disposed);
        Assert.IsNull(credentials.Read(new CredentialScope(Provider, Account, CredentialGrant.ApiKey)));
        Assert.IsEmpty(events);
    }

    [TestMethod]
    public async Task PlanServiceIsBoundToTheConnectedEndpoint()
    {
        var (host, _, _, _) = NewHost();
        Assert.IsNull(host.PlansFor(BaseUri), "No plan service before a connection is validated.");

        await host.ConnectAsync(BaseUri, Token);

        Assert.IsNotNull(host.PlansFor(BaseUri));
        Assert.IsNull(host.PlansFor(new Uri("http://other.home:8123")),
            "A plan can never be sent to an endpoint the session was not validated against.");
    }

    // MARK: - Fixtures

    private static (HomeAssistantSessionHost Host, FakeTransport Transport,
        RecordingCredentialStore Credentials, List<(object? Sender, EventArgs Args)> Events) NewHost()
    {
        var credentials = new RecordingCredentialStore();
        var transport = new FakeTransport();
        transport.Set("GET", "/api/", new HomeAssistantResponse(200, "{}"));
        transport.Set("GET", "/api/config", new HomeAssistantResponse(200, ConfigJson));
        transport.Set("GET", "/api/states", new HomeAssistantResponse(200, DeviceStatesJson));
        transport.Set("POST", "/api/template", new HomeAssistantResponse(200, TemplateJson));

        var events = new List<(object?, EventArgs)>();
        var host = new HomeAssistantSessionHost(credentials, (_, _) => transport);
        host.StateChanged += (sender, args) => events.Add((sender, args));
        return (host, transport, credentials, events);
    }

    private sealed class FakeTransport : IHomeAssistantTransport, IDisposable
    {
        private readonly Dictionary<string, Queue<HomeAssistantResponse>> routes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HomeAssistantResponse> defaults = new(StringComparer.Ordinal);

        public List<HomeAssistantRequest> Requests { get; } = [];

        public bool Disposed { get; private set; }

        public void Set(string method, string path, params HomeAssistantResponse[] responses)
        {
            var key = $"{method} {path}";
            routes[key] = new Queue<HomeAssistantResponse>(responses);
            defaults[key] = responses[^1];
        }

        public Task<HomeAssistantResponse> SendAsync(HomeAssistantRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            var key = $"{request.Method} {request.Uri.AbsolutePath}";
            if (routes.TryGetValue(key, out var queue) && queue.Count > 0)
            {
                return Task.FromResult(queue.Dequeue());
            }

            return Task.FromResult(defaults.GetValueOrDefault(key, new HomeAssistantResponse(404, "{}")));
        }

        public IHomeAssistantSocket OpenSocket(Uri url) =>
            throw new NotSupportedException("The session host does not open sockets.");

        public void Dispose() => Disposed = true;
    }

    private sealed class RecordingCredentialStore : IProtectedCredentialStore
    {
        private readonly InMemoryCredentialStore inner = new();

        public List<(string Provider, string Account)> AccountPurges { get; } = [];

        public void Write(CredentialScope scope, string secret) => inner.Write(scope, secret);

        public string? Read(CredentialScope scope) => inner.Read(scope);

        public bool Delete(CredentialScope scope) => inner.Delete(scope);

        public int DeleteAccount(string provider, string accountId)
        {
            AccountPurges.Add((provider, accountId));
            return inner.DeleteAccount(provider, accountId);
        }
    }
}
