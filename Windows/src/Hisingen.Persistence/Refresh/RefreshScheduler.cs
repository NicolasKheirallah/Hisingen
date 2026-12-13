namespace Hisingen.Persistence.Refresh;

/// <summary>Waits for a delay. Injected so tests can drive time without sleeping.</summary>
public delegate Task RefreshDelay(TimeSpan delay, CancellationToken cancellationToken);

/// <summary>One refresh pass. Its outcome tells the scheduler how to continue.</summary>
public delegate Task<RefreshOutcome> RefreshAttempt(CancellationToken cancellationToken);

public enum RefreshOutcomeKind
{
    Succeeded,
    Failed,
    RateLimited,
    Cancelled
}

/// <summary>
/// What a refresh pass reports back. <see cref="Delay"/> is the next cadence for
/// <see cref="RefreshOutcomeKind.Succeeded"/> and the provider's retry-after for
/// <see cref="RefreshOutcomeKind.RateLimited"/>; it is unused for the other kinds.
/// </summary>
public readonly record struct RefreshOutcome(
    RefreshOutcomeKind Kind,
    TimeSpan? Delay = null,
    bool RequiresNewSession = false)
{
    public bool AddsJitter { get; init; } = true;

    public static RefreshOutcome Succeeded(TimeSpan nextInterval, bool addsJitter = true) =>
        new(RefreshOutcomeKind.Succeeded, nextInterval) { AddsJitter = addsJitter };

    public static RefreshOutcome Failed(bool requiresNewSession = false) =>
        new(RefreshOutcomeKind.Failed, null, requiresNewSession);

    public static RefreshOutcome RateLimited(TimeSpan retryAfter) => new(RefreshOutcomeKind.RateLimited, retryAfter);

    public static RefreshOutcome Cancelled => new(RefreshOutcomeKind.Cancelled);
}

/// <summary>
/// Cadence, jitter and backoff rules for the vehicle refresh schedule. Values match the macOS
/// <c>RefreshPolicy</c>, <c>retryDelay</c> and <c>schedule(after:)</c> implementations.
/// </summary>
public static class RefreshCadence
{
    public static readonly TimeSpan ActiveInterval = TimeSpan.FromSeconds(120);
    public static readonly TimeSpan LiveInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(600);
    public static readonly TimeSpan VehicleAsleepInterval = VehicleRefreshInterval.OfflineInterval;
    public static readonly TimeSpan AvailabilityStaleAfter = TimeSpan.FromSeconds(1_800);
    public static readonly TimeSpan MaximumJitter = TimeSpan.FromSeconds(15);

    /// <summary>Regular cadence: two minutes while charging or climatising, ten minutes otherwise.</summary>
    public static TimeSpan Regular(bool isCharging, bool isClimateActive) =>
        isCharging || isClimateActive ? ActiveInterval : IdleInterval;

    /// <summary>
    /// Effective poll interval. An unavailable vehicle, or an availability frame older than
    /// <see cref="AvailabilityStaleAfter"/>, stretches an idle cadence to at least
    /// <see cref="VehicleAsleepInterval"/>. Charging and climate keep their normal active cadence.
    /// </summary>
    public static TimeSpan Interval(bool isCharging, bool isClimateActive, bool? isVehicleAvailable,
        TimeSpan? availabilityAge)
    {
        var baseInterval = Regular(isCharging, isClimateActive);
        var staleAvailability = (availabilityAge ?? TimeSpan.Zero) > AvailabilityStaleAfter
            && !isCharging && !isClimateActive;
        if (isCharging || isClimateActive || (isVehicleAvailable != false && !staleAvailability))
        {
            return baseInterval;
        }

        return baseInterval > VehicleAsleepInterval ? baseInterval : VehicleAsleepInterval;
    }

    /// <summary>
    /// The cadence for one reading. The availability frame's timestamp is a last-change
    /// time, not a liveness proof: an awake car whose availability last flipped long ago
    /// must not be stretched to the asleep cadence while its battery or charging reports
    /// are fresh. The stretch therefore applies only when the availability frame is stale
    /// AND the newest battery/charging report is stale too (or no report time exists) —
    /// the same newest-report judgement the app's freshness projection makes. Charging and
    /// climate keep their active cadence either way, via <see cref="Interval"/>.
    /// </summary>
    public static TimeSpan ForReading(ReadingSnapshot? snapshot, DateTimeOffset now)
    {
        var signals = TraySignals.From(snapshot);
        bool? available = null;
        TimeSpan? age = null;
        DateTimeOffset? newestReport = null;
        if (snapshot is { } reading)
        {
            if (reading.Values.TryGetValue(NowTelemetry.VehicleAvailable, out var value))
            {
                available = value switch { 0d => false, 1d => true, _ => null };
            }

            if (ReportTime(reading, NowTelemetry.AvailabilityReportedAt) is { } reportedAt)
            {
                age = now - reportedAt;
            }

            var batteryReport = ReportTime(reading, "reportedAtUnixSeconds");
            var chargingReport = ReportTime(reading, NowTelemetry.ChargingReportedAt);
            newestReport = batteryReport is { } battery && chargingReport is { } charging
                ? (battery >= charging ? battery : charging)
                : batteryReport ?? chargingReport;
        }

        // A fresh battery or charging report proves the car is awake and reporting, so the
        // old availability frame alone no longer stretches the idle cadence. With no fresh
        // report the age passes through unchanged and the stretch behaves as before.
        var effectiveAge = age is { } frameAge && frameAge > AvailabilityStaleAfter
            && newestReport is { } latest && now - latest <= AvailabilityStaleAfter
            ? null
            : age;

        return Interval(signals.IsCharging, signals.ClimateActive, available, effectiveAge);
    }

    private static DateTimeOffset? ReportTime(ReadingSnapshot reading, string key) =>
        reading.Values.TryGetValue(key, out var timestamp)
        && timestamp is >= 1 and <= 253402300799 && double.IsFinite(timestamp.Value)
            ? DateTimeOffset.FromUnixTimeSeconds((long)timestamp.Value)
            : null;

    /// <summary>
    /// Uniform jitter in [0, min(15 s, max(1 s, 10% of the interval))], scaled by
    /// <paramref name="unit"/> in [0, 1].
    /// </summary>
    public static TimeSpan Jitter(TimeSpan interval, double unit)
    {
        var maxSeconds = Math.Min(MaximumJitter.TotalSeconds, Math.Max(1, interval.TotalSeconds * 0.1));
        var bounded = double.IsFinite(unit) ? Math.Clamp(unit, 0, 1) : 0;
        return TimeSpan.FromSeconds(maxSeconds * bounded);
    }

    /// <summary>
    /// Backoff after a failure. A provider retry-after is clamped to 30 s to 1 hour. Otherwise the
    /// delay doubles from 30 s and caps at 15 minutes. Re-establishing a session backs off harder:
    /// at least 60 s, doubled, capped at 30 minutes.
    /// </summary>
    public static TimeSpan RetryDelay(int failureCount, TimeSpan? retryAfter, bool requiresNewSession = false)
    {
        if (retryAfter is { } requested)
        {
            return TimeSpan.FromSeconds(Math.Clamp(requested.TotalSeconds, 30, 3_600));
        }

        var exponent = Math.Clamp(failureCount - 1, 0, 5);
        var baseSeconds = Math.Min(30 * Math.Pow(2, exponent), 900);
        if (!requiresNewSession)
        {
            return TimeSpan.FromSeconds(baseSeconds);
        }

        return TimeSpan.FromSeconds(Math.Min(Math.Max(baseSeconds, 60) * 2, 1_800));
    }
}

/// <summary>
/// Owns the cadence of vehicle refreshes: timer ticks, single-flight attempts, failure backoff,
/// rate-limit windows, and pausing across sleep and network loss. It knows nothing about
/// providers or sessions; the attempt delegate does that work and reports an outcome.
/// Platform signals (suspend, resume, network) are forwarded in by the App layer.
/// </summary>
/// <remarks>
/// Rules, in order of precedence:
/// <list type="bullet">
/// <item>While asleep or offline nothing is armed and no attempt starts.</item>
/// <item>At most one attempt runs at a time. A tick or request during an attempt is coalesced.</item>
/// <item>Suspend and network loss cancel the attempt; its outcome is then discarded.</item>
/// <item>Resume and network return refresh immediately, unless a rate-limit window is open,
/// in which case the refresh waits for the window to end.</item>
/// </list>
/// Attempt delegates run off the calling thread, never while the scheduler lock is held.
/// </remarks>
public sealed class RefreshScheduler : IDisposable
{
    private static readonly TimeSpan MaximumRateLimitWindow = TimeSpan.FromHours(1);

    private readonly object gate = new();
    private readonly Func<DateTimeOffset> now;
    private readonly RefreshAttempt attempt;
    private readonly RefreshDelay delay;
    private readonly Func<double> jitterUnit;
    private readonly Action<Exception>? report;
    private CancellationTokenSource? timer;
    private CancellationTokenSource? attemptCancellation;
    private Task? currentAttempt;
    private DateTimeOffset? nextRefresh;
    private DateTimeOffset? rateLimitedUntil;
    private int failureCount;
    private bool sleeping;
    private bool networkAvailable;
    private bool pendingRefresh;
    private bool disposed;

    public RefreshScheduler(
        Func<DateTimeOffset> now,
        RefreshAttempt attempt,
        RefreshDelay? delay = null,
        Func<double>? jitterUnit = null,
        bool networkAvailable = true,
        Action<Exception>? report = null)
    {
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(attempt);
        this.now = now;
        this.attempt = attempt;
        this.delay = delay ?? new RefreshDelay((wait, token) => Task.Delay(wait, token));
        this.jitterUnit = jitterUnit ?? new Func<double>(() => Random.Shared.NextDouble());
        this.networkAvailable = networkAvailable;
        this.report = report;
    }

    /// <summary>When the next timer tick is due, or null when nothing is armed.</summary>
    public DateTimeOffset? NextRefresh
    {
        get { lock (gate) return nextRefresh; }
    }

    /// <summary>The attempt in flight, or null when idle.</summary>
    public Task? CurrentAttempt
    {
        get { lock (gate) return currentAttempt; }
    }

    public bool IsSleeping
    {
        get { lock (gate) return sleeping; }
    }

    public bool IsNetworkAvailable
    {
        get { lock (gate) return networkAvailable; }
    }

    /// <summary>Consecutive failed or rate-limited attempts. Reset by a success.</summary>
    public int FailureCount
    {
        get { lock (gate) return failureCount; }
    }

    /// <summary>Arms a tick after <paramref name="interval"/>, plus jitter when requested.</summary>
    public void ScheduleAfter(TimeSpan interval, bool addsJitter = true)
    {
        lock (gate)
        {
            ScheduleAfterLocked(interval, addsJitter);
        }
    }

    /// <summary>
    /// Starts an attempt now, or refreshes as soon as the rate-limit window allows. Coalesces with
    /// an attempt already in flight. Does nothing while asleep or offline.
    /// </summary>
    public void RequestRefresh()
    {
        lock (gate)
        {
            RequestRefreshLocked();
        }
    }

    /// <summary>Wake: clears the sleep state and refreshes unless still offline or rate-limited.</summary>
    public void Resume()
    {
        var scheduleRateLimit = false;
        var refresh = false;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            if (!sleeping)
            {
                if (networkAvailable && currentAttempt is null && rateLimitedUntil is { } expired
                    && expired <= now())
                {
                    rateLimitedUntil = null;
                    refresh = true;
                }
                else
                {
                    return;
                }
            }
            else
            {
                sleeping = false;
            }

            refresh = RefreshLifecyclePolicy.Decide(
                LifecycleEvent.Resume, false, networkAvailable,
                attemptCancellation is not null, RateLimited()).RequestRefresh;
            scheduleRateLimit = !refresh && RateLimited();
            if (scheduleRateLimit)
            {
                ArmRateLimitLocked(rateLimitedUntil!.Value - now());
            }
        }

        if (refresh && !scheduleRateLimit)
        {
            RequestRefresh();
        }
    }

    /// <summary>Sleep: cancels the timer and any attempt in flight. Its outcome is discarded.</summary>
    public void Suspend()
    {
        lock (gate)
        {
            if (disposed || sleeping)
            {
                return;
            }

            var decision = RefreshLifecyclePolicy.Decide(
                LifecycleEvent.Suspend, true, networkAvailable,
                attemptCancellation is not null, RateLimited());
            sleeping = true;
            if (decision.ClearTimer)
            {
                CancelTimerLocked();
                nextRefresh = null;
            }

            if (decision.CancelAttempt)
            {
                // Cancel under the gate so it cannot race the owning RunAttemptAsync
                // disposing the source when the attempt finishes.
                attemptCancellation?.Cancel();
            }
        }
    }

    // A wall clock stepped backwards must not stretch the window beyond the longest wait
    // RetryDelay can produce.
    private bool RateLimited()
    {
        if (rateLimitedUntil is not { } limit)
        {
            return false;
        }

        var ceiling = now() + MaximumRateLimitWindow;
        if (limit > ceiling)
        {
            rateLimitedUntil = limit = ceiling;
        }

        return limit > now();
    }

    /// <summary>
    /// Network path change. Losing the network cancels work. Regaining it refreshes, unless the
    /// machine is asleep (resume will refresh) or a rate-limit window is open.
    /// </summary>
    public void SetNetworkAvailable(bool available)
    {
        bool refresh;
        lock (gate)
        {
            if (disposed || networkAvailable == available)
            {
                return;
            }

            var decision = RefreshLifecyclePolicy.Decide(
                available ? LifecycleEvent.NetworkRestored : LifecycleEvent.NetworkLost,
                sleeping, available, attemptCancellation is not null, RateLimited());
            networkAvailable = available;
            if (decision.ClearTimer)
            {
                CancelTimerLocked();
                nextRefresh = null;
            }

            if (decision.CancelAttempt)
            {
                // Cancel under the gate so it cannot race the owning RunAttemptAsync
                // disposing the source when the attempt finishes.
                attemptCancellation?.Cancel();
            }

            refresh = decision.RequestRefresh;
            if (available && !refresh && RateLimited())
            {
                ArmRateLimitLocked(rateLimitedUntil!.Value - now());
            }
        }

        if (refresh)
        {
            RequestRefresh();
        }
    }

    /// <summary>Records a failed attempt outside the attempt delegate, applying the backoff.</summary>
    public void RecordFailure(bool requiresNewSession = false)
    {
        lock (gate)
        {
            failureCount++;
            ScheduleAfterLocked(RefreshCadence.RetryDelay(failureCount, null, requiresNewSession), addsJitter: true);
        }
    }

    /// <summary>Cancels all work and timers. Later calls do nothing.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            CancelTimerLocked();
            nextRefresh = null;
            // Cancel under the gate so it cannot race the owning RunAttemptAsync
            // disposing the source when the cancelled attempt finishes.
            attemptCancellation?.Cancel();
        }
    }

    private void ScheduleAfterLocked(TimeSpan interval, bool addsJitter)
    {
        CancelTimerLocked();
        if (disposed || sleeping || !networkAvailable)
        {
            nextRefresh = null;
            return;
        }

        // A zero or negative cadence would re-fire FireAsync immediately; paired with an
        // instantly succeeding attempt that is an unbounded busy loop. Every production
        // cadence is positive (confirmation polls are 2-3 s, retry backoff starts at 30 s),
        // so floor the armed interval at one second instead of trusting the caller.
        if (interval < TimeSpan.FromSeconds(1))
        {
            interval = TimeSpan.FromSeconds(1);
        }

        var jitter = addsJitter ? RefreshCadence.Jitter(interval, jitterUnit()) : TimeSpan.Zero;
        var requested = now() + interval + jitter;
        var deadline = RateLimited() && rateLimitedUntil is { } limit && limit > requested ? limit : requested;
        nextRefresh = deadline;
        ArmLocked(deadline - now());
    }

    private void RequestRefreshLocked()
    {
        if (disposed)
        {
            return;
        }

        if (sleeping || !networkAvailable)
        {
            CancelTimerLocked();
            nextRefresh = null;
            return;
        }

        if (currentAttempt is not null)
        {
            // A cancelled attempt may still be finishing. Remember the request so it runs after.
            if (attemptCancellation?.IsCancellationRequested == true)
            {
                pendingRefresh = true;
            }

            return;
        }

        if (RateLimited() && rateLimitedUntil is { } limit)
        {
            ScheduleAfterLocked(limit - now(), addsJitter: false);
            return;
        }

        StartAttemptLocked();
    }

    private void StartAttemptLocked()
    {
        CancelTimerLocked();
        nextRefresh = null;
        var cancellation = new CancellationTokenSource();
        attemptCancellation = cancellation;
        currentAttempt = RunAttemptAsync(cancellation);
    }

    private async Task RunAttemptAsync(CancellationTokenSource cancellation)
    {
        // Yield first so the caller finishes assigning currentAttempt under the lock, and the
        // attempt delegate never runs while the lock is held.
        await Task.Yield();

        RefreshOutcome outcome;
        try
        {
            outcome = await attempt(cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Only our own cancellation is a cancelled attempt. A stray cancellation is a failure,
            // so the schedule keeps its backoff instead of stalling.
            outcome = cancellation.IsCancellationRequested ? RefreshOutcome.Cancelled : RefreshOutcome.Failed();
        }
        catch (Exception exception)
        {
            try
            {
                report?.Invoke(exception);
            }
            catch (Exception)
            {
            }

            outcome = RefreshOutcome.Failed();
        }

        lock (gate)
        {
            try
            {
                currentAttempt = null;
                if (ReferenceEquals(attemptCancellation, cancellation))
                {
                    attemptCancellation = null;
                }

                if (disposed)
                {
                    return;
                }

                if (cancellation.IsCancellationRequested)
                {
                    if (pendingRefresh)
                    {
                        pendingRefresh = false;
                        RequestRefreshLocked();
                    }

                    return;
                }

                ApplyOutcomeLocked(outcome);
            }
            finally
            {
                // This method owns the attempt source from StartAttemptLocked. The
                // attempt has completed and its outcome is applied, every Cancel()
                // is issued under this gate, and the field no longer points here,
                // so disposing still under the gate races no remaining observer.
                cancellation.Dispose();
            }
        }
    }

    private void ApplyOutcomeLocked(RefreshOutcome outcome)
    {
        switch (outcome.Kind)
        {
            case RefreshOutcomeKind.Succeeded:
                failureCount = 0;
                rateLimitedUntil = null;
                ScheduleAfterLocked(outcome.Delay ?? RefreshCadence.IdleInterval, outcome.AddsJitter);
                break;

            case RefreshOutcomeKind.Failed:
                failureCount++;
                ScheduleAfterLocked(
                    RefreshCadence.RetryDelay(failureCount, null, outcome.RequiresNewSession), addsJitter: true);
                break;

            case RefreshOutcomeKind.RateLimited:
                failureCount++;
                var wait = RefreshCadence.RetryDelay(failureCount, outcome.Delay);
                rateLimitedUntil = now() + wait;
                ScheduleAfterLocked(wait, addsJitter: true);
                break;

            case RefreshOutcomeKind.Cancelled:
                // A delegate cancellation without the scheduler's token means a provider-level
                // failure, not a lifecycle transition. Keep polling with bounded backoff.
                failureCount++;
                ScheduleAfterLocked(
                    RefreshCadence.RetryDelay(failureCount, null), addsJitter: true);
                break;
        }
    }

    private void ArmLocked(TimeSpan wait)
    {
        var source = new CancellationTokenSource();
        timer = source;
        _ = FireAsync(wait < TimeSpan.Zero ? TimeSpan.Zero : wait, source);
    }

    private void ArmRateLimitLocked(TimeSpan wait)
    {
        CancelTimerLocked();
        if (!disposed && !sleeping && networkAvailable)
        {
            ArmLocked(wait);
        }
    }

    private void CancelTimerLocked()
    {
        timer?.Cancel();
        timer = null;
    }

    private async Task FireAsync(TimeSpan wait, CancellationTokenSource source)
    {
        try
        {
            try
            {
                await delay(wait, source.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            lock (gate)
            {
                if (disposed || source.IsCancellationRequested)
                {
                    return;
                }

                timer = null;
                nextRefresh = null;
                RequestRefreshLocked();
            }
        }
        catch (Exception exception)
        {
            // This task is discarded by ArmLocked, so a fault here would otherwise go unobserved.
            try
            {
                report?.Invoke(exception);
            }
            catch (Exception reportFailure)
            {
                System.Diagnostics.Debug.WriteLine(
                    "RefreshScheduler: timer fault report failed (" + reportFailure.GetType().Name + ")");
            }
        }
        finally
        {
            // FireAsync owns the timer source from ArmLocked. Disposing under the
            // gate serializes with CancelTimerLocked, the only other caller of
            // source.Cancel(), and runs after the last IsCancellationRequested read.
            lock (gate)
            {
                if (ReferenceEquals(timer, source))
                {
                    timer = null;
                }

                source.Dispose();
            }
        }
    }
}
