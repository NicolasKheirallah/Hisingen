using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Deterministic coverage of the refresh cadence policy and the scheduler. The clock, the delay and
/// the attempt are all fakes; jitter is pinned unless a test sets it.
/// </summary>
[TestClass]
public sealed class RefreshSchedulerTests
{
    private static readonly TimeSpan TenMinutes = TimeSpan.FromSeconds(600);

    [TestMethod]
    public void CadenceFollowsChargingClimateAndAvailability()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(600), RefreshCadence.Interval(false, false, true, null));
        Assert.AreEqual(TimeSpan.FromSeconds(120), RefreshCadence.Interval(true, false, true, null));
        Assert.AreEqual(TimeSpan.FromSeconds(120), RefreshCadence.Interval(false, true, true, null));
        Assert.AreEqual(TimeSpan.FromSeconds(1_800), RefreshCadence.Interval(false, false, false, null));
        Assert.AreEqual(TimeSpan.FromSeconds(120), RefreshCadence.Interval(true, false, false, null));
        Assert.AreEqual(TimeSpan.FromSeconds(600), RefreshCadence.Interval(false, false, null, null));
    }

    [TestMethod]
    public void StaleAvailabilityCountsAsAsleepOnlyWhenNotChargingOrClimatising()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(1_800),
            RefreshCadence.Interval(false, false, true, TimeSpan.FromSeconds(1_801)));
        Assert.AreEqual(TimeSpan.FromSeconds(600),
            RefreshCadence.Interval(false, false, true, TimeSpan.FromSeconds(1_800)));
        Assert.AreEqual(TimeSpan.FromSeconds(120),
            RefreshCadence.Interval(true, false, true, TimeSpan.FromSeconds(7_200)));
        Assert.AreEqual(TimeSpan.FromSeconds(120),
            RefreshCadence.Interval(false, true, true, TimeSpan.FromSeconds(7_200)));
    }

    // The availability frame timestamp is a last-change time: a fresh battery report proves
    // the car is awake even when that frame is old, so the idle cadence is not stretched.
    [TestMethod]
    public void FreshBatteryReportKeepsIdleCadenceWhenAvailabilityFrameIsOld()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var reading = ReadingWithReports(
            availabilityAt: now.AddSeconds(-2_400),
            batteryAt: now.AddSeconds(-60),
            chargingAt: null);

        Assert.AreEqual(
            RefreshCadence.IdleInterval,
            RefreshCadence.ForReading(reading, now));
    }

    [TestMethod]
    public void FreshChargingReportKeepsIdleCadenceWhenAvailabilityFrameIsOld()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var reading = ReadingWithReports(
            availabilityAt: now.AddSeconds(-2_400),
            batteryAt: now.AddSeconds(-3_600),
            chargingAt: now.AddSeconds(-120));

        Assert.AreEqual(
            RefreshCadence.IdleInterval,
            RefreshCadence.ForReading(reading, now));
    }

    [TestMethod]
    public void OldBatteryAndChargingReportsStretchToTheAsleepCadence()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var reading = ReadingWithReports(
            availabilityAt: now.AddSeconds(-2_400),
            batteryAt: now.AddSeconds(-3_600),
            chargingAt: now.AddSeconds(-2_700));

        Assert.AreEqual(
            RefreshCadence.VehicleAsleepInterval,
            RefreshCadence.ForReading(reading, now));
    }

    [TestMethod]
    public void MissingBatteryAndChargingReportsStretchExactlyAsBefore()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var reading = ReadingWithReports(
            availabilityAt: now.AddSeconds(-2_400),
            batteryAt: null,
            chargingAt: null);

        Assert.AreEqual(
            RefreshCadence.VehicleAsleepInterval,
            RefreshCadence.ForReading(reading, now));
    }

    private static ReadingSnapshot ReadingWithReports(
        DateTimeOffset? availabilityAt, DateTimeOffset? batteryAt, DateTimeOffset? chargingAt)
    {
        var values = new Dictionary<string, double?>
        {
            [NowTelemetry.VehicleAvailable] = 1d
        };
        if (availabilityAt is { } available)
        {
            values[NowTelemetry.AvailabilityReportedAt] = available.ToUnixTimeSeconds();
        }

        if (batteryAt is { } battery)
        {
            values["reportedAtUnixSeconds"] = battery.ToUnixTimeSeconds();
        }

        if (chargingAt is { } charging)
        {
            values[NowTelemetry.ChargingReportedAt] = charging.ToUnixTimeSeconds();
        }

        return new ReadingSnapshot(DateTimeOffset.UtcNow, values, []);
    }

    [TestMethod]
    public void JitterIsCappedByIntervalAndScaledByUnit()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(15), RefreshCadence.Jitter(TenMinutes, 1.0));
        Assert.AreEqual(TimeSpan.Zero, RefreshCadence.Jitter(TenMinutes, 0.0));
        Assert.AreEqual(TimeSpan.FromSeconds(0.5), RefreshCadence.Jitter(TimeSpan.FromSeconds(5), 0.5));
        Assert.AreEqual(TimeSpan.FromSeconds(7.5), RefreshCadence.Jitter(TenMinutes, 0.5));
    }

    [TestMethod]
    public void RetryDelayDoublesFromThirtySecondsAndCapsAtFifteenMinutes()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(30), RefreshCadence.RetryDelay(1, null));
        Assert.AreEqual(TimeSpan.FromSeconds(60), RefreshCadence.RetryDelay(2, null));
        Assert.AreEqual(TimeSpan.FromSeconds(480), RefreshCadence.RetryDelay(5, null));
        Assert.AreEqual(TimeSpan.FromSeconds(900), RefreshCadence.RetryDelay(6, null));
        Assert.AreEqual(TimeSpan.FromSeconds(900), RefreshCadence.RetryDelay(40, null));
    }

    [TestMethod]
    public void RetryAfterIsClampedAndNewSessionBacksOffHarder()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(30), RefreshCadence.RetryDelay(1, TimeSpan.FromSeconds(5)));
        Assert.AreEqual(TimeSpan.FromSeconds(3_600), RefreshCadence.RetryDelay(1, TimeSpan.FromHours(2)));
        Assert.AreEqual(TimeSpan.FromSeconds(120), RefreshCadence.RetryDelay(1, null, requiresNewSession: true));
        Assert.AreEqual(TimeSpan.FromSeconds(1_800), RefreshCadence.RetryDelay(6, null, requiresNewSession: true));
    }

    [TestMethod]
    public void ScheduleAfterArmsTheRequestedIntervalWithoutJitter()
    {
        var harness = new Harness();
        using var scheduler = harness.Create();

        scheduler.ScheduleAfter(TenMinutes, addsJitter: false);

        Assert.AreEqual(TimeSpan.FromSeconds(600), harness.Delay.ActiveWait);
        Assert.AreEqual(harness.Clock.Now + TenMinutes, scheduler.NextRefresh);
    }

    [TestMethod]
    public void ScheduleAfterAddsJitterWhenRequested()
    {
        var harness = new Harness { Jitter = 1.0 };
        using var scheduler = harness.Create();

        scheduler.ScheduleAfter(TenMinutes);

        Assert.AreEqual(TimeSpan.FromSeconds(615), harness.Delay.ActiveWait);
        Assert.AreEqual(harness.Clock.Now + TimeSpan.FromSeconds(615), scheduler.NextRefresh);
    }

    [TestMethod]
    public async Task RequestRefreshIsSingleFlightAndSuccessReArmsFromTheOutcome()
    {
        var harness = new Harness();
        using var scheduler = harness.Create();

        scheduler.RequestRefresh();
        await WaitUntilAsync(() => harness.Attempt.Calls == 1);
        scheduler.RequestRefresh();
        Assert.AreEqual(1, harness.Attempt.Calls);

        harness.Attempt.Complete(0, RefreshOutcome.Succeeded(TimeSpan.FromSeconds(120)));
        await WaitUntilAsync(() => scheduler.NextRefresh is not null);

        Assert.AreEqual(TimeSpan.FromSeconds(120), harness.Delay.ActiveWait);
        Assert.AreEqual(0, scheduler.FailureCount);
        Assert.IsNull(scheduler.CurrentAttempt);
    }

    [TestMethod]
    public async Task ACommandConfirmationSuccessRearmsWithoutJitter()
    {
        var harness = new Harness { Jitter = 1.0 };
        using var scheduler = harness.Create();
        scheduler.RequestRefresh();
        await WaitUntilAsync(() => harness.Attempt.Calls == 1);

        harness.Attempt.Complete(
            0, RefreshOutcome.Succeeded(TimeSpan.FromSeconds(3), addsJitter: false));
        await WaitUntilAsync(() => scheduler.NextRefresh is not null);

        Assert.AreEqual(TimeSpan.FromSeconds(3), harness.Delay.ActiveWait);
        Assert.AreEqual(harness.Clock.Now + TimeSpan.FromSeconds(3), scheduler.NextRefresh);
    }

    [TestMethod]
    public async Task TimerTickDuringAnAttemptIsCoalesced()
    {
        var harness = new Harness();
        using var scheduler = harness.Create();
        scheduler.RequestRefresh();
        await WaitUntilAsync(() => harness.Attempt.Calls == 1);
        scheduler.ScheduleAfter(TimeSpan.FromSeconds(60), addsJitter: false);

        harness.Delay.Fire();
        await WaitUntilAsync(() => !harness.Delay.HasActive);

        Assert.AreEqual(1, harness.Attempt.Calls);
    }

    [TestMethod]
    public async Task SuspendCancelsTheAttemptAndResumeRefreshesAfterItFinishes()
    {
        var harness = new Harness();
        using var scheduler = harness.Create();
        scheduler.RequestRefresh();
        await WaitUntilAsync(() => harness.Attempt.Calls == 1);

        scheduler.Suspend();

        Assert.IsTrue(harness.Attempt.LastToken.IsCancellationRequested);
        Assert.IsTrue(scheduler.IsSleeping);
        Assert.IsNull(scheduler.NextRefresh);
        Assert.IsFalse(harness.Delay.HasActive);

        scheduler.Resume();

        await WaitUntilAsync(() => harness.Attempt.Calls == 2);
        Assert.IsFalse(scheduler.IsSleeping);
    }

    [TestMethod]
    public async Task SuspendDuringRateLimitClearsTheDeferredRefresh()
    {
        var harness = new Harness();
        using var scheduler = harness.Create();
        scheduler.RequestRefresh();
        await WaitUntilAsync(() => harness.Attempt.Calls == 1);

        harness.Attempt.Complete(0, RefreshOutcome.RateLimited(TenMinutes));
        await WaitUntilAsync(() => scheduler.NextRefresh is not null);
        Assert.AreEqual(harness.Clock.Now + TenMinutes, scheduler.NextRefresh);
        Assert.AreEqual(TenMinutes, harness.Delay.ActiveWait);

        scheduler.Suspend();

        Assert.IsTrue(scheduler.IsSleeping);
        Assert.IsNull(scheduler.NextRefresh);
        Assert.IsFalse(harness.Delay.HasActive);

        harness.Clock.Now += TenMinutes;
        scheduler.Resume();
        await WaitUntilAsync(() => harness.Attempt.Calls == 2);
    }

    [TestMethod]
    public void SleepingSchedulerNeitherArmsNorStartsAttempts()
    {
        var harness = new Harness();
        using var scheduler = harness.Create();
        scheduler.Suspend();

        scheduler.ScheduleAfter(TenMinutes, addsJitter: false);
        scheduler.RequestRefresh();

        Assert.IsNull(scheduler.NextRefresh);
        Assert.IsFalse(harness.Delay.HasActive);
        Assert.AreEqual(0, harness.Attempt.Calls);
    }

    [TestMethod]
    public async Task NetworkLossCancelsAndNetworkReturnRefreshes()
    {
        var harness = new Harness();
        using var scheduler = harness.Create();
        scheduler.RequestRefresh();
        await WaitUntilAsync(() => harness.Attempt.Calls == 1);

        scheduler.SetNetworkAvailable(false);

        Assert.IsTrue(harness.Attempt.LastToken.IsCancellationRequested);
        Assert.IsFalse(scheduler.IsNetworkAvailable);
        Assert.IsNull(scheduler.NextRefresh);

        scheduler.SetNetworkAvailable(true);

        await WaitUntilAsync(() => harness.Attempt.Calls == 2);
    }

    [TestMethod]
    public async Task NetworkReturnWhileAsleepWaitsForResume()
    {
        var harness = new Harness();
        using var scheduler = harness.Create(networkAvailable: false);
        scheduler.Suspend();

        scheduler.SetNetworkAvailable(true);
        Assert.AreEqual(0, harness.Attempt.Calls);

        scheduler.Resume();
        await WaitUntilAsync(() => harness.Attempt.Calls == 1);
    }

    [TestMethod]
    public async Task NetworkLossWhileAnAttemptIgnoresCancellationDiscardsItsOutcome()
    {
        var clock = new FakeClock();
        var delay = new FakeDelay();
        var calls = new List<TaskCompletionSource<RefreshOutcome>>();
        using var scheduler = new RefreshScheduler(
            () => clock.Now,
            _ =>
            {
                var completion = new TaskCompletionSource<RefreshOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (calls) calls.Add(completion);
                return completion.Task;
            },
            delay.Wait,
            () => 0.0);

        scheduler.ScheduleAfter(TenMinutes, addsJitter: false);
        scheduler.RequestRefresh();
        await WaitUntilAsync(() => CallCountIs(calls, 1));

        scheduler.SetNetworkAvailable(false);

        Assert.IsNull(scheduler.NextRefresh);
        Assert.IsFalse(delay.HasActive);

        lock (calls) calls[0].TrySetResult(RefreshOutcome.Succeeded(TimeSpan.FromSeconds(30)));
        await WaitUntilAsync(() => scheduler.CurrentAttempt is null);

        Assert.IsNull(scheduler.NextRefresh);
        Assert.AreEqual(0, scheduler.FailureCount);
        Assert.IsFalse(delay.HasActive);
    }

    [TestMethod]
    public async Task ResumeWhileOfflineWaitsForNetworkReturn()
    {
        var harness = new Harness();
        using var scheduler = harness.Create(networkAvailable: false);
        scheduler.Suspend();
        scheduler.Resume();

        Assert.IsFalse(scheduler.IsSleeping);
        Assert.IsFalse(scheduler.IsNetworkAvailable);
        Assert.AreEqual(0, harness.Attempt.Calls);
        Assert.IsNull(scheduler.NextRefresh);
        Assert.IsFalse(harness.Delay.HasActive);

        scheduler.SetNetworkAvailable(true);
        await WaitUntilAsync(() => harness.Attempt.Calls == 1);
    }

    [TestMethod]
    public async Task FlappingNetworkCoalescesIntoOneRefreshAfterTheLastRestore()
    {
        var clock = new FakeClock();
        var delay = new FakeDelay();
        var calls = new List<TaskCompletionSource<RefreshOutcome>>();
        using var scheduler = new RefreshScheduler(
            () => clock.Now,
            _ =>
            {
                var completion = new TaskCompletionSource<RefreshOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (calls) calls.Add(completion);
                return completion.Task;
            },
            delay.Wait,
            () => 0.0);

        scheduler.RequestRefresh();
        await WaitUntilAsync(() => CallCountIs(calls, 1));

        scheduler.SetNetworkAvailable(false);
        scheduler.SetNetworkAvailable(true);
        scheduler.SetNetworkAvailable(false);
        scheduler.SetNetworkAvailable(true);

        Assert.IsTrue(scheduler.IsNetworkAvailable);
        Assert.IsNull(scheduler.NextRefresh);
        Assert.IsFalse(delay.HasActive);
        Assert.IsTrue(CallCountIs(calls, 1), "A flap must not start an attempt while one is in flight.");

        lock (calls) calls[0].TrySetResult(RefreshOutcome.Succeeded(TimeSpan.FromSeconds(30)));
        await WaitUntilAsync(() => CallCountIs(calls, 2));

        Assert.IsTrue(scheduler.IsNetworkAvailable);
        Assert.IsNull(scheduler.NextRefresh);
        Assert.IsFalse(delay.HasActive);
    }

    [TestMethod]
    public async Task FailureBacksOffAndRateLimitDefersRefreshUntilItEnds()
    {
        var harness = new Harness();
        using var scheduler = harness.Create();
        scheduler.RequestRefresh();
        await WaitUntilAsync(() => harness.Attempt.Calls == 1);

        harness.Attempt.Complete(0, RefreshOutcome.Failed());
        await WaitUntilAsync(() => scheduler.FailureCount == 1 && scheduler.NextRefresh is not null);
        Assert.AreEqual(TimeSpan.FromSeconds(30), harness.Delay.ActiveWait);

        harness.Clock.Now += TimeSpan.FromSeconds(30);
        harness.Delay.Fire();
        await WaitUntilAsync(() => harness.Attempt.Calls == 2);
        harness.Attempt.Complete(1, RefreshOutcome.RateLimited(TenMinutes));
        await WaitUntilAsync(() => scheduler.FailureCount == 2 && scheduler.NextRefresh is not null);

        Assert.AreEqual(harness.Clock.Now + TenMinutes, scheduler.NextRefresh);

        scheduler.RequestRefresh();
        Assert.AreEqual(2, harness.Attempt.Calls);
        Assert.IsNull(scheduler.CurrentAttempt);

        harness.Clock.Now += TenMinutes;
        harness.Delay.Fire();
        await WaitUntilAsync(() => harness.Attempt.Calls == 3);
    }

    [TestMethod]
    public async Task ResumeDuringRateLimitWaitsForTheWindowToExpire()
    {
        var harness = new Harness();
        using var scheduler = harness.Create();
        scheduler.RequestRefresh();
        await WaitUntilAsync(() => harness.Attempt.Calls == 1);
        harness.Attempt.Complete(0, RefreshOutcome.RateLimited(TenMinutes));
        await WaitUntilAsync(() => scheduler.NextRefresh is not null);

        scheduler.Suspend();
        scheduler.Resume();

        Assert.AreEqual(1, harness.Attempt.Calls);
        Assert.IsNull(scheduler.CurrentAttempt);
        Assert.IsNull(scheduler.NextRefresh);

        harness.Clock.Now += TenMinutes;
        scheduler.Resume();
        await WaitUntilAsync(() => harness.Attempt.Calls == 2);
    }

    [TestMethod]
    public async Task RateLimitAfterResumeDefersTheNextRefresh()
    {
        var harness = new Harness();
        using var scheduler = harness.Create();
        scheduler.Suspend();
        scheduler.Resume();
        await WaitUntilAsync(() => harness.Attempt.Calls == 1);

        harness.Attempt.Complete(0, RefreshOutcome.RateLimited(TenMinutes));
        await WaitUntilAsync(() => scheduler.NextRefresh is not null);
        Assert.AreEqual(harness.Clock.Now + TenMinutes, scheduler.NextRefresh);

        scheduler.RequestRefresh();
        Assert.AreEqual(1, harness.Attempt.Calls);

        harness.Clock.Now += TenMinutes;
        harness.Delay.Fire();
        await WaitUntilAsync(() => harness.Attempt.Calls == 2);
    }

    [TestMethod]
    public async Task ThrowingAttemptCountsAsFailure()
    {
        var clock = new FakeClock();
        var delay = new FakeDelay();
        using var scheduler = new RefreshScheduler(
            () => clock.Now,
            _ => throw new InvalidOperationException("provider unavailable"),
            delay.Wait,
            () => 0.0);

        scheduler.RequestRefresh();
        await WaitUntilAsync(() => scheduler.FailureCount == 1 && scheduler.NextRefresh is not null);

        Assert.AreEqual(TimeSpan.FromSeconds(30), delay.ActiveWait);
    }

    [TestMethod]
    public async Task DisposeCancelsWorkAndIgnoresLaterCalls()
    {
        var harness = new Harness();
        var scheduler = harness.Create();
        scheduler.ScheduleAfter(TenMinutes, addsJitter: false);
        scheduler.RequestRefresh();
        await WaitUntilAsync(() => harness.Attempt.Calls == 1);

        scheduler.Dispose();
        scheduler.Dispose();
        scheduler.RequestRefresh();
        scheduler.Resume();

        Assert.IsTrue(harness.Attempt.LastToken.IsCancellationRequested);
        Assert.IsFalse(harness.Delay.HasActive);
        Assert.IsNull(scheduler.NextRefresh);
        Assert.AreEqual(1, harness.Attempt.Calls);
    }

    [TestMethod]
    public async Task CompletedAttemptSourceIsDisposedOnceItsOutcomeIsApplied()
    {
        var harness = new Harness();
        using var scheduler = harness.Create();
        scheduler.RequestRefresh();
        await WaitUntilAsync(() => harness.Attempt.Calls == 1);
        var token = harness.Attempt.LastToken;

        harness.Attempt.Complete(0, RefreshOutcome.Succeeded(TimeSpan.FromSeconds(120)));
        await WaitUntilAsync(() => scheduler.NextRefresh is not null && IsDisposed(token));

        // Reading the flag after disposal must stay safe (no ObjectDisposedException).
        Assert.IsFalse(token.IsCancellationRequested);
        Assert.AreEqual(1, harness.Attempt.Calls);
    }

    [TestMethod]
    public async Task ReplacedTimerSourceIsDisposedOnceItsFireCompletes()
    {
        var clock = new FakeClock();
        var tokens = new List<CancellationToken>();
        var delayGate = new object();
        using var scheduler = new RefreshScheduler(
            () => clock.Now,
            _ => Task.FromResult(RefreshOutcome.Succeeded(TimeSpan.FromSeconds(60))),
            (wait, token) =>
            {
                lock (delayGate)
                {
                    tokens.Add(token);
                }

                var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _ = token.Register(() => source.TrySetCanceled(token));
                return source.Task;
            },
            () => 0.0);

        scheduler.ScheduleAfter(TenMinutes, addsJitter: false);
        CancellationToken first;
        lock (delayGate)
        {
            first = tokens[0];
        }

        scheduler.ScheduleAfter(TenMinutes, addsJitter: false);
        await WaitUntilAsync(() => IsDisposed(first));

        Assert.IsTrue(first.IsCancellationRequested);
    }

    [TestMethod]
    public async Task RepeatedSchedulingAndAttemptsDisposeWithoutEscapingObjectDisposed()
    {
        var harness = new Harness();
        using var scheduler = harness.Create();

        for (var index = 0; index < 5; index++)
        {
            scheduler.ScheduleAfter(TimeSpan.FromSeconds(60), addsJitter: false);
            scheduler.ScheduleAfter(TimeSpan.FromSeconds(60), addsJitter: false);
            scheduler.RequestRefresh();
            var attemptIndex = index;
            await WaitUntilAsync(() => harness.Attempt.Calls == attemptIndex + 1);
            var token = harness.Attempt.LastToken;
            harness.Attempt.Complete(attemptIndex, RefreshOutcome.Succeeded(TimeSpan.FromSeconds(120)));
            await WaitUntilAsync(() => scheduler.NextRefresh is not null && IsDisposed(token));
            Assert.IsFalse(token.IsCancellationRequested);
        }

        Assert.AreEqual(5, harness.Attempt.Calls);
    }

    /// <summary>
    /// The WaitHandle getter throws once the source is disposed; on a live source it succeeds.
    /// (Register is not a probe: in modern .NET it quietly returns a no-op for a disposed source.)
    /// </summary>
    private static bool IsDisposed(CancellationToken token)
    {
        try
        {
            _ = token.WaitHandle;
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    private static bool CallCountIs(List<TaskCompletionSource<RefreshOutcome>> calls, int expected)
    {
        lock (calls) return calls.Count == expected;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 5_000 && !condition(); attempt++)
        {
            await Task.Delay(1);
        }

        Assert.IsTrue(condition(), "The scheduler did not reach the expected state.");
    }

    private sealed class FakeClock
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    }

    /// <summary>Holds each delay open until the test fires it, so time only moves when told to.</summary>
    private sealed class FakeDelay
    {
        private readonly object gate = new();
        private readonly List<(TimeSpan Wait, TaskCompletionSource Source)> armed = [];

        public Task Wait(TimeSpan wait, CancellationToken token)
        {
            var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = token.Register(() => source.TrySetCanceled(token));
            lock (gate)
            {
                armed.Add((wait, source));
            }

            return source.Task;
        }

        public bool HasActive
        {
            get { lock (gate) return armed.Any(entry => !entry.Source.Task.IsCompleted); }
        }

        public TimeSpan ActiveWait
        {
            get
            {
                lock (gate)
                {
                    return armed.Last(entry => !entry.Source.Task.IsCompleted).Wait;
                }
            }
        }

        public void Fire()
        {
            TaskCompletionSource? active = null;
            lock (gate)
            {
                active = armed.LastOrDefault(entry => !entry.Source.Task.IsCompleted).Source;
            }

            active?.TrySetResult();
        }
    }

    /// <summary>Each call records its token and waits for the test to complete it.</summary>
    private sealed class FakeAttempt
    {
        private readonly object gate = new();
        private readonly List<TaskCompletionSource<RefreshOutcome>> calls = [];
        private CancellationToken lastToken;

        public int Calls
        {
            get { lock (gate) return calls.Count; }
        }

        public CancellationToken LastToken
        {
            get { lock (gate) return lastToken; }
        }

        public Task<RefreshOutcome> Invoke(CancellationToken token)
        {
            var source = new TaskCompletionSource<RefreshOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = token.Register(() => source.TrySetCanceled(token));
            lock (gate)
            {
                calls.Add(source);
                lastToken = token;
            }

            return source.Task;
        }

        public void Complete(int index, RefreshOutcome outcome)
        {
            TaskCompletionSource<RefreshOutcome> source;
            lock (gate)
            {
                source = calls[index];
            }

            source.TrySetResult(outcome);
        }
    }

    private sealed class Harness
    {
        public FakeClock Clock { get; } = new();
        public FakeDelay Delay { get; } = new();
        public FakeAttempt Attempt { get; } = new();
        public double Jitter { get; init; }

        public RefreshScheduler Create(bool networkAvailable = true) =>
            new(() => Clock.Now, Attempt.Invoke, Delay.Wait, () => Jitter, networkAvailable);
    }
}
