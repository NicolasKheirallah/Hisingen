using System.Diagnostics;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Agent 51 budget-measurement tests for the two per-refresh persistence costs behind the
/// 100 ms history-query budget surface: the ReadTrips first scan (cache miss: full-scope
/// keyset paging plus segmentation, regardless of the requested limit) and the
/// fourteen-kind families fingerprint. Assertions are on exact counts, segmentation counts
/// and fingerprint components, never wall-clock; elapsed times are reported through
/// TestContext for the measurement table. Seeding uses bulk inserts in one transaction,
/// following TripHistoryPagingTests, so seed cost never contaminates the measured reads.
/// </summary>
[TestClass]
public sealed class PerformanceBudgetScaledPersistenceTests
{
    private static readonly DateTimeOffset Origin = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-perf-budget-{Guid.NewGuid():N}.sqlite3");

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

    private void Log(string message)
    {
        if (TestContext is not null)
        {
            TestContext.WriteLine(message);
        }
    }

    private void Report(string label, TimeSpan elapsed) =>
        Log($"PERF {label}: {elapsed.TotalMilliseconds:0} ms");

    // 1,389 blocks of 36 readings at 5-minute spacing (50,004 readings, ~347 days): the
    // first 6 readings of a block move +3 km per step (one 15 km trip), the other 30 are
    // parked with an unchanged odometer.
    private const int Blocks = 1389;
    private const int ReadingsPerBlock = 36;

    [TestMethod]
    public void ReadTripsFirstScanAt50kSegmentsOnceThenServesFromCache()
    {
        var store = new TripHistoryStore(filePath);
        var seedWatch = Stopwatch.StartNew();
        using (var connection = Open())
        using (var transaction = connection.BeginTransaction(deferred: false))
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO trip_samples
                    (provider, account_id, vin, recorded_ticks, odometer_km)
                VALUES ($provider, $account, $vin, $ticks, $odometer)
                """;
            command.Parameters.AddWithValue("$provider", Vehicle.Provider);
            command.Parameters.AddWithValue("$account", Vehicle.AccountId);
            command.Parameters.AddWithValue("$vin", Vehicle.Vin);
            var ticks = command.Parameters.Add("$ticks", SqliteType.Integer);
            var odometer = command.Parameters.Add("$odometer", SqliteType.Real);

            for (var index = 0; index < Blocks * ReadingsPerBlock; index++)
            {
                var block = index / ReadingsPerBlock;
                var position = index % ReadingsPerBlock;
                var blockBase = 10_000d + block * 15;
                ticks.Value = Origin.AddMinutes(index * 5).UtcTicks;
                odometer.Value = position switch
                {
                    0 => blockBase,
                    <= 5 => blockBase + position * 3,
                    _ => blockBase + 15
                };
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        seedWatch.Stop();
        Log($"PERF seed trip_samples rows={Blocks * ReadingsPerBlock}: {seedWatch.ElapsedMilliseconds} ms");

        // Production recording always establishes the privacy row (BeginRefresh) before the
        // first sample lands; the raw seed bypassed it, so create it now. Otherwise the first
        // Record below would legitimately move the fingerprint's privacy component and force
        // one rescan unrelated to the sample it tries (and fails) to admit.
        Assert.IsNotNull(store.BeginRefresh(Vehicle));
        var lastTicks = Origin.AddMinutes((Blocks * ReadingsPerBlock - 1) * 5);
        var lastOdometer = 10_000d + (Blocks - 1) * 15 + 15;

        var firstWatch = Stopwatch.StartNew();
        var first = store.ReadTrips(Vehicle, limit: 100);
        firstWatch.Stop();
        Report("ReadTrips first scan limit=100 (50004 rows)", firstWatch.Elapsed);
        Assert.AreEqual(1, store.SegmentedTripReadCount);
        Assert.HasCount(100, first);
        Assert.AreEqual(15d, first[0].DistanceKm, 1e-9);
        Assert.AreEqual($"{(Blocks - 1) * ReadingsPerBlock + 1}-{(Blocks - 1) * ReadingsPerBlock + 6}",
            first[0].Id);

        var cachedWatch = Stopwatch.StartNew();
        var second = store.ReadTrips(Vehicle, limit: 100);
        cachedWatch.Stop();
        Report("ReadTrips cached limit=100 (fingerprint only)", cachedWatch.Elapsed);
        Assert.AreEqual(1, store.SegmentedTripReadCount);
        Assert.AreEqual(first[0], second[0]);

        var allWatch = Stopwatch.StartNew();
        var all = store.ReadTrips(Vehicle, limit: 10_000);
        allWatch.Stop();
        Report("ReadTrips first scan limit=10000 (50004 rows, new key)", allWatch.Elapsed);
        Assert.AreEqual(2, store.SegmentedTripReadCount);
        Assert.HasCount(Blocks, all);
        Assert.AreEqual(Blocks * 15d, all.Sum(trip => trip.DistanceKm), 1e-9);

        // A rejected (duplicate-counter) sample must not invalidate the cache; an admitted
        // one must, and the next read pays a full rescan.
        Assert.IsFalse(Record(store, new TripSample(lastTicks.AddMinutes(5), OdometerKm: lastOdometer)));
        _ = store.ReadTrips(Vehicle, limit: 100);
        Assert.AreEqual(2, store.SegmentedTripReadCount);

        Assert.IsTrue(Record(store, new TripSample(lastTicks.AddMinutes(10), OdometerKm: lastOdometer + 3)));
        var rescanWatch = Stopwatch.StartNew();
        var afterWrite = store.ReadTrips(Vehicle, limit: 100);
        rescanWatch.Stop();
        Report("ReadTrips rescan after admitted Record (50005 rows)", rescanWatch.Elapsed);
        Assert.AreEqual(3, store.SegmentedTripReadCount);
        Assert.AreEqual(3d, afterWrite[0].DistanceKm, 1e-9);
        Assert.AreEqual($"{Blocks * ReadingsPerBlock}-{Blocks * ReadingsPerBlock + 1}", afterWrite[0].Id);
    }

    [TestMethod]
    public void FamiliesFingerprintAt71kRowsIsExactStableAndSensitive()
    {
        var store = new VehicleHistoryStore(filePath);
        var plan = new (HistoryKind Kind, int Count, int StepMinutes)[]
        {
            (HistoryKind.ConsumptionUnit, 50_000, 10),
            (HistoryKind.BatteryLevel, 20_000, 15),
            (HistoryKind.Activity, 100, 60),
            (HistoryKind.Warning, 100, 60),
            (HistoryKind.Diagnostic, 100, 60),
            (HistoryKind.Health, 100, 60),
            (HistoryKind.Fuel, 100, 60),
            (HistoryKind.Maintenance, 100, 60),
            (HistoryKind.TyrePressure, 100, 60),
            (HistoryKind.AirQuality, 100, 60),
            (HistoryKind.CabinClimate, 100, 60),
            (HistoryKind.Connectivity, 100, 60),
            (HistoryKind.SoftwareVersion, 100, 60),
            (HistoryKind.EnergyBreakdown, 100, 60)
        };
        var totalRows = plan.Sum(item => item.Count);

        var seedWatch = Stopwatch.StartNew();
        using (var connection = Open())
        using (var transaction = connection.BeginTransaction(deferred: false))
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO history_records (provider, account_id, vin, kind, recorded_ticks, payload)
                VALUES ($provider, $account, $vin, $kind, $ticks, '{}')
                """;
            command.Parameters.AddWithValue("$provider", Vehicle.Provider);
            command.Parameters.AddWithValue("$account", Vehicle.AccountId);
            command.Parameters.AddWithValue("$vin", Vehicle.Vin);
            var kind = command.Parameters.Add("$kind", SqliteType.Integer);
            var ticks = command.Parameters.Add("$ticks", SqliteType.Integer);

            foreach (var item in plan)
            {
                kind.Value = (int)item.Kind;
                for (var index = 0; index < item.Count; index++)
                {
                    ticks.Value = Origin.AddMinutes(index * item.StepMinutes).UtcTicks;
                    command.ExecuteNonQuery();
                }
            }

            transaction.Commit();
        }

        seedWatch.Stop();
        Log($"PERF seed history_records rows={totalRows}: {seedWatch.ElapsedMilliseconds} ms");

        // Independent raw aggregate: the expected components are derived from the fixture
        // through a different SQL path than the store's GROUP BY.
        var raw = new Dictionary<int, (long Count, long MaxId, long MinTicks, long MaxTicks)>();
        using (var connection = Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT kind, COUNT(*), MAX(id), MIN(recorded_ticks), MAX(recorded_ticks)
                FROM history_records GROUP BY kind
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                raw[reader.GetInt32(0)] = (reader.GetInt64(1), reader.GetInt64(2),
                    reader.GetInt64(3), reader.GetInt64(4));
            }
        }

        Assert.AreEqual(50_000, raw[(int)HistoryKind.ConsumptionUnit].Count);
        Assert.AreEqual(Origin.UtcTicks, raw[(int)HistoryKind.ConsumptionUnit].MinTicks);
        Assert.AreEqual(Origin.AddMinutes(49_999 * 10).UtcTicks,
            raw[(int)HistoryKind.ConsumptionUnit].MaxTicks);

        var firstWatch = Stopwatch.StartNew();
        var first = store.ReadHistoryFamiliesFingerprint(Vehicle);
        firstWatch.Stop();
        Report($"ReadHistoryFamiliesFingerprint rows={totalRows} kinds=14", firstWatch.Elapsed);
        Log($"PERF fingerprint rows/sec={(totalRows / Math.Max(firstWatch.Elapsed.TotalSeconds, 0.001)):0}");

        // The fingerprint reports each kind's DB-side write revision (one trigger bump per
        // seeded insert), not a scan of the seeded rows; the raw aggregate above pins the seed.
        foreach (var item in plan)
        {
            var expected = $"{(int)item.Kind}:{item.Count};";
            StringAssert.Contains(first, expected);
        }

        var secondWatch = Stopwatch.StartNew();
        var second = store.ReadHistoryFamiliesFingerprint(Vehicle);
        secondWatch.Stop();
        Report("ReadHistoryFamiliesFingerprint steady state (2nd call)", secondWatch.Elapsed);
        Assert.AreEqual(first, second);

        store.Append(Vehicle, HistoryKind.Fuel, Origin.AddDays(400), "{}");
        var afterAppend = store.ReadHistoryFamiliesFingerprint(Vehicle);
        Assert.AreNotEqual(first, afterAppend);
        StringAssert.Contains(afterAppend, $"{(int)HistoryKind.Fuel}:101;");
    }

    private SqliteConnection Open()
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

    private static bool Record(TripHistoryStore store, TripSample sample)
    {
        var refresh = store.BeginRefresh(Vehicle)
            ?? throw new InvalidOperationException("The test scope is being erased.");
        return store.Record(refresh, sample);
    }
}
