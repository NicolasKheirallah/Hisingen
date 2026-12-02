using System.Text;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Storage;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class PersistencePrivacyHardeningTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle =
        new("example", "account-1", "TEST-VIN");
    private string root = null!;
    private string historyPath = null!;
    private string tripPath = null!;
    private string preferencesPath = null!;

    [TestInitialize]
    public void SetUp()
    {
        root = Path.Combine(Path.GetTempPath(), $"hisingen-privacy-hardening-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        historyPath = Path.Combine(root, "history.sqlite3");
        tripPath = Path.Combine(root, "trips.sqlite3");
        preferencesPath = Path.Combine(root, "preferences.sqlite3");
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
    public void CoordinatedLocationClearRevokesConsentAndRejectsAStaleWriter()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var trips = new TripHistoryStore(tripPath);
        var history = new VehicleHistoryStore(historyPath);
        var recorder = new TelemetryRecorder(trips, history, preferences);
        preferences.Set(PreferenceKeys.PersistLocationHistory, true);
        var stale = recorder.BeginRefresh(Vehicle)!;

        new HistoryEraseCoordinator(history, trips, preferences).ClearLocations(Vehicle);

        Assert.IsFalse(preferences.Get(PreferenceKeys.PersistLocationHistory));
        var sample = new ReadingSnapshot(Epoch, new Dictionary<string, double?>(StringComparer.Ordinal)
        {
            ["odometerKm"] = 1_000,
            ["latitude"] = 57.7,
            ["longitude"] = 11.9
        }, []);
        Assert.IsFalse(recorder.Record(stale, sample));
        Assert.AreEqual(0L, Scalar(tripPath, "SELECT COUNT(*) FROM trip_samples"));
        Assert.AreEqual(0L, history.Count(Vehicle));

        var admitted = recorder.BeginRefresh(Vehicle)!;
        Assert.IsTrue(recorder.Record(admitted, sample));
        Assert.AreEqual(0L, Scalar(
            tripPath,
            "SELECT COUNT(*) FROM trip_samples WHERE latitude IS NOT NULL OR longitude IS NOT NULL"));
        var row = history.Read(Vehicle, HistoryKind.ConsumptionUnit).Single();
        Assert.IsFalse(row.Payload.Contains("latitude", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(row.Payload.Contains("longitude", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void InFlightConsentTokenIsRevokedAndItsHistoryBarrierIsRotatedAtRecordTime()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var trips = new TripHistoryStore(tripPath);
        var history = new VehicleHistoryStore(historyPath);
        var recorder = new TelemetryRecorder(trips, history, preferences);
        preferences.Set(PreferenceKeys.PersistLocationHistory, true);
        var queued = recorder.BeginRefresh(Vehicle)!;
        var capturedRevision = queued.HistoryRevision;
        var capturedTripRevision = queued.StoreRefresh.Revision;
        preferences.Set(PreferenceKeys.PersistLocationHistory, false);

        var recorded = recorder.Record(
            queued,
            new ReadingSnapshot(Epoch, new Dictionary<string, double?>(StringComparer.Ordinal)
            {
                ["odometerKm"] = 1_000,
                ["latitude"] = 57.7,
                ["longitude"] = 11.9
            }, []));

        Assert.IsFalse(recorded);
        Assert.AreNotEqual(capturedRevision, history.BeginWriter(Vehicle));
        Assert.AreNotEqual(capturedTripRevision, trips.BeginRefresh(Vehicle)!.Revision);
        Assert.AreEqual(0L, Scalar(tripPath, "SELECT COUNT(*) FROM trip_samples"));
        Assert.AreEqual(0L, history.Count(Vehicle));
        Assert.IsFalse(trips.GetPrivacy(Vehicle).PersistLocation);
        Assert.IsFalse(trips.GetPrivacy(Vehicle).ErasePending);
    }

    [TestMethod]
    public void DirectConsentOptOutUsesTheRegisteredCrossStoreAuthority()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var history = new VehicleHistoryStore(historyPath);
        var trips = new TripHistoryStore(tripPath);
        _ = new TelemetryRecorder(trips, history, preferences);
        preferences.Set(PreferenceKeys.PersistLocationHistory, true);
        trips.SetLocationHistory(Vehicle, true);
        Assert.IsTrue(trips.Record(
            trips.BeginRefresh(Vehicle)!,
            new TripSample(Epoch, OdometerKm: 1_000, Latitude: 57.7, Longitude: 11.9)));
        history.Append(
            Vehicle, HistoryKind.ConsumptionUnit, Epoch,
            """{"values":{"latitude":57.7,"longitude":11.9}}""");
        var stale = trips.BeginRefresh(Vehicle)!;

        trips.SetLocationHistory(Vehicle, false);

        Assert.IsFalse(preferences.Get(PreferenceKeys.PersistLocationHistory));
        Assert.AreEqual(0L, Scalar(
            tripPath,
            "SELECT COUNT(*) FROM trip_samples WHERE latitude IS NOT NULL OR longitude IS NOT NULL"));
        StringAssert.Contains(
            history.Read(Vehicle, HistoryKind.ConsumptionUnit).Single().Payload, "values");
        Assert.IsFalse(history.Read(Vehicle, HistoryKind.ConsumptionUnit).Single().Payload
            .Contains("latitude", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(trips.Record(
            stale, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010,
                Latitude: 57.8, Longitude: 12.0)));
    }

    [TestMethod]
    public void ConsentWriteFailureLeavesAResumableLocationBarrierBeforeErasure()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var history = new VehicleHistoryStore(historyPath);
        var trips = new TripHistoryStore(tripPath);
        var recorder = new TelemetryRecorder(trips, history, preferences);
        preferences.Set(PreferenceKeys.PersistLocationHistory, true);
        var stale = recorder.BeginRefresh(Vehicle)!;
        Execute(preferencesPath, """
            CREATE TRIGGER reject_location_revoke BEFORE UPDATE ON preferences
            WHEN OLD.key = 'persist_location_history'
            BEGIN SELECT RAISE(ABORT, 'injected consent failure'); END;
            """);

        Assert.ThrowsExactly<SqliteException>(
            () => new HistoryEraseCoordinator(history, trips, preferences).ClearLocations(Vehicle));

        Assert.AreEqual(HistoryEraseKind.Locations, history.GetPendingErase(Vehicle)!.Value.Kind);
        Assert.IsNull(recorder.BeginRefresh(Vehicle));
        Assert.IsTrue(preferences.Get(PreferenceKeys.PersistLocationHistory));
        Execute(preferencesPath, "DROP TRIGGER reject_location_revoke");

        var reopenedHistory = new VehicleHistoryStore(historyPath);
        var reopenedTrips = new TripHistoryStore(tripPath);
        _ = new TelemetryRecorder(
            reopenedTrips, reopenedHistory,
            new PreferencesStore(preferencesPath));
        Assert.AreEqual(0, reopenedHistory.ResumePendingErases());
        Assert.IsFalse(new PreferencesStore(preferencesPath)
            .Get(PreferenceKeys.PersistLocationHistory));
        Assert.IsNull(reopenedHistory.GetPendingErase(Vehicle));
        Assert.IsFalse(recorder.Record(
            stale,
            new ReadingSnapshot(Epoch, new Dictionary<string, double?>
            {
                ["odometerKm"] = 1_000,
                ["latitude"] = 57.7,
                ["longitude"] = 11.9
            }, [])));
    }

    [TestMethod]
    public void AnUnprovableLegacyPayloadKeepsErasePendingInsteadOfReportingSuccess()
    {
        var history = new VehicleHistoryStore(historyPath);
        var trips = new TripHistoryStore(tripPath);
        _ = new TelemetryRecorder(
            trips, history, new PreferencesStore(preferencesPath));
        history.Append(Vehicle, HistoryKind.Health, Epoch, "{}");
        Execute(historyPath, "UPDATE history_records SET payload = 'not json'");

        Assert.ThrowsExactly<InvalidDataException>(
            () => history.ScrubLocations(Vehicle));

        Assert.AreEqual(HistoryEraseKind.Locations, history.GetPendingErase(Vehicle)!.Value.Kind);
        Assert.AreEqual("not json",
            history.Read(Vehicle, HistoryKind.Health).Single().Payload);
        Assert.IsTrue(trips.GetPrivacy(Vehicle).ErasePending);
    }

    [TestMethod]
    public void LocationClearCannotDowngradeAFullEraseWhoseTripBarrierWasNeverStarted()
    {
        var history = new VehicleHistoryStore(historyPath);
        var trips = new TripHistoryStore(tripPath);
        var coordinator = new HistoryEraseCoordinator(history, trips);
        history.Append(Vehicle, HistoryKind.Health, Epoch, """{"soh":92}""");
        Assert.IsTrue(trips.Record(
            trips.BeginRefresh(Vehicle)!,
            new TripSample(Epoch, OdometerKm: 1_000, Latitude: 57.7, Longitude: 11.9)));

        // Simulates a crash after the history-side full-erase barrier and before the trip
        // store has seen the coordinated request.
        Assert.AreEqual(
            HistoryEraseKind.Everything,
            history.BeginCoordinatedErase(Vehicle, HistoryEraseKind.Everything).Kind);

        Assert.AreEqual(2, coordinator.ClearLocations(Vehicle));

        Assert.AreEqual(0L, history.Count(Vehicle));
        Assert.AreEqual(0L, Scalar(tripPath, "SELECT COUNT(*) FROM trip_samples"));
        Assert.IsNull(history.GetPendingErase(Vehicle));
        Assert.IsFalse(trips.GetPrivacy(Vehicle).ErasePending);
    }

    [TestMethod]
    public void LocationWrapperReturnsBothStoresChangesWithoutASecondPhysicalCleanup()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var trips = new TripHistoryStore(tripPath);
        var history = new VehicleHistoryStore(historyPath);
        var recorder = new TelemetryRecorder(trips, history, preferences);
        preferences.Set(PreferenceKeys.PersistLocationHistory, true);
        RecorderPrivacyBridge.Apply(preferences, trips, Vehicle);
        Assert.IsTrue(trips.Record(
            trips.BeginRefresh(Vehicle)!,
            new TripSample(Epoch, OdometerKm: 1_000, Latitude: 57.7, Longitude: 11.9)));
        history.Append(
            Vehicle, HistoryKind.ConsumptionUnit, Epoch,
            """{"values":{"latitude":57.7,"longitude":11.9}}""");

        var first = history.ScrubLocations(Vehicle);
        var second = trips.ClearLocations(Vehicle);

        Assert.AreEqual(2, first + second);
        Assert.AreEqual(0L, Scalar(
            tripPath,
            "SELECT COUNT(*) FROM trip_samples WHERE latitude IS NOT NULL OR longitude IS NOT NULL"));
        Assert.AreEqual(0L, Scalar(
            historyPath,
            "SELECT COUNT(*) FROM history_records WHERE payload LIKE '%latitude%' OR payload LIKE '%longitude%'"));
        Assert.IsFalse(recorder.BeginRefresh(Vehicle)!.PersistLocation);
    }

    [TestMethod]
    public void FullEraseFailureAfterHistoryConvergesWhenReopened()
    {
        var history = new VehicleHistoryStore(historyPath);
        var trips = new TripHistoryStore(tripPath);
        history.Append(Vehicle, HistoryKind.Health, Epoch, """{"soh": 92}""");
        Assert.IsTrue(trips.Record(
            trips.BeginRefresh(Vehicle)!,
            new TripSample(Epoch, OdometerKm: 1_000)));
        Execute(tripPath, """
            CREATE TRIGGER reject_trip_erase BEFORE DELETE ON trip_samples
            BEGIN SELECT RAISE(ABORT, 'injected cross-store failure'); END;
            """);

        Assert.ThrowsExactly<SqliteException>(
            () => new HistoryEraseCoordinator(history, trips).Erase(Vehicle));
        Assert.AreEqual(0L, history.Count(Vehicle));
        Assert.AreEqual(1L, Scalar(tripPath, "SELECT COUNT(*) FROM trip_samples"));
        Assert.IsNotNull(history.GetPendingErase(Vehicle));
        Assert.IsTrue(trips.GetPrivacy(Vehicle).ErasePending);

        var reopenedHistory = new VehicleHistoryStore(historyPath);
        var reopenedTrips = new TripHistoryStore(tripPath);
        _ = new TelemetryRecorder(
            reopenedTrips, reopenedHistory,
            new PreferencesStore(preferencesPath));
        Execute(tripPath, "DROP TRIGGER reject_trip_erase");

        Assert.AreEqual(1, reopenedHistory.ResumePendingErases());

        Assert.AreEqual(0L, reopenedHistory.Count(Vehicle));
        Assert.AreEqual(0L, Scalar(tripPath, "SELECT COUNT(*) FROM trip_samples"));
        Assert.IsNull(reopenedHistory.GetPendingErase(Vehicle));
        Assert.AreEqual(0, reopenedHistory.CoordinatedErases().Count);
        Assert.IsFalse(reopenedTrips.GetPrivacy(Vehicle).ErasePending);
    }

    [TestMethod]
    public void StoreConstructorsExposeCorruptionRecoveryAndGuardFutureFiles()
    {
        AssertQuarantined("history.sqlite3",
            path => new VehicleHistoryStore(path).GuardResult);
        AssertQuarantined("trips.sqlite3",
            path => new TripHistoryStore(path).GuardResult);
        AssertQuarantined("preferences.sqlite3",
            path => new PreferencesStore(path).GuardResult);

        AssertFutureRefused("future-history.sqlite3",
            path => new VehicleHistoryStore(path));
        AssertFutureRefused("future-trips.sqlite3",
            path => new TripHistoryStore(path));
        AssertFutureRefused("future-preferences.sqlite3",
            path => new PreferencesStore(path));
    }

    [TestMethod]
    public void StoreConstructorBacksUpBeforeARealMigration()
    {
        Execute(historyPath, """
            CREATE TABLE history_records (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                provider TEXT NOT NULL, account_id TEXT NOT NULL, vin TEXT NOT NULL,
                kind INTEGER NOT NULL, recorded_ticks INTEGER NOT NULL, payload TEXT NOT NULL
            ) STRICT;
            INSERT INTO history_records (provider, account_id, vin, kind, recorded_ticks, payload)
                VALUES ('example', 'account-1', 'TEST-VIN', 6, 0, '{"soh":92}');
            PRAGMA user_version = 1;
            """);

        var store = new VehicleHistoryStore(historyPath);

        Assert.AreEqual(DatabaseGuardAction.BackedUp, store.GuardResult.Action);
        Assert.IsTrue(File.Exists(historyPath + ".bak"));
        Assert.HasCount(1, store.Read(Vehicle, HistoryKind.Health));
    }

    [TestMethod]
    public void RetentionPreservesOpenWarningsDurableRowsAndCacheRank()
    {
        var history = new VehicleHistoryStore(historyPath);
        var old = Epoch.AddDays(-500);
        history.Append(Vehicle, HistoryKind.Warning, old, """{"warning":"open","isOpen":true}""");
        history.Append(Vehicle, HistoryKind.Warning, old, """{"warning":"closed","isOpen":false}""");
        history.Append(Vehicle, HistoryKind.Fuel, old, """{"liters":40}""");
        history.Append(Vehicle, HistoryKind.Maintenance, old, """{"service":"complete"}""");
        history.Append(Vehicle, HistoryKind.HiddenTrip, old, """{"trip":"hidden"}""");
        for (var index = 0; index < HistoryRetentionPolicy.CacheRowCap + 3; index++)
        {
            history.Append(Vehicle, HistoryKind.Cache, Epoch.AddMinutes(index), $$"""{"index":{{index}}}""");
        }

        var policy = new HistoryRetentionPolicy(30);
        Assert.AreEqual(3, history.Prune(
            Vehicle, HistoryKind.Cache,
            Epoch - TimeSpan.FromDays(policy.PruneHorizonDays(HistoryKind.Cache))));
        Assert.AreEqual(1L, history.Prune(
            Vehicle, HistoryKind.Warning,
            Epoch - TimeSpan.FromDays(policy.PruneHorizonDays(HistoryKind.Warning))));
        history.Prune(
            Vehicle, HistoryKind.Fuel,
            Epoch - TimeSpan.FromDays(policy.PruneHorizonDays(HistoryKind.Fuel)));

        var warnings = history.Read(Vehicle, HistoryKind.Warning);
        Assert.HasCount(1, warnings);
        Assert.AreEqual("""{"warning":"open","isOpen":true}""", warnings[0].Payload);
        Assert.AreEqual(1L, history.Count(Vehicle, HistoryKind.Fuel));
        Assert.AreEqual(1L, history.Count(Vehicle, HistoryKind.Maintenance));
        Assert.AreEqual(1L, history.Count(Vehicle, HistoryKind.HiddenTrip));
        Assert.AreEqual((long)HistoryRetentionPolicy.CacheRowCap,
            history.Count(Vehicle, HistoryKind.Cache));
    }

    [TestMethod]
    public void ResetTransferableRollsBackEveryDeleteOnFailure()
    {
        var store = new PreferencesStore(preferencesPath);
        store.Set(PreferenceKeys.DistanceUnit, "miles");
        store.Set(PreferenceKeys.TimeFormat, "12h");
        Execute(preferencesPath, """
            CREATE TRIGGER reject_transfer_reset BEFORE DELETE ON preferences
            WHEN OLD.key = 'time_format'
            BEGIN SELECT RAISE(ABORT, 'injected reset failure'); END;
            """);

        Assert.ThrowsExactly<SqliteException>(() => store.ResetTransferable());

        var reopened = new PreferencesStore(preferencesPath);
        Assert.AreEqual("miles", reopened.Get(PreferenceKeys.DistanceUnit));
        Assert.AreEqual("12h", reopened.Get(PreferenceKeys.TimeFormat));
    }

    private void AssertQuarantined(string name, Func<string, DatabaseGuardResult> open)
    {
        var path = Path.Combine(root, name);
        var original = Encoding.UTF8.GetBytes("not a sqlite database");
        File.WriteAllBytes(path, original);

        var result = open(path);

        Assert.AreEqual(DatabaseGuardAction.Quarantined, result.Action);
        var quarantined = Directory.GetFiles(root, name + ".corrupt-*");
        Assert.AreEqual(1, quarantined.Length);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(quarantined[0]));
        Assert.IsTrue(File.Exists(path));
    }

    private void AssertFutureRefused(string name, Action<string> open)
    {
        var path = Path.Combine(root, name);
        Execute(path, "CREATE TABLE marker (x INTEGER); PRAGMA user_version = 900;");

        var exception = Assert.ThrowsExactly<InvalidDataException>(() => open(path));

        Assert.AreEqual(DatabaseGuardAction.RefusedFutureVersion,
            exception.Data[DatabaseGuard.ExceptionActionKey]);
        Assert.IsTrue(File.Exists(path));
        Assert.AreEqual(900L, Scalar(path, "PRAGMA user_version"));
    }

    private static object? Scalar(string path, string sql)
    {
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void Execute(string path, string sql)
    {
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        connection.Open();
        return connection;
    }
}
