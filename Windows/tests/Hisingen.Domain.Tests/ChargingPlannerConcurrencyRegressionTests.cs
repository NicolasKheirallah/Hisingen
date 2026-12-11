using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// Regression tests for the planner single-flight guard: concurrent passes must never run
/// together, a tick during a pass is a no-op, and the guard is released after a fault.
/// </summary>
[TestClass]
public sealed class ChargingPlannerConcurrencyRegressionTests
{
    private static readonly DateTimeOffset Base = new(2026, 2, 10, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int hour, int minute = 0) =>
        Base.AddHours(hour).AddMinutes(minute);

    private static IReadOnlyList<PlannerPriceSlot> HourlySeries(int cheapHour = 3) =>
        Enumerable.Range(0, 60)
            .Select(hour => new PlannerPriceSlot(
                Base.AddHours(hour), Base.AddHours(hour + 1),
                hour == cheapHour ? 0.1 : 2.0))
            .ToArray();

    private static PlannerVehicleReading Reading(
        string vin = "VIN-1", double? battery = 50, int? target = 51,
        PlannerChargerConnection connection = PlannerChargerConnection.Connected,
        DomainChargingState state = DomainChargingState.Idle,
        int? watts = null) =>
        new(vin, battery, target, connection, state, watts);

    [TestMethod]
    public async Task ConcurrentPassesNeverRunTogetherAndTheSecondCallIsANoOp()
    {
        var host = new BlockingHost(autoStart: true);
        var store = new ThreadSafeMemoryStore();
        var now = At(3, 30);
        var controller = new ChargingPlannerController(host, store, () => now);
        host.Prices = HourlySeries();
        host.VehicleReading = Reading();

        // The first pass runs until its start send, which the host holds open.
        var first = controller.EvaluateAsync();
        Assert.IsFalse(first.IsCompleted);
        Assert.IsTrue(controller.IsEvaluating);
        Assert.AreEqual(1, host.StartCount);

        // A tick arriving during the pass is a no-op.
        var second = controller.EvaluateAsync();
        Assert.IsTrue(second.IsCompleted);
        Assert.AreEqual(1, host.StartCount);
        Assert.IsTrue(controller.IsEvaluating);

        // Parallel attempts and keep-awake refreshes from other threads stay consistent.
        Parallel.For(0, 32, _ =>
        {
            var attempt = controller.EvaluateAsync();
            Assert.IsTrue(attempt.IsCompleted);
            controller.RefreshKeepAwake();
            _ = controller.RefusedStarts.Count;
            _ = controller.RefusedStops.Count;
        });
        Assert.AreEqual(1, host.StartCount);
        Assert.IsTrue(controller.IsEvaluating);

        host.ReleaseStart(PlannerSendOutcome.Sent);
        await first;

        Assert.IsFalse(controller.IsEvaluating);
        Assert.AreEqual(1, host.StartCount);
        Assert.IsNotNull(store.CommittedWindow("VIN-1"));
        Assert.AreEqual(0, controller.RefusedStarts.Count);
        Assert.AreEqual(0, controller.RefusedStops.Count);

        // The guard was released: a sequential pass runs again, but the committed
        // window means it does not send a second start.
        await controller.EvaluateAsync();
        Assert.AreEqual(1, host.StartCount);
    }

    [TestMethod]
    public async Task GuardIsReleasedAfterAFaultAndTheStopIsRetried()
    {
        var host = new BlockingHost(autoStart: true) { StopFaults = true };
        var store = new ThreadSafeMemoryStore();
        var now = At(4, 30);
        var controller = new ChargingPlannerController(host, store, () => now);
        host.Prices = HourlySeries();
        host.VehicleReading = Reading(
            battery: 51, target: 51, state: DomainChargingState.Charging);
        store.SetCommittedWindow("VIN-1", new PlannerWindow(At(3), At(4)));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => controller.EvaluateAsync());

        Assert.IsFalse(controller.IsEvaluating);
        Assert.AreEqual(1, host.StopCount);
        Assert.IsNotNull(store.CommittedWindow("VIN-1"));

        host.StopFaults = false;
        await controller.EvaluateAsync();

        Assert.AreEqual(2, host.StopCount);
        Assert.IsNull(store.CommittedWindow("VIN-1"));
        Assert.AreEqual(0, controller.RefusedStops.Count);
        Assert.IsFalse(controller.IsEvaluating);
    }

    [TestMethod]
    public async Task RefusedCountsAreSnapshotCopiesNotTheLiveMaps()
    {
        var host = new BlockingHost(autoStart: true);
        var store = new ThreadSafeMemoryStore();
        var now = At(3, 30);
        var controller = new ChargingPlannerController(host, store, () => now);
        host.Prices = HourlySeries();
        host.VehicleReading = Reading();

        var pass = controller.EvaluateAsync();
        host.ReleaseStart(PlannerSendOutcome.Refused);
        await pass;
        Assert.AreEqual(1, controller.RefusedStarts["VIN-1"]);

        var snapshot = controller.RefusedStarts;
        Assert.AreNotSame(snapshot, controller.RefusedStarts,
            "Each read must hand out a copy, not the live ConcurrentDictionary.");

        // A second refused pass advances the live count but not the earlier snapshot,
        // and mutating a snapshot cannot rewrite the guard's counts.
        await controller.EvaluateAsync();
        Assert.AreEqual(2, controller.RefusedStarts["VIN-1"]);
        Assert.AreEqual(1, snapshot["VIN-1"]);
        ((Dictionary<string, int>)snapshot)["VIN-1"] = 99;
        Assert.AreEqual(2, controller.RefusedStarts["VIN-1"]);
        Assert.AreEqual(0, controller.RefusedStops.Count);
    }

    private sealed class BlockingHost(bool autoStart) : IChargingPlannerHost
    {
        private readonly TaskCompletionSource<PlannerSendOutcome> startGate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int startCount;
        private int stopCount;
        private volatile bool keepAwakeHeld;

        public bool Available { get; set; } = true;
        public bool NotificationsEnabled { get; set; } = true;
        public bool WindowNoticeEnabled { get; set; } = true;
        public bool PricesNoticeEnabled { get; set; } = true;
        public bool AutoStartEnabled { get; set; } = autoStart;
        public bool KeepAwakeEnabled { get; set; }
        public int LeadMinutes { get; set; } = 15;
        public TimeZoneInfo HomeZone { get; set; } = TimeZoneInfo.Utc;
        public string PriceZoneKey { get; set; } = "SE3";
        public string Currency { get; set; } = "SEK";
        public string? TargetVin { get; set; }
        public IReadOnlyList<string> ActiveVins { get; set; } = ["VIN-1"];
        public IReadOnlyList<PlannerPriceSlot> Prices { get; set; } = [];
        public DateTimeOffset? PricesFetchedAt { get; set; }
        public double ChargerPowerKw { get; set; } = 10;
        public double? UsableBatteryCapacityKwh { get; set; } = 100;
        public TimeSpan PriceGranularity { get; set; } = TimeSpan.FromHours(1);

        public PlannerVehicleReading VehicleReading { get; set; } = Reading();

        public bool StopFaults { get; set; }

        public int StartCount => Volatile.Read(ref startCount);

        public int StopCount => Volatile.Read(ref stopCount);

        public bool KeepAwakeHeld => keepAwakeHeld;

        public void ReleaseStart(PlannerSendOutcome outcome) =>
            startGate.TrySetResult(outcome);

        public PlannerVehicleReading? Vehicle(string? vin)
        {
            if (vin is { Length: > 0 } && !string.Equals(vin, VehicleReading.Vin, StringComparison.OrdinalIgnoreCase))
            {
                return VehicleReading with { Vin = vin };
            }

            return VehicleReading;
        }

        public bool HomeAssistantOwns(string vin) => false;

        public Task<PlannerSendOutcome> StartChargingAsync(string vin, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref startCount);
            return startGate.Task;
        }

        public Task<PlannerSendOutcome> StopChargingAsync(string vin, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref stopCount);
            if (StopFaults)
            {
                throw new InvalidOperationException("Simulated stop failure.");
            }

            return Task.FromResult(PlannerSendOutcome.Sent);
        }

        public void Publish(PlannerNotice notice)
        {
        }

        public void UpdateKeepAwake(PlannerWindow? window, bool hold) => keepAwakeHeld = hold;
    }

    private sealed class ThreadSafeMemoryStore : IChargingPlannerStateStore
    {
        private readonly object gate = new();
        private readonly Dictionary<string, PlannerWindow> windows = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTimeOffset> notified = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> days = new(StringComparer.Ordinal);

        public PlannerWindow? CommittedWindow(string vin)
        {
            lock (gate)
            {
                return windows.TryGetValue(vin, out var window) ? window : null;
            }
        }

        public void SetCommittedWindow(string vin, PlannerWindow? window)
        {
            lock (gate)
            {
                if (window is { } value)
                {
                    windows[vin] = value;
                }
                else
                {
                    windows.Remove(vin);
                }
            }
        }

        public DateTimeOffset? NotifiedWindowEnd(string vin)
        {
            lock (gate)
            {
                return notified.TryGetValue(vin, out var end) ? end : null;
            }
        }

        public void SetNotifiedWindowEnd(string vin, DateTimeOffset? windowEnd)
        {
            lock (gate)
            {
                if (windowEnd is { } value)
                {
                    notified[vin] = value;
                }
                else
                {
                    notified.Remove(vin);
                }
            }
        }

        public int? PricesNotifiedDay(string zone)
        {
            lock (gate)
            {
                return days.TryGetValue(zone, out var day) ? day : null;
            }
        }

        public void SetPricesNotifiedDay(string zone, int day)
        {
            lock (gate)
            {
                days[zone] = day;
            }
        }
    }
}
