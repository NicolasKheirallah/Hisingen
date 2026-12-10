using System.Buffers.Binary;
using System.Net;
using System.Text;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Provider details the Windows port still dropped: the OTA scheduler beside GetSoftwareInfo,
/// one health read per refresh, and the device-registry serial for Home Assistant chargers.
/// No test opens a socket or reads a real credential.
/// </summary>
[TestClass]
public sealed class ProviderParityTests
{
    private const string Vin = "YSMTEST0000000042";
    private const string Token = "fixture-access-token-not-real";
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task PolestarGarageDiscoveryNeedsOnlyTheAccountAndListsBothCars()
    {
        var transport = new PolestarTransport(uri =>
            uri.AbsolutePath.Contains("mystar-v2", StringComparison.Ordinal)
                ? PolestarHttpResponse.Json(200, """
                    {"data":{"getConsumerCarsV2":[
                      {"vin":"YSMTEST0000000001","modelName":"Polestar 2","modelYear":2024},
                      {"vin":"YSMTEST0000000001","modelName":"Polestar 3","modelYear":2025}
                    ]}}
                    """)
                : throw new InvalidOperationException("Discovery needs no vehicle request."));
        var tokens = new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero));
        tokens.Adopt(new TokenLifecycle.Grant("access", null, 3600), Now);
        var provider = new PolestarProvider(transport, new MemoryStore(), tokens, () => Now);

        var discovery = await provider.DiscoverAsync("account-1");

        Assert.AreEqual(2, discovery.Cars.Count);
        CollectionAssert.AreEquivalent(
            new[] { "YSMTEST0000000001", "YSMTEST0000000001" },
            discovery.Cars.Select(car => car.Vin.Value).ToArray());
    }

    [TestMethod]
    public async Task SoftwareReadUsesTheCurrentLocaleAndMergesTheSchedulerFields()
    {
        ProtoMessage? softwareRequest = null;
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Discovery();
            }

            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/GetSoftwareInfo", StringComparison.Ordinal))
            {
                return Reply(new ProtoWriter().Message(1, new ProtoWriter()
                    .String(1, "sw-downloaded")
                    .Int(4, 3)
                    .String(6, "P04.01")
                    .Message(2, new ProtoWriter().String(1, "Update").String(3, "Release notes"))).ToArray());
            }

            if (path.EndsWith("/GetSchedule", StringComparison.Ordinal))
            {
                return Reply(new ProtoWriter().Message(1, new ProtoWriter()
                    .Int(2, 90)
                    .Message(3, new ProtoWriter().Int(1, 1_790_000_000))
                    .String(4, "sw-scheduled")
                    .Int(5, 2)).ToArray());
            }

            if (path.EndsWith("/GetMyCars", StringComparison.Ordinal))
            {
                return Reply([]);
            }

            throw new InvalidOperationException("Feature gates should skip " + request.RequestUri);
        });
        var client = new PolestarCarDataClient(new PolestarCommandClient(
            new HttpClient(handler), zone: TimeZoneInfo.Utc), locale: () => "sv-SE");

        var data = await client.ReadAsync(Vin, Token, null,
            new HashSet<string> { AppFeatures.Id(AppFeature.SoftwareUpdates) }, default);

        var softwareBody = handler.Bodies.Single(pair =>
            pair.Key.EndsWith("/GetSoftwareInfo", StringComparison.Ordinal)).Value;
        softwareRequest = ProtoMessage.TryParse(softwareBody[5..]);
        Assert.IsNotNull(softwareRequest);
        Assert.AreEqual("sv-SE", Encoding.UTF8.GetString(softwareRequest!.Data(2)!));
        Assert.IsNotNull(data.Software);
        Assert.AreEqual("P04.01", data.Software!.Version);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1_790_000_000), data.Software.ScheduledAt);
        Assert.AreEqual(90, data.Software.ScheduleRelativeMinutes);
        Assert.AreEqual(2, data.Software.ScheduleSetBy);
        Assert.AreEqual("sw-scheduled", data.Software.SoftwareId);
    }

    [TestMethod]
    public async Task EmptyOptionalReadIsQuietAndStandsDownForAnHour()
    {
        var now = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var requested = 0;
        var diagnostics = new List<string>();
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Discovery();
            }

            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/GetPreCleaning", StringComparison.Ordinal)
                || path.EndsWith("/GetLatestDashboard", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref requested);
                return Reply([]);
            }

            throw new InvalidOperationException("Unexpected optional read " + path);
        });
        var client = new PolestarCarDataClient(
            new PolestarCommandClient(new HttpClient(handler), zone: TimeZoneInfo.Utc),
            diagnostics.Add, now: () => now);
        var features = new HashSet<string>
        {
            AppFeatures.Id(AppFeature.AirQuality),
            AppFeatures.Id(AppFeature.ConnectivityDiagnostics)
        };

        var first = await client.ReadAsync(Vin, Token, null, features, default);

        Assert.IsNull(first.AirQuality);
        Assert.IsNull(first.Connectivity);
        Assert.AreEqual(2, Volatile.Read(ref requested));
        Assert.AreEqual(0, diagnostics.Count);

        now = now.AddMinutes(30);
        var second = await client.ReadAsync(Vin, Token, null, features, default);

        Assert.IsNull(second.AirQuality);
        Assert.IsNull(second.Connectivity);
        Assert.AreEqual(2, Volatile.Read(ref requested));
        Assert.AreEqual(0, diagnostics.Count);
    }

    [TestMethod]
    public async Task ExplicitlyUnsupportedCapabilitiesSkipTheirReads()
    {
        var calls = new List<string>();
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Discovery();
            }

            var path = request.RequestUri!.AbsolutePath;
            calls.Add(path);
            if (path.EndsWith("/GetMyCars", StringComparison.Ordinal))
            {
                return Reply([]);
            }

            throw new InvalidOperationException("A gated read should not run: " + path);
        });
        var client = new PolestarCarDataClient(
            new PolestarCommandClient(new HttpClient(handler), zone: TimeZoneInfo.Utc));
        var features = new HashSet<string>
        {
            AppFeatures.Id(AppFeature.AirQuality),
            AppFeatures.Id(AppFeature.SoftwareUpdates),
            AppFeatures.Id(AppFeature.TripMeters)
        };
        var capabilities = new Dictionary<VehicleCapability, bool>
        {
            [VehicleCapability.PreCleaning] = false,
            [VehicleCapability.SoftwareStatus] = false,
            [VehicleCapability.SoftwareInstallControl] = false,
            [VehicleCapability.TripMeters] = false
        };

        var data = await client.ReadAsync(
            Vin, Token, null, features, default, capabilities);

        Assert.IsNull(data.AirQuality);
        Assert.IsNull(data.Software);
        Assert.AreEqual(1, calls.Count);
        Assert.IsTrue(calls[0].EndsWith("/GetMyCars", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task OtaCommandDiscoveryAlsoUsesTheCurrentLocale()
    {
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Discovery();
            }

            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/GetSoftwareInfo", StringComparison.Ordinal))
            {
                return Reply(new ProtoWriter().Message(1,
                    new ProtoWriter().String(1, "sw-install").Int(4, 3)).ToArray());
            }

            if (path.EndsWith("/GetSchedule", StringComparison.Ordinal))
            {
                return Reply(new ProtoWriter().Message(1,
                    new ProtoWriter().Int(1, 2).String(4, "sw-install")).ToArray());
            }

            return Reply(new ProtoWriter().Message(1, new ProtoWriter().Int(1, 1)).ToArray());
        });
        var client = new PolestarCommandClient(new HttpClient(handler), zone: TimeZoneInfo.Utc,
            softwareLocale: () => "de-DE");

        var result = await client.SendAsync(CommandCase.InstallOtaNow, Vin,
            new Dictionary<string, string>(), new PolestarCommandTokens(Token, Token));

        Assert.IsTrue(result.Accepted);
        var body = handler.Bodies.Single(pair =>
            pair.Key.EndsWith("/GetSoftwareInfo", StringComparison.Ordinal)).Value;
        var request = ProtoMessage.TryParse(body[5..]);
        Assert.IsNotNull(request);
        Assert.AreEqual("de-DE", Encoding.UTF8.GetString(request!.Data(2)!));
    }

    [TestMethod]
    public async Task HealthIsReadOnceAndFeedsBothTheNowReadingsAndTheCarDetail()
    {
        var healthRequests = 0;
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Discovery();
            }

            if (request.RequestUri!.AbsolutePath.EndsWith("/GetHealth", StringComparison.Ordinal))
            {
                healthRequests++;
                return Reply(new ProtoWriter().String(2, Vin).Message(3, new ProtoWriter()
                    .Message(1, new ProtoWriter().Int(1, 1_790_000_000))
                    .Int(2, 120)
                    .Int(3, 90)
                    .Int(4, 8000)
                    .Int(9, 2)
                    .Int(14, 2)
                    .Int(38, 2)
                    .Float(39, 182)).ToArray());
            }

            throw new InvalidOperationException("Only GetHealth is enabled.");
        });
        var commandClient = new PolestarCommandClient(new HttpClient(handler), zone: TimeZoneInfo.Utc);
        var enabled = new HashSet<string> { AppFeatures.Id(AppFeature.TyreAndWarnings) };

        var nowRead = await new PolestarNowClient(commandClient)
            .ReadDetailedAsync(Vin, Token, enabled, default);
        var carData = await new PolestarCarDataClient(commandClient)
            .ReadAsync(Vin, Token, null, enabled, default);

        Assert.AreEqual(1, healthRequests);
        Assert.AreEqual(182d, nowRead.Values[NowTelemetry.TyrePressure("frontLeft")]);
        Assert.AreEqual(90d, nowRead.Values["daysToService"]);
        Assert.IsNotNull(nowRead.Health);
        Assert.AreEqual(120, nowRead.Health!.EngineHoursToService);
        Assert.IsTrue(nowRead.Health.LowVoltageWarning);
        CollectionAssert.Contains(nowRead.Health.FailedLights!.ToArray(), "Left brake light");
        Assert.IsNull(carData.Health, "The car data client must not decode a second health reply.");
    }

    [TestMethod]
    public async Task VolvoDiagnosticsKeepsThePreferredWorkshopAndLeavesMissingFieldsUnknown()
    {
        var transport = new VolvoTransport();
        transport.Set("/energy", 200, """{"data":{"batteryChargeLevel":{"value":68}}}""");
        transport.Set("/status", 200, """{"data":{"odometer":{"value":42317}}}""");
        transport.Set("/now-status/diagnostics", 200, """
            {"data":{"workshopName":{"value":"Volvo City"},"workshopId":{"value":"W-42"}}}
            """);
        var provider = new VolvoProvider(transport, new MemoryStore(),
            new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero)),
            () => Now, fixtureMode: true);
        var scope = new VolvoRequestScope("account-1", Vin);

        var read = await provider.ReadTelemetryDetailedAsync(scope, default,
            new HashSet<string> { AppFeatures.Id(AppFeature.VehicleHealth) });

        Assert.IsNotNull(read.Details);
        Assert.AreEqual("Volvo City", read.Details!.PreferredWorkshopName);
        Assert.AreEqual("W-42", read.Details.PreferredWorkshopId);
        Assert.AreEqual(read.Details, provider.Details(Vin));
    }

    [TestMethod]
    public async Task VolvoDiagnosticsWithoutWorkshopFieldsLeavesThemUnknown()
    {
        var transport = new VolvoTransport();
        transport.Set("/energy", 200, """{"data":{"batteryChargeLevel":{"value":68}}}""");
        transport.Set("/status", 200, """{"data":{"odometer":{"value":42317}}}""");
        transport.Set("/now-status/diagnostics", 200, """
            {"data":{"workshopName":{"value":"null"},"serviceWarning":{"value":"NO_WARNING"}}}
            """);
        var provider = new VolvoProvider(transport, new MemoryStore(),
            new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero)),
            () => Now, fixtureMode: true);

        var read = await provider.ReadTelemetryDetailedAsync(
            new VolvoRequestScope("account-1", Vin), default,
            new HashSet<string> { AppFeatures.Id(AppFeature.VehicleHealth) });

        Assert.IsNull(read.Details?.PreferredWorkshopName);
        Assert.IsNull(read.Details?.PreferredWorkshopId);
        Assert.IsNull(provider.Details(Vin));
    }

    [TestMethod]
    public async Task HomeAssistantUsesTheDeviceSerialForANexBlueChargerWhenTheRegistryAnswers()
    {
        var transport = new HaTransport();
        var credentials = new MemoryStore();
        var client = new HomeAssistantClient(credentials, transport);
        await client.SetUpAsync(new Uri("https://ha.example.invalid/"), "fixture-long-lived-token");

        var discovery = await client.DiscoverAsync();

        var charger = discovery.Chargers.Single(item => item.Kind == ChargerKind.NexBlue);
        Assert.AreEqual("NX-SERIAL-7", charger.Id);
        Assert.AreEqual("NexBlue Wallbox", charger.Name);
        Assert.IsNotNull(charger.Entities.Power, "Power units such as KW match case-insensitively.");
    }

    [TestMethod]
    public async Task HomeAssistantKeepsThePrefixOnlyWithoutADeviceSerial()
    {
        var transport = new HaTransport { TemplateForbidden = true };
        var client = new HomeAssistantClient(new MemoryStore(), transport);
        await client.SetUpAsync(new Uri("https://ha.example.invalid/"), "fixture-long-lived-token");

        var discovery = await client.DiscoverAsync();

        var charger = discovery.Chargers.Single(item => item.Kind == ChargerKind.NexBlue);
        Assert.AreEqual("nx1", charger.Id);
        Assert.IsFalse(discovery.UsedDeviceRegistry);
    }

    private static byte[] Frame(byte[] message)
    {
        var frame = new byte[5 + message.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1, 4), (uint)message.Length);
        message.CopyTo(frame, 5);
        return frame;
    }

    private static HttpResponseMessage Reply(byte[] message)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Frame(message))
        };
        response.TrailingHeaders.TryAddWithoutValidation("grpc-status", "0");
        return response;
    }

    private static HttpResponseMessage Discovery() => new(HttpStatusCode.OK)
    {
        Content = new StringContent("{\"c3\":{\"grpcHost\":\"c3.example.invalid\",\"grpcPort\":443}}")
    };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Bodies { get; } = new(StringComparer.Ordinal);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var body = request.Content is null
                ? []
                : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (request.RequestUri is { } uri)
            {
                Bodies[uri.AbsolutePath] = body;
            }

            return respond(request);
        }
    }

    private sealed class MemoryStore : IProtectedCredentialStore
    {
        private readonly Dictionary<CredentialScope, string> values = [];

        public string? Read(CredentialScope scope) => values.GetValueOrDefault(scope);

        public void Write(CredentialScope scope, string secret) => values[scope] = secret;

        public bool Delete(CredentialScope scope) => values.Remove(scope);

        public int DeleteAccount(string provider, string accountId) =>
            values.Keys.Where(scope => scope.Provider == provider && scope.AccountId == accountId)
                .Select(scope => values.Remove(scope) ? 1 : 0).Sum();
    }

    private sealed class PolestarTransport(Func<Uri, PolestarHttpResponse> respond) : IPolestarTransport
    {
        public Task<PolestarHttpResponse> SendAsync(
            Uri uri, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(uri));
        }
    }

    private sealed class VolvoTransport : IVolvoTransport
    {
        private readonly Dictionary<string, VolvoHttpResponse> responses = new(StringComparer.Ordinal);

        public void Set(string path, int status, string? body) =>
            responses[path] = new VolvoHttpResponse(status, body);

        public Task<VolvoHttpResponse> SendAsync(
            string path, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responses.TryGetValue(path, out var response)
                ? response
                : new VolvoHttpResponse(404, null));
        }
    }

    private sealed class HaTransport : IHomeAssistantTransport
    {
        public bool TemplateForbidden { get; init; }

        public Task<HomeAssistantResponse> SendAsync(
            HomeAssistantRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = request.Uri.AbsolutePath;
            if (path == "/api/states")
            {
                return Task.FromResult(new HomeAssistantResponse(200, """
                    [
                      {"entity_id":"sensor.nx1_charging_state","state":"idle","attributes":
                        {"options":["idle","connected","charging","finished","error","lb_waiting","delay_waiting","ev_waiting"]},
                       "last_reported":"2026-11-29T11:59:00Z"},
                      {"entity_id":"sensor.nx1_power","state":"7.4","attributes":
                        {"device_class":"power","unit_of_measurement":"KW"},"last_reported":"2026-11-29T11:59:00Z"},
                      {"entity_id":"sensor.nx1_session_energy","state":"4.2","attributes":
                        {"device_class":"energy","state_class":"total"},"last_reported":"2026-11-29T11:59:00Z"},
                      {"entity_id":"switch.nx1_charge","state":"off","attributes":{},"last_reported":"2026-11-29T11:59:00Z"}
                    ]
                    """));
            }

            if (path == "/api/config")
            {
                return Task.FromResult(new HomeAssistantResponse(200,
                    """{"location_name":"Home","time_zone":"Europe/Stockholm","version":"2026.11.0","components":["nexblue"]}"""));
            }

            if (path == "/api/")
            {
                return Task.FromResult(new HomeAssistantResponse(200, "{}"));
            }

            if (path == "/api/template")
            {
                return Task.FromResult(TemplateForbidden
                    ? new HomeAssistantResponse(403, "{}")
                    : new HomeAssistantResponse(200, """
                        [
                          {"entity_id":"sensor.nx1_charging_state","device_id":"nx-device","name":"Wallbox",
                           "manufacturer":"NexBlue","model":"One","serial":"NX-SERIAL-7"},
                          {"entity_id":"sensor.nx1_power","device_id":"nx-device","name":"Wallbox",
                           "manufacturer":"NexBlue","model":"One","serial":"NX-SERIAL-7"},
                          {"entity_id":"sensor.nx1_session_energy","device_id":"nx-device","name":"Wallbox",
                           "manufacturer":"NexBlue","model":"One","serial":"NX-SERIAL-7"},
                          {"entity_id":"switch.nx1_charge","device_id":"nx-device","name":"Wallbox",
                           "manufacturer":"NexBlue","model":"One","serial":"NX-SERIAL-7"}
                        ]
                        """));
            }

            return Task.FromResult(new HomeAssistantResponse(404, "{}"));
        }

        public IHomeAssistantSocket OpenSocket(Uri url) =>
            throw new NotSupportedException("Discovery does not open a socket.");
    }
}
