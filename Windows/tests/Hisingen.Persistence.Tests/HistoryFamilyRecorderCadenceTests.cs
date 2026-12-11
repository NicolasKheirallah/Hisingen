using Hisingen.Persistence.History;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The recorder's slow families must not append a row on every refresh: they carry the same
/// gates as the macOS recorder (battery 1%/30 min/plug flip, cabin and connectivity one hour,
/// air quality one hour plus AQI/PM2.5 deltas, software version changes only).
/// </summary>
[TestClass]
public sealed class HistoryFamilyRecorderCadenceTests
{
    private static readonly DateTimeOffset At = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-family-cadence-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    private static ReadingSnapshot SnapshotAt(
        DateTimeOffset at, params (string Key, double Value)[] values) =>
        new(at, values.ToDictionary(item => item.Key, item => (double?)item.Value, StringComparer.Ordinal), []);

    [TestMethod]
    public void BatteryLevelKeepsOnlyMovesPlugFlipsAndTheThirtyMinuteHeartbeat()
    {
        var store = new VehicleHistoryStore(filePath);
        Record(store, At, ("batteryChargeLevelPercent", 62), ("pluggedIn", 1));
        Record(store, At.AddMinutes(2), ("batteryChargeLevelPercent", 62.5), ("pluggedIn", 1));
        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.BatteryLevel));

        Record(store, At.AddMinutes(4), ("batteryChargeLevelPercent", 63), ("pluggedIn", 1));
        Assert.AreEqual(2L, store.Count(Vehicle, HistoryKind.BatteryLevel));

        Record(store, At.AddMinutes(6), ("batteryChargeLevelPercent", 63), ("pluggedIn", 0));
        Assert.AreEqual(3L, store.Count(Vehicle, HistoryKind.BatteryLevel));

        Record(store, At.AddMinutes(36), ("batteryChargeLevelPercent", 63), ("pluggedIn", 0));
        Assert.AreEqual(4L, store.Count(Vehicle, HistoryKind.BatteryLevel));
    }

    [TestMethod]
    public void CabinClimateKeepsOneRowPerHour()
    {
        var store = new VehicleHistoryStore(filePath);
        Record(store, At, ("interiorTemperatureCelsius", 21.5));
        Record(store, At.AddMinutes(30), ("interiorTemperatureCelsius", 25));
        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.CabinClimate));

        Record(store, At.AddHours(1), ("interiorTemperatureCelsius", 25));
        Assert.AreEqual(2L, store.Count(Vehicle, HistoryKind.CabinClimate));
    }

    [TestMethod]
    public void AirQualityKeepsHourlyOrMovedReadingsOnly()
    {
        var store = new VehicleHistoryStore(filePath);
        Record(store, At, ("airQualityIndex", 12), ("particulateMatter25", 8));
        Record(store, At.AddMinutes(30), ("airQualityIndex", 16), ("particulateMatter25", 8));
        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.AirQuality));

        // AQI moved by exactly the five-point delta: kept.
        Record(store, At.AddMinutes(40), ("airQualityIndex", 17), ("particulateMatter25", 8));
        Assert.AreEqual(2L, store.Count(Vehicle, HistoryKind.AirQuality));

        Record(store, At.AddMinutes(50), ("airQualityIndex", 17), ("particulateMatter25", 8));
        Assert.AreEqual(2L, store.Count(Vehicle, HistoryKind.AirQuality));

        Record(store, At.AddHours(2), ("airQualityIndex", 17), ("particulateMatter25", 8));
        Assert.AreEqual(3L, store.Count(Vehicle, HistoryKind.AirQuality));
    }

    [TestMethod]
    public void AirQualityPm10MoveWritesEvenWhenAqiAndPm25AreUnchanged()
    {
        var store = new VehicleHistoryStore(filePath);
        Record(store, At,
            ("airQualityIndex", 12), ("particulateMatter25", 8), ("particulateMatter10", 10));
        Record(store, At.AddMinutes(30),
            ("airQualityIndex", 12), ("particulateMatter25", 8), ("particulateMatter10", 20));
        Assert.AreEqual(2L, store.Count(Vehicle, HistoryKind.AirQuality),
            "A PM10 move of five or more must write even when AQI and PM2.5 are unchanged.");

        Record(store, At.AddMinutes(40),
            ("airQualityIndex", 12), ("particulateMatter25", 8), ("particulateMatter10", 20));
        Assert.AreEqual(2L, store.Count(Vehicle, HistoryKind.AirQuality));
    }

    [TestMethod]
    public void AirQualityCorruptPredecessorDoesNotGateTheNextReading()
    {
        var store = new VehicleHistoryStore(filePath);
        // Append validates JSON, so seed the corrupt predecessor with a raw insert —
        // the shape a pre-validation-era or imported row would take in a real store.
        _ = store.Count(Vehicle, HistoryKind.AirQuality);
        using (var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = filePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO history_records (provider, account_id, vin, kind, recorded_ticks, payload)
                VALUES ($provider, $account, $vin, $kind, $ticks, $payload)
                """;
            command.Parameters.AddWithValue("$provider", Vehicle.Provider);
            command.Parameters.AddWithValue("$account", Vehicle.AccountId);
            command.Parameters.AddWithValue("$vin", Vehicle.Vin);
            command.Parameters.AddWithValue("$kind", (int)HistoryKind.AirQuality);
            command.Parameters.AddWithValue("$ticks", At.UtcTicks);
            command.Parameters.AddWithValue("$payload", "not-json");
            command.ExecuteNonQuery();
        }

        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.AirQuality));

        // Small values the old invented-zero comparison would have gated out (< 5 from zero):
        // a predecessor that did not parse proves no previous values, so the row is kept.
        Record(store, At.AddMinutes(10),
            ("airQualityIndex", 2), ("particulateMatter25", 2), ("particulateMatter10", 2));
        Assert.AreEqual(2L, store.Count(Vehicle, HistoryKind.AirQuality));
    }

    [TestMethod]
    public void ConnectivityAndSoftwareKeepOnlyChangesInsideTheHour()
    {
        var store = new VehicleHistoryStore(filePath);
        var first = CarData("Connected", "LTE", "P3.0");
        Assert.AreEqual(2, HistoryFamilyRecorder.Record(store, Vehicle, SnapshotAt(At), first));

        Assert.AreEqual(0, HistoryFamilyRecorder.Record(
            store, Vehicle, SnapshotAt(At.AddMinutes(10)), CarData("Connected", "LTE", "P3.0")));
        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.Connectivity));
        Assert.AreEqual(1L, store.Count(Vehicle, HistoryKind.SoftwareVersion));

        Assert.AreEqual(1, HistoryFamilyRecorder.Record(
            store, Vehicle, SnapshotAt(At.AddMinutes(20)), CarData("Disconnected", "LTE", "P3.0")));
        Assert.AreEqual(1, HistoryFamilyRecorder.Record(
            store, Vehicle, SnapshotAt(At.AddMinutes(30)), CarData("Disconnected", "LTE", "P3.1")));
        Assert.AreEqual(2L, store.Count(Vehicle, HistoryKind.Connectivity));
        Assert.AreEqual(2L, store.Count(Vehicle, HistoryKind.SoftwareVersion));

        // Same connectivity after the hour: the heartbeat row is kept again, software is not.
        Assert.AreEqual(1, HistoryFamilyRecorder.Record(
            store, Vehicle, SnapshotAt(At.AddHours(1).AddMinutes(30)), CarData("Disconnected", "LTE", "P3.1")));
        Assert.AreEqual(3L, store.Count(Vehicle, HistoryKind.Connectivity));
    }

    private void Record(
        VehicleHistoryStore store, DateTimeOffset at, params (string Key, double Value)[] values) =>
        HistoryFamilyRecorder.Record(store, Vehicle, SnapshotAt(at, values));

    private static PolestarCarData CarData(string state, string network, string version) => new(
        Connectivity: new CarConnectivity(state, network, "Strong", "Charging", At),
        Software: new CarSoftware(version, "Update", "Up to date", At, null, "Notes"));
}
