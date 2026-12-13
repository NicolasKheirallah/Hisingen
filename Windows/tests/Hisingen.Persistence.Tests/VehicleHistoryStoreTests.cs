using Hisingen.Domain;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class VehicleHistoryStoreTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 2, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-history-test-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
        for (var index = 0; index < 3; index++)
        {
            File.Delete(filePath + ".bak" + (index == 0 ? string.Empty : "." + index));
        }
    }

    [TestMethod]
    public void ACompletedChargingSessionKeepsLocationPriceAndWallboxMetadata()
    {
        var store = new VehicleHistoryStore(filePath);
        var revision = store.BeginWriter(Vehicle)!;
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Epoch, DomainChargingState.Charging, 11_000, 40,
                LocationName: "Home",
                WallboxEnergyKwh: 9.5,
                WallboxCost: 21.4,
                SpotCost: 12.3,
                StoredCost: 18.8,
                TariffPricePerKwh: 1.85,
                CurrencySymbol: "SEK")));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Epoch.AddMinutes(20), DomainChargingState.Complete, null, 52)));

        var record = store.Read(Vehicle, HistoryKind.ChargingSession).Single();
        using var document = System.Text.Json.JsonDocument.Parse(record.Payload);
        var root = document.RootElement;
        Assert.AreEqual("Home", root.GetProperty("locationName").GetString());
        Assert.AreEqual(9.5, root.GetProperty("wallboxEnergyKwh").GetDouble(), 0.001);
        Assert.AreEqual(21.4, root.GetProperty("wallboxCost").GetDouble(), 0.001);
        Assert.IsTrue(root.GetProperty("hasWallbox").GetBoolean());
        Assert.AreEqual(12.3, root.GetProperty("spotCost").GetDouble(), 0.001);
        Assert.AreEqual(18.8, root.GetProperty("storedCost").GetDouble(), 0.001);
        Assert.AreEqual(1.85, root.GetProperty("tariffPricePerKwh").GetDouble(), 0.001);
        Assert.AreEqual("SEK", root.GetProperty("currencySymbol").GetString());
    }

    [TestMethod]
    public void CompletedChargingWithoutAValidPowerPairFallsBackToSocGain()
    {
        var store = new VehicleHistoryStore(filePath);
        var revision = store.BeginWriter(Vehicle)!;
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Epoch, DomainChargingState.Charging, 11_000, 40,
                UsableBatteryCapacityKwh: 75)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Epoch.AddMinutes(20), DomainChargingState.Complete, null, 50)));

        using var document = System.Text.Json.JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual(7.5, root.GetProperty("energyKwh").GetDouble(), 0.001);
        Assert.IsTrue(root.GetProperty("energyKwhKnown").GetBoolean());
    }

    [TestMethod]
    public void CompletedChargingNeverOverwritesAKnownTotalWithNull()
    {
        var store = new VehicleHistoryStore(filePath);
        var revision = store.BeginWriter(Vehicle)!;
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Epoch, DomainChargingState.Charging, 11_000, 40,
                UsableBatteryCapacityKwh: 75)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Epoch.AddMinutes(5), DomainChargingState.Charging, 11_000, 45,
                UsableBatteryCapacityKwh: 75)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Epoch.AddMinutes(10), DomainChargingState.Charging, 11_000, 50,
                UsableBatteryCapacityKwh: 75)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Epoch.AddMinutes(15), DomainChargingState.Complete, null, 50)));

        using var document = System.Text.Json.JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.IsTrue(root.GetProperty("energyKwhKnown").GetBoolean());
        Assert.IsTrue(root.GetProperty("energyKwh").GetDouble() > 0);
    }

    [TestMethod]
    public void A_pause_poll_does_not_let_stale_power_cover_the_pause_interval()
    {
        var store = new VehicleHistoryStore(filePath);
        var revision = store.BeginWriter(Vehicle)!;
        ChargingObservation Sample(int minutes, DomainChargingState state, double? watts, double soc) =>
            new(Epoch.AddMinutes(minutes), state, watts, soc, UsableBatteryCapacityKwh: 75);

        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(0, DomainChargingState.Charging, 11_000, 40)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(10, DomainChargingState.Charging, 11_000, 42)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(20, DomainChargingState.Charging, 11_000, 44)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(30, DomainChargingState.Charging, 11_000, 46)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(35, DomainChargingState.Paused, null, 47)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(40, DomainChargingState.Charging, 11_000, 48)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(45, DomainChargingState.Complete, null, 50)));

        using var document = System.Text.Json.JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual(7.5, root.GetProperty("energyKwh").GetDouble(), 0.001,
            "Only the 30 observed minutes integrate; the pause is not charged at the old power.");
        Assert.AreEqual("socCapacityEstimate", root.GetProperty("energySource").GetString());
        Assert.IsTrue(root.GetProperty("sampleCoverage").GetDouble() < 0.70);
    }

    [TestMethod]
    public void A_partial_integration_that_undercounts_the_soc_gain_uses_the_soc_gain()
    {
        var store = new VehicleHistoryStore(filePath);
        var revision = store.BeginWriter(Vehicle)!;
        ChargingObservation Sample(int minutes, DomainChargingState state, double? watts, double soc) =>
            new(Epoch.AddMinutes(minutes), state, watts, soc, UsableBatteryCapacityKwh: 75);

        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(0, DomainChargingState.Charging, 11_000, 40)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(5, DomainChargingState.Charging, 11_000, 42)));
        // Exactly the 15-minute gap boundary still integrates.
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(20, DomainChargingState.Charging, 11_000, 45)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(25, DomainChargingState.Complete, null, 50)));

        using var document = System.Text.Json.JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual(7.5, root.GetProperty("energyKwh").GetDouble(), 0.001);
        Assert.AreEqual("socCapacityEstimate", root.GetProperty("energySource").GetString());
        Assert.AreEqual("medium", root.GetProperty("confidence").GetString());
        Assert.AreEqual(0.8, root.GetProperty("sampleCoverage").GetDouble(), 0.01);
    }

    [TestMethod]
    public void A_stale_session_closes_at_its_last_observation_without_using_later_state()
    {
        var store = new VehicleHistoryStore(filePath);
        var revision = store.BeginWriter(Vehicle)!;
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Epoch, DomainChargingState.Charging, 11_000, 40,
                UsableBatteryCapacityKwh: 75)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Epoch.AddHours(13), DomainChargingState.Complete, null, 50)));

        using var document = System.Text.Json.JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual(Epoch, root.GetProperty("endedAt").GetDateTimeOffset());
        Assert.AreEqual(0, root.GetProperty("energyKwh").GetDouble(), 0.001,
            "State that arrived after a 12-hour gap cannot prove energy for the stale session.");
    }

    [TestMethod]
    public void A_two_idle_completion_uses_the_terminal_soc_instead_of_full_coverage()
    {
        var store = new VehicleHistoryStore(filePath);
        var revision = store.BeginWriter(Vehicle)!;
        ChargingObservation Sample(int minutes, DomainChargingState state, double? watts, double soc) =>
            new(Epoch.AddMinutes(minutes), state, watts, soc, UsableBatteryCapacityKwh: 75);

        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(0, DomainChargingState.Charging, 11_000, 40)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(10, DomainChargingState.Charging, 11_000, 42)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(20, DomainChargingState.Idle, 0, 43)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(30, DomainChargingState.Idle, null, 45)));

        using var document = System.Text.Json.JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual(Epoch.AddMinutes(30), root.GetProperty("endedAt").GetDateTimeOffset());
        Assert.IsTrue(root.GetProperty("sampleCoverage").GetDouble() < 0.90,
            "A nil terminal poll is uncovered time, not full coverage.");
        Assert.AreEqual("socCapacityEstimate", root.GetProperty("energySource").GetString());
        Assert.IsTrue(root.GetProperty("energyKwh").GetDouble() > 2.75,
            "The terminal 45% SoC must feed the SoC gain.");
    }

    [TestMethod]
    public void A_stale_session_closes_at_the_last_poll_even_when_it_was_paused()
    {
        var store = new VehicleHistoryStore(filePath);
        var revision = store.BeginWriter(Vehicle)!;
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Epoch, DomainChargingState.Charging, 11_000, 40,
                UsableBatteryCapacityKwh: 75)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Epoch.AddMinutes(10), DomainChargingState.Charging, 11_000, 42,
                UsableBatteryCapacityKwh: 75)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Epoch.AddMinutes(20), DomainChargingState.Paused, null, 46)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Epoch.AddHours(13), DomainChargingState.Complete, null, 50)));

        using var document = System.Text.Json.JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual(Epoch.AddMinutes(20), root.GetProperty("endedAt").GetDateTimeOffset());
        Assert.AreEqual("socCapacityEstimate", root.GetProperty("energySource").GetString());
        Assert.AreEqual(4.5, root.GetProperty("energyKwh").GetDouble(), 0.001,
            "The paused poll's 46% is the last observed state, not the post-gap 50%.");
    }

    [TestMethod]
    public void A_session_crossing_a_tariff_boundary_keeps_its_weighted_cost()
    {
        var store = new VehicleHistoryStore(filePath);
        var revision = store.BeginWriter(Vehicle)!;
        ChargingObservation Sample(int minutes, double rate) =>
            new(Epoch.AddMinutes(minutes), DomainChargingState.Charging, 10_000, 40 + minutes / 6d,
                TariffPricePerKwh: rate);

        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(0, 1.0)));
        Assert.IsNotNull(store.ReadActiveChargingSession(Vehicle));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(10, 1.0)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(20, 1.0)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(30, 1.0)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(40, 2.0)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(50, 2.0)));
        Assert.IsTrue(store.RecordCharging(Vehicle, revision, Sample(59, 2.0)));
        var active = store.ReadActiveChargingSession(Vehicle);
        Assert.IsNotNull(active);
        Assert.IsTrue(active.EnergyKwh is > 0, "active energy " + active.EnergyKwh);
        Assert.IsTrue(store.RecordCharging(Vehicle, revision,
            new ChargingObservation(Epoch.AddMinutes(60), DomainChargingState.Complete,
                null, 50, TariffPricePerKwh: 2.0)));

        using var document = System.Text.Json.JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual(System.Text.Json.JsonValueKind.Number,
            root.GetProperty("estimatedCost").ValueKind, root.ToString());
        var weighted = root.GetProperty("estimatedCost").GetDouble();
        Assert.IsTrue(weighted is > 13 and < 15.2,
            "The weighted cost must sit between an all-day one-rate and an all-final-rate figure; actual "
            + weighted.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.AreEqual(9.833, root.GetProperty("energyKwh").GetDouble(), 0.01);
    }

    [TestMethod]
    public void UpdatingASessionMergesOnlyTheFactsTheHostSupplies()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.ChargingSession, Epoch,
            """{"id":"session-1","startedAt":"2026-02-01T08:00:00+00:00","energyKwh":10,"energyKwhKnown":true}""");
        var other = new TripHistoryScope("example", "account-2", Vehicle.Vin);
        store.Append(other, HistoryKind.ChargingSession, Epoch, """{"id":"session-1"}""");

        Assert.IsFalse(store.UpdateChargingSessionMetadata(other, "missing",
            new ChargingSessionMetadata(LocationName: "Elsewhere")));
        Assert.IsTrue(store.UpdateChargingSessionMetadata(Vehicle, "session-1",
            new ChargingSessionMetadata(LocationName: "Work", WallboxCost: 14.25,
                Note: "Paid at the meter", OverstayFee: 6.5)));

        using var document = System.Text.Json.JsonDocument.Parse(
            store.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual("Work", root.GetProperty("locationName").GetString());
        Assert.AreEqual(14.25, root.GetProperty("wallboxCost").GetDouble(), 0.001);
        Assert.AreEqual("Paid at the meter", root.GetProperty("note").GetString());
        Assert.AreEqual(6.5, root.GetProperty("overstayFee").GetDouble(), 0.001);
        Assert.AreEqual(10, root.GetProperty("energyKwh").GetDouble(), 0.001);
        Assert.IsFalse(root.TryGetProperty("spotCost", out _));
        Assert.AreEqual("{\"id\":\"session-1\"}",
            store.Read(other, HistoryKind.ChargingSession).Single().Payload);
    }

    [TestMethod]
    public void RecordsAreScopedOrderedAndPrunedByUtcCutoff()
    {
        var store = new VehicleHistoryStore(filePath);
        var other = new TripHistoryScope("example", "account-2", Vehicle.Vin);
        var third = new TripHistoryScope("polestar", "account-1", Vehicle.Vin);
        Assert.IsTrue(store.Append(Vehicle, HistoryKind.ChargingSession, Epoch, "{\"kwh\":10}") > 0);
        store.Append(Vehicle, HistoryKind.ChargingSample, Epoch.AddMinutes(5), "{\"kw\":11}");
        store.Append(Vehicle, HistoryKind.ChargingSession, Epoch.AddMinutes(10).ToOffset(TimeSpan.FromHours(-5)),
            "{\"kwh\":12}");
        store.Append(other, HistoryKind.ChargingSession, Epoch, "{\"kwh\":99}");
        store.Append(third, HistoryKind.ChargingSession, Epoch, "{\"kwh\":98}");

        var sessions = store.Read(Vehicle, HistoryKind.ChargingSession);
        Assert.HasCount(2, sessions);
        Assert.AreEqual("{\"kwh\":12}", sessions[0].Payload);
        Assert.AreEqual(Epoch.AddMinutes(10), sessions[0].RecordedAt);
        Assert.AreEqual(2L, store.Count(Vehicle, HistoryKind.ChargingSession));
        Assert.AreEqual(3L, store.Count(Vehicle));
        Assert.AreEqual(1L, store.Count(other));

        Assert.AreEqual(2, store.Prune(Vehicle, Epoch.AddMinutes(10)));
        Assert.AreEqual(1L, store.Count(Vehicle));
        Assert.AreEqual(1, store.Prune(Vehicle, Epoch.AddMinutes(11)));
        Assert.AreEqual(0L, store.Count(Vehicle));
        Assert.AreEqual(1L, store.Count(other));
        Assert.AreEqual(1L, store.Count(third));
    }

    [TestMethod]
    public void ReadLimitsAndTimeBoundsAreApplied()
    {
        var store = new VehicleHistoryStore(filePath);
        for (var minute = 0; minute < 5; minute++)
        {
            store.Append(Vehicle, HistoryKind.Activity, Epoch.AddMinutes(minute), $"{{\"n\":{minute}}}");
        }

        Assert.HasCount(2, store.Read(Vehicle, HistoryKind.Activity, limit: 2));
        Assert.HasCount(2, store.Read(Vehicle, HistoryKind.Activity, since: Epoch.AddMinutes(3)));
        Assert.HasCount(2, store.Read(Vehicle, HistoryKind.Activity, until: Epoch.AddMinutes(1)));
        Assert.IsEmpty(store.Read(Vehicle, HistoryKind.Activity, limit: 0));
    }

    [TestMethod]
    public void NonJsonPayloadsAndEditsDuringPendingEraseAreRejected()
    {
        var store = new VehicleHistoryStore(filePath);
        Assert.ThrowsExactly<ArgumentException>(() =>
            store.Append(Vehicle, HistoryKind.Health, Epoch, "not json"));
        // A row must exist for the aborting DELETE trigger to fire.
        Assert.IsTrue(store.Append(Vehicle, HistoryKind.Cache, Epoch, "{}") > 0);

        using (var connection = OpenForTest())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TRIGGER reject_delete BEFORE DELETE ON history_records
                BEGIN SELECT RAISE(ABORT, 'test erase failure'); END;
                """;
            command.ExecuteNonQuery();
        }

        Assert.ThrowsExactly<SqliteException>(() => store.StartErase(Vehicle, HistoryEraseKind.Everything));
        Assert.AreEqual(HistoryEraseKind.Everything, store.GetPendingErase(Vehicle)?.Kind);
        Assert.AreEqual(0L, store.Append(Vehicle, HistoryKind.Health, Epoch, "{}"));
        Assert.AreEqual(0L, new VehicleHistoryStore(filePath).Count(Vehicle, HistoryKind.Health));
    }

    [TestMethod]
    public void APendingEraseSurvivesReopenAndIsResumedForDetachedScopes()
    {
        var store = new VehicleHistoryStore(filePath);
        store.Append(Vehicle, HistoryKind.Cache, Epoch, "{}");
        store.Append(Vehicle, HistoryKind.Health, Epoch, "{}");
        using (var connection = OpenForTest())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TRIGGER reject_delete BEFORE DELETE ON history_records
                BEGIN SELECT RAISE(ABORT, 'test erase failure'); END;
                """;
            command.ExecuteNonQuery();
        }

        Assert.ThrowsExactly<SqliteException>(() => store.StartErase(Vehicle, HistoryEraseKind.Everything));
        using (var connection = OpenForTest())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP TRIGGER reject_delete";
            command.ExecuteNonQuery();
        }

        var reopened = new VehicleHistoryStore(filePath);
        Assert.AreEqual(2L, reopened.Count(Vehicle));
        Assert.AreEqual(2, reopened.ResumePendingErases());
        Assert.AreEqual(0L, reopened.Count(Vehicle));
        Assert.IsNull(reopened.GetPendingErase(Vehicle));
    }

    [TestMethod]
    public void ASampleEraseKeepsDurableMetadata()
    {
        var store = new VehicleHistoryStore(filePath);
        foreach (var kind in Enum.GetValues<HistoryKind>())
        {
            store.Append(Vehicle, kind, Epoch, $"{{\"kind\":\"{kind}\"}}");
        }

        Assert.IsTrue(store.StartErase(Vehicle, HistoryEraseKind.Samples) >= 0);
        Assert.IsFalse(store.Read(Vehicle, HistoryKind.ChargingSample).Any());
        Assert.IsFalse(store.Read(Vehicle, HistoryKind.ConsumptionUnit).Any());
        Assert.HasCount(1, store.Read(Vehicle, HistoryKind.Activity), "Activity ages out by retention, not by a sample wipe.");
        Assert.HasCount(1, store.Read(Vehicle, HistoryKind.ChargingSession));
        Assert.HasCount(1, store.Read(Vehicle, HistoryKind.Health));
        Assert.HasCount(1, store.Read(Vehicle, HistoryKind.TripPurpose));
        Assert.HasCount(1, store.Read(Vehicle, HistoryKind.HiddenTrip));
        Assert.IsNull(store.GetPendingErase(Vehicle));
    }

    [TestMethod]
    public void EraseAllLocalDataClearsEveryScope()
    {
        var store = new VehicleHistoryStore(filePath);
        var other = new TripHistoryScope("polestar", "account-9", "OTHER-VIN");
        store.Append(Vehicle, HistoryKind.Fuel, Epoch, "{}");
        store.Append(other, HistoryKind.Fuel, Epoch, "{}");
        Assert.AreEqual(2, store.EraseAllLocalData());
        Assert.AreEqual(0L, store.Count(Vehicle));
        Assert.AreEqual(0L, store.Count(other));
    }

    [TestMethod]
    public void ConcurrentAppendsKeepEveryRecord()
    {
        var first = new VehicleHistoryStore(filePath);
        var second = new VehicleHistoryStore(filePath);
        Parallel.For(0, 20, index =>
        {
            var store = index % 2 == 0 ? first : second;
            store.Append(Vehicle, HistoryKind.Warning, Epoch.AddSeconds(index), $"{{\"n\":{index}}}");
        });

        Assert.AreEqual(20L, new VehicleHistoryStore(filePath).Count(Vehicle));
    }

    [TestMethod]
    public void VersionOneUpgradesWithoutLosingRows()
    {
        using (var connection = OpenForTest())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE history_records (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    provider TEXT NOT NULL, account_id TEXT NOT NULL, vin TEXT NOT NULL,
                    kind INTEGER NOT NULL, recorded_ticks INTEGER NOT NULL, payload TEXT NOT NULL
                ) STRICT;
                INSERT INTO history_records (provider, account_id, vin, kind, recorded_ticks, payload)
                    VALUES ('example', 'account-1', 'TEST-VIN', 6, 0, '{"soh":92}');
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
        }

        var store = new VehicleHistoryStore(filePath);
        Assert.AreEqual(4L, Scalar("PRAGMA user_version"));
        Assert.AreEqual(1L, Scalar("SELECT COUNT(*) FROM sqlite_schema WHERE name = 'pending_erasures'"));
        Assert.HasCount(1, store.Read(Vehicle, HistoryKind.Health));
    }

    [TestMethod]
    public void VersionThreeUpgradesWithoutLosingNewFamilyRows()
    {
        using (var connection = OpenForTest())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE history_records (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    provider TEXT NOT NULL, account_id TEXT NOT NULL, vin TEXT NOT NULL,
                    kind INTEGER NOT NULL, recorded_ticks INTEGER NOT NULL, payload TEXT NOT NULL
                ) STRICT;
                INSERT INTO history_records (provider, account_id, vin, kind, recorded_ticks, payload)
                    VALUES ('example', 'account-1', 'TEST-VIN', 17, 0, '{"batteryPercent":62}');
                INSERT INTO history_records (provider, account_id, vin, kind, recorded_ticks, payload)
                    VALUES ('example', 'account-1', 'TEST-VIN', 12, 0, '{"position":"frontLeft","kilopascals":240}');
                CREATE TABLE pending_erasures (
                    provider TEXT NOT NULL, account_id TEXT NOT NULL, vin TEXT NOT NULL,
                    kind INTEGER NOT NULL, revision TEXT NOT NULL,
                    PRIMARY KEY (provider, account_id, vin)
                ) STRICT;
                CREATE TABLE coordinated_erasures (
                    provider TEXT NOT NULL, account_id TEXT NOT NULL, vin TEXT NOT NULL,
                    kind INTEGER NOT NULL, revision TEXT NOT NULL,
                    PRIMARY KEY (provider, account_id, vin)
                ) STRICT;
                CREATE TABLE charging_recording (
                    provider TEXT NOT NULL, account_id TEXT NOT NULL, vin TEXT NOT NULL,
                    last_ticks INTEGER NOT NULL, active_session TEXT,
                    PRIMARY KEY (provider, account_id, vin)
                ) STRICT;
                CREATE TABLE recording_epoch (
                    id INTEGER PRIMARY KEY CHECK (id = 1), revision TEXT NOT NULL,
                    erased_ticks INTEGER NOT NULL
                ) STRICT;
                INSERT INTO recording_epoch VALUES (1, 'revision', 0);
                CREATE INDEX history_records_by_scope
                    ON history_records (provider, account_id, vin, kind, recorded_ticks DESC, id DESC);
                PRAGMA application_id = 1213417555;
                PRAGMA user_version = 3;
                """;
            command.ExecuteNonQuery();
        }

        var store = new VehicleHistoryStore(filePath);

        Assert.AreEqual(4L, Scalar("PRAGMA user_version"));
        Assert.AreEqual(1L, Scalar(
            "SELECT COUNT(*) FROM sqlite_schema WHERE name = 'history_records_by_scope_recorded'"));
        Assert.HasCount(1, store.Read(Vehicle, HistoryKind.BatteryLevel));
        Assert.HasCount(1, store.Read(Vehicle, HistoryKind.TyrePressure));
    }

    [TestMethod]
    public void ForeignAndFutureDatabasesAreRefused()
    {
        var futurePath = filePath + "-future";
        var foreignPath = filePath + "-foreign";
        try
        {
            CreateDatabase(futurePath, "PRAGMA user_version = 900;");
            Assert.ThrowsExactly<InvalidDataException>(() => new VehicleHistoryStore(futurePath));

            CreateDatabase(foreignPath, "PRAGMA application_id = 99; CREATE TABLE unrelated (x);");
            Assert.ThrowsExactly<InvalidDataException>(() => new VehicleHistoryStore(foreignPath));
        }
        finally
        {
            File.Delete(futurePath);
            File.Delete(foreignPath);
        }
    }

    private long Scalar(string sql)
    {
        using var connection = OpenForTest();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    private static void CreateDatabase(string path, string statements)
    {
        var options = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        };
        using var connection = new SqliteConnection(options.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = statements;
        command.ExecuteNonQuery();
    }

    private SqliteConnection OpenForTest()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        connection.Open();
        return connection;
    }
}
