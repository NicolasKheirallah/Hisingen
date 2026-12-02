using System.Buffers.Binary;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Deterministic regression cases for the WIN-06B recorder barrier. These complement the
/// store tests by using database triggers as falsification points: if a stale refresh ever
/// reached the insert path, the trigger would abort instead of reporting a suppressed write.
/// </summary>
[TestClass]
public sealed class RecorderBarrierRegressionTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp()
    {
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-barrier-test-{Guid.NewGuid():N}.sqlite3");
    }

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    [TestMethod]
    public void ASecondInstanceOfTheSameFileCannotAdmitARefresh()
    {
        var recorder = new TripHistoryStore(filePath);
        var sibling = new TripHistoryStore(filePath);
        var token = sibling.BeginRefresh(Vehicle)!;

        Assert.IsFalse(recorder.Record(token, new TripSample(Epoch, OdometerKm: 1_000)));
        Assert.AreEqual(0L, SampleCount());
    }

    [TestMethod]
    public void AQueuedRefreshReachesNoInsertAfterAFullErase()
    {
        var store = new TripHistoryStore(filePath);
        var queued = store.BeginRefresh(Vehicle)!;
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000)));
        Assert.AreEqual(1, store.Erase(Vehicle));

        // A barrier bypass would execute INSERT and abort here rather than being silently ignored.
        ExecuteNonQuery("""
            CREATE TRIGGER reject_post_erase_write BEFORE INSERT ON trip_samples
            BEGIN SELECT RAISE(ABORT, 'stale refresh reached the insert path'); END;
            """);

        Assert.IsFalse(store.Record(queued, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010)));
        Assert.AreEqual(0L, SampleCount());
        // A full erase also removes the privacy row, so a new session is admitted normally.
        Assert.IsNotNull(store.BeginRefresh(Vehicle));
    }

    [TestMethod]
    public void AFailedFullEraseCannotBeDowngradedToALocationRequest()
    {
        var store = new TripHistoryStore(filePath);
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000)));
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010)));
        ExecuteNonQuery("""
            CREATE TRIGGER reject_erase BEFORE DELETE ON trip_samples
            BEGIN SELECT RAISE(ABORT, 'test erase failure'); END;
            """);

        Assert.ThrowsExactly<SqliteException>(() => store.Erase(Vehicle));
        Assert.AreEqual(new TripHistoryPrivacy(false, true), store.GetPrivacy(Vehicle));
        Assert.IsNull(store.BeginRefresh(Vehicle));
        Assert.ThrowsExactly<InvalidOperationException>(() => store.SetLocationHistory(Vehicle, enabled: true));
        Assert.AreEqual(2L, SampleCount());

        ExecuteNonQuery("DROP TRIGGER reject_erase");
        Assert.AreEqual(2, store.RetryPendingErase(Vehicle));
        Assert.AreEqual(new TripHistoryPrivacy(false, false), store.GetPrivacy(Vehicle));
        Assert.AreEqual(0L, SampleCount());
    }

    [TestMethod]
    public void AStaleCallbackCannotRestoreCoordinatesToTheDatabaseFiles()
    {
        var recorder = new TripHistoryStore(filePath);
        recorder.SetLocationHistory(Vehicle, enabled: true);
        const double latitude = 45.25;
        var first = new TripSample(Epoch, OdometerKm: 1_000, Latitude: latitude, Longitude: 12.5);
        Assert.IsTrue(Record(recorder, Vehicle, first));
        var stale = recorder.BeginRefresh(Vehicle)!;

        recorder.SetLocationHistory(Vehicle, enabled: false);
        var later = first with { Timestamp = Epoch.AddMinutes(5), OdometerKm = 1_010 };
        Assert.IsFalse(recorder.Record(stale, later));

        var encoded = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(encoded, BitConverter.DoubleToInt64Bits(latitude));
        Assert.IsTrue(ReadDatabaseAndJournal().AsSpan().IndexOf(encoded) < 0);
        Assert.AreEqual(1L, SampleCount());
    }

    [TestMethod]
    public void APendingEraseBlocksAdmissionUntilTheRetrySucceeds()
    {
        var store = new TripHistoryStore(filePath);
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000)));
        ExecuteNonQuery("""
            CREATE TRIGGER reject_scrub BEFORE DELETE ON trip_samples
            BEGIN SELECT RAISE(ABORT, 'test scrub failure'); END;
            """);

        Assert.ThrowsExactly<SqliteException>(() => store.Erase(Vehicle));
        Assert.IsNull(store.BeginRefresh(Vehicle));
        var reopened = new TripHistoryStore(filePath);
        Assert.IsNull(reopened.BeginRefresh(Vehicle));

        ExecuteNonQuery("DROP TRIGGER reject_scrub");
        Assert.AreEqual(1, reopened.RetryPendingErase(Vehicle));
        var admitted = reopened.BeginRefresh(Vehicle)!;
        Assert.IsTrue(reopened.Record(admitted, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010)));
        Assert.AreEqual(1L, SampleCount());
    }

    private static bool Record(TripHistoryStore store, TripHistoryScope scope, TripSample sample) =>
        store.Record(store.BeginRefresh(scope) ?? throw new InvalidOperationException("Scope is being erased."), sample);

    private long SampleCount() => (long)(ExecuteScalar("SELECT COUNT(*) FROM trip_samples") ?? 0L);

    private object? ExecuteScalar(string sql)
    {
        using var connection = OpenForTest();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private void ExecuteNonQuery(string sql)
    {
        using var connection = OpenForTest();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private byte[] ReadDatabaseAndJournal()
    {
        var journalPath = filePath + "-wal";
        return File.Exists(journalPath)
            ? [.. ReadSharedFile(filePath), .. ReadSharedFile(journalPath)]
            : ReadSharedFile(filePath);
    }

    private static byte[] ReadSharedFile(string path)
    {
        using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var snapshot = new MemoryStream();
        input.CopyTo(snapshot);
        return snapshot.ToArray();
    }

    private SqliteConnection OpenForTest()
    {
        var options = new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Pooling = false,
            DefaultTimeout = 5
        };
        var connection = new SqliteConnection(options.ToString());
        connection.Open();
        return connection;
    }
}
