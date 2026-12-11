using Hisingen.App.Views.History;
using Hisingen.Domain;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The fingerprint-gated core cache behind the shell reader (see <see cref="App"/>): a
/// steady-state refresh with no new ConsumptionUnit/ChargingSession/ChargingSample row skips
/// the three core reads entirely, any core write forces one, an invalidation landing during an
/// in-flight read bars that read from storing its stale-tagged result, and supplement
/// publication is newer-wins under concurrency.
/// </summary>
[TestClass]
public sealed class CoreHistoryCacheTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("example", "account-1", "TEST-VIN");
    private string filePath = null!;

    [TestInitialize]
    public void SetUp()
    {
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-core-cache-test-{Guid.NewGuid():N}.sqlite3");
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

    private static ShellCoreData EmptyCore() => new([], [], [], [], []);

    [TestMethod]
    public void SecondReadWithUnchangedFingerprintSkipsTheCoreReads()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryCoreCache((_, _) => "v1");
        var reads = 0;
        ShellCoreData Read()
        {
            reads++;
            return EmptyCore();
        }

        cache.GetOrRead(store, Vehicle, null, Read);
        var second = cache.GetOrRead(store, Vehicle, null, Read);

        Assert.AreEqual(1, reads);
        Assert.AreEqual(0, second.Sessions.Count);
    }

    [TestMethod]
    public void CoreWriteMovesTheRealFingerprintAndForcesAReread()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryCoreCache(App.HistoryCoreFingerprint);
        var reads = 0;
        ShellCoreData Read()
        {
            reads++;
            return EmptyCore();
        }

        cache.GetOrRead(store, Vehicle, null, Read);
        cache.GetOrRead(store, Vehicle, null, Read);
        Assert.AreEqual(1, reads);

        // A fuel append is outside the core kinds and leaves the core fingerprint alone.
        store.Append(Vehicle, HistoryKind.Fuel, Epoch,
            """{"date":"2026-01-01T12:00:00Z","liters":10,"pricePerLiter":1.5}""");
        cache.GetOrRead(store, Vehicle, null, Read);
        Assert.AreEqual(1, reads);

        store.Append(Vehicle, HistoryKind.ChargingSample, Epoch,
            """{"sessionId":"session-1","batteryPercent":50,"powerWatts":11000}""");
        cache.GetOrRead(store, Vehicle, null, Read);
        Assert.AreEqual(2, reads);
    }

    [TestMethod]
    public void UnknownCoreFingerprintAlwaysReadsFresh()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryCoreCache((_, _) => null);
        var reads = 0;
        ShellCoreData Read()
        {
            reads++;
            return EmptyCore();
        }

        cache.GetOrRead(store, Vehicle, null, Read);
        cache.GetOrRead(store, Vehicle, null, Read);

        Assert.AreEqual(2, reads);
    }

    [TestMethod]
    public void ScopeAndReferenceArePartOfTheCoreKey()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryCoreCache((_, _) => "v1");
        var reads = 0;
        ShellCoreData Read()
        {
            reads++;
            return EmptyCore();
        }

        cache.GetOrRead(store, Vehicle, 70, Read);
        cache.GetOrRead(store, new TripHistoryScope("example", "account-2", Vehicle.Vin), 70, Read);
        cache.GetOrRead(store, Vehicle, 80, Read);

        Assert.AreEqual(3, reads);
    }

    [TestMethod]
    public void CachedCoreListsCannotPoisonLaterReads()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryCoreCache((_, _) => "v1");
        var session = new HistoryChargingSession("session-1", Epoch);
        ShellCoreData Read() => new([], [], [], new[] { session }, []);

        var first = cache.GetOrRead(store, Vehicle, null, Read);
        ((HistoryChargingSession[])first.Sessions)[0] = session with { LocationName = "Poisoned" };
        var second = cache.GetOrRead(store, Vehicle, null, Read);

        Assert.AreEqual("session-1", second.Sessions[0].Id);
        Assert.IsNull(second.Sessions[0].LocationName);
    }

    [TestMethod]
    public void InvalidateDuringACoreReadBarsTheInFlightStore()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryCoreCache((_, _) => "v1");
        var reads = 0;
        ShellCoreData Read()
        {
            reads++;
            if (reads == 1)
            {
                // A manual edit invalidates while this read is in flight; its fingerprint was
                // computed before the read, so storing it would resurrect stale data.
                cache.Invalidate();
            }

            return EmptyCore();
        }

        cache.GetOrRead(store, Vehicle, null, Read);
        cache.GetOrRead(store, Vehicle, null, Read);
        Assert.AreEqual(2, reads);

        // The second read stored normally, so the third is a hit.
        cache.GetOrRead(store, Vehicle, null, Read);
        Assert.AreEqual(2, reads);
    }

    [TestMethod]
    public void InvalidateDuringAFamiliesReadBarsTheInFlightStore()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryFamiliesCache((_, _) => "v1");
        var reads = 0;
        StoredHistoryFamilies Read()
        {
            reads++;
            if (reads == 1)
            {
                cache.Invalidate();
            }

            return StoredHistoryFamilies.Empty;
        }

        cache.GetOrRead(store, Vehicle, null, Read);
        cache.GetOrRead(store, Vehicle, null, Read);
        Assert.AreEqual(2, reads);

        cache.GetOrRead(store, Vehicle, null, Read);
        Assert.AreEqual(2, reads);
    }

    // The store fingerprint's per-kind segment shape: kind ids 2/0/1 (ConsumptionUnit,
    // ChargingSession, ChargingSample) with revisions, then the global epoch/pending segments.
    private const string KindsV1 = "2:1;0:1;1:1;epoch=seed;pending=-;";

    private static ShellConsumptionCore EmptyConsumption() => new([], [], []);

    private static ShellChargeSampleGroup Group(string sessionId) =>
        new(sessionId, new[] { new LogChargeSample(Epoch, PowerKw: 11) });

    [TestMethod]
    public void PerKindFullHitReadsNothingAndReturnsTheSameAssembledCore()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryCoreCache((_, _) => KindsV1);
        var consumptionReads = 0;
        var sessionReads = 0;
        var sampleReads = 0;
        ShellCoreData Read()
        {
            return cache.GetOrReadPerKind(
                store, Vehicle, null,
                () => { consumptionReads++; return EmptyConsumption(); },
                () => { sessionReads++; return new[] { new HistoryChargingSession("session-1", Epoch) }; },
                () => { sampleReads++; return new[] { Group("session-1") }; });
        }

        var first = Read();
        var second = Read();

        Assert.AreEqual(1, consumptionReads);
        Assert.AreEqual(1, sessionReads);
        Assert.AreEqual(1, sampleReads);
        // The hit path hands out the cached assembly itself (read-only contract), no clones.
        Assert.AreSame(first, second);
        Assert.AreSame(first.Samples, second.Samples);
        Assert.AreEqual(1, first.ChargeSamples.Count);
    }

    [TestMethod]
    public void PerKindSampleAppendRereadsOnlySampleGroups()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryCoreCache(App.HistoryCoreFingerprint);
        var consumptionReads = 0;
        var sessionReads = 0;
        var sampleReads = 0;
        ShellCoreData Read() => cache.GetOrReadPerKind(
            store, Vehicle, null,
            () => { consumptionReads++; return EmptyConsumption(); },
            () => { sessionReads++; return []; },
            () => { sampleReads++; return []; });

        Read();
        Read();
        Assert.AreEqual(1, consumptionReads);
        Assert.AreEqual(1, sessionReads);
        Assert.AreEqual(1, sampleReads);

        // A samples-only append moves only the ChargingSample segment.
        store.Append(Vehicle, HistoryKind.ChargingSample, Epoch,
            """{"sessionId":"session-1","batteryPercent":50,"powerWatts":11000}""");
        Read();
        Assert.AreEqual(1, consumptionReads);
        Assert.AreEqual(1, sessionReads);
        Assert.AreEqual(2, sampleReads);

        // A ConsumptionUnit append likewise leaves sessions/samples cached.
        store.Append(Vehicle, HistoryKind.ConsumptionUnit, Epoch,
            """{"fetchedAt":"2026-01-01T12:00:00.0000000+00:00","values":{"odometerKm":1000}}""");
        Read();
        Assert.AreEqual(2, consumptionReads);
        Assert.AreEqual(1, sessionReads);
        Assert.AreEqual(2, sampleReads);

        // A non-core append moves nothing.
        store.Append(Vehicle, HistoryKind.Fuel, Epoch,
            """{"date":"2026-01-01T12:00:00Z","liters":10,"pricePerLiter":1.5}""");
        Read();
        Assert.AreEqual(2, consumptionReads);
        Assert.AreEqual(1, sessionReads);
        Assert.AreEqual(2, sampleReads);
    }

    [TestMethod]
    public void PerKindAssemblyRegroupsCachedSamplesAgainstFreshSessions()
    {
        var store = new VehicleHistoryStore(filePath);
        var fingerprint = KindsV1;
        var cache = new HistoryCoreCache((_, _) => fingerprint);
        var sessions = new List<HistoryChargingSession> { new("session-1", Epoch) };
        var sampleReads = 0;
        ShellCoreData Read() => cache.GetOrReadPerKind(
            store, Vehicle, null,
            EmptyConsumption,
            () => sessions,
            () =>
            {
                sampleReads++;
                return new[] { Group("session-1"), Group("session-2"), Group("ghost") };
            });

        var first = Read();
        CollectionAssert.AreEqual(
            new[] { "session-1" },
            first.ChargeSamples.Select(group => group.SessionId).ToArray());

        // The sessions kind moves (a second session row lands); the cached unfiltered sample
        // groups regroup against the fresh sessions without re-reading samples.
        sessions.Add(new HistoryChargingSession("session-2", Epoch.AddHours(1)));
        fingerprint = "2:1;0:2;1:1;epoch=seed;pending=-;";
        var second = Read();

        Assert.AreEqual(1, sampleReads);
        CollectionAssert.AreEqual(
            new[] { "session-1", "session-2" },
            second.ChargeSamples.Select(group => group.SessionId).ToArray());
    }

    [TestMethod]
    public void PerKindGlobalSegmentMovesEveryKindAndOpaqueFingerprintsFallBack()
    {
        var store = new VehicleHistoryStore(filePath);
        var fingerprint = KindsV1;
        var cache = new HistoryCoreCache((_, _) => fingerprint);
        var reads = 0;
        ShellCoreData Read() => cache.GetOrReadPerKind(
            store, Vehicle, null,
            () => { reads++; return EmptyConsumption(); },
            () => { reads++; return []; },
            () => { reads++; return []; });

        Read();
        Assert.AreEqual(3, reads);

        // An epoch move (erase/scrub start) invalidates every kind despite unmoved revisions.
        fingerprint = "2:1;0:1;1:1;epoch=rotated;pending=-;";
        Read();
        Assert.AreEqual(6, reads);

        // An opaque fingerprint keys every kind by the whole string, as the monolithic cache did.
        fingerprint = "v1";
        Read();
        Assert.AreEqual(9, reads);
        fingerprint = "v2";
        Read();
        Assert.AreEqual(12, reads);
        Read();
        Assert.AreEqual(12, reads);
    }

    [TestMethod]
    public void PerKindUnknownFingerprintAlwaysReadsEveryKind()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryCoreCache((_, _) => null);
        var reads = 0;
        ShellCoreData Read() => cache.GetOrReadPerKind(
            store, Vehicle, null,
            () => { reads++; return EmptyConsumption(); },
            () => { reads++; return []; },
            () => { reads++; return []; });

        Read();
        Read();

        Assert.AreEqual(6, reads);
    }

    [TestMethod]
    public void InvalidateDuringAPerKindReadBarsTheInFlightStore()
    {
        var store = new VehicleHistoryStore(filePath);
        var cache = new HistoryCoreCache((_, _) => KindsV1);
        var reads = 0;
        ShellCoreData Read() => cache.GetOrReadPerKind(
            store, Vehicle, null,
            () =>
            {
                reads++;
                if (reads == 1)
                {
                    cache.Invalidate();
                }

                return EmptyConsumption();
            },
            () => [],
            () => []);

        Read();
        Read();
        Assert.AreEqual(2, reads);

        // The second read stored normally, so the third is a full hit.
        Read();
        Assert.AreEqual(2, reads);
    }

    private static LogHistorySupplement SupplementAt(DateTimeOffset readAt) => new(
        Vehicle.Vin,
        new HashSet<string>(),
        new Dictionary<string, string>(),
        [],
        [],
        [],
        [],
        null,
        null,
        readAt);

    [TestMethod]
    public void OlderSupplementNeverOverwritesANewerOne()
    {
        LogHistorySupplement? slot = null;
        var newer = SupplementAt(Epoch.AddMinutes(2));
        var older = SupplementAt(Epoch);

        Assert.IsTrue(App.PublishLogHistorySupplement(ref slot, newer));
        Assert.AreSame(newer, slot);

        Assert.IsFalse(App.PublishLogHistorySupplement(ref slot, older));
        Assert.AreSame(newer, slot);

        // An equal timestamp still publishes, matching the previous check-then-write rule.
        var equal = SupplementAt(Epoch.AddMinutes(2));
        Assert.IsTrue(App.PublishLogHistorySupplement(ref slot, equal));
        Assert.AreSame(equal, slot);
    }

    [TestMethod]
    public void ConcurrentPublishLeavesTheNewestSupplementInstalled()
    {
        LogHistorySupplement? slot = null;
        var newest = Epoch.AddMinutes(500);
        Parallel.For(0, 200, step =>
        {
            App.PublishLogHistorySupplement(ref slot, SupplementAt(Epoch.AddMinutes(step)));
        });

        Assert.IsNotNull(slot);
        Assert.AreEqual(Epoch.AddMinutes(199), slot!.ReadAt);
        Assert.IsTrue(App.PublishLogHistorySupplement(ref slot, SupplementAt(newest)));
        Assert.AreEqual(newest, slot!.ReadAt);
    }
}
