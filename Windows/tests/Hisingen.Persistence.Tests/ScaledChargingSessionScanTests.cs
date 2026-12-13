using System.Globalization;
using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Scaled exact-value checks for the JSON1 prefilter in the charging-session scans: the
/// filtered paths must rewrite/match exactly the rows the managed predicates would, among
/// thousands of other sessions, malformed rows and a numeric-id row.
/// </summary>
[TestClass]
public sealed class ScaledChargingSessionScanTests
{
    private static readonly DateTimeOffset Origin = new(2026, 2, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-scaled-scan-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    private void InsertRaw(int kind, DateTimeOffset recordedAt, string payload)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = filePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO history_records (provider, account_id, vin, kind, recorded_ticks, payload)
            VALUES ($provider, $account, $vin, $kind, $ticks, $payload)
            """;
        command.Parameters.AddWithValue("$provider", Vehicle.Provider);
        command.Parameters.AddWithValue("$account", Vehicle.AccountId);
        command.Parameters.AddWithValue("$vin", Vehicle.Vin);
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$ticks", recordedAt.UtcTicks);
        command.Parameters.AddWithValue("$payload", payload);
        command.ExecuteNonQuery();
    }

    private static string Stamp(DateTimeOffset at) =>
        at.ToString("yyyy-MM-ddTHH:mm:ss.fffffffzzz", CultureInfo.InvariantCulture);

    [TestMethod]
    public void BundledSqliteProvidesJsonExtract()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT json_extract('{\"id\":\"probe\"}', '$.id')";
        Assert.AreEqual("probe", command.ExecuteScalar() as string);

        command.CommandText = "SELECT CASE WHEN json_valid('not json') THEN 1 ELSE 0 END";
        Assert.AreEqual(0L, (long)command.ExecuteScalar()!);
    }

    [TestMethod]
    public void UpdateAtScaleRewritesOnlyTheTargetRow()
    {
        var store = new VehicleHistoryStore(filePath);
        const int count = 1_200;
        for (var index = 0; index < count; index++)
        {
            store.Append(Vehicle, HistoryKind.ChargingSession, Origin.AddMinutes(index),
                $$"""{"id":"s-{{index}}","startedAt":"{{Stamp(Origin.AddDays(index))}}","energyKwh":10}""");
        }

        // Rows the managed parser rejects must not break the filtered scan, and a numeric
        // id must not match the text session id (the old GetValue<string>() behavior).
        InsertRaw((int)HistoryKind.ChargingSession, Origin.AddMinutes(count), "not json at all");
        InsertRaw((int)HistoryKind.ChargingSession, Origin.AddMinutes(count + 1), """{"id":1199}""");

        Assert.IsFalse(store.UpdateChargingSessionMetadata(Vehicle, "missing",
            new ChargingSessionMetadata(LocationName: "Nowhere")));
        Assert.IsFalse(store.UpdateChargingSessionMetadata(Vehicle, "1199",
            new ChargingSessionMetadata(LocationName: "Numeric")));
        Assert.IsTrue(store.UpdateChargingSessionMetadata(Vehicle, "s-1199",
            new ChargingSessionMetadata(LocationName: "Target", WallboxCost: 42.5)));

        var rows = store.Read(Vehicle, HistoryKind.ChargingSession, limit: int.MaxValue);
        Assert.AreEqual(count + 2L, rows.Count);
        var updated = rows.Where(row => row.Payload.Contains("\"Target\"", StringComparison.Ordinal)).ToArray();
        Assert.HasCount(1, updated);
        using var document = JsonDocument.Parse(updated[0].Payload);
        Assert.AreEqual("s-1199", document.RootElement.GetProperty("id").GetString());
        Assert.AreEqual(42.5, document.RootElement.GetProperty("wallboxCost").GetDouble(), 1e-9);
        Assert.AreEqual(1, rows.Count(row => row.Payload.Contains("\"wallboxCost\"", StringComparison.Ordinal)));
    }

    private static NormalizedChargingSession Report(
        DateTimeOffset start, DateTimeOffset end, double kwh, string key, string chargerId = "EH123") =>
        NormalizedChargingSession.Measured(ChargerKind.Easee, chargerId, start, end, kwh) with
        {
            Key = key,
            KeyKind = "vendor_session_id"
        };

    private static string VehiclePayload(int index, DateTimeOffset start)
    {
        var end = start.AddHours(2);
        return $$"""{"id":"veh-{{index}}","sessionKey":"veh-key-{{index}}","source":"vehicleTelemetry","startedAt":"{{Stamp(start)}}","endedAt":"{{Stamp(end)}}","energyKwh":20,"energyKwhKnown":true,"place":"home"}""";
    }

    [TestMethod]
    public void ImportAtScaleMatchesOnlyTheOverlappingOrKeyedRow()
    {
        var store = new VehicleHistoryStore(filePath);
        const int count = 1_200;
        // One bulk transaction keeps the scaled fixture fast; Append does the same insert.
        using (var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = filePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString()))
        {
            connection.Open();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO history_records (provider, account_id, vin, kind, recorded_ticks, payload)
                VALUES ($provider, $account, $vin, $kind, $ticks, $payload)
                """;
            var ticks = command.Parameters.Add("$ticks", SqliteType.Integer);
            var payload = command.Parameters.Add("$payload", SqliteType.Text);
            command.Parameters.AddWithValue("$provider", Vehicle.Provider);
            command.Parameters.AddWithValue("$account", Vehicle.AccountId);
            command.Parameters.AddWithValue("$vin", Vehicle.Vin);
            command.Parameters.AddWithValue("$kind", (int)HistoryKind.ChargingSession);
            for (var index = 0; index < count; index++)
            {
                var start = Origin.AddDays(index);
                ticks.Value = start.UtcTicks;
                payload.Value = VehiclePayload(index, start);
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        // Exact key, window a year away from the keyed row: still the same physical charge.
        var keyedStart = Origin.AddDays(3_000);
        Assert.IsFalse(store.ImportChargingSession(Vehicle,
            Report(keyedStart, keyedStart.AddHours(1), 15, "veh-key-7")));
        Assert.AreEqual(count, store.Count(Vehicle, HistoryKind.ChargingSession));

        // Overlapping window with no charger id on the stored row: same charge.
        var overlapStart = Origin.AddDays(600).AddMinutes(30);
        Assert.IsFalse(store.ImportChargingSession(Vehicle,
            Report(overlapStart, overlapStart.AddHours(3), 18, "direct:new")));
        Assert.AreEqual(count, store.Count(Vehicle, HistoryKind.ChargingSession));

        // Entirely new window and key: stored as a direct-charger row.
        var newStart = Origin.AddDays(5_000);
        Assert.IsTrue(store.ImportChargingSession(Vehicle,
            Report(newStart, newStart.AddHours(1), 11, "direct:new2")));
        Assert.AreEqual(count + 1, store.Count(Vehicle, HistoryKind.ChargingSession));

        // The same window from a different charger is a different physical charge from the
        // direct row (a vehicle row, having no charger id, would accept either report).
        Assert.IsTrue(store.ImportChargingSession(Vehicle,
            Report(newStart, newStart.AddHours(1), 12, "direct:other", "OTHER9")));
        Assert.AreEqual(count + 2, store.Count(Vehicle, HistoryKind.ChargingSession));

        var rows = store.Read(Vehicle, HistoryKind.ChargingSession, limit: int.MaxValue);
        var enriched = rows.Where(row => row.Payload.Contains("\"veh-key-7\"", StringComparison.Ordinal)).ToArray();
        Assert.HasCount(1, enriched);
        using var document = JsonDocument.Parse(enriched[0].Payload);
        Assert.AreEqual(15d, document.RootElement.GetProperty("wallboxEnergyKwh").GetDouble(), 1e-9);
    }
}
