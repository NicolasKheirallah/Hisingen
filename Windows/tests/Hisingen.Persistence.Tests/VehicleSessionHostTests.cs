using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class VehicleSessionHostTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle =
        new(ProviderRegistry.VolvoProviderName, "account-1", "VIN-1");
    private static readonly TripHistoryScope OtherVin =
        new(ProviderRegistry.VolvoProviderName, "account-1", "VIN-2");

    private string root = null!;
    private string tripPath = null!;
    private string historyPath = null!;
    private string preferencesPath = null!;
    private string receiptPath = null!;
    private DateTimeOffset clock;
    private TripHistoryStore trips = null!;
    private VehicleHistoryStore history = null!;
    private PreferencesStore preferences = null!;
    private CommandReceiptStore receipts = null!;
    private InMemoryCredentialStore credentials = null!;
    private FakeAdapter volvo = null!;
    private ProviderRegistry registry = null!;
    private VehicleSessionHost host = null!;

    [TestInitialize]
    public void SetUp()
    {
        root = Path.Combine(Path.GetTempPath(), $"hisingen-session-host-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        tripPath = Path.Combine(root, "trips.sqlite3");
        historyPath = Path.Combine(root, "history.sqlite3");
        preferencesPath = Path.Combine(root, "preferences.sqlite3");
        receiptPath = Path.Combine(root, "receipts.sqlite3");
        clock = Epoch;

        trips = new TripHistoryStore(tripPath);
        history = new VehicleHistoryStore(historyPath);
        preferences = new PreferencesStore(preferencesPath);
        // Charging-history tests exercise the recorder, not the opt-in gate.
        preferences.Set(PreferenceKeys.StoreChargingHistory, true);
        receipts = new CommandReceiptStore(receiptPath, () => clock);
        credentials = new InMemoryCredentialStore();
        volvo = new FakeAdapter(ProviderRegistry.VolvoProviderName, ["VIN-1", "VIN-2"],
            read: (_, _) => Task.FromResult(Snapshot(Epoch)));
        host = NewHost(volvo);
    }

    [TestCleanup]
    public void CleanUp()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task DiscoverySelectRefreshRecordAndProjectToTray()
    {
        var listed = await host.DiscoverAsync(volvo.Name, "account-1");

        Assert.HasCount(2, listed);
        Assert.IsTrue(listed.All(vehicle =>
            vehicle.Provider == ProviderRegistry.VolvoProviderName && vehicle.AccountId == "account-1"));
        Assert.IsTrue(host.Select(volvo.Name, "account-1", "VIN-1"));
        volvo.Read = (_, _) => Task.FromResult(Snapshot(Epoch, allFlags: true));

        var result = await host.RefreshSelectedAsync();

        Assert.IsTrue(result.Selected);
        Assert.AreEqual(Vehicle, result.Scope);
        Assert.AreEqual(RefreshStatus.Fresh, result.Status);
        Assert.IsTrue(result.Recorded);
        Assert.IsFalse(result.IsCached);
        Assert.IsFalse(result.IsOffline);
        Assert.IsEmpty(result.Missing);
        Assert.IsTrue(result.Tray.IsCharging);
        Assert.IsTrue(result.Tray.PluggedIn);
        Assert.IsTrue(result.Tray.ClimateActive);
        Assert.IsTrue(result.Tray.AlarmTriggered);
        var domain = result.Tray.ToTrayStatusInputs();
        Assert.IsTrue(domain.IsCharging && domain.PluggedIn && domain.ClimateActive && domain.AlarmTriggered);
        Assert.AreEqual(1L, history.Count(Vehicle, HistoryKind.ConsumptionUnit));
        Assert.AreEqual(1L, Count(tripPath, "SELECT COUNT(*) FROM trip_samples"));
    }

    [TestMethod]
    public async Task RefreshWithoutASelectionFailsClosedWithoutFetching()
    {
        var result = await host.RefreshSelectedAsync();

        Assert.IsFalse(result.Selected);
        Assert.IsNull(result.Scope);
        Assert.IsNull(result.Reading);
        Assert.AreEqual(RefreshStatus.Cancelled, result.Status);
        Assert.IsTrue(result.IsOffline);
        Assert.IsFalse(result.IsCached);
        Assert.IsFalse(result.Recorded);
        Assert.AreEqual(default(TraySignals), result.Tray);
        Assert.AreEqual(0, volvo.ReadCalls);
        Assert.IsEmpty(host.PendingReceipts());
    }

    [TestMethod]
    public async Task LateRefreshForAPreviousScopeIsDropped()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<ReadingSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        volvo.Read = async (scope, token) =>
        {
            if (scope.Vin == "VIN-1")
            {
                entered.TrySetResult();
                return await release.Task.WaitAsync(token);
            }

            return Snapshot(Epoch, allFlags: true);
        };
        Assert.IsTrue(host.Select(volvo.Name, "account-1", "VIN-1"));
        var pending = host.RefreshSelectedAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsTrue(host.Select(volvo.Name, "account-1", "VIN-2"));
        release.TrySetResult(Snapshot(Epoch.AddMinutes(1), allFlags: true));
        var dropped = await pending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(Vehicle, dropped.Scope);
        Assert.AreEqual(RefreshStatus.Cancelled, dropped.Status);
        Assert.IsFalse(dropped.Recorded);
        Assert.IsTrue(dropped.IsOffline);
        Assert.AreEqual(default(TraySignals), dropped.Tray);
        Assert.AreEqual(0L, history.Count(Vehicle, HistoryKind.ConsumptionUnit));

        var current = await host.RefreshSelectedAsync();
        Assert.AreEqual(OtherVin, current.Scope);
        Assert.IsTrue(current.Recorded);
        Assert.AreEqual(1L, history.Count(OtherVin, HistoryKind.ConsumptionUnit));
        Assert.AreEqual(0L, history.Count(Vehicle, HistoryKind.ConsumptionUnit));
    }

    [TestMethod]
    public async Task PartialRefreshRecordsReportedValuesAndKeepsMissingKeys()
    {
        host.Select(volvo.Name, "account-1", "VIN-1");
        volvo.Read = (_, _) => Task.FromResult(new ReadingSnapshot(Epoch,
            new Dictionary<string, double?>(StringComparer.Ordinal)
            {
                ["odometerKm"] = 1_000,
                ["tripAutomaticKm"] = 0d,
                [TraySignals.ChargingKey] = 1d
            },
            ["batteryChargeLevelPercent", "latitude"]));

        var result = await host.RefreshSelectedAsync();

        Assert.AreEqual(RefreshStatus.Partial, result.Status);
        Assert.IsTrue(result.Recorded);
        CollectionAssert.AreEqual(
            new[] { "batteryChargeLevelPercent", "latitude" }, result.Missing.ToArray());
        Assert.IsTrue(result.Tray.IsCharging);
        Assert.IsFalse(result.Tray.PluggedIn);
        Assert.IsFalse(result.Tray.ClimateActive);
        Assert.IsFalse(result.Tray.AlarmTriggered);
        Assert.AreEqual(1L, history.Count(Vehicle, HistoryKind.ConsumptionUnit));
        // End-to-end proof: missing keys are named in the "missing" list, never given a value in
        // the "values" object. A fabricated zero would put them under "values".
        var payload = history.Read(Vehicle, HistoryKind.ConsumptionUnit)[0].Payload;
        using var stored = JsonDocument.Parse(payload);
        var values = stored.RootElement.GetProperty("values");
        Assert.IsTrue(values.TryGetProperty("odometerKm", out _));
        Assert.IsFalse(values.TryGetProperty("batteryChargeLevelPercent", out _), payload);
        Assert.IsFalse(values.TryGetProperty("latitude", out _), payload);
        CollectionAssert.AreEquivalent(
            new[] { "batteryChargeLevelPercent", "latitude" },
            stored.RootElement.GetProperty("missing").EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    [TestMethod]
    public async Task FailedAndStaleRefreshesRecordNothingAndReportOffline()
    {
        host.Select(volvo.Name, "account-1", "VIN-1");
        volvo.Read = (_, _) => Task.FromResult(Snapshot(Epoch, allFlags: true));
        Assert.IsTrue((await host.RefreshSelectedAsync()).Recorded);

        volvo.Read = (_, _) => throw new InvalidOperationException("transport unavailable");
        var stale = await host.RefreshSelectedAsync();

        Assert.AreEqual(RefreshStatus.Stale, stale.Status);
        Assert.IsTrue(stale.IsCached);
        Assert.IsTrue(stale.IsOffline);
        Assert.IsFalse(stale.Recorded);
        Assert.IsTrue(stale.Tray.IsCharging);
        Assert.AreEqual(1L, history.Count(Vehicle, HistoryKind.ConsumptionUnit));
        Assert.AreEqual(1L, Count(tripPath, "SELECT COUNT(*) FROM trip_samples"));
    }

    [TestMethod]
    public async Task RefreshAfterTheCachedReadingWentStaleIsRecorded()
    {
        host.Select(volvo.Name, "account-1", "VIN-1");
        volvo.Read = (_, _) => Task.FromResult(Snapshot(Epoch));
        Assert.IsTrue((await host.RefreshSelectedAsync()).Recorded);

        // Longer than the coordinator's fresh window, as after the 30-minute asleep cadence.
        clock = Epoch.AddMinutes(31);
        // The car moved: the trip store skips unchanged counters inside its heartbeat.
        volvo.Read = (_, _) => Task.FromResult(new ReadingSnapshot(clock,
            new Dictionary<string, double?>(StringComparer.Ordinal) { ["odometerKm"] = 1_010 }, []));

        Assert.IsTrue((await host.RefreshSelectedAsync()).Recorded);
        Assert.AreEqual(2L, history.Count(Vehicle, HistoryKind.ConsumptionUnit));
    }

    [TestMethod]
    public async Task AFailedRefreshWithNoCacheRecordsNothing()
    {
        host.Select(volvo.Name, "account-1", "VIN-1");
        volvo.Read = (_, _) => throw new InvalidOperationException("transport unavailable");

        var result = await host.RefreshSelectedAsync();

        Assert.AreEqual(RefreshStatus.Failed, result.Status);
        Assert.IsFalse(result.IsCached);
        Assert.IsTrue(result.IsOffline);
        Assert.IsFalse(result.Recorded);
        Assert.IsEmpty(result.Missing);
        Assert.AreEqual(default(TraySignals), result.Tray);
        Assert.AreEqual(0L, history.Count(Vehicle, HistoryKind.ConsumptionUnit));
    }

    [TestMethod]
    public async Task PendingHistoryEraseBlocksRecordingOfAFreshReading()
    {
        history.Append(Vehicle, HistoryKind.Cache, Epoch, "{}");
        ExecuteNonQuery(historyPath, """
            CREATE TRIGGER reject_delete BEFORE DELETE ON history_records
            BEGIN SELECT RAISE(ABORT, 'test erase failure'); END;
            """);
        Assert.ThrowsExactly<SqliteException>(() => history.StartErase(Vehicle, HistoryEraseKind.Everything));
        Assert.IsNotNull(history.GetPendingErase(Vehicle));
        host.Select(volvo.Name, "account-1", "VIN-1");
        volvo.Read = (_, _) => Task.FromResult(Snapshot(Epoch, allFlags: true));

        var result = await host.RefreshSelectedAsync();

        Assert.AreEqual(RefreshStatus.Fresh, result.Status);
        Assert.IsFalse(result.Recorded);
        Assert.AreEqual(0L, history.Count(Vehicle, HistoryKind.ConsumptionUnit));
        Assert.AreEqual(0L, Count(tripPath, "SELECT COUNT(*) FROM trip_samples"));
    }

    [TestMethod]
    public void StartupFinishesPendingHistoryEraseForADisconnectedVehicle()
    {
        history.Append(OtherVin, HistoryKind.Cache, Epoch, "{}");
        ExecuteNonQuery(historyPath, """
            CREATE TRIGGER reject_delete BEFORE DELETE ON history_records
            BEGIN SELECT RAISE(ABORT, 'test erase failure'); END;
            """);
        Assert.ThrowsExactly<SqliteException>(() => history.StartErase(OtherVin, HistoryEraseKind.Everything));
        ExecuteNonQuery(historyPath, "DROP TRIGGER reject_delete");

        _ = NewHost(volvo);

        Assert.IsNull(history.GetPendingErase(OtherVin));
        Assert.AreEqual(0L, history.Count(OtherVin, HistoryKind.Cache));
    }

    [TestMethod]
    public void LocalDeparturesStayWithTheirVehicleAndAccountAndCanBeEdited()
    {
        var store = new DepartureScheduleStore(preferences);
        var departure = new PlanSchedule(ScheduleKind.Departure, StartHour: 7, StartMinute: 30,
            Weekdays: [PlanWeekday.Monday]);
        Assert.IsTrue(store.Save(Vehicle, departure));
        var sameVinOtherAccount = new TripHistoryScope(Vehicle.Provider, "other-account", Vehicle.Vin);
        var reopened = new DepartureScheduleStore(new PreferencesStore(preferencesPath));

        Assert.IsEmpty(reopened.Read(OtherVin));
        Assert.IsEmpty(reopened.Read(sameVinOtherAccount));
        var local = reopened.Read(Vehicle).Single();
        var later = local with { StartHour = 8 };

        Assert.IsFalse(reopened.Save(sameVinOtherAccount, later));
        Assert.IsFalse(reopened.Delete(OtherVin, local));
        Assert.IsTrue(reopened.Save(Vehicle, later));
        Assert.AreEqual(8, reopened.Read(Vehicle).Single().StartHour);
        Assert.IsTrue(reopened.Delete(Vehicle, later));
        Assert.IsEmpty(reopened.Read(Vehicle));
        Assert.IsFalse(reopened.Save(Vehicle, departure with { Kind = ScheduleKind.Climate }));
    }

    [TestMethod]
    public async Task ChargingWithoutTripCountersSurvivesRestartAndRecordsMeasuredTimeOnce()
    {
        host.Select(volvo.Name, Vehicle.AccountId, Vehicle.Vin);
        volvo.Read = (_, _) => Task.FromResult(
            ChargingSnapshot(clock, DomainChargingState.Charging, 6000, 16, 230));
        Assert.IsTrue((await host.RefreshSelectedAsync()).Recorded);
        clock = Epoch.AddMinutes(10);
        volvo.Read = (_, _) => Task.FromResult(
            ChargingSnapshot(clock, DomainChargingState.Charging, 6000, 16, 230));
        Assert.IsTrue((await host.RefreshSelectedAsync()).Recorded);
        Assert.IsFalse((await host.RefreshSelectedAsync()).Recorded);

        history = new VehicleHistoryStore(historyPath);
        host = NewHost(volvo);
        host.Select(volvo.Name, Vehicle.AccountId, Vehicle.Vin);
        clock = Epoch.AddMinutes(20);
        volvo.Read = (_, _) => Task.FromResult(ChargingSnapshot(clock, DomainChargingState.Complete, 0));
        Assert.IsTrue((await host.RefreshSelectedAsync()).Recorded);
        Assert.IsFalse((await host.RefreshSelectedAsync()).Recorded);

        var session = history.Read(Vehicle, HistoryKind.ChargingSession).Single();
        using var document = JsonDocument.Parse(session.Payload);
        Assert.AreEqual(Epoch, document.RootElement.GetProperty("startedAt").GetDateTimeOffset());
        Assert.AreEqual(clock, document.RootElement.GetProperty("endedAt").GetDateTimeOffset());
        Assert.AreEqual(1.5d, document.RootElement.GetProperty("energyKwh").GetDouble(), 1e-9);
        Assert.IsTrue(document.RootElement.GetProperty("energyKwhKnown").GetBoolean());
        Assert.AreEqual(3L, history.Count(Vehicle, HistoryKind.ChargingSample));
        var firstSample = history.Read(Vehicle, HistoryKind.ChargingSample).Last();
        using var sample = JsonDocument.Parse(firstSample.Payload);
        Assert.AreEqual(16d, sample.RootElement.GetProperty("currentAmps").GetDouble());
        Assert.AreEqual(230d, sample.RootElement.GetProperty("voltageVolts").GetDouble());
        Assert.AreEqual(0L, history.Count(OtherVin, HistoryKind.ChargingSession));
        Assert.AreEqual(0L, history.Count(Vehicle, HistoryKind.ConsumptionUnit));
    }

    [TestMethod]
    public async Task ChargingGapMarksIntegratedEnergyUnknown()
    {
        host.Select(volvo.Name, Vehicle.AccountId, Vehicle.Vin);
        volvo.Read = (_, _) => Task.FromResult(ChargingSnapshot(
            clock, DomainChargingState.Charging, 6000));
        Assert.IsTrue((await host.RefreshSelectedAsync()).Recorded);

        clock = Epoch.AddMinutes(20);
        volvo.Read = (_, _) => Task.FromResult(ChargingSnapshot(
            clock, DomainChargingState.Complete, 0));
        Assert.IsTrue((await host.RefreshSelectedAsync()).Recorded);

        var session = history.Read(Vehicle, HistoryKind.ChargingSession).Single();
        using var document = JsonDocument.Parse(session.Payload);
        Assert.AreEqual(JsonValueKind.Null, document.RootElement.GetProperty("energyKwh").ValueKind);
        Assert.IsFalse(document.RootElement.GetProperty("energyKwhKnown").GetBoolean());
    }

    [TestMethod]
    public async Task ACompletedEraseRejectsChargingWorkThatWasAlreadyFetching()
    {
        host.Select(volvo.Name, Vehicle.AccountId, Vehicle.Vin);
        var response = new TaskCompletionSource<ReadingSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        volvo.Read = (_, _) => response.Task;

        var pending = host.RefreshSelectedAsync();
        history.StartErase(Vehicle, HistoryEraseKind.Everything);
        response.SetResult(ChargingSnapshot(clock, DomainChargingState.Charging, 6000));

        Assert.IsFalse((await pending).Recorded);
        Assert.AreEqual(0L, history.Count(Vehicle, HistoryKind.ChargingSession));
    }

    private static ReadingSnapshot ChargingSnapshot(
        DateTimeOffset at,
        DomainChargingState state,
        double watts,
        double? currentAmps = null,
        double? voltageVolts = null) =>
        new(at, new Dictionary<string, double?>
        {
            [VehicleReadouts.ChargingStateKey] = (int)state,
            ["chargingPowerWatts"] = watts,
            [NowTelemetry.ChargingCurrent] = currentAmps,
            [NowTelemetry.ChargingVoltage] = voltageVolts,
            [NowTelemetry.ChargingReportedAt] = at.ToUnixTimeSeconds(),
            [NowTelemetry.ChargingPowerReportedAt] = at.ToUnixTimeSeconds()
        }, []);

    [TestMethod]
    public async Task TraySignalsNeverInferStateFromAbsentOrUnrelatedValues()
    {
        host.Select(volvo.Name, "account-1", "VIN-1");
        volvo.Read = (_, _) => Task.FromResult(new ReadingSnapshot(Epoch,
            new Dictionary<string, double?>(StringComparer.Ordinal)
            {
                ["odometerKm"] = 1_000,
                ["chargingPowerWatts"] = 3_000,
                ["batteryChargeLevelPercent"] = 30,
                [TraySignals.ChargingKey] = 0d,
                [TraySignals.PluggedInKey] = null,
                [TraySignals.AlarmTriggeredKey] = double.NaN
            },
            ["climateActive"]));

        var result = await host.RefreshSelectedAsync();

        Assert.AreEqual(RefreshStatus.Partial, result.Status);
        Assert.AreEqual(default(TraySignals), result.Tray);
        Assert.IsFalse(result.Tray.IsCharging);
        Assert.IsFalse(result.Tray.PluggedIn);
        Assert.IsFalse(result.Tray.ClimateActive);
        Assert.IsFalse(result.Tray.AlarmTriggered);
    }

    [TestMethod]
    public void RetentionPrunesBothStoresByPolicyHorizons()
    {
        host.Select(volvo.Name, "account-1", "VIN-1");
        var oldTrip = trips.BeginRefresh(Vehicle)!;
        Assert.IsTrue(trips.Record(oldTrip, new TripSample(Epoch.AddDays(-100), OdometerKm: 1_000)));
        var recentTrip = trips.BeginRefresh(Vehicle)!;
        Assert.IsTrue(trips.Record(recentTrip, new TripSample(Epoch.AddDays(-1), OdometerKm: 1_010)));
        history.Append(Vehicle, HistoryKind.ConsumptionUnit, Epoch.AddDays(-800), "{\"n\":0}");
        history.Append(Vehicle, HistoryKind.ConsumptionUnit, Epoch.AddDays(-10), "{\"n\":1}");

        host.ApplyRetention();

        Assert.AreEqual(1L, Count(tripPath, "SELECT COUNT(*) FROM trip_samples"));
        Assert.AreEqual(Epoch.AddDays(-1), ReadTripTimestamp());
        Assert.AreEqual(1L, history.Count(Vehicle, HistoryKind.ConsumptionUnit));
        Assert.AreEqual(Epoch.AddDays(-10), history.Read(Vehicle, HistoryKind.ConsumptionUnit)[0].RecordedAt);
    }

    [TestMethod]
    public void RetentionHonorsTheSavedSampleHorizon()
    {
        host = NewHost(volvo, new HistoryRetentionPolicy(30));
        host.Select(volvo.Name, "account-1", "VIN-1");
        var expired = trips.BeginRefresh(Vehicle)!;
        Assert.IsTrue(trips.Record(expired, new TripSample(Epoch.AddDays(-60), OdometerKm: 1_000)));
        var kept = trips.BeginRefresh(Vehicle)!;
        Assert.IsTrue(trips.Record(kept, new TripSample(Epoch.AddDays(-10), OdometerKm: 1_010)));

        host.ApplyRetention();

        Assert.AreEqual(1L, Count(tripPath, "SELECT COUNT(*) FROM trip_samples"));
        Assert.AreEqual(Epoch.AddDays(-10), ReadTripTimestamp());
    }

    [TestMethod]
    public void RetentionRunsAtMostOncePerHourPerHost()
    {
        host.Select(volvo.Name, "account-1", "VIN-1");
        history.Append(Vehicle, HistoryKind.ConsumptionUnit, Epoch.AddDays(-800), "{\"n\":0}");

        host.ApplyRetention();
        Assert.AreEqual(0L, history.Count(Vehicle, HistoryKind.ConsumptionUnit));

        history.Append(Vehicle, HistoryKind.ConsumptionUnit, Epoch.AddDays(-800), "{\"n\":1}");
        host.ApplyRetention();
        Assert.AreEqual(1L, history.Count(Vehicle, HistoryKind.ConsumptionUnit),
            "A second pass inside the hour must be gated out.");

        clock = Epoch.AddHours(1);
        host.ApplyRetention();
        Assert.AreEqual(0L, history.Count(Vehicle, HistoryKind.ConsumptionUnit));
    }

    [TestMethod]
    public void PendingReceiptsAreScopedAndExpireAtTheConfirmationWindow()
    {
        host.Select(volvo.Name, "account-1", "VIN-1");
        receipts.Save(Vehicle, CommandReceiptRecord.Create("fresh", CommandCase.Lock, Epoch));
        receipts.Save(Vehicle, CommandReceiptRecord.Create("old", CommandCase.CloseWindows, Epoch.AddMinutes(-10)));

        var pending = host.PendingReceipts();

        Assert.HasCount(1, pending);
        Assert.AreEqual("fresh", pending[0].ReceiptId);
        // The ten-minute-old receipt is already past the five-minute window at Epoch, so the
        // first sweep closes it. Only the fresh one remains for the boundary checks below.
        Assert.AreEqual(1, host.ExpireStaleReceipts());
        clock = Epoch.AddMinutes(5).AddTicks(-1);
        Assert.HasCount(1, host.PendingReceipts());
        Assert.AreEqual(0, host.ExpireStaleReceipts());

        clock = Epoch.AddMinutes(5);
        Assert.AreEqual(1, host.ExpireStaleReceipts());
        Assert.IsEmpty(host.PendingReceipts());
        Assert.AreEqual(CommandReceiptStatus.Expired, receipts.Read("old")!.State);
        Assert.AreEqual(CommandReceiptStatus.Expired, receipts.Read("fresh")!.State);
        // Both receipts are now terminal; a further sweep is a no-op.
        Assert.AreEqual(0, host.ExpireStaleReceipts());
    }

    [TestMethod]
    public void RestoreRequiresAGrantAndNoExplicitSignOut()
    {
        credentials.Write(new CredentialScope(volvo.Name, "account-1", CredentialGrant.Read), string.Empty);
        Assert.IsTrue(host.CanRestore(volvo.Name, "account-1"));

        preferences.Set(SignInCoordinator.ExplicitSignOut, true,
            PreferenceScope.Account(volvo.Name, "account-1"));
        Assert.IsFalse(host.CanRestore(volvo.Name, "account-1"));

        preferences.Set(SignInCoordinator.ExplicitSignOut, false,
            PreferenceScope.Account(volvo.Name, "account-1"));
        Assert.IsTrue(host.CanRestore(volvo.Name, "account-1"));
        Assert.IsFalse(host.CanRestore(volvo.Name, "account-2"));

        credentials.DeleteAccount(volvo.Name, "account-1");
        Assert.IsFalse(host.CanRestore(volvo.Name, "account-1"));
    }

    [TestMethod]
    public void AnInjectedRestoreGateOverridesLocalChecks()
    {
        var gated = NewHost(volvo, new HistoryRetentionPolicy(), restoreGate: (provider, account) =>
            provider == volvo.Name && account == "account-2");
        credentials.Write(new CredentialScope(volvo.Name, "account-1", CredentialGrant.Read), string.Empty);
        preferences.Set(SignInCoordinator.ExplicitSignOut, true,
            PreferenceScope.Account(volvo.Name, "account-1"));

        Assert.IsFalse(gated.CanRestore(volvo.Name, "account-1"));
        Assert.IsTrue(gated.CanRestore(volvo.Name, "account-2"));
    }

    private VehicleSessionHost NewHost(
        FakeAdapter adapter,
        HistoryRetentionPolicy? policy = null,
        Func<string, string, bool>? restoreGate = null)
    {
        var coordinator = new VehicleRefreshCoordinator(() => clock);
        registry = new ProviderRegistry(coordinator, adapter,
            new FakeAdapter(ProviderRegistry.PolestarProviderName));
        var recorder = new TelemetryRecorder(trips, history, preferences, now: () => clock);
        return new VehicleSessionHost(
            registry,
            recorder,
            history,
            trips,
            preferences,
            policy ?? new HistoryRetentionPolicy(),
            receipts,
            () => clock,
            credentials,
            restoreGate);
    }

    private static ReadingSnapshot Snapshot(DateTimeOffset at, bool allFlags = false)
    {
        var values = new Dictionary<string, double?>(StringComparer.Ordinal)
        {
            ["odometerKm"] = 1_000,
            ["batteryChargeLevelPercent"] = 70
        };
        if (allFlags)
        {
            AddFlags(values);
        }

        return new ReadingSnapshot(at, values, []);
    }

    private DateTimeOffset ReadTripTimestamp()
    {
        using var connection = Open(tripPath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT recorded_ticks FROM trip_samples LIMIT 1";
        return new DateTimeOffset((long)command.ExecuteScalar()!, TimeSpan.Zero);
    }

    private static long Count(string path, string sql)
    {
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)(command.ExecuteScalar() ?? 0L);
    }

    private void ExecuteNonQuery(string path, string sql)
    {
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static SqliteConnection Open(string path)
    {
        var options = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        };
        var connection = new SqliteConnection(options.ToString());
        connection.Open();
        return connection;
    }

    private static void AddFlags(Dictionary<string, double?> values)
    {
        values[TraySignals.ChargingKey] = 1d;
        values[TraySignals.PluggedInKey] = 1d;
        values[TraySignals.ClimateActiveKey] = 1d;
        values[TraySignals.AlarmTriggeredKey] = 1d;
    }

    private sealed class FakeAdapter : IProviderAdapter
    {
        private readonly IReadOnlyList<string> vins;
        private readonly Func<string, CancellationToken, Task<IReadOnlyList<FleetVehicle>>> discover;

        public FakeAdapter(
            string name,
            IReadOnlyList<string>? vins = null,
            Func<string, CancellationToken, Task<IReadOnlyList<FleetVehicle>>>? discover = null,
            Func<TripHistoryScope, CancellationToken, Task<ReadingSnapshot>>? read = null)
        {
            Name = name;
            this.vins = vins ?? [];
            this.discover = discover ?? DefaultDiscover;
            Read = read ?? DefaultRead;
        }

        public string Name { get; }

        public Func<TripHistoryScope, CancellationToken, Task<ReadingSnapshot>> Read { get; set; }

        public int ReadCalls { get; private set; }

        public Task<IReadOnlyList<FleetVehicle>> DiscoverAsync(
            string accountId, CancellationToken cancellationToken) =>
            discover(accountId, cancellationToken);

        public async Task<ReadingSnapshot> ReadTelemetryAsync(
            TripHistoryScope scope, CancellationToken cancellationToken)
        {
            ReadCalls++;
            return await Read(scope, cancellationToken).ConfigureAwait(false);
        }

        public void SignOut(string accountId)
        {
        }

        private Task<IReadOnlyList<FleetVehicle>> DefaultDiscover(
            string accountId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<FleetVehicle>>(
                [.. vins.Select(vin => new FleetVehicle(Name, accountId, vin))]);
        }

        private static Task<ReadingSnapshot> DefaultRead(
            TripHistoryScope scope, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new ReadingSnapshot(
                Epoch, new Dictionary<string, double?>(StringComparer.Ordinal) { ["odometerKm"] = 1_000 }, []));
        }
    }
}
