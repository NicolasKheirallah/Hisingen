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
        Assert.AreEqual(3L, Scalar("PRAGMA user_version"));
        Assert.AreEqual(1L, Scalar("SELECT COUNT(*) FROM sqlite_schema WHERE name = 'pending_erasures'"));
        Assert.HasCount(1, store.Read(Vehicle, HistoryKind.Health));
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
