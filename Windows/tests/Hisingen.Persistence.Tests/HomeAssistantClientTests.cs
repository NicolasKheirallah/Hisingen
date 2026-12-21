using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HomeAssistantClientTests
{
    private static readonly Uri BaseUri = new("https://ha.example.invalid/");
    private static readonly DateTimeOffset Start = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private const string Token = "fixture-long-lived-token-not-real";
    private const string Account = "home-account";
    private const string ChargerId = "nx1";

    private const string ConfigJson = """
        {"location_name":"Home","time_zone":"Europe/Stockholm","version":"2026.11.0",
         "components":["sensor","switch","tibber","nexblue","easee","zaptec"]}
        """;

    private const string NexBlueStatesJson = """
        [
          {"entity_id":"sensor.nx1_charging_state","state":"idle","attributes":
            {"friendly_name":"NexBlue state","options":["idle","connected","charging","finished","error",
             "lb_waiting","delay_waiting","ev_waiting"]},"last_reported":"2026-11-29T11:59:00Z"},
          {"entity_id":"sensor.nx1_power","state":"3.6","attributes":
            {"device_class":"power","unit_of_measurement":"kW"},"last_reported":"2026-11-29T11:59:00Z"},
          {"entity_id":"sensor.nx1_session_energy","state":"4.2","attributes":
            {"device_class":"energy","state_class":"total","unit_of_measurement":"kWh"},
           "last_reported":"2026-11-29T11:59:00Z"},
          {"entity_id":"switch.nx1_charge","state":"off","attributes":{"friendly_name":"Charge"},
           "last_reported":"2026-11-29T11:59:00Z"}
        ]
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
          {"entity_id":"sensor.zaptec_charging_state","state":"connected","attributes":
            {"options":["idle","connected","charging","finished","error"]},
           "last_reported":"2026-11-29T11:59:00Z"},
          {"entity_id":"sensor.zaptec_power","state":"7.2","attributes":
            {"device_class":"power","unit_of_measurement":"kW"},"last_reported":"2026-11-29T11:59:00Z"},
          {"entity_id":"sensor.zaptec_energy","state":"9.1","attributes":
            {"device_class":"energy","state_class":"total","unit_of_measurement":"kWh"},
           "last_reported":"2026-11-29T11:59:00Z"},
          {"entity_id":"switch.zaptec_charge","state":"on","attributes":{},"last_reported":"2026-11-29T11:59:00Z"},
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
           "manufacturer":"Easee","model":"Home","serial":"EAS-1"},
          {"entity_id":"sensor.zaptec_charging_state","device_id":"zaptec-device","name":"Go",
           "manufacturer":"Zaptec","model":"Go","serial":"ZAP-1"},
          {"entity_id":"sensor.zaptec_power","device_id":"zaptec-device","name":"Go",
           "manufacturer":"Zaptec","model":"Go","serial":"ZAP-1"},
          {"entity_id":"sensor.zaptec_energy","device_id":"zaptec-device","name":"Go",
           "manufacturer":"Zaptec","model":"Go","serial":"ZAP-1"},
          {"entity_id":"switch.zaptec_charge","device_id":"zaptec-device","name":"Go",
           "manufacturer":"Zaptec","model":"Go","serial":"ZAP-1"}
        ]
        """;

    [TestMethod]
    public async Task SetupValidatesTheTokenThenStoresItOnlyAsAnApiKeyGrant()
    {
        var transport = NewTransport();
        var credentials = new RecordingCredentialStore();
        var timing = new FakeTiming();
        var client = new HomeAssistantClient(credentials, transport, timing: timing);

        var setup = await client.SetUpAsync(BaseUri, Token, Account);

        Assert.AreEqual(Account, setup.AccountId);
        Assert.AreEqual("Europe/Stockholm", setup.TimeZone);
        Assert.IsTrue(setup.HasTibber);
        Assert.AreEqual(1, credentials.Writes.Count);
        Assert.AreEqual(CredentialGrant.ApiKey, credentials.Writes[0].Grant);
        Assert.AreEqual(Account, credentials.Writes[0].AccountId);
        Assert.AreEqual(Token, credentials.Read(credentials.Writes[0]));
        Assert.AreEqual($"Bearer {Token}", transport.Requests[0].Headers["Authorization"]);
        Assert.IsFalse(client.ToString().Contains(Token, StringComparison.Ordinal));
        Assert.IsTrue(await client.ValidateTokenAsync());
        Assert.IsEmpty(credentials.Writes.Where(scope => scope.Grant != CredentialGrant.ApiKey));
    }

    [TestMethod]
    public async Task SetupWithARejectedTokenDoesNotPersistIt()
    {
        var transport = NewTransport();
        transport.Set("GET", "/api/", new HomeAssistantResponse(401, """{"message":"unauthorized"}"""));
        var credentials = new RecordingCredentialStore();
        var client = new HomeAssistantClient(credentials, transport, timing: new FakeTiming());

        var failure = await Assert.ThrowsExactlyAsync<HomeAssistantException>(
            () => client.SetUpAsync(BaseUri, Token, Account));

        Assert.AreEqual(HomeAssistantFailure.Unauthorized, failure.Error.Kind);
        Assert.IsEmpty(credentials.Writes);
        Assert.IsFalse(failure.Message.Contains(Token, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task DiscoveryFindsNexBlueEaseeAndZaptecWithoutLosingUnconfirmableSwitches()
    {
        var (client, transport, _, _) = await NewConfiguredClientAsync();
        transport.Set("GET", "/api/states", new HomeAssistantResponse(200, DeviceStatesJson));
        transport.Set("POST", "/api/template", new HomeAssistantResponse(200, TemplateJson));

        var discovery = await client.DiscoverAsync();

        Assert.AreEqual(3, discovery.Chargers.Count);
        Assert.AreEqual("Europe/Stockholm", discovery.TimeZone);
        Assert.AreEqual("2026.11.0", discovery.Version);
        Assert.IsTrue(discovery.HasTibber);
        Assert.IsTrue(discovery.UsedDeviceRegistry);

        var easee = discovery.Chargers.Single(charger => charger.Kind == ChargerKind.Easee);
        Assert.AreEqual("EAS-1", easee.Id);
        Assert.IsNotNull(easee.Entities.Power);
        Assert.IsNotNull(easee.Entities.SessionEnergy);
        // A plain status sensor with no option list cannot confirm a start, so no write is offered.
        Assert.IsNull(easee.Entities.ChargingSwitch);

        var zaptec = discovery.Chargers.Single(charger => charger.Kind == ChargerKind.Zaptec);
        Assert.AreEqual("ZAP-1", zaptec.Id);
        Assert.AreEqual("switch.zaptec_charge", zaptec.Entities.ChargingSwitch);

        var nexblue = discovery.Chargers.Single(charger => charger.Kind == ChargerKind.NexBlue);
        Assert.AreEqual("sensor.nx1_charging_state", nexblue.Entities.ChargingState);
        Assert.IsTrue(nexblue.Entities.IsUsable);

        Assert.AreEqual(1, discovery.BatterySensors.Count);
        Assert.AreEqual(63.0, discovery.BatterySensors[0].Percent ?? -1);
        Assert.IsTrue(discovery.Entities.Any(entity => entity.Domain == "number" ||
            entity.Domain == "switch" || entity.Domain == "binary_sensor" || entity.Domain == "sensor"));
        var template = transport.Requests.Single(request => request.Uri.AbsolutePath == "/api/template");
        StringAssert.Contains(template.Body!, "nexblue");
        StringAssert.Contains(template.Body!, "easee");
        StringAssert.Contains(template.Body!, "zaptec");
    }

    [TestMethod]
    public async Task DiscoveryFallsBackToNamePrefixWhenTheDeviceTemplateIsForbidden()
    {
        var (client, transport, _, _) = await NewConfiguredClientAsync();
        transport.Set("POST", "/api/template", new HomeAssistantResponse(403, """{"message":"admin only"}"""));

        var discovery = await client.DiscoverAsync();

        Assert.IsFalse(discovery.UsedDeviceRegistry);
        Assert.AreEqual(1, discovery.Chargers.Count);
        Assert.AreEqual(ChargerKind.NexBlue, discovery.Chargers[0].Kind);
    }

    [TestMethod]
    public async Task HandshakeReconnectsOnceAndRecordsBoundedBackoff()
    {
        var options = new HomeAssistantClientOptions
        {
            BaseReconnectDelay = TimeSpan.FromSeconds(1),
            MaxReconnectDelay = TimeSpan.FromSeconds(3),
            MaxReconnectAttempts = 2
        };
        var dead = new FakeSocket();
        var live = new FakeSocket();
        live.ScriptAuth(Token);
        var transport = NewTransport(index => index == 1 ? dead : live);
        var timing = new FakeTiming();
        var (client, _, _, _) = await NewConfiguredClientAsync(transport: transport, timing: timing, options: options);

        Assert.IsTrue(await client.ConnectAsync());

        Assert.AreEqual(2, transport.OpenedSockets.Count);
        Assert.IsTrue(dead.Closed);
        CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(1) }, timing.Delays);
        Assert.AreEqual(TimeSpan.FromSeconds(1), client.LastBackoff ?? TimeSpan.Zero);
        Assert.AreEqual("wss", transport.SocketUrls[0].Scheme);
        Assert.AreEqual("/api/websocket", transport.SocketUrls[0].AbsolutePath);
        StringAssert.Contains(live.Sent[0], "\"type\":\"auth\"");
        StringAssert.Contains(live.Sent[0], "\"access_token\"");
        StringAssert.Contains(live.Sent[1], "subscribe_events");
    }

    [TestMethod]
    public async Task ReconnectAttemptsAndBackoffStayBoundedWhenEverySocketFails()
    {
        var options = new HomeAssistantClientOptions
        {
            BaseReconnectDelay = TimeSpan.FromSeconds(1),
            MaxReconnectDelay = TimeSpan.FromSeconds(2),
            MaxReconnectAttempts = 3
        };
        var transport = NewTransport(_ => new FakeSocket());
        var timing = new FakeTiming();
        var (client, _, _, _) = await NewConfiguredClientAsync(transport: transport, timing: timing, options: options);

        Assert.IsFalse(await client.ConnectAsync());

        Assert.AreEqual(4, transport.OpenedSockets.Count);
        CollectionAssert.AreEqual(new[]
        {
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)
        }, timing.Delays);
        Assert.IsTrue(timing.Delays.All(delay => delay <= TimeSpan.FromSeconds(2)));
    }

    [TestMethod]
    public async Task StaleSocketReadingIsDroppedAndCannotConfirmAnEarlierCommand()
    {
        var (client, transport, _, timing) = await NewConfiguredClientAsync();
        transport.Set("POST", "/api/services/switch/turn_on", new HomeAssistantResponse(200, "{}"));
        await client.DiscoverAsync();
        var socket = await ConnectedSocketAsync(client, transport);
        StringAssert.Contains(socket.Sent[1], "subscribe_trigger");
        StringAssert.Contains(socket.Sent[1], "sensor.nx1_charging_state");
        var receipt = await client.SendChargeCommandAsync(ChargerId, ChargerAction.Start, Start);

        client.Apply(Status("charging", Start));
        var fresh = Status("charging", Start.AddSeconds(5));
        socket.EmitState("sensor.nx1_charging_state", "idle", Start.AddMinutes(-5));
        socket.EmitState("sensor.nx1_charging_state", "charging", Start.AddSeconds(5));
        var change = await client.ReadChangeAsync();

        Assert.IsNotNull(change);
        Assert.AreEqual(Start.AddSeconds(5), change.NewState?.ReportedAt ?? DateTimeOffset.MinValue);
        var snapshot = client.Normalize(ChargerId, client.States, Start.AddSeconds(5), ChargerKind.NexBlue);
        Assert.AreEqual(ChargerState.Charging, snapshot.State);
        Assert.AreEqual(Start.AddSeconds(5), snapshot.ObservedAt);
        Assert.AreEqual(SessionConfirmation.Confirmed, client.Confirm(receipt, snapshot, Start.AddSeconds(5)));
        Assert.IsFalse(client.Apply(Status("idle", Start.AddSeconds(4))));
        Assert.AreEqual(ChargerState.Charging,
            client.Normalize(ChargerId, client.States, Start.AddSeconds(5), ChargerKind.NexBlue).State);

        var laterReceipt = new ActionReceipt(ChargerId, ChargerAction.Start, Start.AddSeconds(30));
        Assert.AreEqual(SessionConfirmation.Unconfirmed, client.Confirm(laterReceipt, snapshot, Start.AddSeconds(30)));
        var expired = new ActionReceipt(ChargerId, ChargerAction.Start, Start.AddMinutes(-10));
        Assert.AreEqual(SessionConfirmation.Stale, client.Confirm(expired, snapshot, Start));
        timing.Now = Start.AddSeconds(30);
    }

    [TestMethod]
    public async Task ScheduleOwnershipNeedsConfirmationAndRefusesASecondOwnerOrReplayedReceipt()
    {
        var (client, transport, _, timing) = await NewConfiguredClientAsync();
        transport.Set("POST", "/api/services/switch/turn_on", new HomeAssistantResponse(200, "{}"));
        await client.DiscoverAsync();
        var receipt = await client.SendChargeCommandAsync(ChargerId, ChargerAction.Start, Start.AddSeconds(-2));

        var early = client.Normalize(ChargerId, [Status("charging", Start.AddSeconds(-4))], Start, ChargerKind.NexBlue);
        Assert.AreEqual(
            HomeAssistantClaimResult.Unconfirmed,
            client.ClaimScheduleOwner(ChargerId, "vin-1", receipt, early));
        Assert.IsEmpty(client.Owners);

        var fresh = client.Normalize(ChargerId, [Status("charging", Start)], Start, ChargerKind.NexBlue);
        Assert.AreEqual(
            HomeAssistantClaimResult.Claimed,
            client.ClaimScheduleOwner(ChargerId, "vin-1", receipt, fresh));
        Assert.AreEqual("vin-1", client.Owners[ChargerId]);

        var secondReceipt = await client.SendChargeCommandAsync(ChargerId, ChargerAction.Start, Start.AddSeconds(1));
        var later = client.Normalize(ChargerId, [Status("charging", Start.AddSeconds(2))], Start.AddSeconds(2), ChargerKind.NexBlue);
        Assert.AreEqual(
            HomeAssistantClaimResult.AlreadyOwned,
            client.ClaimScheduleOwner(ChargerId, "vin-2", secondReceipt, later));
        Assert.AreEqual(
            HomeAssistantClaimResult.AlreadyClaimed,
            client.ClaimScheduleOwner(ChargerId, "vin-2", receipt, fresh));

        var session = client.NormalizeSession(
            ChargerId, Start.AddSeconds(-60), Start, [Status("charging", Start)], receipt, Start);
        Assert.AreEqual(SessionConfirmation.Confirmed, session.Confirmation);
        Assert.IsTrue(session.IsConfirmed);
        Assert.IsTrue(client.ReleaseScheduleOwner(ChargerId, "vin-1"));
        timing.Now = Start.AddSeconds(2);
        Assert.AreEqual(
            HomeAssistantClaimResult.Claimed,
            client.ClaimScheduleOwner(ChargerId, "vin-2", secondReceipt, later));
    }

    [TestMethod]
    public async Task ReconnectCannotLetAStaleReceiptClaimOwnershipTwice()
    {
        var (client, transport, _, _) = await NewConfiguredClientAsync();
        transport.Set("POST", "/api/services/switch/turn_on", new HomeAssistantResponse(200, "{}"));
        await client.DiscoverAsync();
        var socket = await ConnectedSocketAsync(client, transport);
        var receipt = await client.SendChargeCommandAsync(ChargerId, ChargerAction.Start, Start.AddSeconds(-1));
        var beforeReconnect = client.Normalize(
            ChargerId, [Status("charging", Start)], Start, ChargerKind.NexBlue);

        Assert.AreEqual(
            HomeAssistantClaimResult.Claimed,
            client.ClaimScheduleOwner(ChargerId, "vin-1", receipt, beforeReconnect));
        var generation = client.Generation;

        var reconnected = new FakeSocket();
        reconnected.ScriptAuth(Token);
        reconnected.ScriptResult(1, success: true);
        transport.NextSocket = reconnected;
        Assert.IsTrue(await client.ConnectAsync());
        Assert.IsTrue(client.Generation > generation);
        Assert.AreEqual(
            HomeAssistantClaimResult.StaleReceipt,
            client.ClaimScheduleOwner(ChargerId, "vin-1", receipt, beforeReconnect));
        var afterReconnect = client.Normalize(
            ChargerId, [Status("charging", Start.AddSeconds(2))], Start.AddSeconds(2), ChargerKind.NexBlue);
        Assert.AreEqual(
            HomeAssistantClaimResult.StaleReceipt,
            client.ClaimScheduleOwner(ChargerId, "vin-2", receipt, afterReconnect));
        Assert.AreEqual(1, client.Owners.Count);
        Assert.AreEqual("vin-1", client.Owners[ChargerId]);

        var newReceipt = await client.SendChargeCommandAsync(ChargerId, ChargerAction.Start, Start.AddSeconds(3));
        var confirmed = client.Normalize(
            ChargerId, [Status("charging", Start.AddSeconds(4))], Start.AddSeconds(4), ChargerKind.NexBlue);
        Assert.AreEqual(
            HomeAssistantClaimResult.AlreadyOwned,
            client.ClaimScheduleOwner(ChargerId, "vin-2", newReceipt, confirmed));
    }

    [TestMethod]
    public async Task SignOutPurgesCredentialSocketAndOwnership()
    {
        var (client, transport, credentials, _) = await NewConfiguredClientAsync();
        transport.Set("POST", "/api/services/switch/turn_on", new HomeAssistantResponse(200, "{}"));
        await client.DiscoverAsync();
        var socket = await ConnectedSocketAsync(client, transport);
        var receipt = await client.SendChargeCommandAsync(ChargerId, ChargerAction.Start, Start.AddSeconds(-1));
        var snapshot = client.Normalize(ChargerId, [Status("charging", Start)], Start, ChargerKind.NexBlue);
        Assert.AreEqual(
            HomeAssistantClaimResult.Claimed,
            client.ClaimScheduleOwner(ChargerId, "vin-1", receipt, snapshot));

        await client.SignOutAsync();

        Assert.IsNull(credentials.Read(new CredentialScope("home-assistant", Account, CredentialGrant.ApiKey)));
        Assert.AreEqual(1, credentials.AccountPurges.Count);
        Assert.AreEqual(Account, credentials.AccountPurges[0].Account);
        Assert.IsEmpty(client.Owners);
        Assert.IsTrue(socket.Closed);
        Assert.IsFalse(client.IsConfigured);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.ValidateTokenAsync());
    }

    // MARK: - Fixtures

    private static FakeTransport NewTransport(Func<int, FakeSocket>? socketFactory = null)
    {
        var transport = new FakeTransport(socketFactory ?? (_ => new FakeSocket()));
        transport.Set("GET", "/api/", new HomeAssistantResponse(200, "{}"));
        transport.Set("GET", "/api/config", new HomeAssistantResponse(200, ConfigJson));
        transport.Set("GET", "/api/states", new HomeAssistantResponse(200, NexBlueStatesJson));
        transport.Set("POST", "/api/template", new HomeAssistantResponse(403, """{"message":"admin only"}"""));
        return transport;
    }

    private static async Task<(HomeAssistantClient Client, FakeTransport Transport,
        RecordingCredentialStore Credentials, FakeTiming Timing)> NewConfiguredClientAsync(
        FakeTransport? transport = null, FakeTiming? timing = null, HomeAssistantClientOptions? options = null)
    {
        transport ??= NewTransport();
        timing ??= new FakeTiming { Now = Start };
        var credentials = new RecordingCredentialStore();
        var client = new HomeAssistantClient(credentials, transport, options, timing);
        await client.SetUpAsync(BaseUri, Token, Account);
        return (client, transport, credentials, timing);
    }

    [TestMethod]
    public async Task OneMissingEntityDoesNotStopTheOthersFromRefreshing()
    {
        var (client, transport, _, _) = await NewConfiguredClientAsync();
        await client.DiscoverAsync();
        transport.Set("GET", "/api/states/sensor.nx1_charging_state", new HomeAssistantResponse(200,
            """{"entity_id":"sensor.nx1_charging_state","state":"charging","attributes":{},"last_reported":"2026-11-29T12:05:00Z"}"""));
        var map = new HomeChargerEntityMap
        {
            Power = "sensor.nx1_power",
            ChargingState = "sensor.nx1_charging_state"
        };

        await client.RefreshChargerStatesAsync(CancellationToken.None, map);

        Assert.AreEqual("charging", client.States.Single(state => state.EntityId == "sensor.nx1_charging_state").State);
        Assert.IsFalse(client.States.Any(state => state.EntityId == "sensor.nx1_power"));
    }

    [TestMethod]
    public async Task ARefreshStillReportsARejectedToken()
    {
        var (client, transport, _, _) = await NewConfiguredClientAsync();
        transport.Set("GET", "/api/states/sensor.nx1_power", new HomeAssistantResponse(401, "{}"));

        var failure = await Assert.ThrowsExactlyAsync<HomeAssistantException>(() => client.RefreshChargerStatesAsync(
            CancellationToken.None, new HomeChargerEntityMap { Power = "sensor.nx1_power" }));

        Assert.AreEqual(HomeAssistantFailure.Unauthorized, failure.Error.Kind);
    }

    [TestMethod]
    public async Task ARefusedTriggerFallsBackToStateChanges()
    {
        var (client, transport, _, _) = await NewConfiguredClientAsync();
        await client.DiscoverAsync();
        var socket = new FakeSocket();
        socket.ScriptAuth(Token);
        socket.ScriptResult(1, success: false);
        socket.ScriptResult(2, success: true);
        transport.NextSocket = socket;

        Assert.IsTrue(await client.ConnectAsync());

        Assert.AreEqual(3, socket.Sent.Count);
        StringAssert.Contains(socket.Sent[2], "subscribe_events");
        StringAssert.Contains(socket.Sent[2], "state_changed");
    }

    private static async Task<FakeSocket> ConnectedSocketAsync(HomeAssistantClient client, FakeTransport transport)
    {
        var socket = new FakeSocket();
        socket.ScriptAuth(Token);
        socket.ScriptResult(1, success: true);
        transport.NextSocket = socket;
        Assert.IsTrue(await client.ConnectAsync());
        return socket;
    }

    private static HomeAssistantEntityState Status(string state, DateTimeOffset at) =>
        new("sensor.nx1_charging_state", state, new Dictionary<string, string>(StringComparer.Ordinal), [], at);

    private sealed class FakeTransport(Func<int, FakeSocket> socketFactory) : IHomeAssistantTransport
    {
        private readonly Dictionary<string, Queue<HomeAssistantResponse>> routes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HomeAssistantResponse> defaults = new(StringComparer.Ordinal);

        public List<HomeAssistantRequest> Requests { get; } = [];

        public List<FakeSocket> OpenedSockets { get; } = [];

        public List<Uri> SocketUrls { get; } = [];

        public FakeSocket? NextSocket { get; set; }

        public void Set(string method, string path, params HomeAssistantResponse[] responses)
        {
            var key = $"{method} {path}";
            routes[key] = new Queue<HomeAssistantResponse>(responses);
            defaults[key] = responses[^1];
        }

        public Task<HomeAssistantResponse> SendAsync(HomeAssistantRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var key = $"{request.Method} {request.Uri.AbsolutePath}";
            if (routes.TryGetValue(key, out var queue) && queue.Count > 0)
            {
                return Task.FromResult(queue.Dequeue());
            }

            return Task.FromResult(defaults.GetValueOrDefault(key, new HomeAssistantResponse(404, "{}")));
        }

        public IHomeAssistantSocket OpenSocket(Uri url)
        {
            SocketUrls.Add(url);
            var socket = NextSocket ?? socketFactory(OpenedSockets.Count + 1);
            NextSocket = null;
            OpenedSockets.Add(socket);
            return socket;
        }
    }

    private sealed class FakeSocket : IHomeAssistantSocket
    {
        private readonly Queue<string?> frames = new();

        public List<string> Sent { get; } = [];

        public bool Closed { get; private set; }

        public void ScriptAuth(string token)
        {
            frames.Enqueue("""{"type":"auth_required"}""");
            frames.Enqueue("""{"type":"auth_ok"}""");
            _ = token;
        }

        public void ScriptResult(int id, bool success) =>
            frames.Enqueue(JsonSerializer.Serialize(new { id, type = "result", success }));

        public void EmitState(string entityId, string state, DateTimeOffset at)
        {
            var frame = JsonSerializer.Serialize(new
            {
                type = "event",
                @event = new
                {
                    variables = new
                    {
                        trigger = new
                        {
                            entity_id = entityId,
                            to_state = new
                            {
                                entity_id = entityId,
                                state,
                                attributes = new { },
                                last_reported = at.ToString("O")
                            }
                        }
                    }
                }
            });
            frames.Enqueue(frame);
        }

        public Task<string?> ReceiveAsync(CancellationToken cancellationToken) =>
            Task.FromResult(frames.Count > 0 ? frames.Dequeue() : null);

        public Task SendAsync(string frame, CancellationToken cancellationToken)
        {
            Sent.Add(frame);
            return Task.CompletedTask;
        }

        public void Dispose() => Closed = true;
    }

    private sealed class FakeTiming : IHomeAssistantTiming
    {
        public DateTimeOffset Now { get; set; } = Start;

        public List<TimeSpan> Delays { get; } = [];

        public Task DelayAsync(TimeSpan duration, CancellationToken cancellationToken)
        {
            Delays.Add(duration);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingCredentialStore : IProtectedCredentialStore
    {
        private readonly InMemoryCredentialStore inner = new();

        public List<CredentialScope> Writes { get; } = [];

        public List<(string Provider, string Account)> AccountPurges { get; } = [];

        public void Write(CredentialScope scope, string secret)
        {
            Writes.Add(scope);
            inner.Write(scope, secret);
        }

        public string? Read(CredentialScope scope) => inner.Read(scope);

        public bool Delete(CredentialScope scope) => inner.Delete(scope);

        public int DeleteAccount(string provider, string accountId)
        {
            AccountPurges.Add((provider, accountId));
            return inner.DeleteAccount(provider, accountId);
        }
    }
}
