using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class IntegrationParityEnergyPersistenceTests
{
    private static readonly Uri HomeAssistant = new("https://ha.example.invalid/bridge/");
    private static readonly DateTimeOffset Now = new(2026, 11, 16, 10, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void PriceSlotsKeepTheLatestFiniteReadingAndNegativePrices()
    {
        var at = new DateTimeOffset(2026, 11, 16, 1, 0, 0, TimeSpan.Zero);
        var slots = PriceSlots.FromOrdered(
        [
            (at, 0.8d, PriceLevel.Normal),
            (at, -0.05d, PriceLevel.VeryCheap),
            (at.AddMinutes(15), double.NaN, PriceLevel.Normal)
        ], PriceProvenance.TibberApi);

        Assert.AreEqual(1, slots.Count);
        Assert.AreEqual(-0.05d, slots[0].SekPerKwh, 1e-9);
        Assert.AreEqual(at, slots[0].Start);
        Assert.AreEqual(TimeSpan.FromMinutes(15), slots[0].End - slots[0].Start);
    }

    [TestMethod]
    public void ALaterNonFinitePriceCannotEraseAnEarlierFiniteSlot()
    {
        var at = new DateTimeOffset(2026, 11, 16, 1, 0, 0, TimeSpan.Zero);
        var inputs = new (DateTimeOffset Start, double Price, PriceLevel? Level)[]
        {
            (at, -0.12d, PriceLevel.VeryCheap),
            (at, double.NaN, PriceLevel.Normal)
        };

        var ordered = PriceSlots.FromOrdered(inputs, PriceProvenance.TibberApi);
        var normalized = PriceSlots.Normalize(
            inputs, at, at.AddMinutes(15), PriceProvenance.TibberApi);

        Assert.AreEqual(1, ordered.Count);
        Assert.AreEqual(-0.12d, ordered[0].SekPerKwh, 1e-9);
        Assert.AreEqual(1, normalized.Count);
        Assert.AreEqual(-0.12d, normalized[0].SekPerKwh, 1e-9);
    }

    [TestMethod]
    public void NamedHomeAssistantPriceSelectionDoesNotFallBackToAnotherHome()
    {
        const string json =
            """{"prices":{"Other":[{"start_time":"2026-11-16T02:00:00+01:00","price":0.8}]}}""";

        Assert.IsEmpty(TibberPriceClient.ParseHomeAssistantResponse(json, "Missing"));
        Assert.AreEqual(1, TibberPriceClient.ParseHomeAssistantResponse(json).Count);
    }

    [TestMethod]
    public void MalformedPricePayloadsBecomeTypedProviderFailures()
    {
        var failure = Assert.ThrowsExactly<PriceProviderException>(
            () => TibberPriceClient.ParseApiResponse("{"));

        Assert.AreEqual(PriceFailure.MalformedResponse, failure.Error.Kind);
    }

    [TestMethod]
    public async Task PriceProviderErrorsCannotEchoCredentialMaterial()
    {
        const string secret = "fixture-token-1234567890-secret";
        var transport = new PriceTransport(_ =>
            new PriceResponse(200, $$"""{"errors":[{"message":"{{secret}}"}]}"""));
        var client = new TibberPriceClient(new InMemoryCredentialStore(), transport);

        var failure = await Assert.ThrowsExactlyAsync<PriceProviderException>(
            () => client.SetUpAsync(secret));

        Assert.AreEqual(PriceFailure.Rejected, failure.Error.Kind);
        Assert.IsFalse(failure.Message.Contains(secret, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task HomeAssistantReadRetriesAreBoundedAndWritesAreNeverRetried()
    {
        var transport = new HomeAssistantTransport();
        transport.Queue("GET /bridge/api/",
            new HomeAssistantResponse(503, """{"message":"restarting"}"""),
            new HomeAssistantResponse(200, "{}"));
        transport.Queue("GET /bridge/api/config",
            new HomeAssistantResponse(200, """{"time_zone":"Europe/Stockholm","components":[]}"""));
        var timing = new Timing();
        var client = new HomeAssistantClient(
            new InMemoryCredentialStore(), transport,
            new HomeAssistantClientOptions
            {
                MaxReadRetries = 1,
                ReadRetryDelay = TimeSpan.Zero,
                MaxReconnectDelay = TimeSpan.Zero
            }, timing);

        await client.SetUpAsync(HomeAssistant, "fixture-token", "account");

        Assert.AreEqual(2, transport.Requests.Count(request => request.Method == "GET"
            && request.Uri.AbsolutePath == "/bridge/api/"));
        Assert.AreEqual(1, timing.Delays.Count);
        transport.Queue("GET /bridge/api/states",
            new HomeAssistantResponse(200, ChargerStatesJson));
        transport.Queue("GET /bridge/api/config",
            new HomeAssistantResponse(200, """{"time_zone":"Europe/Stockholm","components":[]}"""));
        transport.Queue("POST /bridge/api/services/switch/turn_on",
            new HomeAssistantResponse(503, """{"message":"restarting"}"""));
        await client.DiscoverAsync();

        var failure = await Assert.ThrowsExactlyAsync<HomeAssistantException>(
            () => client.SendChargeCommandAsync("nx1", ChargerAction.Start));

        Assert.AreEqual(HomeAssistantFailure.ShuttingDown, failure.Error.Kind);
        Assert.AreEqual(1, transport.Requests.Count(request =>
            request.Method == "POST"
            && request.Uri.AbsolutePath == "/bridge/api/services/switch/turn_on"));
    }

    [TestMethod]
    public async Task HomeAssistantCommandTimeoutDoesNotYieldAReceipt()
    {
        var transport = new HomeAssistantTransport { StallWrites = true };
        transport.Queue("GET /bridge/api/", new HomeAssistantResponse(200, "{}"));
        transport.Queue("GET /bridge/api/config",
            new HomeAssistantResponse(200, """{"time_zone":"Europe/Stockholm","components":[]}"""));
        transport.Queue("GET /bridge/api/states", new HomeAssistantResponse(200, ChargerStatesJson));
        var client = new HomeAssistantClient(
            new InMemoryCredentialStore(), transport,
            new HomeAssistantClientOptions { CommandTimeout = TimeSpan.FromMilliseconds(30) });
        await client.SetUpAsync(HomeAssistant, "fixture-token", "account");
        transport.Queue("GET /bridge/api/config",
            new HomeAssistantResponse(200, """{"time_zone":"Europe/Stockholm","components":[]}"""));
        await client.DiscoverAsync();

        var failure = await Assert.ThrowsExactlyAsync<HomeAssistantException>(
            () => client.SendChargeCommandAsync("nx1", ChargerAction.Start));

        Assert.AreEqual(HomeAssistantFailure.Unreachable, failure.Error.Kind);
        Assert.AreEqual(1, transport.Requests.Count(request =>
            request.Method == "POST"
            && request.Uri.AbsolutePath == "/bridge/api/services/switch/turn_on"));
    }

    [TestMethod]
    public void ChargerSessionWithoutAMeasuredSensorIsExplicitlyEstimated()
    {
        var client = new HomeAssistantClient(
            new InMemoryCredentialStore(), new HomeAssistantTransport());
        var states = new[]
        {
            State("sensor.nx1_charging_state", "charging"),
            State("sensor.nx1_power", "3600", new Dictionary<string, string>
            {
                ["device_class"] = "power",
                ["unit_of_measurement"] = "W"
            })
        };
        var session = client.NormalizeSession(
            "nx1", Now, Now.AddHours(1), states, now: Now);

        Assert.AreEqual(EnergyProvenance.Estimated, session.Provenance);
        Assert.AreEqual(3.6d, session.EnergyKwh, 1e-9);
    }

    [TestMethod]
    public void HomeAssistantWebSocketPathKeepsAReverseProxyPrefix()
    {
        var socket = HomeAssistantHttpTransport.WebSocketUri(HomeAssistant);

        Assert.AreEqual("wss", socket.Scheme);
        Assert.AreEqual("/bridge/api/websocket", socket.AbsolutePath);
        Assert.AreEqual(string.Empty, socket.Query);
    }

    [TestMethod]
    public void PerificWallLabelsUseTheFirstRealMinuteAfterASpringGap()
    {
        var zone = GridTariffZones.ZoneFor(GridTariffRegion.Sweden);
        var parsed = PerificTime.Local("2026-03-29T02:30:00", zone);

        Assert.AreEqual(
            new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero), parsed);
    }

    [TestMethod]
    public void DiagnosticRedactionConsumesCompleteQuotedAndEscapedCredentialValues()
    {
        const string simple = """password: "hello world" owner=visible""";
        const string escaped =
            """{"password":"say \"hello world\" then stop","accessToken":"abc123"}""";

        var simpleResult = Hisingen.Persistence.Diagnostics.DiagnosticRedaction.SingleLine(simple);
        var escapedResult = Hisingen.Persistence.Diagnostics.DiagnosticRedaction.SingleLine(escaped);

        StringAssert.Contains(simpleResult, "password: \"[redacted]\"");
        StringAssert.Contains(simpleResult, "owner=visible");
        Assert.IsFalse(simpleResult.Contains("hello world", StringComparison.Ordinal));
        Assert.IsFalse(escapedResult.Contains("say", StringComparison.Ordinal));
        Assert.IsFalse(escapedResult.Contains("hello world", StringComparison.Ordinal));
        Assert.IsFalse(escapedResult.Contains("abc123", StringComparison.Ordinal));
        StringAssert.Contains(escapedResult, "\"password\":\"[redacted]\"");
        StringAssert.Contains(escapedResult, "\"accessToken\":\"[redacted]\"");
    }

    private static HomeAssistantEntityState State(
        string id,
        string value,
        IReadOnlyDictionary<string, string>? attributes = null) =>
        new(id, value, attributes ?? new Dictionary<string, string>(StringComparer.Ordinal),
            id.EndsWith("_charging_state", StringComparison.Ordinal)
                ? ["idle", "connected", "charging", "finished", "error", "lb_waiting"]
                : [], Now);

    private const string ChargerStatesJson = """
        [
          {"entity_id":"sensor.nx1_charging_state","state":"idle",
           "attributes":{"options":["idle","connected","charging","finished","error","lb_waiting"]},
           "last_reported":"2026-11-16T09:59:00Z"},
          {"entity_id":"sensor.nx1_power","state":"3600",
           "attributes":{"device_class":"power","unit_of_measurement":"W"},
           "last_reported":"2026-11-16T09:59:00Z"},
          {"entity_id":"sensor.nx1_session_energy","state":"1.2",
           "attributes":{"device_class":"energy","state_class":"total","unit_of_measurement":"kWh"},
           "last_reported":"2026-11-16T09:59:00Z"},
          {"entity_id":"switch.nx1_charge","state":"off","attributes":{}}
        ]
        """;

    private sealed class HomeAssistantTransport : IHomeAssistantTransport
    {
        private readonly Dictionary<string, Queue<HomeAssistantResponse>> routes = new(StringComparer.Ordinal);

        public bool StallWrites { get; init; }
        public List<HomeAssistantRequest> Requests { get; } = [];

        public void Queue(string route, params HomeAssistantResponse[] responses) =>
            routes[route] = new Queue<HomeAssistantResponse>(responses);

        public async Task<HomeAssistantResponse> SendAsync(
            HomeAssistantRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (StallWrites && request.Method == "POST"
                && request.Uri.AbsolutePath.Contains("/services/", StringComparison.Ordinal))
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            var key = request.Method + " " + request.Uri.AbsolutePath;
            return routes.TryGetValue(key, out var responses) && responses.TryDequeue(out var response)
                ? response
                : new HomeAssistantResponse(404, "{}");
        }

        public IHomeAssistantSocket OpenSocket(Uri url) =>
            throw new InvalidOperationException("No socket is needed by this fixture.");
    }

    private sealed class PriceTransport(Func<PriceRequest, PriceResponse> respond) : IPriceTransport
    {
        public Task<PriceResponse> SendAsync(PriceRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }

    private sealed class Timing : IHomeAssistantTiming
    {
        public DateTimeOffset Now => IntegrationParityEnergyPersistenceTests.Now;
        public List<TimeSpan> Delays { get; } = [];

        public Task DelayAsync(TimeSpan duration, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Delays.Add(duration);
            return Task.CompletedTask;
        }
    }
}
