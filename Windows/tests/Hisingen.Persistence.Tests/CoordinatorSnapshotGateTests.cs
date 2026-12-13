using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The durable snapshot cache must not be reached while the coordinator gate is held: a
/// blocked write (slow SQLite) cannot stall reads, generation checks or invalidation. The
/// fake cache blocks on an explicit gate, so completion assertions are event-driven, not
/// timing races against the blocked call itself.
/// </summary>
[TestClass]
public sealed class CoordinatorSnapshotGateTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");

    [TestMethod]
    public async Task ABlockedSnapshotWriteDoesNotHoldTheCoordinatorGate()
    {
        var cache = new BlockingSnapshotCache();
        var coordinator = new VehicleRefreshCoordinator(now: () => Now, snapshotCache: cache);
        coordinator.Select("volvo", "account-1", "VIN-1");

        // On a pool thread: with a synchronously completing fetch the whole refresh runs
        // inline on the caller, so calling it here would block the test thread inside the
        // fake write and ReleaseWrite below could never be reached.
        var refresh = Task.Run(() => coordinator.RefreshAsync(Vehicle, _ => Task.FromResult(Snapshot())));
        Assert.IsTrue(cache.WriteEntered.Wait(TimeSpan.FromSeconds(10)),
            "The refresh should reach the durable write.");

        // Memory state is stored before the durable write, and neither read this nor the
        // generation may wait on the blocked write.
        var read = Task.Run(() => coordinator.Read(Vehicle));
        Assert.IsTrue(read.Wait(TimeSpan.FromSeconds(10)),
            "Read blocked behind the durable snapshot write.");
        Assert.AreEqual(RefreshStatus.Fresh, read.Result?.Status);

        var invalidate = Task.Run(coordinator.InvalidateAll);
        Assert.IsTrue(
            SpinWait.SpinUntil(() => coordinator.CachedScopeCount == 0, TimeSpan.FromSeconds(10)),
            "InvalidateAll did not clear memory while the durable write was blocked.");

        cache.ReleaseWrite();
        Assert.IsTrue(invalidate.Wait(TimeSpan.FromSeconds(10)));
        var result = await refresh.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(RefreshStatus.Fresh, result.Status);
    }

    [TestMethod]
    public void SchedulerFloorsZeroAndNegativeCadencesInsteadOfRefiringImmediately()
    {
        var waits = new List<TimeSpan>();
        var gate = new object();
        var parked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var scheduler = new RefreshScheduler(
            () => Now,
            _ => Task.FromResult(RefreshOutcome.Succeeded(TimeSpan.Zero, addsJitter: false)),
            (wait, _) =>
            {
                lock (gate)
                {
                    waits.Add(wait);
                    // Complete the first two waits so the zero outcome re-arms once through
                    // the same path, then park so the fake cannot spin the scheduler.
                    return waits.Count <= 2 ? Task.CompletedTask : parked.Task;
                }
            },
            () => 0.0);

        scheduler.ScheduleAfter(TimeSpan.Zero, addsJitter: false);
        scheduler.RequestRefresh();

        Assert.IsTrue(SpinWait.SpinUntil(() =>
        {
            lock (gate)
            {
                return waits.Count >= 2;
            }
        }, TimeSpan.FromSeconds(10)));
        lock (gate)
        {
            Assert.IsTrue(waits.All(wait => wait >= TimeSpan.FromSeconds(1)),
                $"Zero cadence armed a sub-second wait: {string.Join(",", waits)}");
        }

        scheduler.ScheduleAfter(TimeSpan.FromSeconds(-30), addsJitter: false);
        lock (gate)
        {
            Assert.IsTrue(waits[^1] >= TimeSpan.FromSeconds(1),
                $"Negative cadence armed a sub-second wait: {waits[^1]}");
        }
    }

    [TestMethod]
    public void PrivacyInvalidationDuringADurableReadDoesNotResurrectCoordinates()
    {
        var cache = new BlockingReadSnapshotCache(CoordinateSnapshot());
        var coordinator = new VehicleRefreshCoordinator(now: () => Now, snapshotCache: cache);
        coordinator.Select("volvo", "account-1", "VIN-1");
        var generationBefore = coordinator.Generation;

        var read = Task.Run(() => coordinator.Read(Vehicle));
        Assert.IsTrue(cache.ReadEntered.Wait(TimeSpan.FromSeconds(10)),
            "The read should reach the blocked durable read.");

        var invalidate = Task.Run(() => coordinator.InvalidatePrivacy(Vehicle));
        Assert.IsTrue(
            SpinWait.SpinUntil(() => coordinator.Generation > generationBefore,
                TimeSpan.FromSeconds(10)),
            "InvalidatePrivacy should bump the generation while the durable read is blocked.");

        cache.ReleaseRead();
        Assert.IsTrue(read.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsNull(read.Result,
            "A restore that started before the privacy invalidation must not resurrect its reading.");

        Assert.IsTrue(invalidate.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsNull(coordinator.Read(Vehicle),
            "The stripped state must stay stripped once the invalidation completes.");
        Assert.AreEqual(0, coordinator.CachedScopeCount);
    }

    [TestMethod]
    public async Task PrivacyInvalidationDuringARetainRestoreDoesNotResurrectCoordinates()
    {
        var cache = new BlockingReadSnapshotCache(CoordinateSnapshot());
        var coordinator = new VehicleRefreshCoordinator(now: () => Now, snapshotCache: cache);
        coordinator.Select("volvo", "account-1", "VIN-1");
        var generationBefore = coordinator.Generation;

        var refresh = Task.Run(() => coordinator.RefreshAsync(Vehicle,
            _ => Task.FromException<ReadingSnapshot>(new IOException("offline"))));
        Assert.IsTrue(cache.ReadEntered.Wait(TimeSpan.FromSeconds(10)),
            "The failed refresh should reach the blocked durable restore.");

        var invalidate = Task.Run(() => coordinator.InvalidatePrivacy(Vehicle));
        Assert.IsTrue(
            SpinWait.SpinUntil(() => coordinator.Generation > generationBefore,
                TimeSpan.FromSeconds(10)),
            "InvalidatePrivacy should bump the generation while the durable restore is blocked.");

        cache.ReleaseRead();
        var result = await refresh.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(RefreshStatus.Failed, result.Status);
        Assert.IsNull(result.Snapshot,
            "The retained reading must not resurrect coordinates stripped mid-restore.");

        Assert.IsTrue(invalidate.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsNull(coordinator.Read(Vehicle)?.Snapshot,
            "No coordinates may answer from memory after the invalidation completes.");
    }

    [TestMethod]
    public async Task ConcurrentFreshDuringRetainRestoreIsReturnedUnchangedNotDemoted()
    {
        var cache = new BlockingReadSnapshotCache(Snapshot());
        var coordinator = new VehicleRefreshCoordinator(now: () => Now, snapshotCache: cache);
        coordinator.Select("volvo", "account-1", "VIN-1");

        // The first refresh fails and parks in RetainAfterFailure's durable restore.
        var failed = Task.Run(() => coordinator.RefreshAsync(Vehicle,
            _ => Task.FromException<ReadingSnapshot>(new IOException("offline"))));
        Assert.IsTrue(cache.ReadEntered.Wait(TimeSpan.FromSeconds(10)),
            "The failed refresh should reach the blocked durable restore.");

        // A concurrent refresh succeeds and stores a Fresh reading in memory while the
        // durable restore is still blocked (its own durable write waits on snapshotGate).
        var fresh = Task.Run(() => coordinator.RefreshAsync(Vehicle,
            _ => Task.FromResult(Snapshot())));
        // Observe the cache count, never Read: while the restore above is blocked inside
        // the fake read it holds snapshotGate, and a cache-miss Read on this test thread
        // would park on that gate with ReleaseRead below unreachable. CachedScopeCount
        // takes only the coordinator gate, and the entry appears exactly when the fresh
        // refresh stores it (before its own durable write blocks on snapshotGate).
        Assert.IsTrue(
            SpinWait.SpinUntil(() => coordinator.CachedScopeCount == 1,
                TimeSpan.FromSeconds(10)),
            "The concurrent refresh should store its Fresh reading in memory.");

        cache.ReleaseRead();

        var retained = await failed.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(RefreshStatus.Fresh, retained.Status,
            "RetainAfterFailure must return the raced Fresh entry unchanged, not demote it.");
        Assert.AreEqual(RefreshStatus.Fresh,
            (await fresh.WaitAsync(TimeSpan.FromSeconds(10))).Status);
        Assert.AreEqual(RefreshStatus.Fresh, coordinator.Read(Vehicle)?.Status,
            "The raced Fresh entry must stay Fresh in the cache.");
    }

    private static ReadingSnapshot Snapshot() =>
        new(Now, new Dictionary<string, double?> { ["battery"] = 70 }, []);

    private static ReadingSnapshot CoordinateSnapshot() =>
        new(Now, new Dictionary<string, double?>
        {
            ["battery"] = 70,
            ["latitude"] = 57.7,
            ["longitude"] = 11.9
        }, []);

    private sealed class BlockingSnapshotCache : ISnapshotCache
    {
        private readonly ManualResetEventSlim release = new(false);
        public ManualResetEventSlim WriteEntered { get; } = new(false);

        public ReadingSnapshot? Read(TripHistoryScope scope) => null;

        public void Write(TripHistoryScope scope, ReadingSnapshot snapshot)
        {
            WriteEntered.Set();
            release.Wait();
        }

        public void Clear(TripHistoryScope scope)
        {
        }

        public void ReleaseWrite() => release.Set();
    }

    /// <summary>A durable cache whose read blocks until released, mirroring the coordinator's
    /// snapshotGate: a Clear queued behind the blocked read only lands after the read returns
    /// the snapshot it captured, exactly like the real cache under its lock.</summary>
    private sealed class BlockingReadSnapshotCache(ReadingSnapshot? stored) : ISnapshotCache
    {
        private readonly ManualResetEventSlim release = new(false);
        private int cleared;

        public ManualResetEventSlim ReadEntered { get; } = new(false);

        public ReadingSnapshot? Read(TripHistoryScope scope)
        {
            ReadEntered.Set();
            release.Wait();
            return Volatile.Read(ref cleared) == 0 ? stored : null;
        }

        public void Write(TripHistoryScope scope, ReadingSnapshot snapshot)
        {
        }

        public void Clear(TripHistoryScope scope) => Volatile.Write(ref cleared, 1);

        public void ReleaseRead() => release.Set();
    }
}
