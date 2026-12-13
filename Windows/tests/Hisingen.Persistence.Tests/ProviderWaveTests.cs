using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The provider-layer slice of the PROV-13…17 wave. Every fixture is sanitized inline JSON and a
/// recording fake is the only transport; no provider account is touched.
/// </summary>
[TestClass]
public sealed class ProviderWaveTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task HomeAssistantCurrentLimitUsesTheNumberSetValueServiceAndClamps()
    {
        var transport = new HomeAssistantFake(request => request.Uri.AbsolutePath switch
        {
            "/api/" => new HomeAssistantResponse(200, "{}"),
            "/api/config" => new HomeAssistantResponse(200,
                """{"location_name":"Home","time_zone":"Europe/Stockholm","version":"2026.12.0","components":[]}"""),
            "/api/services/number/set_value" => new HomeAssistantResponse(200, "{}"),
            _ => new HomeAssistantResponse(404, "{}")
        });
        var client = new HomeAssistantClient(new InMemoryCredentialStore(), transport);
        await client.SetUpAsync(new Uri("https://ha.example.invalid/"), "fixture-token");

        var sent = await client.SetCurrentLimitAsync("number.nx1_limit", 13.4, 6, 16);
        Assert.AreEqual(13d, sent, 1e-9);
        var write = transport.Requests.Last(request => request.Uri.AbsolutePath
            == "/api/services/number/set_value");
        Assert.AreEqual("POST", write.Method);
        using var body = JsonDocument.Parse(write.Body!);
        Assert.AreEqual("number.nx1_limit", body.RootElement.GetProperty("entity_id").GetString());
        Assert.AreEqual(13d, body.RootElement.GetProperty("value").GetDouble(), 1e-9);
        Assert.AreEqual(16d, HomeAssistantClient.ClampCurrentLimit(40, 6, 16), 1e-9);
        Assert.AreEqual(6d, HomeAssistantClient.ClampCurrentLimit(1, 6, 16), 1e-9);
    }

    [TestMethod]
    public async Task HomeAssistantSessionImportCallsTheComponentWithReturnResponse()
    {
        var transport = new HomeAssistantFake(request => request.Uri.AbsolutePath switch
        {
            "/api/" => new HomeAssistantResponse(200, "{}"),
            "/api/config" => new HomeAssistantResponse(200,
                """{"location_name":"Home","time_zone":"Europe/Stockholm","version":"2026.12.0","components":[]}"""),
            "/api/services/hisingen_home_charging/get_sessions" => new HomeAssistantResponse(200,
                """
                {"changed_states":[],"service_response":{"sessions":[
                  {"id":"NX1-1","started_at":"2026-12-08T22:00:00+01:00",
                   "ended_at":"2026-12-09T02:00:00+01:00","energy_kwh":7.2,"intervals":[]}
                ]}}
                """),
            _ => new HomeAssistantResponse(404, "{}")
        });
        var client = new HomeAssistantClient(new InMemoryCredentialStore(), transport);
        await client.SetUpAsync(new Uri("https://ha.example.invalid/"), "fixture-token");
        var plans = new HomeChargingPlanClient(client);

        var sessions = await plans.GetSessionsAsync("NX1", Now.AddDays(-2));

        Assert.AreEqual(1, sessions!.Count);
        Assert.AreEqual("homeassistant:NX1-1", sessions[0].Key);
        var request = transport.Requests.Last(item =>
            item.Uri.AbsolutePath == "/api/services/hisingen_home_charging/get_sessions");
        StringAssert.Contains(request.Uri.Query, "return_response");
        using var body = JsonDocument.Parse(request.Body!);
        Assert.AreEqual("NX1", body.RootElement.GetProperty("charger_id").GetString());
        Assert.IsTrue(body.RootElement.GetProperty("since").GetString()!.Length > 0);
    }

    [TestMethod]
    public void HomeAssistantCapturedSessionsDecodeVendorIdAndHourlyIntervals()
    {
        const string json = """
            {"changed_states":[],"service_response":{"sessions":[
              {"id":"NX1-2026-12-08T22:00:00","started_at":"2026-12-08T22:00:00+01:00",
               "ended_at":"2026-12-09T02:00:00+01:00","energy_kwh":7.2,"coarse":false,
               "intervals":[
                 {"start":"2026-12-08T22:00:00+01:00","end":"2026-12-08T23:00:00+01:00","kwh":3.1},
                 {"start":"2026-12-08T23:00:00+01:00","end":"2026-12-09T00:00:00+01:00","kwh":4.1}
               ]}
            ],"version":"1"}}
            """;

        var sessions = HomeChargingPlanClient.ParseSessions(json, "NX1");

        var session = sessions.Single();
        Assert.AreEqual("homeassistant:NX1-2026-12-08T22:00:00", session.Key);
        Assert.AreEqual(HomeChargingSessionKeyKind.VendorSessionId, session.KeyKind);
        Assert.AreEqual(7.2, session.EnergyKwh, 1e-9);
        Assert.AreEqual(2, session.Intervals.Count);
        Assert.AreEqual(3.1, session.Intervals[0].Kwh, 1e-9);
        Assert.AreEqual("home_assistant_capture", session.EnergySource);
        Assert.IsNotNull(session.EnergyProfileNote);
    }

    [TestMethod]
    public void HomeAssistantNormalizationExposesCableLockEnabledAndVehicleBattery()
    {
        var states = new[]
        {
            State("sensor.nx1_charging_state", "charging", ("friendly_name", "State")),
            State("sensor.nx1_power", "3.6", ("device_class", "power"), ("unit_of_measurement", "kW")),
            State("sensor.nx1_session_energy", "4.2", ("device_class", "energy"),
                ("state_class", "total"), ("unit_of_measurement", "kWh")),
            State("binary_sensor.nx1_charging_enabled", "on"),
            State("binary_sensor.nx1_cable_lock", "off", ("device_class", "lock")),
            State("sensor.nx1_vehicle_battery", "63", ("device_class", "battery"),
                ("unit_of_measurement", "%"))
        };
        var client = new HomeAssistantClient(new InMemoryCredentialStore(), new HomeAssistantFake(
            _ => new HomeAssistantResponse(200, "{}")));

        var snapshot = client.Normalize("NX1", states, Now, ChargerKind.HomeAssistant);

        Assert.AreEqual(true, snapshot.ChargingEnabled);
        Assert.AreEqual(true, snapshot.CableLocked, "A lock-class sensor is on when unlocked.");
        Assert.AreEqual(63d, snapshot.VehicleBatteryPercent);
    }

    [TestMethod]
    public void NexBlueScheduleKeepsRepeatDaysAndRejectsOutOfRange()
    {
        const string detail = """
            {"data":{"online":true,"role":0,"device_operator_type":1,
             "place_data":{"tz_id":"Europe/Stockholm"}}}
            """;
        const string schedule = """
            {"data":{"schedule_mode":2,"charge_schedules":[
              {"start_hour":22,"start_minute":0,"stop_hour":6,"stop_minute":30,
               "repeat_days":[1,2,3,4,5],"enabled":true,"schedule_current_limit":16},
              {"start_hour":7,"start_minute":0,"stop_hour":8,"stop_minute":0,
               "repeat_days":[1,9],"enabled":false}
            ]}}
            """;

        var parsed = NexBlueProvider.ParseSchedule(detail, schedule, "NX1");

        Assert.AreEqual(2, parsed.Items.Count);
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5 }, parsed.Items[0].RepeatDays!.ToArray());
        Assert.AreEqual(16, parsed.Items[0].ScheduleCurrentLimit);
        CollectionAssert.AreEqual(new[] { 1 }, parsed.Items[1].RepeatDays!.ToArray());
    }

    [TestMethod]
    public async Task NexBlueTimerWriteSendsRepeatDaysAndUsesTheDocumentedResult()
    {
        var transport = new PriceFake((request, _) => request.Uri.AbsolutePath switch
        {
            "/third_party/openapi/account/refresh_token" =>
                """{"access_token":"fixture-bearer","expires_in":3600}""",
            "/third_party/openapi/chargers/NB1/cmd/schedule" => """{"result":0}""",
            _ => "{}"
        });
        var provider = new NexBlueProvider(transport, "fixture-refresh", now: () => Now);

        await provider.WriteTimerAsync("NB1", new PlanChargerScheduleItem(
            22, 15, 6, 30, true, 16, [1, 2, 3, 4, 5]), 0);

        var write = transport.Requests.Single(request => request.Method == "PUT");
        using var body = JsonDocument.Parse(write.Body!);
        var item = body.RootElement.GetProperty("schedule_item");
        Assert.AreEqual(22, item.GetProperty("start_hour").GetInt32());
        Assert.AreEqual(15, item.GetProperty("start_minute").GetInt32());
        Assert.AreEqual(6, item.GetProperty("stop_hour").GetInt32());
        Assert.AreEqual(30, item.GetProperty("stop_minute").GetInt32());
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5 },
            item.GetProperty("repeat_days").EnumerateArray().Select(day => day.GetInt32()).ToArray());
        Assert.AreEqual(16, item.GetProperty("schedule_current_limit").GetInt32());
        Assert.AreEqual(0, body.RootElement.GetProperty("schedule_index").GetInt32());
    }

    [TestMethod]
    public async Task NexBlueSessionsAttachTheHourlyMeasurementProfile()
    {
        var start = new DateTimeOffset(2026, 12, 8, 22, 0, 0, TimeSpan.Zero);
        var transport = new PriceFake((request, _) => request.Uri.AbsolutePath switch
        {
            "/third_party/openapi/account/refresh_token" =>
                """{"access_token":"fixture-bearer","expires_in":3600}""",
            "/third_party/openapi/sessions/charger/NB1" => """
                {"data":[{"start_timestamp":1796767200000,"end_timestamp":1796774400000,
                 "consumption":5.5,"start_reason":"plugged","stop_reason":"full"}]}
                """,
            "/third_party/openapi/measurement/chargers/NB1" => """
                {"data":[
                  {"date":"2026-12-08T22:00:00Z","consumption":2.5},
                  {"date":"2026-12-08T23:00:00Z","consumption":3.0}
                ]}
                """,
            _ => "{}"
        });
        var provider = new NexBlueProvider(transport, "fixture-refresh", now: () => Now);

        var sessions = await provider.SessionsAsync("NB1", start, start.AddHours(3));

        Assert.AreEqual(1, sessions.Count);
        Assert.AreEqual(2, sessions[0].Intervals.Count);
        Assert.AreEqual(5.5, sessions[0].Intervals.Sum(interval => interval.Kwh), 1e-9);
        Assert.IsNotNull(sessions[0].EnergyProfileNote);
    }

    [TestMethod]
    public void NexBlueHourlyMeasurementRowsKeepOnlyRealDraws()
    {
        const string json = """
            {"data":[
              {"date":"2026-12-08T22:00:00Z","consumption":3.1},
              {"date":"2026-12-08T23:00:00Z","consumption":null},
              {"date":"2026-12-09T00:00:00Z","consumption":0},
              {"date":"2026-12-09T01:00:00Z","consumption":2.4}
            ]}
            """;

        var hours = NexBlueProvider.ParseHourlyEnergy(json);

        Assert.AreEqual(2, hours.Count);
        Assert.AreEqual(3.1, hours[0].Kwh, 1e-9);
        Assert.AreEqual(2.4, hours[1].Kwh, 1e-9);
        var intervals = HomeEnergyProfile.Intervals(hours,
            new DateTimeOffset(2026, 12, 8, 22, 15, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 9, 1, 30, 0, TimeSpan.Zero), 5.5);
        Assert.AreEqual(2, intervals!.Count);
        Assert.AreEqual(5.5, intervals.Sum(interval => interval.Kwh), 1e-9);
    }

    [TestMethod]
    public async Task TibberConsumptionAndProductionReadBackPagesAndKeepGaps()
    {
        var transport = new PriceFake((request, body) =>
        {
            if (body.Contains("viewer { homes", StringComparison.Ordinal))
            {
                return """
                    {"data":{"viewer":{"homes":[{"id":"home-1","timeZone":"Europe/Stockholm",
                     "currentSubscription":{"priceInfo":{"current":{"currency":"SEK"}}}}]}}}
                    """;
            }

            if (body.Contains("consumption(", StringComparison.Ordinal))
            {
                return body.Contains("\"before\"", StringComparison.Ordinal)
                    ? """
                      {"data":{"viewer":{"home":{"consumption":{"edges":[
                        {"cursor":"c2","node":{"from":"2026-12-08T00:00:00Z","to":"2026-12-08T01:00:00Z",
                         "consumption":1.5,"cost":2.1,"currency":"SEK"}}
                      ]}}}}}
                      """
                    : """
                      {"data":{"viewer":{"home":{"consumption":{"edges":[
                        {"cursor":"c1","node":{"from":"2026-12-09T00:00:00Z","to":"2026-12-09T01:00:00Z",
                         "consumption":2.5,"cost":3.2,"currency":"SEK"}}
                      ]}}}}}
                      """;
            }

            return """
                {"data":{"viewer":{"home":{"production":{"edges":[
                  {"cursor":"p1","node":{"from":"2026-12-09T00:00:00Z","to":"2026-12-09T01:00:00Z",
                   "production":4.2}}
                ]}}}}}
                """;
        });
        var client = TibberClient(transport, out _);
        await client.SetUpAsync("fixture-token", cancellationToken: default);

        var days = await client.FetchConsumptionAsync(
            "home-1", TibberEnergyResolution.Hourly,
            new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero));
        var production = await client.FetchProductionAsync(
            "home-1", TibberEnergyResolution.Hourly,
            new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero));

        Assert.AreEqual(2, days.Count);
        Assert.AreEqual(1.5, days[0].Kwh, 1e-9);
        Assert.AreEqual(2.1, days[0].Cost);
        Assert.AreEqual("SEK", days[0].Currency);
        Assert.AreEqual(1, production.Count);
        Assert.AreEqual(4.2, production[0].Kwh, 1e-9);
        Assert.AreEqual(2, transport.Requests.Count(request =>
            request.Body!.Contains("consumption(", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task TibberLiveStreamMetadataAndFrameAreReadWithoutFabricatingFields()
    {
        var transport = new PriceFake((_, body) => body.Contains("websocketSubscriptionUrl", StringComparison.Ordinal)
            ? """
              {"data":{"viewer":{"websocketSubscriptionUrl":"wss://api.tibber.com/v1-beta/gql/subscriptions",
               "home":{"features":{"realTimeConsumptionEnabled":true}}}}}
              """
            : body.Contains("viewer { homes", StringComparison.Ordinal)
                ? """
                  {"data":{"viewer":{"homes":[{"id":"home-1","timeZone":"Europe/Stockholm",
                   "currentSubscription":{"priceInfo":{"current":{"currency":"SEK"}}}}]}}}
                  """
                : "{}");
        var client = TibberClient(transport, out _);
        await client.SetUpAsync("fixture-token");
        var stream = await client.FetchLiveStreamAsync("home-1");

        Assert.IsTrue(stream.RealTimeEnabled);
        Assert.AreEqual("wss", stream.Url!.Scheme);

        var measurement = TibberPriceClient.ParseLiveFrame("""
            {"type":"next","payload":{"data":{"liveMeasurement":{
              "timestamp":"2026-12-09T12:00:00Z","power":1250,"powerProduction":3000,
              "currentL1":6.2,"currentL2":null,"currentL3":5.5,
              "voltagePhase1":230,"accumulatedConsumption":12.4,"accumulatedCost":18.5,
              "currency":"SEK"}}}}
            """);

        Assert.IsNotNull(measurement);
        Assert.AreEqual(1.25, measurement.ImportKw, 1e-9);
        Assert.AreEqual(3d, measurement.ProductionKw!.Value, 1e-9);
        Assert.AreEqual(6.2, measurement.PhaseCurrentsAmps![1]);
        Assert.AreEqual(12.4, measurement.AccumulatedConsumptionKwh);
        Assert.AreEqual("SEK", measurement.Currency);
        Assert.IsNull(TibberPriceClient.ParseLiveFrame("""{"type":"ping"}"""));
    }

    [TestMethod]
    public async Task TibberLiveClientAuthenticatesSubscribesAndReadsTheNextFrame()
    {
        var socket = new FakeTibberSocket();
        socket.Frames.Enqueue("""{"type":"connection_ack"}""");
        socket.Frames.Enqueue("""
            {"type":"next","payload":{"data":{"liveMeasurement":{
              "timestamp":"2026-12-09T12:00:00Z","power":900,"powerProduction":2000,
              "currentL1":4.0,"voltagePhase1":230,"currency":"SEK"}}}}
            """);
        var connector = new FakeTibberConnector(socket);

        using var live = await TibberLiveClient.OpenAsync(
            new Uri("wss://api.tibber.com/v1-beta/gql/subscriptions"), "fixture-token", "home-1",
            connector, default);
        var measurement = await live.ReadAsync();

        Assert.IsNotNull(measurement);
        Assert.AreEqual(0.9, measurement.ImportKw, 1e-9);
        Assert.AreEqual(2d, measurement.ProductionKw!.Value, 1e-9);
        StringAssert.Contains(socket.Sent[0], "connection_init");
        StringAssert.Contains(socket.Sent[0], "fixture-token");
        StringAssert.Contains(socket.Sent[1], "subscribe");
        StringAssert.Contains(socket.Sent[1], "home-1");
    }

    [TestMethod]
    public async Task TibberHandshakeWithoutAckIsBoundedByFrameBudget()
    {
        var socket = new FakeTibberSocket();
        for (var index = 0; index < 100; index++)
        {
            socket.Frames.Enqueue("""{"type":"ping"}""");
        }

        await Assert.ThrowsExactlyAsync<PriceProviderException>(() =>
            TibberLiveClient.OpenAsync(
                new Uri("wss://api.tibber.com/v1-beta/gql/subscriptions"), "fixture-token", "home-1",
                new FakeTibberConnector(socket), default));

        // connection_init plus at most the bounded pong replies: the subscribe is never sent.
        Assert.IsTrue(socket.Sent.Count <= 17, $"Sent {socket.Sent.Count} frames.");
        Assert.IsFalse(socket.Sent.Any(frame => frame.Contains("subscribe", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task TibberReadAsyncRefusesAStreamThatNeverYieldsAMeasurement()
    {
        var socket = new FakeTibberSocket();
        socket.Frames.Enqueue("""{"type":"connection_ack"}""");
        for (var index = 0; index < 100; index++)
        {
            socket.Frames.Enqueue("""{"type":"ping"}""");
        }

        socket.Frames.Enqueue("""
            {"type":"next","payload":{"data":{"liveMeasurement":{
              "timestamp":"2026-12-09T12:00:00Z","power":900,"currency":"SEK"}}}}
            """);
        using var live = await TibberLiveClient.OpenAsync(
            new Uri("wss://api.tibber.com/v1-beta/gql/subscriptions"), "fixture-token", "home-1",
            new FakeTibberConnector(socket), default);

        var refused = await Assert.ThrowsExactlyAsync<PriceProviderException>(() => live.ReadAsync());
        Assert.AreEqual(PriceFailure.Unreachable, refused.Error.Kind);
        // The cap bounds the pongs: connection_init + subscribe + at most the bounded pongs.
        Assert.IsTrue(socket.Sent.Count(frame => frame.Contains("pong", StringComparison.Ordinal)) <= 16,
            $"Sent {socket.Sent.Count} frames.");
        Assert.AreEqual(84, socket.Frames.Count,
            "Only the capped pings are consumed; the rest of the flood stays queued.");
        StringAssert.Contains(socket.Frames.ToArray()[^1], "liveMeasurement",
            "The measurement queued behind the ping flood must not be consumed.");
    }

    [TestMethod]
    public async Task TibberReadAsyncAnswersPingLightStreamsUntilTheMeasurement()
    {
        var socket = new FakeTibberSocket();
        socket.Frames.Enqueue("""{"type":"connection_ack"}""");
        for (var index = 0; index < 3; index++)
        {
            socket.Frames.Enqueue("""{"type":"ping"}""");
        }

        socket.Frames.Enqueue("""
            {"type":"next","payload":{"data":{"liveMeasurement":{
              "timestamp":"2026-12-09T12:00:00Z","power":900,"currency":"SEK"}}}}
            """);
        using var live = await TibberLiveClient.OpenAsync(
            new Uri("wss://api.tibber.com/v1-beta/gql/subscriptions"), "fixture-token", "home-1",
            new FakeTibberConnector(socket), default);

        var measurement = await live.ReadAsync();

        Assert.IsNotNull(measurement);
        Assert.AreEqual(0.9, measurement.ImportKw, 1e-9);
        Assert.AreEqual(3, socket.Sent.Count(frame => frame.Contains("pong", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task TibberOversizedFramesAreRejectedInHandshakeAndStream()
    {
        var handshakeSocket = new FakeTibberSocket();
        handshakeSocket.Frames.Enqueue(new string('x', TibberLiveClient.MaxFrameBytes + 1));

        await Assert.ThrowsExactlyAsync<PriceProviderException>(() =>
            TibberLiveClient.OpenAsync(
                new Uri("wss://api.tibber.com/v1-beta/gql/subscriptions"), "fixture-token", "home-1",
                new FakeTibberConnector(handshakeSocket), default));
        Assert.AreEqual(1, handshakeSocket.Sent.Count);

        var streamSocket = new FakeTibberSocket();
        streamSocket.Frames.Enqueue("""{"type":"connection_ack"}""");
        streamSocket.Frames.Enqueue(new string('x', TibberLiveClient.MaxFrameBytes + 1));
        using var live = await TibberLiveClient.OpenAsync(
            new Uri("wss://api.tibber.com/v1-beta/gql/subscriptions"), "fixture-token", "home-1",
            new FakeTibberConnector(streamSocket), default);

        await Assert.ThrowsExactlyAsync<PriceProviderException>(() => live.ReadAsync());
    }

    [TestMethod]
    public async Task TibberOpenAsyncHonoursCallerCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var socket = new FakeTibberSocket();
        socket.Frames.Enqueue("""{"type":"connection_ack"}""");

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            TibberLiveClient.OpenAsync(
                new Uri("wss://api.tibber.com/v1-beta/gql/subscriptions"), "fixture-token", "home-1",
                new FakeTibberConnector(socket), cancellation.Token));
    }

    [TestMethod]
    public async Task PerificRestoreReadsTheStoredGrantAndLatestPhaseLoad()
    {
        var store = new InMemoryCredentialStore();
        store.Write(new CredentialScope(PerificPriceClientOptions.DefaultProviderName,
            PerificPriceClientOptions.DefaultAccountId, CredentialGrant.ApiKey), "fixture-token");
        var transport = new PriceFake((request, _) => request.Uri.AbsolutePath switch
        {
            "/getaccountoverview" => """
                {"Items":[{"ItemType":"Phase","ItemId":"77","Name":"House",
                 "TimeZone":"Europe/Stockholm"}]}
                """,
            "/getlatestpackets" => """
                [{"ItemId":"77","LatestPackets":{
                  "PhaseRealTime":{"ts":1796817600000,"data":
                    {"iavg":[2.0,3.0,1.0],"uavg":[230,230,230]}},
                  "PhaseMinute":{"ts":1796817600000,"data":{"hwi":100,"hwo":10}},
                  "PhaseDay":{"ts":1796774400000,"data":{"hwi":10,"hwo":1}}}}]
                """,
            _ => "{}"
        });
        var client = new PerificPriceClient(store, transport, now: () => Now);

        var restored = await client.RestoreAsync();
        var latest = await client.FetchLatestAsync("77");

        Assert.IsNotNull(restored);
        Assert.AreEqual("77", restored.Meters.Single().Id);
        Assert.IsNotNull(latest);
        Assert.AreEqual(1_380d, latest.NetWatts, 1e-9);
        Assert.AreEqual(1.38, latest.ImportKw, 1e-9);
        Assert.AreEqual(0d, latest.ExportKw, 1e-9);
        Assert.AreEqual(100d, latest.ImportedKwh);
        Assert.IsTrue(latest.HasLiveReading);
    }

    [TestMethod]
    public void SolarAdvisorCoversThePlannedDrawFromCurrentExportAndPanels()
    {
        var start = Now;
        var forecast = new SolarForecast(
            [
                new SolarForecastPoint(start, 500, 500),
                new SolarForecastPoint(start.AddHours(1), 300, 320),
                new SolarForecastPoint(start.AddHours(2), 700, 760)
            ], TimeZoneInfo.Utc, Now.AddMinutes(-5));
        var array = new SolarArray(35, 180, Kwp: 5);
        var battery = new SolarAdvisorBattery(55, 80, Now.AddMinutes(-2), IsCached: false, IsCharging: false);
        var live = new TibberLiveMeasurement(Now.AddSeconds(-20), 500, ProductionW: 3_000);

        var result = SolarSurplusAdvisor.Evaluate(
            battery, drawKw: 1.5, SolarSurplusAdvisor.GridExport(live, null, null, Now),
            array, forecast, Now);

        Assert.AreEqual(SolarSurplusResultKind.Available, result.Kind);
        Assert.AreEqual(SolarSurplusAdvice.CoversPlannedDraw, result.Advice);
        Assert.AreEqual(2d, result.CurrentOutput!.Value.Kw, 1e-9);
        Assert.AreEqual(2.5, result.GridExport!.Value.Kw, 1e-9);
        Assert.IsNull(result.NextStrongerHour);

        var stale = SolarSurplusAdvisor.Evaluate(
            battery with { ReportedAt = Now.AddHours(-2) }, 1.5, result.GridExport,
            array, forecast, Now);
        Assert.AreEqual(SolarSurplusResultKind.NeedsBattery, stale.Kind);

        var full = SolarSurplusAdvisor.Evaluate(
            battery with { Percent = 80 }, 1.5, result.GridExport, array, forecast, Now);
        Assert.AreEqual(SolarSurplusResultKind.ChargeLimitReached, full.Kind);
    }

    private static TibberPriceClient TibberClient(PriceFake transport, out InMemoryCredentialStore store)
    {
        store = new InMemoryCredentialStore();
        return new TibberPriceClient(store, transport, now: () => Now);
    }

    private static HomeAssistantEntityState State(
        string id, string state, params (string Key, string Value)[] attributes) =>
        new(id, state,
            attributes.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
            [], Now);

    private sealed class HomeAssistantFake(Func<HomeAssistantRequest, HomeAssistantResponse> respond)
        : IHomeAssistantTransport
    {
        public List<HomeAssistantRequest> Requests { get; } = [];

        public Task<HomeAssistantResponse> SendAsync(
            HomeAssistantRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }

        public IHomeAssistantSocket OpenSocket(Uri url) =>
            throw new InvalidOperationException("No socket is opened by these fixtures.");
    }

    private sealed class PriceFake(Func<PriceRequest, string, string> respond) : IPriceTransport
    {
        public List<PriceRequest> Requests { get; } = [];

        public Task<PriceResponse> SendAsync(PriceRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var body = request.Body ?? string.Empty;
            return Task.FromResult(new PriceResponse(200, respond(request, body)));
        }
    }

    private sealed class FakeTibberConnector(FakeTibberSocket socket) : ITibberSocketConnector
    {
        public ITibberSocket Connect(Uri url)
        {
            Assert.AreEqual("wss", url.Scheme);
            return socket;
        }
    }

    private sealed class FakeTibberSocket : ITibberSocket
    {
        public Queue<string?> Frames { get; } = new();
        public List<string> Sent { get; } = [];

        public Task SendAsync(string text, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Sent.Add(text);
            return Task.CompletedTask;
        }

        public Task<string?> ReceiveAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Frames.Count > 0 ? Frames.Dequeue() : null);
        }

        public void Dispose()
        {
        }
    }
}
