using System.Text;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Storage;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>Regression cases for the privacy, retention and durability audit rows (BUG-13 to BUG-17).</summary>
[TestClass]
public sealed class PrivBugFixTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private const string LatitudeText = "51.123456";
    private const string LongitudeText = "-0.654321";
    private const string AddressText = "Storgatan 1";

    private string root = null!;
    private string tripPath = null!;
    private string historyPath = null!;
    private string preferencesPath = null!;

    [TestInitialize]
    public void SetUp()
    {
        root = Path.Combine(Path.GetTempPath(), $"hisingen-priv-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        tripPath = Path.Combine(root, "trips.sqlite3");
        historyPath = Path.Combine(root, "history.sqlite3");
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
    public void EachHistoryKindPrunesAtItsOwnHorizonAndLocationKindsUseTheLocationHorizon()
    {
        var policy = new HistoryRetentionPolicy();

        Assert.AreEqual(90, policy.LocationHorizonDays);
        Assert.AreEqual(90, policy.PruneHorizonDays(HistoryKind.ConsumptionUnit));
        Assert.AreEqual(90, policy.PruneHorizonDays(HistoryKind.ChargingSession));
        Assert.AreEqual(180, policy.PruneHorizonDays(HistoryKind.Activity));
        Assert.AreEqual(730, policy.PruneHorizonDays(HistoryKind.Health));
        Assert.AreEqual(1, policy.PruneHorizonDays(HistoryKind.Diagnostic));

        var longest = new HistoryRetentionPolicy(365);
        Assert.AreEqual(365, longest.PruneHorizonDays(HistoryKind.ConsumptionUnit));
        Assert.AreEqual(180, longest.PruneHorizonDays(HistoryKind.Activity));
    }

    [TestMethod]
    public void PruningOneKindLeavesOtherKindsUntouched()
    {
        var history = new VehicleHistoryStore(historyPath);
        history.Append(Vehicle, HistoryKind.Diagnostic, Epoch.AddDays(-2), "{\"n\":1}");
        history.Append(Vehicle, HistoryKind.Health, Epoch.AddDays(-2), "{\"n\":2}");

        Assert.AreEqual(1L, history.Prune(Vehicle, HistoryKind.Diagnostic, Epoch.AddDays(-1)));

        Assert.AreEqual(0L, history.Count(Vehicle, HistoryKind.Diagnostic));
        Assert.AreEqual(1L, history.Count(Vehicle, HistoryKind.Health));
    }

    [TestMethod]
    public void LocationErasureScrubsCoordinatesFromEveryTableAndTheFilesThemselves()
    {
        var trips = new TripHistoryStore(tripPath);
        var history = new VehicleHistoryStore(historyPath);
        trips.SetLocationHistory(Vehicle, enabled: true);
        var token = trips.BeginRefresh(Vehicle)!;
        Assert.IsTrue(trips.Record(token,
            new TripSample(Epoch, OdometerKm: 1_000, Latitude: 51.123456, Longitude: -0.654321)));
        history.Append(Vehicle, HistoryKind.ConsumptionUnit, Epoch,
            "{\"fetchedAt\":\"2026-01-01T12:00:00.0000000+00:00\",\"values\":{\"odometerKm\":1000,"
            + "\"latitude\":51.123456,\"longitude\":-0.654321},\"missing\":[],\"persistLocation\":true}");
        history.Append(Vehicle, HistoryKind.Health, Epoch, "{\"address\":\"Storgatan 1\",\"score\":3}");
        history.Append(Vehicle, HistoryKind.Fuel, Epoch, "{\"litres\":40}");

        Assert.AreEqual(2, history.ScrubLocations(Vehicle));
        trips.ClearLocations(Vehicle);

        Assert.AreEqual(0L, Count(historyPath,
            "SELECT COUNT(*) FROM history_records WHERE payload LIKE '%latitude%' OR payload LIKE '%longitude%' OR payload LIKE '%address%'"));
        Assert.AreEqual(0L, Count(tripPath, "SELECT COUNT(*) FROM trip_samples WHERE latitude IS NOT NULL OR longitude IS NOT NULL"));
        Assert.AreEqual(1L, Count(historyPath, "SELECT COUNT(*) FROM history_records WHERE kind = 7"));
        Assert.IsFalse(FileContains(historyPath, LatitudeText));
        Assert.IsFalse(FileContains(historyPath, AddressText));
        Assert.IsFalse(FileContains(tripPath, LatitudeText));
        Assert.IsFalse(FileContains(tripPath, LongitudeText));
    }

    [TestMethod]
    public void AnInterruptedTripEraseResumesWhenTheHostResumesPendingErases()
    {
        var trips = new TripHistoryStore(tripPath);
        var token = trips.BeginRefresh(Vehicle)!;
        Assert.IsTrue(trips.Record(token, new TripSample(Epoch, OdometerKm: 1_000)));
        // Simulates an erase that committed its pending state and then stopped before finishing.
        Execute(tripPath, "UPDATE trip_privacy SET pending_erase = 2");

        var reopened = new TripHistoryStore(tripPath);
        Assert.IsTrue(reopened.GetPrivacy(Vehicle).ErasePending);
        Assert.IsNull(reopened.BeginRefresh(Vehicle));

        Assert.AreEqual(1, reopened.ResumePendingErases());
        Assert.IsFalse(reopened.GetPrivacy(Vehicle).ErasePending);
        Assert.AreEqual(0L, Count(tripPath, "SELECT COUNT(*) FROM trip_samples"));
        Assert.IsNotNull(reopened.BeginRefresh(Vehicle));
    }

    [TestMethod]
    public void MigrationBackupIncludesRowsThatLiveOnlyInTheWalFile()
    {
        var path = Path.Combine(root, "guarded.sqlite3");
        using var connection = Open(path);
        Execute(connection, "PRAGMA journal_mode = WAL");
        Execute(connection, "PRAGMA wal_autocheckpoint = 0");
        Execute(connection, "PRAGMA user_version = 1");
        Execute(connection, "CREATE TABLE guarded (value INTEGER NOT NULL)");
        Execute(connection, "INSERT INTO guarded (value) VALUES (42)");

        // The writer stays open, so the row is still only in the WAL when the guard copies the file.
        var result = DatabaseGuard.Prepare(path, supportedVersion: 2, preexisting: true,
            fileSystem: new PhysicalDatabaseGuardFileSystem());

        Assert.AreEqual(DatabaseGuardAction.BackedUp, result.Action);
        using var backup = Open(result.ArtifactPath!);
        using var command = backup.CreateCommand();
        command.CommandText = "SELECT value FROM guarded";
        Assert.AreEqual(42L, command.ExecuteScalar());
    }

    [TestMethod]
    public void AStaleRefreshAfterAnEraseWritesNeitherTripNorHistoryRow()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var trips = new TripHistoryStore(tripPath);
        var history = new VehicleHistoryStore(historyPath);
        var recorder = new TelemetryRecorder(trips, history, preferences, privacyGate: (_, _, _) => { });
        var stale = recorder.BeginRefresh(Vehicle)!;
        trips.Erase(Vehicle);

        Assert.IsFalse(recorder.Record(stale, Snapshot(1_000, Epoch)));

        Assert.AreEqual(0L, history.Count(Vehicle, HistoryKind.ConsumptionUnit));
        Assert.AreEqual(0L, Count(tripPath, "SELECT COUNT(*) FROM trip_samples"));
    }

    [TestMethod]
    public void TripAndHistoryRowsStayPairedAcrossAcceptedAndRejectedReadings()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var trips = new TripHistoryStore(tripPath);
        var history = new VehicleHistoryStore(historyPath);
        var recorder = new TelemetryRecorder(trips, history, preferences, privacyGate: (_, _, _) => { });
        var token = recorder.BeginRefresh(Vehicle)!;

        Assert.IsTrue(recorder.Record(token, Snapshot(1_000, Epoch)));
        Assert.IsFalse(recorder.Record(token, Snapshot(1_000, Epoch)));
        Assert.IsTrue(recorder.Record(token, Snapshot(1_010, Epoch.AddMinutes(5))));

        Assert.AreEqual(2L, history.Count(Vehicle, HistoryKind.ConsumptionUnit));
        Assert.AreEqual(2L, Count(tripPath, "SELECT COUNT(*) FROM trip_samples"));
    }

    private static ReadingSnapshot Snapshot(double odometerKm, DateTimeOffset fetchedAt) =>
        new(fetchedAt, new Dictionary<string, double?>(StringComparer.Ordinal) { ["odometerKm"] = odometerKm },
            Array.Empty<string>());

    private static bool FileContains(string path, string text)
    {
        var pattern = Encoding.UTF8.GetBytes(text);
        foreach (var candidate in new[] { path, path + "-wal" })
        {
            if (File.Exists(candidate) && File.ReadAllBytes(candidate).AsSpan().IndexOf(pattern) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void Execute(string path, string sql)
    {
        using var connection = Open(path);
        Execute(connection, sql);
    }

    private static long Count(string path, string sql)
    {
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }
}
