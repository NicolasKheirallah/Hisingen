using Hisingen.Domain;
using Hisingen.Persistence.Energy;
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

    private sealed class CollectingSink : IChargingSessionSink
    {
        public ChargingSessionImportSet Import { get; } = new();

        public bool Commit(NormalizedChargingSession session) => Import.Import(session);
    }
}
