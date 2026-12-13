using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Refresh;

public enum RefreshStatus
{
    Fresh,
    Partial,
    Stale,
    Failed,
    Cancelled
}

public enum ReadingAcquisition
{
    Normal,
    Degraded,
    Unavailable
}

public readonly record struct ReadingSnapshot(
    DateTimeOffset FetchedAt,
    IReadOnlyDictionary<string, double?> Values,
    IReadOnlyList<string> Missing)
{
    public ReadingAcquisition Acquisition { get; init; }
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>Per-field provider reason codes (sanitised enum-like tokens such as
    /// <c>POWER_SAVING_MODE</c>), keyed by the provider's wire field name. Empty when the
    /// provider named no reason; a missing entry never changes the numeric readings.</summary>
    public IReadOnlyDictionary<string, string> Reasons { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>A provider failure that can say whether only a new sign-in recovers.</summary>
public interface ISignInFailure
{
    bool RequiresSignIn { get; }
}

public readonly record struct CachedReading(
    RefreshStatus Status,
    ReadingSnapshot? Snapshot,
    DateTimeOffset FetchedAt,
    long Generation)
{
    public DateTimeOffset? RetryAt { get; init; }

    /// <summary>The last attempt failed because the grant is gone; retrying cannot recover.</summary>
    public bool RequiresSignIn { get; init; }
}

/// <summary>
/// One application-level refresh authority. Results are isolated by provider, account and VIN;
/// switching accounts or vehicles, suspending the app, or changing privacy invalidates in-flight
/// work and marks cached values stale instead of letting them leak into a different scope.
/// </summary>
public sealed class VehicleRefreshCoordinator
{
    private readonly object gate = new();
    // Serializes durable snapshot IO only. The coordinator gate is never held across a
    // snapshot-cache read/write/clear (SQLite IO, including compaction on clear), so a slow
    // durable write cannot stall selection, reads or cancellation for every scope.
    private readonly object snapshotGate = new();
    private readonly Dictionary<TripHistoryScope, CachedReading> cache = [];
    private readonly Dictionary<TripHistoryScope, CancellationTokenSource> inFlight = [];
    private readonly Func<DateTimeOffset> now;
    private readonly TimeSpan freshWindow;
    private readonly ISnapshotCache? snapshotCache;
    private readonly Action<Exception>? report;
    private string provider = string.Empty;
    private string account = string.Empty;
    private string vin = string.Empty;
    private long generation;
    private bool suspended;

    public VehicleRefreshCoordinator(
        Func<DateTimeOffset>? now = null,
        TimeSpan? freshWindow = null,
        ISnapshotCache? snapshotCache = null,
        Action<Exception>? report = null)
    {
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        this.freshWindow = freshWindow ?? TimeSpan.FromMinutes(15);
        this.snapshotCache = snapshotCache;
        this.report = report;
    }

    public long Generation
    {
        get { lock (gate) return generation; }
    }

    public bool Suspended
    {
        get { lock (gate) return suspended; }
    }

    public void Select(string provider, string account, string vin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(account);
        ArgumentException.ThrowIfNullOrWhiteSpace(vin);
        var canonicalVin = vin.Trim().ToUpperInvariant();
        lock (gate)
        {
            if (!suspended && this.provider == provider && this.account == account && this.vin == canonicalVin)
            {
                return;
            }

            generation++;
            this.provider = provider;
            this.account = account;
            this.vin = canonicalVin;
            suspended = false;
            CancelAllLocked();
            MarkAllStaleLocked();
        }
    }

    internal void ClearSelection()
    {
        lock (gate)
        {
            provider = account = vin = string.Empty;
            generation++;
            CancelAllLocked();
            MarkAllStaleLocked();
        }
    }

    public void Suspend()
    {
        lock (gate)
        {
            if (suspended)
            {
                return;
            }

            suspended = true;
            generation++;
            CancelAllLocked();
            MarkAllStaleLocked();
        }
    }

    public void Resume()
    {
        lock (gate)
        {
            if (!suspended)
            {
                return;
            }

            suspended = false;
            generation++;
            MarkAllStaleLocked();
        }
    }

    /// <summary>
    /// Drops every cached reading and cancels all in-flight work while keeping the current
    /// selection. A full local-data erase uses this so an erased snapshot cannot keep answering
    /// from memory until the next fetch.
    /// </summary>
    public void InvalidateAll()
    {
        List<TripHistoryScope> scopes;
        TripHistoryScope? selected = null;
        lock (gate)
        {
            generation++;
            CancelAllLocked();
            scopes = cache.Keys.ToList();
            if (provider.Length > 0 && account.Length > 0 && vin.Length > 0)
            {
                selected = new TripHistoryScope(provider, account, vin);
            }

            cache.Clear();
        }

        if (snapshotCache is not null)
        {
            lock (snapshotGate)
            {
                foreach (var scope in scopes)
                {
                    snapshotCache.Clear(scope);
                }

                if (selected is { } selectedScope)
                {
                    snapshotCache.Clear(selectedScope);
                }
            }
        }
    }

    /// <summary>Privacy changes invalidate cached coordinates without touching other scopes.
    /// The generation bump also invalidates any durable-snapshot restore that captured the
    /// previous generation before its read: the restore rechecks under the gate and must not
    /// resurrect coordinates that this invalidation just stripped.</summary>
    public void InvalidatePrivacy(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        lock (gate)
        {
            generation++;

            if (inFlight.Remove(scope, out var cancellation))
            {
                cancellation.Cancel();
            }

            if (cache.TryGetValue(scope, out var cached) && cached.Snapshot is { } snapshot)
            {
                var safe = snapshot.Values.Where(pair => !IsCoordinateKey(pair.Key))
                    .ToDictionary(pair => pair.Key, pair => pair.Value);
                var missing = snapshot.Missing.Concat(snapshot.Values.Keys.Where(IsCoordinateKey)).Distinct().ToArray();
                cache[scope] = new CachedReading(RefreshStatus.Partial,
                    snapshot with { Values = safe, Missing = missing }, snapshot.FetchedAt, generation);
            }
        }

        if (snapshotCache is not null)
        {
            lock (snapshotGate)
            {
                snapshotCache.Clear(scope);
            }
        }
    }

    public async Task<CachedReading> RefreshAsync(
        TripHistoryScope scope,
        Func<CancellationToken, Task<ReadingSnapshot>> fetch)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(fetch);
        long capture;
        CachedReading? entryAtCapture;
        CancellationTokenSource cancellation;
        lock (gate)
        {
            capture = generation;
            entryAtCapture = cache.TryGetValue(scope, out var atCapture) ? atCapture : null;
            if (suspended || provider != scope.Provider || account != scope.AccountId || vin != scope.Vin)
            {
                return new CachedReading(RefreshStatus.Cancelled, null, now(), capture);
            }

            if (inFlight.TryGetValue(scope, out var previous))
            {
                previous.Cancel();
            }

            cancellation = new CancellationTokenSource();
            inFlight[scope] = cancellation;
        }

        try
        {
            var snapshot = await fetch(cancellation.Token).ConfigureAwait(false);
            CachedReading result;
            DateTimeOffset? unavailableRetryAt = null;
            var unavailable = false;
            lock (gate)
            {
                if (capture != generation || cancellation.IsCancellationRequested)
                {
                    return new CachedReading(RefreshStatus.Cancelled, null, now(), capture);
                }

                var retryAt = snapshot.RetryAfter is { } delay && delay > TimeSpan.Zero
                    && delay <= DateTimeOffset.MaxValue - snapshot.FetchedAt
                    ? (DateTimeOffset?)(snapshot.FetchedAt + delay) : null;
                if (snapshot.Acquisition == ReadingAcquisition.Unavailable)
                {
                    unavailable = true;
                    unavailableRetryAt = retryAt;
                    result = default;
                }
                else
                {
                    var status = snapshot.Missing.Count == 0 && snapshot.Acquisition == ReadingAcquisition.Normal
                        ? RefreshStatus.Fresh : RefreshStatus.Partial;
                    result = new CachedReading(status, snapshot, snapshot.FetchedAt, generation) { RetryAt = retryAt };
                    cache[scope] = result;
                }
            }

            if (unavailable)
            {
                return RetainAfterFailure(scope, unavailableRetryAt, capture, entryAtCapture);
            }

            if (snapshotCache is not null)
            {
                // Durable write outside the coordinator gate. The recheck under snapshotGate
                // keeps an erase/privacy cancellation that landed after the memory store from
                // resurrecting the snapshot in the durable cache.
                lock (snapshotGate)
                {
                    bool current;
                    lock (gate)
                    {
                        current = capture == generation && !cancellation.IsCancellationRequested;
                    }

                    if (current)
                    {
                        snapshotCache.Write(scope, snapshot);
                    }
                }
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            lock (gate)
            {
                if (capture != generation || cancellation.IsCancellationRequested)
                {
                    return new CachedReading(RefreshStatus.Cancelled, null, now(), capture);
                }
            }

            return RetainAfterFailure(scope, null, capture, entryAtCapture);
        }
        catch (Exception exception)
        {
            lock (gate)
            {
                if (capture != generation || cancellation.IsCancellationRequested)
                {
                    return new CachedReading(RefreshStatus.Cancelled, null, now(), capture);
                }
            }

            try
            {
                report?.Invoke(exception);
            }
            catch (Exception)
            {
            }

            return RetainAfterFailure(scope, null, capture, entryAtCapture,
                exception is ISignInFailure { RequiresSignIn: true });
        }
        finally
        {
            lock (gate)
            {
                if (inFlight.TryGetValue(scope, out var active) && ReferenceEquals(active, cancellation))
                {
                    inFlight.Remove(scope);
                }

                cancellation.Dispose();
            }
        }
    }

    // Callers must not hold the gate: the durable fallback read runs under snapshotGate only.
    // The caller's capture token (generation + the entry seen when its fetch started) tells a
    // concurrent successful refresh apart from the entry this failure is retaining: a raced
    // Fresh/Partial entry is returned unchanged instead of being demoted to Stale here.
    private CachedReading RetainAfterFailure(
        TripHistoryScope scope, DateTimeOffset? retryAt, long capture, CachedReading? entryAtCapture,
        bool requiresSignIn = false)
    {
        lock (gate)
        {
            if (cache.TryGetValue(scope, out var previous) && previous.Snapshot is not null)
            {
                if (!EqualityComparer<CachedReading?>.Default.Equals(entryAtCapture, previous))
                {
                    return previous;
                }

                var retained = previous with
                {
                    Status = RefreshStatus.Stale,
                    Generation = generation,
                    RetryAt = retryAt,
                    RequiresSignIn = requiresSignIn
                };
                cache[scope] = retained;
                return retained;
            }
        }

        ReadingSnapshot? restored = null;
        if (snapshotCache is not null)
        {
            lock (snapshotGate)
            {
                restored = snapshotCache.Read(scope);
            }
        }

        lock (gate)
        {
            // A concurrent successful refresh may have filled the cache during the durable
            // read; its reading is newer than the restored fallback and wins, unchanged.
            if (cache.TryGetValue(scope, out var current) && current.Snapshot is not null)
            {
                if (!EqualityComparer<CachedReading?>.Default.Equals(entryAtCapture, current))
                {
                    return current;
                }

                var retained = current with
                {
                    Status = RefreshStatus.Stale,
                    Generation = generation,
                    RetryAt = retryAt,
                    RequiresSignIn = requiresSignIn
                };
                cache[scope] = retained;
                return retained;
            }

            if (capture != generation)
            {
                // An invalidation landed during the durable read, so the restored snapshot
                // predates it and may carry coordinates the invalidation just stripped.
                // Keep only the failure marker; never store the restored reading.
                var failed = new CachedReading(RefreshStatus.Failed, null, now(), generation)
                {
                    RetryAt = retryAt,
                    RequiresSignIn = requiresSignIn
                };
                cache[scope] = failed;
                return failed;
            }

            var result = restored is { } snapshot
                ? new CachedReading(RefreshStatus.Stale, snapshot, snapshot.FetchedAt, generation)
                : new CachedReading(RefreshStatus.Failed, null, now(), generation);
            result = result with { RetryAt = retryAt, RequiresSignIn = requiresSignIn };
            cache[scope] = result;
            return result;
        }
    }

    public CachedReading? Read(TripHistoryScope scope, DateTimeOffset? at = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        long capture;
        lock (gate)
        {
            capture = generation;
            if (cache.TryGetValue(scope, out var cached))
            {
                return FreshnessAdjusted(cached, at ?? now());
            }
        }

        ReadingSnapshot? restored = null;
        if (snapshotCache is not null)
        {
            lock (snapshotGate)
            {
                restored = snapshotCache.Read(scope);
            }
        }

        lock (gate)
        {
            if (cache.TryGetValue(scope, out var raced))
            {
                return FreshnessAdjusted(raced, at ?? now());
            }

            if (restored is not { } snapshot)
            {
                return null;
            }

            if (capture != generation)
            {
                // An invalidation landed during the durable read; the restored snapshot
                // predates it and must not be stored back over the stripped state.
                return null;
            }

            var cached = new CachedReading(RefreshStatus.Stale, snapshot, snapshot.FetchedAt, generation);
            cache[scope] = cached;
            return FreshnessAdjusted(cached, at ?? now());
        }
    }

    private CachedReading FreshnessAdjusted(CachedReading cached, DateTimeOffset reference)
    {
        var stale = cached.Status is RefreshStatus.Failed or RefreshStatus.Cancelled
            || (cached.Status is RefreshStatus.Fresh or RefreshStatus.Partial
                && reference - cached.FetchedAt > freshWindow);
        return stale ? cached with { Status = RefreshStatus.Stale } : cached;
    }

    public int CachedScopeCount
    {
        get { lock (gate) return cache.Count; }
    }

    private void CancelAllLocked()
    {
        foreach (var cancellation in inFlight.Values)
        {
            cancellation.Cancel();
        }

        inFlight.Clear();
    }

    private void MarkAllStaleLocked()
    {
        foreach (var (scope, cached) in cache.ToArray())
        {
            cache[scope] = cached with { Status = RefreshStatus.Stale };
        }
    }

    private static bool IsCoordinateKey(string key) =>
        key.Contains("latitude", StringComparison.OrdinalIgnoreCase)
        || key.Contains("longitude", StringComparison.OrdinalIgnoreCase);
}
