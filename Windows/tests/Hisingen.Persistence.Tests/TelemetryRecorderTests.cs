using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class TelemetryRecorderTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string tripPath = null!;
    private string historyPath = null!;
    private string preferencesPath = null!;

    [TestInitialize]
    public void SetUp()
    {
        var root = Path.Combine(Path.GetTempPath(), $"hisingen-recorder-{Guid.NewGuid():N}");
        tripPath = Path.Combine(root, "trips.sqlite3");
        historyPath = Path.Combine(root, "history.sqlite3");
        preferencesPath = Path.Combine(root, "preferences.sqlite3");
        Directory.CreateDirectory(root);
    }

    [TestCleanup]
    public void CleanUp()
    {
        var root = Path.GetDirectoryName(tripPath)!;
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void NormalizeKeepsMissingFieldsAndDiscardsNonFiniteNumbers()
    {
        var values = new Dictionary<string, double?>(StringComparer.Ordinal)
        {
            ["odometer"] = 1_234.5,
            ["tripAutoKm"] = 0d,
            ["longitude"] = double.NaN,
            ["ambientTemperature"] = -7.25,
            ["averageConsumptionLPer100Km"] = 6.2,
            ["usableBatteryCapacityKwh"] = 77.8
        };
        var missing = new[] { "latitude", "battery" };
        var reading = TelemetryRecorder.Normalize(new ReadingSnapshot(Epoch, values, missing));

        Assert.AreEqual(Epoch, reading.FetchedAt);
        Assert.AreEqual(1_234.5, reading.OdometerKm);
        Assert.AreEqual(0d, reading.TripAutomaticKm);
        Assert.IsNull(reading.TripManualKm);
        Assert.IsNull(reading.Longitude);
        Assert.AreEqual(-7.25, reading.AmbientTemperatureCelsius);
        Assert.AreEqual(6.2, reading.AverageConsumption);
        Assert.AreEqual("l", reading.AverageConsumptionUnit);
        Assert.AreEqual(77.8, reading.UsableBatteryCapacityKwh);
        Assert.IsTrue(reading.HasCounters);
        CollectionAssert.AreEqual(missing, reading.Missing.ToArray());

        var empty = TelemetryRecorder.Normalize(
            new ReadingSnapshot(Epoch, new Dictionary<string, double?>(), ["odometerKm"]));
        Assert.IsFalse(empty.HasCounters);
    }

    [TestMethod]
    public void RecordRoutesOneReadingIntoBothStoresWithoutFabricatingFields()
    {
        var preferences = new PreferencesStore(preferencesPath);
        preferences.Set(PreferenceKeys.PersistLocationHistory, true);
        var trips = new TripHistoryStore(tripPath);
        var history = new VehicleHistoryStore(historyPath);
        var recorder = new TelemetryRecorder(trips, history, preferences);
        var token = recorder.BeginRefresh(Vehicle)!;

        var snapshot = new ReadingSnapshot(Epoch, new Dictionary<string, double?>(StringComparer.Ordinal)
        {
            ["odometerKm"] = 1_000,
            ["usableBatteryCapacityKwh"] = 78,
            ["latitude"] = 45.25,
            ["longitude"] = 12.5,
            ["battery"] = 70
        }, ["tripAutomaticKm", "tripManualKm", "averageConsumption", "ambientTemperatureCelsius"]);

        Assert.IsTrue(recorder.Record(token, snapshot));
        using (var connection = Open(tripPath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT recorded_ticks, odometer_km, auto_km, manual_km, consumption,
                       ambient_c, latitude, longitude FROM trip_samples
                """;
            using var reader = command.ExecuteReader();
            Assert.IsTrue(reader.Read());
            Assert.AreEqual(Epoch.UtcTicks, reader.GetInt64(0));
            Assert.AreEqual(1_000d, reader.GetDouble(1));
            Assert.IsTrue(reader.IsDBNull(2));
            Assert.IsTrue(reader.IsDBNull(3));
            Assert.IsTrue(reader.IsDBNull(4));
            Assert.IsTrue(reader.IsDBNull(5));
            Assert.AreEqual(45.25d, reader.GetDouble(6));
            Assert.AreEqual(12.5d, reader.GetDouble(7));
            Assert.IsFalse(reader.Read());
        }

        var rows = history.Read(Vehicle, HistoryKind.ConsumptionUnit);
        Assert.AreEqual(1, rows.Count);
        Assert.AreEqual(Epoch, rows[0].RecordedAt);
        using var document = JsonDocument.Parse(rows[0].Payload);
        var values = document.RootElement.GetProperty("values");
        Assert.AreEqual(1_000d, values.GetProperty("odometerKm").GetDouble());
        Assert.AreEqual(78d, values.GetProperty("usableBatteryCapacityKwh").GetDouble());
        Assert.AreEqual(45.25d, values.GetProperty("latitude").GetDouble());
        Assert.IsFalse(values.TryGetProperty("tripManualKm", out _));
        Assert.IsFalse(values.TryGetProperty("averageConsumption", out _));
        Assert.IsFalse(values.TryGetProperty("battery", out _));
        Assert.AreEqual(4, document.RootElement.GetProperty("missing").GetArrayLength());
    }

    [TestMethod]
    public void AQueuedRefreshIsRejectedAfterConsentChanges()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var trips = new TripHistoryStore(tripPath);
        var history = new VehicleHistoryStore(historyPath);
        var recorder = new TelemetryRecorder(trips, history, preferences);
        var queued = recorder.BeginRefresh(Vehicle)!;

        preferences.Set(PreferenceKeys.PersistLocationHistory, true);
        var admitted = recorder.BeginRefresh(Vehicle)!;
        var snapshot = Reading(1_000);

        Assert.IsFalse(recorder.Record(queued, snapshot));
        Assert.IsTrue(recorder.Record(admitted, snapshot));
        Assert.AreEqual(1, Count(tripPath, "SELECT COUNT(*) FROM trip_samples"));
        Assert.AreEqual(1L, history.Count(Vehicle, HistoryKind.ConsumptionUnit));
    }

    [TestMethod]
    public void APendingTripEraseBlocksAdmission()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var trips = new TripHistoryStore(tripPath);
        var history = new VehicleHistoryStore(historyPath);
        var recorder = new TelemetryRecorder(trips, history, preferences);
        var admitted = recorder.BeginRefresh(Vehicle)!;
        Assert.IsTrue(recorder.Record(admitted, Reading(1_000)));
        var queued = recorder.BeginRefresh(Vehicle)!;

        ExecuteNonQuery(tripPath, """
            CREATE TRIGGER reject_scrub BEFORE DELETE ON trip_samples
            BEGIN SELECT RAISE(ABORT, 'test scrub failure'); END;
            """);
        Assert.ThrowsExactly<SqliteException>(() => trips.Erase(Vehicle));
        Assert.IsTrue(trips.GetPrivacy(Vehicle).ErasePending);

        Assert.IsNull(recorder.BeginRefresh(Vehicle));
        Assert.IsFalse(recorder.Record(queued, Reading(1_010)));
        Assert.AreEqual(0L, recorder.Append(queued, HistoryKind.Activity, "{}"));
        Assert.AreEqual(1, Count(tripPath, "SELECT COUNT(*) FROM trip_samples"));
        Assert.AreEqual(0L, history.Count(Vehicle, HistoryKind.Activity));
    }

    [TestMethod]
    public void APendingHistoryEraseBlocksBothWritePaths()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var trips = new TripHistoryStore(tripPath);
        var history = new VehicleHistoryStore(historyPath);
        var recorder = new TelemetryRecorder(trips, history, preferences);
        var queued = recorder.BeginRefresh(Vehicle)!;

        // The recorder barrier consults each store's pending-erase marker. Seed the marker
        // directly: a failed erase is exactly the state that leaves a pending row behind, and
        // the cross-store contract lives in the recorder, not in VehicleHistoryStore.StartErase.
        Assert.IsTrue(history.Append(Vehicle, HistoryKind.Cache, Epoch, "{}") > 0);
        ExecuteNonQuery(historyPath, $"""
            INSERT INTO pending_erasures (provider, account_id, vin, kind, revision)
            VALUES ('{Vehicle.Provider}', '{Vehicle.AccountId}', '{Vehicle.Vin}', 2, 'pending-revision');
            """);
        Assert.IsNotNull(history.GetPendingErase(Vehicle));
        Assert.AreEqual(1L, history.Count(Vehicle, HistoryKind.Cache),
            "A pending erase must leave its rows intact.");

        Assert.IsNull(recorder.BeginRefresh(Vehicle));
        Assert.IsFalse(recorder.Record(queued, Reading(1_000)));
        Assert.AreEqual(0L, recorder.Append(queued, HistoryKind.Activity, "{}"));
        Assert.AreEqual(0, Count(tripPath, "SELECT COUNT(*) FROM trip_samples"));
        Assert.AreEqual(0L, history.Count(Vehicle, HistoryKind.Activity));
    }

    [TestMethod]
    public void WithoutConsentCoordinatesAreDroppedFromBothStores()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var trips = new TripHistoryStore(tripPath);
        var history = new VehicleHistoryStore(historyPath);
        var recorder = new TelemetryRecorder(new TripHistoryScope("example", "account-1", "test-vin"),
            trips, history, preferences);
        Assert.IsFalse(preferences.Get(PreferenceKeys.PersistLocationHistory));

        var snapshot = new ReadingSnapshot(Epoch, new Dictionary<string, double?>(StringComparer.Ordinal)
        {
            ["odometerKm"] = 1_000,
            ["latitude"] = 45.25,
            ["longitude"] = 12.5
        }, []);
        Assert.IsTrue(recorder.Record(snapshot));

        using (var connection = Open(tripPath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT latitude, longitude FROM trip_samples";
            using var reader = command.ExecuteReader();
            Assert.IsTrue(reader.Read());
            Assert.IsTrue(reader.IsDBNull(0));
            Assert.IsTrue(reader.IsDBNull(1));
        }

        var rows = history.Read(Vehicle, HistoryKind.ConsumptionUnit);
        using var document = JsonDocument.Parse(rows.Single().Payload);
        Assert.IsFalse(document.RootElement.GetProperty("persistLocation").GetBoolean());
        Assert.IsFalse(document.RootElement.GetProperty("values").TryGetProperty("latitude", out _));
        Assert.IsFalse(document.RootElement.GetProperty("values").TryGetProperty("longitude", out _));
    }

    [TestMethod]
    public void ChargingHistoryStaysOffUntilTheReaderOptsIn()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var trips = new TripHistoryStore(tripPath);
        var history = new VehicleHistoryStore(historyPath);
        var recorder = new TelemetryRecorder(trips, history, preferences, now: () => Epoch);

        var off = recorder.BeginRefresh(Vehicle)!;
        Assert.IsFalse(recorder.Record(off, Charging(Epoch, DomainChargingState.Charging, 6_000)));
        Assert.AreEqual(0L, history.Count(Vehicle, HistoryKind.ChargingSession));
        Assert.AreEqual(0L, history.Count(Vehicle, HistoryKind.ChargingSample));

        preferences.Set(PreferenceKeys.StoreChargingHistory, true);
        var start = recorder.BeginRefresh(Vehicle)!;
        Assert.IsTrue(recorder.Record(start,
            Charging(Epoch.AddMinutes(1), DomainChargingState.Charging, 6_000)));
        var complete = recorder.BeginRefresh(Vehicle)!;
        Assert.IsTrue(recorder.Record(complete,
            Charging(Epoch.AddMinutes(2), DomainChargingState.Complete, 0)));

        var session = history.Read(Vehicle, HistoryKind.ChargingSession).Single();
        using var document = JsonDocument.Parse(session.Payload);
        Assert.AreEqual(Epoch.AddMinutes(1),
            document.RootElement.GetProperty("startedAt").GetDateTimeOffset());
        Assert.AreEqual(1L, history.Count(Vehicle, HistoryKind.ChargingSession));
    }

    [TestMethod]
    public void ChargingObservationsCarryThePriceContextTheRecorderWasGiven()
    {
        var preferences = new PreferencesStore(preferencesPath);
        preferences.Set(PreferenceKeys.StoreChargingHistory, true);
        var trips = new TripHistoryStore(tripPath);
        var history = new VehicleHistoryStore(historyPath);
        var recorder = new TelemetryRecorder(
            trips, history, preferences,
            now: () => Epoch,
            chargingPrice: _ => new ChargingPriceContext(1.5, 2.0, "SEK", "spot"));

        Assert.IsTrue(recorder.Record(recorder.BeginRefresh(Vehicle)!,
            Charging(Epoch, DomainChargingState.Charging, 6_000)));
        Assert.IsTrue(recorder.Record(recorder.BeginRefresh(Vehicle)!,
            Charging(Epoch.AddMinutes(5), DomainChargingState.Complete, 0)));

        using var document = JsonDocument.Parse(
            history.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual(1.5, root.GetProperty("spotCost").GetDouble(), 0.001);
        Assert.IsTrue(root.GetProperty("spotCostIsRate").GetBoolean(),
            "The recorder stores a per-kWh rate, not a session total.");
        Assert.AreEqual(2.0, root.GetProperty("tariffPricePerKwh").GetDouble(), 0.001);
        Assert.AreEqual("SEK", root.GetProperty("currencySymbol").GetString());
        Assert.AreEqual("spot", root.GetProperty("pricingBasis").GetString());
    }

    [TestMethod]
    public void ChargingObservationsUseTheCapacityFromTheSnapshotOrTheRecorderFallback()
    {
        var preferences = new PreferencesStore(preferencesPath);
        preferences.Set(PreferenceKeys.StoreChargingHistory, true);
        var trips = new TripHistoryStore(tripPath);
        var history = new VehicleHistoryStore(historyPath);
        var recorder = new TelemetryRecorder(
            trips, history, preferences,
            now: () => Epoch,
            usableCapacity: scope => 80);

        Assert.IsTrue(recorder.Record(recorder.BeginRefresh(Vehicle)!,
            ChargingWithBattery(Epoch, DomainChargingState.Charging, null, 40)));
        Assert.IsTrue(recorder.Record(recorder.BeginRefresh(Vehicle)!,
            ChargingWithBattery(Epoch.AddMinutes(10), DomainChargingState.Charging, null, 42)));
        Assert.IsTrue(recorder.Record(recorder.BeginRefresh(Vehicle)!,
            ChargingWithBattery(Epoch.AddMinutes(20), DomainChargingState.Complete, null, 50)));

        using var document = JsonDocument.Parse(
            history.Read(Vehicle, HistoryKind.ChargingSession).Single().Payload);
        var root = document.RootElement;
        Assert.AreEqual(80, root.GetProperty("usableCapacityKwh").GetDouble(), 0.001,
            "Without a provider capacity the configured usable capacity supplies the SoC fallback.");
        Assert.AreEqual(8, root.GetProperty("energyKwh").GetDouble(), 0.001);
        Assert.AreEqual("socCapacityEstimate", root.GetProperty("energySource").GetString());
    }

    private static ReadingSnapshot ChargingWithBattery(
        DateTimeOffset at, DomainChargingState state, double? watts, double percent) =>
        new(at, new Dictionary<string, double?>(StringComparer.Ordinal)
        {
            [VehicleReadouts.ChargingStateKey] = (int)state,
            ["chargingPowerWatts"] = watts,
            ["batteryChargeLevelPercent"] = percent,
            ["reportedAtUnixSeconds"] = at.ToUnixTimeSeconds(),
            [NowTelemetry.ChargingReportedAt] = at.ToUnixTimeSeconds(),
            [NowTelemetry.ChargingPowerReportedAt] = at.ToUnixTimeSeconds()
        }, []);

    private static ReadingSnapshot Charging(
        DateTimeOffset at, DomainChargingState state, double watts) =>
        new(at, new Dictionary<string, double?>(StringComparer.Ordinal)
        {
            [VehicleReadouts.ChargingStateKey] = (int)state,
            ["chargingPowerWatts"] = watts,
            [NowTelemetry.ChargingReportedAt] = at.ToUnixTimeSeconds(),
            [NowTelemetry.ChargingPowerReportedAt] = at.ToUnixTimeSeconds()
        }, []);

    private static ReadingSnapshot Reading(double odometer) =>
        new(Epoch, new Dictionary<string, double?>(StringComparer.Ordinal) { ["odometerKm"] = odometer }, []);

    private static SqliteConnection Open(string path)
    {
        var options = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            DefaultTimeout = 5
        };
        var connection = new SqliteConnection(options.ToString());
        connection.Open();
        return connection;
    }

    private static long Count(string path, string sql)
    {
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    private static void ExecuteNonQuery(string path, string sql)
    {
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
