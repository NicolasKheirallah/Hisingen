using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Direct charger adapters (Easee, Zaptec, NexBlue) and the session import they feed. Every
/// payload is a small sanitized fake; nothing opens a socket.
/// </summary>
[TestClass]
public sealed class DirectChargerEnergyTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void ThrottleCarriesServerRetryDelay()
    {
        var wait = TimeSpan.FromMinutes(22);
        var failure = Assert.ThrowsExactly<DirectChargerException>(() => DirectChargerSession.Check(429, null, wait));
        Assert.AreEqual(wait, failure.RetryAfter);
    }

    [TestMethod]
    public void EaseeChargerListSkipsAnEqualizer()
    {
        var chargers = EaseeProvider.ParseChargers("""
            [{"id":"EH123","name":"Driveway","productCode":1},
             {"id":"EQ1","name":"Equalizer","productCode":1000}]
            """);

        Assert.AreEqual(1, chargers.Count);
        Assert.AreEqual("EH123", chargers[0].Id);
        Assert.AreEqual("Driveway", chargers[0].Name);
    }

    [TestMethod]
    public void EaseeTelemetryFoldsObservationsIntoTheCardsState()
    {
        var json = """
            {"observations":[
              {"id":109,"value":3},{"id":120,"value":4.2},{"id":121,"value":5.5},
              {"id":124,"value":1200},{"id":48,"value":16},{"id":103,"value":true},
              {"id":38,"value":3},{"id":141,"value":1},{"id":250,"value":true},
              {"id":104,"value":16},{"id":96,"value":0}
            ]}
            """;

        var telemetry = EaseeProvider.ParseTelemetry(json, Now);

        Assert.AreEqual(HomeChargerStatus.Charging, telemetry.State);
        Assert.AreEqual(4.2, telemetry.PowerKw!.Value.Value, 1e-9);
        Assert.AreEqual(5.5, telemetry.SessionEnergyKwh!.Value.Value, 1e-9);
        Assert.AreEqual(1200, telemetry.LifetimeEnergyKwh!.Value.Value, 1e-9);
        Assert.AreEqual(16, telemetry.CurrentLimitAmps!.Value.Value, 1e-9);
        Assert.AreEqual(16, telemetry.CableLimitAmps!.Value.Value, 1e-9);
        Assert.AreEqual(HomeChargerPhaseMode.ThreePhase, telemetry.PhaseMode!.Value.Value);
        Assert.AreEqual(HomeChargerNetwork.Wifi, telemetry.Network!.Value.Value);
        Assert.IsTrue(telemetry.CableLocked!.Value.Value);
        Assert.IsTrue(telemetry.ChargingEnabled!.Value.Value);
        Assert.AreEqual(Now, telemetry.Status!.Value.Timestamp);
    }

    [TestMethod]
    public void EaseeStatusExplainsAWaitingCarAPauseAndAnOfflineCharger()
    {
        Assert.AreEqual(HomeChargerStatus.WaitingForPower,
            EaseeProvider.MapStatus(2, 1, 16));
        Assert.AreEqual(HomeChargerStatus.DelayedStart,
            EaseeProvider.MapStatus(2, 54, 16));
        Assert.AreEqual(HomeChargerStatus.PluggedIn,
            EaseeProvider.MapStatus(2, null, 0));
        Assert.AreEqual(HomeChargerStatus.WaitingForVehicle,
            EaseeProvider.MapStatus(2, null, 16));
        Assert.AreEqual(HomeChargerStatus.Finished, EaseeProvider.MapStatus(4, null, 16));
        Assert.AreEqual(HomeChargerStatus.Error, EaseeProvider.MapStatus(5, null, 16));
        Assert.AreEqual(HomeChargerStatus.Unrecognised, EaseeProvider.MapStatus(99, null, 16));

        var offline = EaseeProvider.ParseTelemetry(
            """{"observations":[{"id":109,"value":1},{"id":250,"value":false}]}""", Now);
        Assert.AreEqual(HomeChargerStatus.Unavailable, offline.State);
        Assert.IsNull(offline.PowerKw);
    }

    [TestMethod]
    public void EaseeSessionsKeepOnlyCompleteMeasuredSessions()
    {
        var json = """
            [{"id":123,"isComplete":true,"kiloWattHours":12.4,
              "firstEnergyTransferPeriodStarted":"2026-11-15T22:00:00Z",
              "lastEnergyTransferPeriodEnd":"2026-11-16T02:00:00Z",
              "carConnected":"2026-11-15T21:50:00Z","carDisconnected":"2026-11-16T02:10:00Z"},
             {"id":124,"isComplete":false,"kiloWattHours":3.0,
              "carConnected":"2026-11-16T03:00:00Z","carDisconnected":"2026-11-16T04:00:00Z"},
             {"id":125,"isComplete":true,"kiloWattHours":0.001,
              "carConnected":"2026-11-16T03:00:00Z","carDisconnected":"2026-11-16T04:00:00Z"}]
            """;

        var sessions = EaseeProvider.ParseSessions(json, "EH123");

        Assert.AreEqual(1, sessions.Count);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 15, 22, 0, 0, TimeSpan.Zero), sessions[0].StartedAt);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 16, 2, 0, 0, TimeSpan.Zero), sessions[0].EndedAt);
        Assert.AreEqual(12.4, sessions[0].EnergyKwh, 1e-9);
        Assert.AreEqual(HomeChargingSessionKeyKind.VendorSessionId, sessions[0].KeyKind);
        StringAssert.Contains(sessions[0].Key, "EH123");
    }

    [TestMethod]
    public void ZaptecTelemetryReadsStatesAndPairsPhases()
    {
        var json = """
            [{"stateId":710,"valueAsString":"3"},
             {"stateId":513,"valueAsString":"4100"},
             {"stateId":553,"valueAsString":"7.5"},
             {"stateId":708,"valueAsString":"16"},
             {"stateId":501,"valueAsString":"230"},{"stateId":507,"valueAsString":"10"},
             {"stateId":502,"valueAsString":"231"},{"stateId":508,"valueAsString":"11"},
             {"stateId":519,"valueAsString":"4"},{"stateId":150,"valueAsString":"wifi"},
             {"stateId":-2,"valueAsString":"true"}]
            """;

        var telemetry = ZaptecProvider.ParseTelemetry(json, Now);

        Assert.AreEqual(HomeChargerStatus.Charging, telemetry.State);
        Assert.AreEqual(4.1, telemetry.PowerKw!.Value.Value, 1e-9);
        Assert.AreEqual(7.5, telemetry.SessionEnergyKwh!.Value.Value, 1e-9);
        Assert.AreEqual(2, telemetry.Phases!.Value.Value.Count, "A phase without both readings stays out.");
        Assert.AreEqual(230d, telemetry.Phases.Value.Value[0].Volts, 1e-9);
        Assert.AreEqual(HomeChargerPhaseMode.ThreePhase, telemetry.PhaseMode!.Value.Value);
        Assert.AreEqual(HomeChargerNetwork.Wifi, telemetry.Network!.Value.Value);
    }

    [TestMethod]
    public void ZaptecStateAndScheduleRulesDoNotInventEvents()
    {
        Assert.AreEqual(HomeChargerStatus.Unplugged, ZaptecProvider.MapStatus(1, null, false));
        Assert.AreEqual(HomeChargerStatus.DelayedStart, ZaptecProvider.MapStatus(2, null, true));
        Assert.AreEqual(HomeChargerStatus.PluggedIn, ZaptecProvider.MapStatus(5, true, false));
        Assert.AreEqual(HomeChargerStatus.Finished, ZaptecProvider.MapStatus(5, false, false));
        Assert.IsFalse(ZaptecProvider.IsScheduled("0", Now));
        Assert.IsFalse(ZaptecProvider.IsScheduled(null, Now));
        Assert.IsTrue(ZaptecProvider.IsScheduled("2026-11-16T18:00:00Z", Now));
        Assert.IsFalse(ZaptecProvider.IsScheduled("2026-11-16T10:00:00Z", Now));

        Assert.AreEqual(HomeChargerPhaseMode.SinglePhase, ZaptecProvider.ParsePhaseMode("5"));
        Assert.AreEqual(HomeChargerPhaseMode.ThreePhase, ZaptecProvider.ParsePhaseMode("9"));
        Assert.IsNull(ZaptecProvider.ParsePhaseMode("7"));
        Assert.AreEqual(HomeChargerNetwork.Mobile, ZaptecProvider.ParseNetwork("LTE"));
        Assert.IsNull(ZaptecProvider.ParseNetwork("PLC"));
    }

    [TestMethod]
    public void ZaptecIntervalsTurnCumulativeReadingsIntoEnergy()
    {
        var start = new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
        using var document = System.Text.Json.JsonDocument.Parse("""
            [{"timestamp":"2026-11-16T01:00:00Z","energy":10},
             {"timestamp":"2026-11-16T02:00:00Z","energy":14}]
            """);

        var intervals = ZaptecProvider.Intervals(document.RootElement, start, start.AddHours(3));

        Assert.AreEqual(2, intervals.Count);
        Assert.AreEqual(start, intervals[0].Start);
        Assert.AreEqual(10d, intervals[0].Kwh, 1e-9);
        Assert.AreEqual(start.AddHours(1), intervals[1].Start);
        Assert.AreEqual(4d, intervals[1].Kwh, 1e-9);
        Assert.AreEqual(TimeSpan.FromHours(1), intervals[1].End - intervals[1].Start);
    }

    [TestMethod]
    public void NexBlueReadsChargersStatusAndSessions()
    {
        var chargers = NexBlueProvider.ParseChargers(
            """{"data":[{"serial_number":"NB1"},{"serial_number":""}]}""");
        Assert.AreEqual(1, chargers.Count);
        Assert.AreEqual("NB1", chargers[0].Id);

        var telemetry = NexBlueProvider.ParseTelemetry("""
            {"charging_state":2,"power":6.1,"energy":8.2,"current_limit":16,
             "is_disable":false,"is_lock":true,"voltage_list":[230,231,229],
             "current_list":[9,10,9],"phase_charging":2,"network_status":1,
             "cable_current_limit":32,"circuit_fuse":25}
            """, Now);
        Assert.AreEqual(HomeChargerStatus.Charging, telemetry.State);
        Assert.AreEqual(6.1, telemetry.PowerKw!.Value.Value, 1e-9);
        Assert.AreEqual(3, telemetry.Phases!.Value.Value.Count);
        Assert.AreEqual(HomeChargerPhaseMode.ThreePhase, telemetry.PhaseMode!.Value.Value);
        Assert.AreEqual(HomeChargerNetwork.Wifi, telemetry.Network!.Value.Value);
        Assert.IsTrue(telemetry.CableLocked!.Value.Value);
        Assert.IsTrue(telemetry.ChargingEnabled!.Value.Value);

        var sessions = NexBlueProvider.ParseSessions("""
            {"data":[{"start_timestamp":1794787200000,"end_timestamp":1794798000000,
                      "consumption":9.5,"start_reason":"plugged","stop_reason":"full"}]}
            """, "NB1");
        Assert.AreEqual(1, sessions.Count);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.Zero), sessions[0].StartedAt);
        Assert.AreEqual(9.5, sessions[0].EnergyKwh, 1e-9);
        Assert.AreEqual(HomeChargingSessionKeyKind.VendorWindow, sessions[0].KeyKind);
        Assert.AreEqual("full", sessions[0].StopReason);
    }

    [TestMethod]
    public void NexBlueScheduleReadsTheSiteClockAndTimerItems()
    {
        var schedule = NexBlueProvider.ParseSchedule(
            """
            {"data":{"online":true,"role":0,"device_operator_type":1,
                     "place_data":{"country":"SE","tz_id":"Europe/Stockholm"}}}
            """,
            """
            {"data":{"schedule_mode":2,"charge_schedules":[
                {"start_hour":1,"start_minute":30,"stop_hour":5,"stop_minute":0,
                 "repeat_days":[1,2],"enabled":true,"schedule_current_limit":16},
                {"start_hour":24,"start_minute":0,"stop_hour":5,"stop_minute":0,
                 "repeat_days":[],"enabled":true}
            ]}}
            """,
            "NB1");

        Assert.AreEqual("nexblue", schedule.Source);
        Assert.AreEqual("Europe/Stockholm", schedule.TimeZoneId);
        Assert.AreEqual(1, schedule.Items.Count, "An impossible clock time is dropped, not repaired.");
        Assert.AreEqual(1, schedule.Items[0].StartHour);
        Assert.AreEqual(30, schedule.Items[0].StartMinute);
        Assert.AreEqual(5, schedule.Items[0].StopHour);
        Assert.AreEqual(16, schedule.Items[0].ScheduleCurrentLimit);
        Assert.IsTrue(schedule.Items[0].Enabled);
    }

    [TestMethod]
    public void NexBlueScheduleRefusesAnOfflineRestrictedOrForeignModeCharger()
    {
        var offline = Assert.ThrowsExactly<DirectChargerException>(() =>
            NexBlueProvider.ParseSchedule(
                """{"online":false,"role":0,"device_operator_type":1,"place_data":{"tz_id":"Europe/Stockholm"}}""",
                """{"schedule_mode":2,"charge_schedules":[]}""", "NB1"));
        Assert.AreEqual(DirectChargerFailure.ChargerOffline, offline.Failure);

        var restricted = Assert.ThrowsExactly<DirectChargerException>(() =>
            NexBlueProvider.ParseSchedule(
                """{"online":true,"role":2,"device_operator_type":1,"place_data":{"tz_id":"Europe/Stockholm"}}""",
                """{"schedule_mode":2,"charge_schedules":[]}""", "NB1"));
        Assert.AreEqual(DirectChargerFailure.Forbidden, restricted.Failure);

        var foreignMode = Assert.ThrowsExactly<DirectChargerException>(() =>
            NexBlueProvider.ParseSchedule(
                """{"online":true,"role":0,"device_operator_type":1,"place_data":{"tz_id":"Europe/Stockholm"}}""",
                """{"schedule_mode":1,"charge_schedules":[]}""", "NB1"));
        Assert.AreEqual(DirectChargerFailure.Rejected, foreignMode.Failure);
    }

    [TestMethod]
    public async Task NexBlueCommandAcceptsAnIntegerZeroOrTheSuccessString()
    {
        var answers = new Queue<string>(["""{"result":0}""", """{"result":"success"}"""]);
        var transport = new FakeTransport(request =>
            request.Uri.AbsolutePath.EndsWith("/account/refresh_token", StringComparison.Ordinal)
                ? RefreshGrant("refresh-next")
                : new PriceResponse(200, answers.Dequeue()));
        var provider = new NexBlueProvider(transport, "refresh-1", now: () => Now);

        await provider.SendAsync(
            HomeChargerCommandKind.Start, "NB1", new HomeChargerTelemetry(), default);
        await provider.SendAsync(
            HomeChargerCommandKind.Pause, "NB1", new HomeChargerTelemetry(), default);

        Assert.AreEqual(0, answers.Count);
        Assert.AreEqual(2, transport.Requests.Count(request =>
            request.Uri.AbsolutePath.Contains("/cmd/", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task NexBlueCommandMapsTheVendorRejectionResults()
    {
        var cases = new (string Body, DirectChargerFailure Failure, int Status, string? Message)[]
        {
            ("""{"result":2}""", DirectChargerFailure.Forbidden, 0, null),
            ("""{"result":3}""", DirectChargerFailure.Rejected, 200,
                "The charger's safety self-test failed."),
            ("""{"result":4}""", DirectChargerFailure.Rejected, 200,
                "Charging is disabled on this charger."),
            ("""{"result":5}""", DirectChargerFailure.Rejected, 200,
                "Another user is using this charger.")
        };

        foreach (var item in cases)
        {
            var transport = new FakeTransport(request =>
                request.Uri.AbsolutePath.EndsWith("/account/refresh_token", StringComparison.Ordinal)
                    ? RefreshGrant("refresh-next")
                    : new PriceResponse(200, item.Body));
            var provider = new NexBlueProvider(transport, "refresh-1", now: () => Now);

            var failure = await Assert.ThrowsExactlyAsync<DirectChargerException>(
                () => provider.SendAsync(
                    HomeChargerCommandKind.Start, "NB1", new HomeChargerTelemetry(), default));

            Assert.AreEqual(item.Failure, failure.Failure, item.Body);
            Assert.AreEqual(item.Status, failure.StatusCode, item.Body);
            if (item.Message is not null)
            {
                Assert.AreEqual(item.Message, failure.Message, item.Body);
            }
        }
    }

    [TestMethod]
    public async Task NexBlueCommandRejectsAnAnswerWithoutAUsableResult()
    {
        var bodies = new[]
        {
            "{}",
            """{"result":"ok"}""",
            """{"result":true}""",
            """{"result":null}""",
            """{"code":0}""",
            "not-json"
        };

        foreach (var body in bodies)
        {
            var transport = new FakeTransport(request =>
                request.Uri.AbsolutePath.EndsWith("/account/refresh_token", StringComparison.Ordinal)
                    ? RefreshGrant("refresh-next")
                    : new PriceResponse(200, body));
            var provider = new NexBlueProvider(transport, "refresh-1", now: () => Now);

            var failure = await Assert.ThrowsExactlyAsync<DirectChargerException>(
                () => provider.SendAsync(
                    HomeChargerCommandKind.Pause, "NB1", new HomeChargerTelemetry(), default));

            Assert.AreEqual(DirectChargerFailure.MalformedResponse, failure.Failure, body);
        }
    }

    [TestMethod]
    public void CredentialCompareAndSwapDoesNotResurrectADeletedGrant()
    {
        var store = new InMemoryCredentialStore();
        var scope = new CredentialScope("nexblue", "owner", CredentialGrant.ApiKey);
        store.Write(scope, "refresh-1");

        Assert.IsTrue(store.TryWriteIfUnchanged(scope, "refresh-1", "refresh-2"));
        Assert.AreEqual("refresh-2", store.Read(scope));
        Assert.IsFalse(store.TryWriteIfUnchanged(scope, "refresh-1", "stale"),
            "A stale provider cannot overwrite the newer token.");
        Assert.AreEqual("refresh-2", store.Read(scope));

        store.Delete(scope);
        Assert.IsFalse(store.TryWriteIfUnchanged(scope, "refresh-2", "resurrected"));
        Assert.IsNull(store.Read(scope), "A deleted grant stays deleted.");
    }

    [TestMethod]
    public async Task NexBlueSignInListsChargersWithTheLoginBearerAndKeepsTheTokenUnrotated()
    {
        var bearer = new List<string?>();
        string? loginBody = null;
        var transport = new FakeTransport(request =>
        {
            if (request.Uri.AbsolutePath.EndsWith("/account/login", StringComparison.Ordinal))
            {
                loginBody = request.Body;
                return RefreshGrant("refresh-login");
            }

            if (request.Uri.AbsolutePath.EndsWith("/chargers", StringComparison.Ordinal))
            {
                bearer.Add(request.Headers.GetValueOrDefault("Authorization"));
                return new PriceResponse(200, """{"data":[{"serial_number":"NB1"}]}""");
            }

            throw new InvalidOperationException("Unexpected NexBlue request " + request.Uri);
        });

        var setup = await NexBlueProvider.SignInAsync(
            new DirectChargerCredentials("owner", "secret"), transport);

        Assert.AreEqual("refresh-login", setup.RefreshToken,
            "The login refresh token is returned untouched.");
        Assert.AreEqual(1, setup.Chargers.Count);
        StringAssert.Contains(loginBody!, "\"account_type\":0");
        Assert.IsFalse(loginBody!.Contains("\"account_type\":\"0\"", StringComparison.Ordinal),
            "The live API rejects the string form of the account type.");
        CollectionAssert.AreEqual(new[] { "Bearer fixture-access-token" }, bearer,
            "Chargers are listed with the just-issued login bearer.");
        Assert.IsFalse(transport.Requests.Any(request =>
                request.Uri.AbsolutePath.EndsWith("/account/refresh_token", StringComparison.Ordinal)),
            "Signing in must not rotate the refresh token before it is persisted.");
    }

    [TestMethod]
    public async Task NexBluePersistFailureStopsTheGrantBeforeABearerIsUsed()
    {
        var transport = new FakeTransport(request =>
            request.Uri.AbsolutePath.EndsWith("/account/refresh_token", StringComparison.Ordinal)
                ? RefreshGrant("refresh-next")
                : new PriceResponse(200, """{"data":[{"serial_number":"NB1"}]}"""));
        var provider = new NexBlueProvider(
            transport, "refresh-1", now: () => Now,
            persistRefreshToken: _ => throw new IOException("credential storage is unavailable"));

        var failure = await Assert.ThrowsExactlyAsync<DirectChargerException>(
            () => provider.ChargersAsync());

        Assert.AreEqual(DirectChargerFailure.Unreachable, failure.Failure);
        Assert.IsFalse(transport.Requests.Any(request =>
                request.Uri.AbsolutePath.EndsWith("/chargers", StringComparison.Ordinal)),
            "No request carries a bearer built from a token that could not be persisted.");
    }

    [TestMethod]
    public async Task NexBlueRotatedRefreshTokenIsPersistedForTheNextProvider()
    {
        var presented = new List<string?>();
        var rotated = new Queue<string>(["refresh-2", "refresh-3"]);
        var transport = new FakeTransport(request =>
        {
            if (request.Uri.AbsolutePath.EndsWith("/account/refresh_token", StringComparison.Ordinal))
            {
                presented.Add(RefreshTokenIn(request.Body));
                return RefreshGrant(rotated.Dequeue());
            }

            if (request.Uri.AbsolutePath.EndsWith("/chargers", StringComparison.Ordinal))
            {
                return new PriceResponse(200, """{"data":[{"serial_number":"NB1"}]}""");
            }

            throw new InvalidOperationException("Unexpected NexBlue request " + request.Uri);
        });
        var store = new InMemoryCredentialStore();
        var scope = new CredentialScope("nexblue", "owner", CredentialGrant.ApiKey);
        store.Write(scope, "refresh-1");

        var first = new NexBlueProvider(
            transport, store.Read(scope), now: () => Now,
            persistRefreshToken: token => store.Write(scope, token));
        var firstChargers = await first.ChargersAsync();

        Assert.AreEqual(1, firstChargers.Count);
        Assert.AreEqual("refresh-2", store.Read(scope),
            "The rotated token is durable before the command path returns.");

        var second = new NexBlueProvider(
            transport, store.Read(scope), now: () => Now,
            persistRefreshToken: token => store.Write(scope, token));
        await second.ChargersAsync();

        CollectionAssert.AreEqual(new[] { "refresh-1", "refresh-2" }, presented,
            "A restarted provider presents the token the previous grant persisted.");
        Assert.AreEqual("refresh-3", store.Read(scope));
    }

    [TestMethod]
    public async Task NexBlueTokensStayOutOfTextAndFailures()
    {
        const string secret = "fixture-refresh-token-secret";
        var token = new DirectChargerToken(secret, TimeSpan.FromHours(1));
        Assert.IsFalse(token.ToString().Contains(secret, StringComparison.Ordinal),
            "A token's own text names only its lifetime.");

        var setup = new NexBlueSetup(token, secret, []);
        Assert.IsFalse(setup.ToString().Contains(secret, StringComparison.Ordinal));

        var transport = new FakeTransport(_ =>
            new PriceResponse(401, $$"""{"message":"{{secret}}"}"""));
        var provider = new NexBlueProvider(transport, secret, now: () => Now);

        var failure = await Assert.ThrowsExactlyAsync<DirectChargerException>(
            () => provider.ChargersAsync());

        Assert.AreEqual(DirectChargerFailure.Unauthorized, failure.Failure);
        Assert.IsFalse(failure.Message.Contains(secret, StringComparison.Ordinal),
            "A vendor refusal cannot echo the token.");
    }

    [TestMethod]
    public void SessionImportDeduplicatesOverlappingReportsFromOneCharger()
    {
        var start = new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
        var sink = new CollectingSink();
        var first = Candidate("vendor:1", start, start.AddHours(2), 10);
        var overlapping = Candidate("vendor:2", start.AddMinutes(30), start.AddHours(3), 12);
        var later = Candidate("vendor:3", start.AddHours(4), start.AddHours(5), 4);

        var result = DirectChargerSessionImport.Accept(
            new[] { first, overlapping, later }, ChargerKind.Easee, "EH123", sink);

        Assert.IsTrue(result.Failed == false);
        Assert.AreEqual(3, result.Offered);
        Assert.AreEqual(2, result.Added, "The overlapping report is the same session, not a second one.");
        Assert.AreEqual(2, sink.Import.Count);
        Assert.AreEqual(12d + 4d, sink.Import.TotalEnergyKwh, 1e-9,
            "The longer overlapping report is preferred without adding the first one's energy.");
    }

    [TestMethod]
    public void SessionImportIgnoresAnotherChargersCandidatesAndInvalidSpans()
    {
        var start = new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
        var sink = new CollectingSink();
        var other = Candidate("vendor:1", start, start.AddHours(1), 5) with { ChargerId = "OTHER" };
        var zero = Candidate("vendor:2", start, start, 5);

        var result = DirectChargerSessionImport.Accept(
            new[] { other, zero }, ChargerKind.Zaptec, "ZAP1", sink);

        Assert.AreEqual(0, result.Offered);
        Assert.AreEqual(0, result.Added);
        Assert.AreEqual(0, sink.Import.Count);
    }

    [TestMethod]
    public void EnergyProfileClampsHourlyReadingsToTheSession()
    {
        var start = new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
        var intervals = HomeEnergyProfile.Intervals(new[]
        {
            new HomeEnergyProfileHour(start.AddHours(-1), start.AddHours(1), 5),
            new HomeEnergyProfileHour(start.AddHours(1), start.AddHours(2), 3),
            new HomeEnergyProfileHour(start.AddMinutes(-15), start, 9)
        }, start, start.AddHours(2), 8);

        Assert.IsNotNull(intervals);
        Assert.AreEqual(2, intervals!.Count);
        Assert.AreEqual(start, intervals[0].Start);
        Assert.AreEqual(start.AddHours(1), intervals[0].End);
        Assert.AreEqual(5d, intervals[0].Kwh, 1e-9);
        Assert.AreEqual(3d, intervals[1].Kwh, 1e-9);
    }

    [TestMethod]
    public void NormalizedSessionKeepsItsMeasuredProvenance()
    {
        var start = new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
        var session = HomeSessionReconstructor.Normalize(Candidate("k", start, start.AddHours(1), 6),
            ChargerKind.NexBlue);

        Assert.IsNotNull(session);
        Assert.AreEqual(EnergyProvenance.Measured, session!.Provenance);
        Assert.AreEqual(6d, session.EnergyKwh, 1e-9);
        Assert.IsNull(HomeSessionReconstructor.Normalize(
            Candidate("k", start, start, 6), ChargerKind.NexBlue));
    }

    private static PriceResponse RefreshGrant(string rotatedRefreshToken) =>
        new(200, $$"""
            {"access_token":"fixture-access-token","expires_in":3600,
             "refresh_token":"{{rotatedRefreshToken}}"}
            """);

    private static string? RefreshTokenIn(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        using var document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("refresh_token", out var value)
            ? value.GetString()
            : null;
    }

    private static HomeChargingSessionCandidate Candidate(
        string key, DateTimeOffset start, DateTimeOffset end, double kwh) => new()
        {
            Key = key,
            KeyKind = HomeChargingSessionKeyKind.VendorSessionId,
            ChargerId = "EH123",
            StartedAt = start,
            EndedAt = end,
            EnergyKwh = kwh,
            EnergySource = "fixture",
            MeasuredAt = end
        };

    private sealed class FakeTransport(Func<PriceRequest, PriceResponse> respond) : IPriceTransport
    {
        public List<PriceRequest> Requests { get; } = [];

        public Task<PriceResponse> SendAsync(PriceRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class CollectingSink : IChargingSessionSink
    {
        public ChargingSessionImportSet Import { get; } = new();

        public bool Commit(NormalizedChargingSession session) => Import.Import(session);
    }
}
