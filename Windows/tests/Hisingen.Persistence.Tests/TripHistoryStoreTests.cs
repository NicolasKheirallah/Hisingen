using System.Buffers.Binary;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class TripHistoryStoreTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp()
    {
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-trip-test-{Guid.NewGuid():N}.sqlite3");
    }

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
    public void ReopensAndDerivesTripsWithInclusiveUtcCutoff()
    {
        var store = new TripHistoryStore(filePath);
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000)));
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch.AddMinutes(5).ToOffset(TimeSpan.FromHours(-5)),
            OdometerKm: 1_012)));
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch.AddMinutes(10), OdometerKm: 1_024)));
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch.AddMinutes(15), OdometerKm: 1_048)));
        var trip = store.ReadTrips(Vehicle).Single();
        Assert.AreEqual(48d, trip.DistanceKm);

        var reopened = new TripHistoryStore(filePath);
        var canonical = new TripHistoryScope("example", "account-1", " test-vin ");
        Assert.AreEqual(trip, reopened.ReadTrips(canonical).Single());
        var clipped = reopened.ReadTrips(canonical, int.MaxValue, Epoch.AddMinutes(5)).Single();
        Assert.AreEqual(36d, clipped.DistanceKm);
        Assert.AreEqual(Epoch.AddMinutes(5), clipped.StartedAt);
        Assert.AreNotEqual(trip.Id, clipped.Id);
        Assert.IsEmpty(reopened.ReadTrips(canonical, since: Epoch.AddMinutes(16)));
        Assert.IsEmpty(reopened.ReadTrips(canonical, limit: 0));
    }

    [TestMethod]
    public void FirstStationarySampleBreaksTripsAndHeartbeatIsInclusive()
    {
        var store = new TripHistoryStore(filePath);
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000)));
        Assert.IsFalse(Record(store, Vehicle, new TripSample(Epoch.AddMinutes(1), OdometerKm: 1_000)));
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010)));
        Assert.IsFalse(Record(store, Vehicle, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010)));
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch.AddMinutes(6), OdometerKm: 1_010)));
        Assert.IsFalse(Record(store, Vehicle, new TripSample(Epoch.AddMinutes(7), OdometerKm: 1_010)));
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch.AddMinutes(12), OdometerKm: 1_020)));
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch.AddMinutes(13), OdometerKm: 1_020)));
        Assert.IsFalse(Record(store, Vehicle, new TripSample(Epoch.AddMinutes(13).AddHours(24).AddTicks(-1),
            OdometerKm: 1_020)));
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch.AddMinutes(13).AddHours(24), OdometerKm: 1_020)));

        var trips = store.ReadTrips(Vehicle);
        Assert.HasCount(2, trips);
        Assert.AreEqual(Epoch.AddMinutes(6), trips[0].StartedAt);
        Assert.AreEqual(10d, trips[0].DistanceKm);
        Assert.AreEqual(Epoch, trips[1].StartedAt);
        Assert.AreEqual(10d, trips[1].DistanceKm);
    }

    [TestMethod]
    public void SameTimestampMovementsKeepInsertionOrderAndMissingValues()
    {
        var store = new TripHistoryStore(filePath);
        Assert.IsFalse(Record(store, Vehicle, new TripSample(Epoch, OdometerKm: double.NaN)));
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch, TripAutomaticKm: 15)));
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch, TripAutomaticKm: 17)));
        Assert.IsTrue(Record(store, Vehicle, new TripSample(Epoch.AddMinutes(1), TripAutomaticKm: 20,
            AverageConsumption: double.PositiveInfinity)));

        var trip = store.ReadTrips(Vehicle).Single();
        Assert.AreEqual(5d, trip.DistanceKm);
        Assert.IsNull(trip.AverageConsumption);
        Assert.IsNull(trip.AmbientTemperatureCelsius);
    }

    [TestMethod]
    public void AnOutOfOrderRetryDoesNotSplitAnExistingTrip()
    {
        var store = new TripHistoryStore(filePath);
        var middle = new TripSample(Epoch.AddMinutes(3), OdometerKm: 1_005);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(6), OdometerKm: 1_010));
        Assert.IsTrue(Record(store, Vehicle, middle));
        Assert.IsFalse(Record(store, Vehicle, middle with { Timestamp = middle.Timestamp.ToOffset(TimeSpan.FromHours(2)) }));
        Assert.AreEqual(10d, store.ReadTrips(Vehicle).Single().DistanceKm);
    }

    [TestMethod]
    public void LocationRequiresOptInAndCanBeClearedForOneScope()
    {
        var store = new TripHistoryStore(filePath);
        var otherAccount = new TripHistoryScope("example", "account-2", Vehicle.Vin);
        var first = new TripSample(Epoch, OdometerKm: 1_000, Latitude: 45, Longitude: 25);
        var second = first with { Timestamp = Epoch.AddMinutes(10), OdometerKm = 1_010 };
        var third = first with { Timestamp = Epoch.AddMinutes(15), OdometerKm = 1_015, Latitude = 91 };
        Record(store, Vehicle, first);
        store.SetLocationHistory(Vehicle, enabled: true);
        Record(store, Vehicle, second);
        Record(store, Vehicle, third);
        store.SetLocationHistory(otherAccount, enabled: true);
        Record(store, otherAccount, first);
        Record(store, otherAccount, second);

        using (var connection = OpenForTest())
        using (var query = connection.CreateCommand())
        {
            query.CommandText = "SELECT COUNT(*) FROM trip_samples WHERE latitude IS NOT NULL OR longitude IS NOT NULL";
            Assert.AreEqual(3L, query.ExecuteScalar());
        }

        var trip = store.ReadTrips(Vehicle).Single();
        Assert.IsNull(trip.StartLatitude);
        Assert.IsNull(trip.StartLongitude);
        Assert.IsNull(trip.EndLatitude);
        Assert.IsNull(trip.EndLongitude);
        Assert.AreEqual(1, store.ClearLocations(Vehicle));
        Assert.AreEqual(0, store.ClearLocations(Vehicle));
        Assert.AreEqual(trip, store.ReadTrips(Vehicle).Single());
        Assert.AreEqual(45d, store.ReadTrips(otherAccount).Single().StartLatitude);
    }

    [TestMethod]
    public void RetentionAndErasureKeepOtherAccountsVehiclesAndProviders()
    {
        var store = new TripHistoryStore(filePath);
        var otherScopes = new[]
        {
            new TripHistoryScope("example", "account-2", Vehicle.Vin),
            new TripHistoryScope("example", "account-1", "OTHER-VIN"),
            new TripHistoryScope("other-provider", "account-1", Vehicle.Vin)
        };
        foreach (var scope in otherScopes.Append(Vehicle))
        {
            Record(store, scope, new TripSample(Epoch, OdometerKm: 1_000));
            Record(store, scope, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010));
            Record(store, scope, new TripSample(Epoch.AddMinutes(10), OdometerKm: 1_030));
        }

        Assert.AreEqual(1, store.Prune(Vehicle, Epoch.AddMinutes(5)));
        Assert.AreEqual(20d, store.ReadTrips(Vehicle).Single().DistanceKm);
        var prior = store.ReadTrips(Vehicle).Single().Id;
        Assert.AreEqual(2, store.Erase(Vehicle));
        Assert.IsEmpty(store.ReadTrips(Vehicle));
        foreach (var scope in otherScopes)
        {
            Assert.AreEqual(30d, store.ReadTrips(scope).Single().DistanceKm);
        }

        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010));
        Assert.AreNotEqual(prior, store.ReadTrips(Vehicle).Single().Id);
    }

    [TestMethod]
    public void ConcurrentWritersAcceptOnlyOneCopy()
    {
        var first = new TripHistoryStore(filePath);
        var second = new TripHistoryStore(filePath);
        var sample = new TripSample(Epoch, OdometerKm: 1_000);
        bool acceptedFirst = false, acceptedSecond = false;
        Parallel.Invoke(
            () => acceptedFirst = Record(first, Vehicle, sample),
            () => acceptedSecond = Record(second, Vehicle, sample));

        Assert.AreNotEqual(acceptedFirst, acceptedSecond);
    }

    [TestMethod]
    public void FutureSchemaRemainsUntouched()
    {
        var store = new TripHistoryStore(filePath);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000));
        using var connection = OpenForTest();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version = 900";
        command.ExecuteNonQuery();

        Assert.ThrowsExactly<InvalidDataException>(() => new TripHistoryStore(filePath));
        command.CommandText = "PRAGMA user_version";
        Assert.AreEqual(900L, command.ExecuteScalar());
        command.CommandText = "SELECT COUNT(*) FROM trip_samples";
        Assert.AreEqual(1L, command.ExecuteScalar());
    }

    [TestMethod]
    public void UnidentifiedExistingDatabaseIsNotAdopted()
    {
        using var connection = OpenForTest();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE sqliteCustomer (name TEXT); INSERT INTO sqliteCustomer VALUES ('keep')";
        command.ExecuteNonQuery();

        Assert.ThrowsExactly<InvalidDataException>(() => new TripHistoryStore(filePath));
        command.CommandText = "SELECT name FROM sqliteCustomer";
        Assert.AreEqual("keep", command.ExecuteScalar());
        command.CommandText = "PRAGMA user_version";
        Assert.AreEqual(0L, command.ExecuteScalar());
    }

    [TestMethod]
    public void LocationClearRemovesCoordinatesFromDatabaseAndJournalFiles()
    {
        const double latitude = 45.123456789123;
        var encoded = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(encoded, BitConverter.DoubleToInt64Bits(latitude));
        var store = new TripHistoryStore(filePath);
        store.SetLocationHistory(Vehicle, enabled: true);
        using var keepJournalOpen = OpenForTest();
        using (var read = keepJournalOpen.CreateCommand())
        {
            read.CommandText = "SELECT COUNT(*) FROM trip_samples";
            read.ExecuteScalar();
        }
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000, Latitude: latitude,
            Longitude: 23.45));

        var journal = new FileInfo(filePath + "-wal");
        Assert.IsTrue(journal.Exists && journal.Length > 0);
        Assert.IsTrue(ReadDatabaseAndJournal().AsSpan().IndexOf(encoded) >= 0);
        Assert.AreEqual(1, store.ClearLocations(Vehicle));
        Assert.IsTrue(ReadDatabaseAndJournal().AsSpan().IndexOf(encoded) < 0);
    }

    [TestMethod]
    public void DelayedRefreshCannotWriteAfterOptOutOrAReenable()
    {
        var recorder = new TripHistoryStore(filePath);
        var settings = new TripHistoryStore(filePath);
        var other = new TripHistoryScope("example", "account-2", Vehicle.Vin);
        var beforeConsent = BeginRefresh(recorder, Vehicle);
        settings.SetLocationHistory(Vehicle, enabled: true);
        var first = new TripSample(Epoch, OdometerKm: 1_000, Latitude: 45, Longitude: 25);
        Assert.IsFalse(recorder.Record(beforeConsent, first));
        Assert.IsTrue(Record(recorder, Vehicle, first));
        var delayed = BeginRefresh(recorder, Vehicle);
        var otherRefresh = BeginRefresh(recorder, other);
        var second = first with { Timestamp = Epoch.AddMinutes(5), OdometerKm = 1_010 };

        settings.SetLocationHistory(Vehicle, enabled: false);
        Assert.IsFalse(recorder.Record(delayed, second));
        var afterOptOut = BeginRefresh(recorder, Vehicle);
        Assert.IsTrue(recorder.Record(afterOptOut, second));
        Assert.IsTrue(recorder.Record(otherRefresh, second));
        Assert.IsFalse(new TripHistoryStore(filePath).GetPrivacy(Vehicle).PersistLocation);
        var trip = recorder.ReadTrips(Vehicle).Single();
        Assert.IsNull(trip.StartLatitude);
        Assert.IsNull(trip.EndLatitude);

        settings.SetLocationHistory(Vehicle, enabled: true);
        Assert.IsTrue(new TripHistoryStore(filePath).GetPrivacy(Vehicle).PersistLocation);
        var third = second with { Timestamp = Epoch.AddMinutes(10), OdometerKm = 1_020 };
        Assert.IsFalse(recorder.Record(delayed, third));
        Assert.IsFalse(recorder.Record(afterOptOut, third));
        Assert.IsTrue(Record(recorder, Vehicle, third));
        Assert.AreEqual(45d, recorder.ReadTrips(Vehicle).Single().EndLatitude);
    }

    [TestMethod]
    public void HistoryEraseRejectsEarlierRefreshAfterTheScopeIsRecreated()
    {
        var recorder = new TripHistoryStore(filePath);
        var settings = new TripHistoryStore(filePath);
        var queued = BeginRefresh(recorder, Vehicle);
        Assert.IsTrue(recorder.Record(queued, new TripSample(Epoch, OdometerKm: 1_000)));
        Assert.AreEqual(1, settings.Erase(Vehicle));
        Assert.AreEqual(0L, ExecuteScalar("SELECT COUNT(*) FROM trip_privacy"));
        var replacement = BeginRefresh(recorder, Vehicle);

        Assert.IsFalse(recorder.Record(queued, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010)));
        Assert.IsTrue(recorder.Record(replacement, new TripSample(Epoch.AddMinutes(10), OdometerKm: 1_020)));
        Assert.AreEqual(1L, ExecuteScalar("SELECT COUNT(*) FROM trip_samples"));
    }

    [TestMethod]
    public void RacingARefreshAgainstEraseCannotLeaveTheQueuedSample()
    {
        var recorder = new TripHistoryStore(filePath);
        var settings = new TripHistoryStore(filePath);
        var queued = BeginRefresh(recorder, Vehicle);
        var sample = new TripSample(Epoch, OdometerKm: 1_000);

        Parallel.Invoke(() => recorder.Record(queued, sample), () => settings.Erase(Vehicle));

        Assert.AreEqual(0L, ExecuteScalar("SELECT COUNT(*) FROM trip_samples"));
        Assert.IsFalse(recorder.Record(queued, sample));
        Assert.IsNotNull(recorder.BeginRefresh(Vehicle));
    }

    [TestMethod]
    public void CleanupFailureKeepsOptOutAndRejectsRecordingAcrossReopenUntilRetry()
    {
        var recorder = new TripHistoryStore(filePath);
        recorder.SetLocationHistory(Vehicle, enabled: true);
        var first = new TripSample(Epoch, OdometerKm: 1_000, Latitude: 45, Longitude: 25);
        Record(recorder, Vehicle, first);
        Record(recorder, Vehicle, first with { Timestamp = Epoch.AddMinutes(5), OdometerKm = 1_010 });
        var delayed = BeginRefresh(recorder, Vehicle);
        ExecuteScalar("""
            CREATE TRIGGER reject_scrub BEFORE UPDATE OF latitude ON trip_samples
            BEGIN SELECT RAISE(ABORT, 'test scrub failure'); END;
            """);

        Assert.ThrowsExactly<SqliteException>(() => recorder.ClearLocations(Vehicle));
        var reopened = new TripHistoryStore(filePath);
        Assert.AreEqual(new TripHistoryPrivacy(false, true), reopened.GetPrivacy(Vehicle));
        Assert.IsNull(reopened.BeginRefresh(Vehicle));
        Assert.IsFalse(recorder.Record(delayed, first with { OdometerKm = 1_030 }));
        Assert.ThrowsExactly<InvalidOperationException>(() => reopened.SetLocationHistory(Vehicle, enabled: true));
        Assert.IsNull(reopened.ReadTrips(Vehicle).Single().StartLatitude);
        Assert.AreEqual(2L, ExecuteScalar("SELECT COUNT(*) FROM trip_samples WHERE latitude IS NOT NULL"));

        ExecuteScalar("DROP TRIGGER reject_scrub");
        Assert.AreEqual(2, reopened.RetryPendingErase(Vehicle));
        Assert.AreEqual(new TripHistoryPrivacy(false, false), reopened.GetPrivacy(Vehicle));
        Assert.AreEqual(0L, ExecuteScalar("SELECT COUNT(*) FROM trip_samples WHERE latitude IS NOT NULL"));
        Assert.IsFalse(recorder.Record(delayed, first with { OdometerKm = 1_030 }));
    }

    [TestMethod]
    public void ALocationRequestCannotDowngradeAnUnfinishedFullErase()
    {
        var store = new TripHistoryStore(filePath);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(5), OdometerKm: 1_010));
        ExecuteScalar("""
            CREATE TRIGGER reject_erase BEFORE DELETE ON trip_samples
            BEGIN SELECT RAISE(ABORT, 'test erase failure'); END;
            """);
        Assert.ThrowsExactly<SqliteException>(() => store.Erase(Vehicle));
        Assert.IsEmpty(store.ReadTrips(Vehicle));
        ExecuteScalar("DROP TRIGGER reject_erase");

        Assert.AreEqual(2, store.ClearLocations(Vehicle));
        Assert.AreEqual(0L, ExecuteScalar("SELECT COUNT(*) FROM trip_samples"));
        Assert.AreEqual(0L, ExecuteScalar("SELECT COUNT(*) FROM trip_privacy"));
    }

    [TestMethod]
    public void EraseRemainsPendingWhenAReaderBlocksJournalTruncation()
    {
        var store = new TripHistoryStore(filePath);
        store.SetLocationHistory(Vehicle, enabled: true);
        var first = new TripSample(Epoch, OdometerKm: 1_000, Latitude: 45, Longitude: 25);
        Record(store, Vehicle, first);
        Record(store, Vehicle, first with { Timestamp = Epoch.AddMinutes(5), OdometerKm = 1_010 });
        var delayed = BeginRefresh(store, Vehicle);

        using (var reader = OpenForTest())
        using (var snapshot = reader.BeginTransaction(deferred: true))
        using (var query = reader.CreateCommand())
        {
            query.Transaction = snapshot;
            query.CommandText = "SELECT latitude FROM trip_samples ORDER BY id LIMIT 1";
            Assert.AreEqual(45d, query.ExecuteScalar());

            Assert.ThrowsExactly<IOException>(() => store.ClearLocations(Vehicle));
            Assert.AreEqual(new TripHistoryPrivacy(false, true), store.GetPrivacy(Vehicle));
            Assert.IsNull(store.BeginRefresh(Vehicle));
            Assert.AreEqual(0L, ExecuteScalar("SELECT COUNT(*) FROM trip_samples WHERE latitude IS NOT NULL"));
        }

        var reopened = new TripHistoryStore(filePath);
        Assert.AreEqual(new TripHistoryPrivacy(false, true), reopened.GetPrivacy(Vehicle));
        Assert.AreEqual(0, reopened.RetryPendingErase(Vehicle));
        Assert.IsFalse(reopened.GetPrivacy(Vehicle).ErasePending);
        Assert.IsFalse(store.Record(delayed, first with { OdometerKm = 1_030 }));
        Assert.IsNull(reopened.ReadTrips(Vehicle).Single().StartLatitude);
    }

    [TestMethod]
    public void MigratesVersionOneWithoutInferringLocationConsent()
    {
        var store = new TripHistoryStore(filePath);
        store.SetLocationHistory(Vehicle, enabled: true);
        var first = new TripSample(Epoch, OdometerKm: 1_000, Latitude: 45, Longitude: 25);
        Record(store, Vehicle, first);
        Record(store, Vehicle, first with { Timestamp = Epoch.AddMinutes(5), OdometerKm = 1_010 });
        ExecuteScalar("DROP TABLE trip_privacy; PRAGMA user_version = 1;");

        var migrated = new TripHistoryStore(filePath);
        Assert.AreEqual(2L, ExecuteScalar("PRAGMA user_version"));
        Assert.AreEqual(new TripHistoryPrivacy(false, true), migrated.GetPrivacy(Vehicle));
        Assert.AreEqual(10d, migrated.ReadTrips(Vehicle).Single().DistanceKm);
        Assert.IsNull(migrated.ReadTrips(Vehicle).Single().StartLatitude);
        Assert.AreEqual(2, migrated.RetryPendingErase(Vehicle));
        Assert.AreEqual(0L, ExecuteScalar("SELECT COUNT(*) FROM trip_samples WHERE latitude IS NOT NULL"));
    }

    [TestMethod]
    public void WholeKilometreOdometerAndFractionalTripMeterAreNotDoubleCounted()
    {
        var store = new TripHistoryStore(filePath);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000, TripAutomaticKm: 0));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(1), OdometerKm: 1_000, TripAutomaticKm: 0.1));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(2), OdometerKm: 1_000, TripAutomaticKm: 0.2));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(3), OdometerKm: 1_001, TripAutomaticKm: 0.3));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(4), OdometerKm: 1_001, TripAutomaticKm: 0.4));

        var trip = store.ReadTrips(Vehicle).Single();
        Assert.AreEqual(0.4, trip.DistanceKm, 0.0001);
    }

    [TestMethod]
    public void ReconciledLongGapProducesOneReportedTrip()
    {
        var store = new TripHistoryStore(filePath);
        Record(store, Vehicle, new TripSample(Epoch, OdometerKm: 1_000));
        Record(store, Vehicle, new TripSample(Epoch.AddMinutes(60), OdometerKm: 1_005));

        var trip = store.ReadTrips(Vehicle).Single();
        Assert.IsTrue(trip.IsReconciledGap);
        Assert.AreEqual(5d, trip.DistanceKm);
    }

    [TestMethod]
    public void ARefreshFromAnotherFileIsRejected()
    {
        var recorder = new TripHistoryStore(filePath);
        var otherFile = filePath + "-other";
        try
        {
            var other = new TripHistoryStore(otherFile);
            Assert.IsFalse(other.Record(BeginRefresh(recorder, Vehicle),
                new TripSample(Epoch, OdometerKm: 1_000)));
        }
        finally
        {
            File.Delete(otherFile);
        }
    }

    private static TripHistoryStore.Refresh BeginRefresh(TripHistoryStore store, TripHistoryScope scope) =>
        store.BeginRefresh(scope) ?? throw new InvalidOperationException("The test scope is being erased.");

    private static bool Record(TripHistoryStore store, TripHistoryScope scope, TripSample sample) =>
        store.Record(BeginRefresh(store, scope), sample);

    private object? ExecuteScalar(string sql)
    {
        using var connection = OpenForTest();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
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
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }
}
