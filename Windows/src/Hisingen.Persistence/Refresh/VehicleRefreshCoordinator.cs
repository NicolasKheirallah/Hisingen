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
}

public readonly record struct CachedReading(
    RefreshStatus Status,
    ReadingSnapshot? Snapshot,
    DateTimeOffset FetchedAt,
    long Generation)
{
    public DateTimeOffset? RetryAt { get; init; }
}

/// <summary>
/// One application-level refresh authority. Results are isolated by provider, account and VIN;
/// switching accounts or vehicles, suspending the app, or changing privacy invalidates in-flight
/// work and marks cached values stale instead of letting them leak into a different scope.
/// </summary>
public sealed class VehicleRefreshCoordinator
{
    private readonly object gate = new();
    private readonly Dictionary<TripHistoryScope, CachedReading> cache = [];
    private readonly Dictionary<TripHistoryScope, CancellationTokenSource> inFlight = [];
    private readonly Func<DateTimeOffset> now;
    private readonly TimeSpan freshWindow;
    private readonly ISnapshotCache? snapshotCache;
    private string provider = string.Empty;
    private string account = string.Empty;
    private string vin = string.Empty;
    private long generation;
    private bool suspended;

    public VehicleRefreshCoordinator(
        Func<DateTimeOffset>? now = null,
        TimeSpan? freshWindow = null,
        ISnapshotCache? snapshotCache = null)
    {
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        this.freshWindow = freshWindow ?? TimeSpan.FromMinutes(15);
        this.snapshotCache = snapshotCache;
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
        lock (gate)
        {
            generation++;
            CancelAllLocked();
            foreach (var scope in cache.Keys)
            {
                snapshotCache?.Clear(scope);
            }

            if (snapshotCache is not null && provider.Length > 0 && account.Length > 0 && vin.Length > 0)
            {
                snapshotCache.Clear(new TripHistoryScope(provider, account, vin));
            }

            cache.Clear();
        }
    }

    /// <summary>Privacy changes invalidate cached coordinates without touching other scopes.</summary>
    public void InvalidatePrivacy(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        lock (gate)
        {
            if (inFlight.Remove(scope, out var cancellation))
            {
                cancellation.Cancel();
            }

            snapshotCache?.Clear(scope);
            if (!cache.TryGetValue(scope, out var cached) || cached.Snapshot is not { } snapshot)
            {
                return;
            }

            var safe = snapshot.Values.Where(pair => !IsCoordinateKey(pair.Key))
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            var missing = snapshot.Missing.Concat(snapshot.Values.Keys.Where(IsCoordinateKey)).Distinct().ToArray();
            cache[scope] = new CachedReading(RefreshStatus.Partial,
                snapshot with { Values = safe, Missing = missing }, snapshot.FetchedAt, generation);
        }
    }

    public async Task<CachedReading> RefreshAsync(
        TripHistoryScope scope,
        Func<CancellationToken, Task<ReadingSnapshot>> fetch)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(fetch);
        long capture;
        CancellationTokenSource cancellation;
        lock (gate)
        {
            capture = generation;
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
                    return RetainAfterFailure(scope, retryAt);
                }

                var status = snapshot.Missing.Count == 0 && snapshot.Acquisition == ReadingAcquisition.Normal
                    ? RefreshStatus.Fresh : RefreshStatus.Partial;
                var result = new CachedReading(status, snapshot, snapshot.FetchedAt, generation) { RetryAt = retryAt };
                cache[scope] = result;
                snapshotCache?.Write(scope, snapshot);
                return result;
            }
        }
        catch (OperationCanceledException)
        {
            lock (gate)
            {
                if (capture != generation || cancellation.IsCancellationRequested)
                {
                    return new CachedReading(RefreshStatus.Cancelled, null, now(), capture);
                }

                return RetainAfterFailure(scope);
            }
        }
        catch (Exception)
        {
            lock (gate)
            {
                if (capture != generation || cancellation.IsCancellationRequested)
                {
                    return new CachedReading(RefreshStatus.Cancelled, null, now(), capture);
                }

                return RetainAfterFailure(scope);
            }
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

    private CachedReading RetainAfterFailure(TripHistoryScope scope, DateTimeOffset? retryAt = null)
    {
        var result = cache.TryGetValue(scope, out var previous) && previous.Snapshot is not null
            ? previous with { Status = RefreshStatus.Stale, Generation = generation }
            : snapshotCache?.Read(scope) is { } restored
                ? new CachedReading(RefreshStatus.Stale, restored, restored.FetchedAt, generation)
                : new CachedReading(RefreshStatus.Failed, null, now(), generation);
        result = result with { RetryAt = retryAt };
        cache[scope] = result;
        return result;
    }

    public CachedReading? Read(TripHistoryScope scope, DateTimeOffset? at = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        lock (gate)
        {
            if (!cache.TryGetValue(scope, out var cached))
            {
                if (snapshotCache?.Read(scope) is { } restored)
                {
                    cached = new CachedReading(RefreshStatus.Stale, restored, restored.FetchedAt, generation);
                    cache[scope] = cached;
                }
                else
                {
                    return null;
                }
            }

            var reference = at ?? now();
            var stale = cached.Status is RefreshStatus.Failed or RefreshStatus.Cancelled
                || (cached.Status is RefreshStatus.Fresh or RefreshStatus.Partial
                    && reference - cached.FetchedAt > freshWindow);
            return stale ? cached with { Status = RefreshStatus.Stale } : cached;
        }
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
