using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// PLAN-11: the background planner owns a minute tick, a persisted committed window and the
/// exactly-once start/stop decisions. Every test drives the controller with a fake clock, a fake
/// sender and an in-memory store, so no timer, network, vehicle or notification host is involved.
/// </summary>
[TestClass]
public sealed class ChargingPlannerControllerTests
{
    private static readonly DateTimeOffset Base = new(2026, 2, 10, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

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
    public void StartArmsTheTickAndEvaluatesOnce()
    {
        var harness = new Harness();
        harness.Controller.Start();
        harness.Controller.Start();

        Assert.IsTrue(harness.Controller.IsArmed);
        Assert.AreEqual(1, harness.Host.PriceReads);
    }

    [TestMethod]
    public void StopDisarmsAndReleasesTheSleepAssertion()
    {
        var harness = new Harness(autoStart: true, keepAwake: true);
        harness.Controller.Start();
        harness.Settle();
        Assert.IsTrue(harness.Host.KeepAwakeHeld);

        harness.Controller.Stop();

        Assert.IsFalse(harness.Controller.IsArmed);
        Assert.IsFalse(harness.Host.KeepAwakeHeld);
    }

    [TestMethod]
    public void ThePlannerNeedsBothItsPermissionAndAPriceSource()
    {
        Assert.IsFalse(PlannerPermissions.Available(false, false));
        Assert.IsFalse(PlannerPermissions.Available(true, false));
        Assert.IsFalse(PlannerPermissions.Available(false, true));
        Assert.IsTrue(PlannerPermissions.Available(true, true));

        Assert.IsTrue(PlannerPermissions.HasPriceSource(
            automatic: false, tibberHomeConnected: false, swedishMarket: false,
            europeanZoneConfigured: false));
        Assert.IsTrue(PlannerPermissions.HasPriceSource(
            automatic: true, tibberHomeConnected: true, swedishMarket: false,
            europeanZoneConfigured: false));
        Assert.IsTrue(PlannerPermissions.HasPriceSource(
            automatic: true, tibberHomeConnected: false, swedishMarket: true,
            europeanZoneConfigured: false));
        Assert.IsFalse(PlannerPermissions.HasPriceSource(
            automatic: true, tibberHomeConnected: false, swedishMarket: false,
            europeanZoneConfigured: false));
    }

    [TestMethod]
    public void AnUnusableTibberSeriesFallsBackToTheSwedishSpotSeries()
    {
        PlannerPriceSlot[] spot = [new(Base, Base.AddHours(1), 0.5)];

        var (chosen, fellBack) = PlannerPermissions.TibberOrSpot([], spot);
        Assert.IsTrue(fellBack);
        CollectionAssert.AreEqual(spot, chosen.ToArray());

        PlannerPriceSlot[] tibber = [new(Base, Base.AddHours(1), 0.2)];
        var (preferred, preferredFallback) = PlannerPermissions.TibberOrSpot(tibber, spot);
        Assert.IsFalse(preferredFallback);
        CollectionAssert.AreEqual(tibber, preferred.ToArray());

        var (empty, emptyFallback) = PlannerPermissions.TibberOrSpot([], []);
        Assert.IsFalse(emptyFallback);
        Assert.IsEmpty(empty);
    }

    [TestMethod]
    public void AFirstFutureSlotIsUsedWhenNoPriceCoversNow()
    {
        var prices = new[]
        {
            new PlannerPriceSlot(Base.AddHours(4), Base.AddHours(5), 0.2),
            new PlannerPriceSlot(Base.AddHours(5), Base.AddHours(6), 2.0)
        };

        var plan = ChargingPlanner.CheapestWindow(
            prices, At(3, 30), 1.1, 10, TimeSpan.FromHours(1));

        Assert.IsNotNull(plan);
        Assert.AreEqual(Base.AddHours(4), plan!.Value.Start);
        Assert.AreEqual(0.2, plan.Value.CurrentPrice, 0.0001);
        Assert.AreEqual(0.2, ChargingPlanner.FirstFuturePrice(prices, At(3, 30))!.Value, 0.0001);
    }

    [TestMethod]
    public void AutoStartSendsOnceAndRecordsTheCommittedWindow()
    {
        var harness = new Harness();
        harness.Host.Prices = HourlySeries();

        harness.Controller.Start();
        harness.Settle();
        harness.Controller.OnTick();
        harness.Settle();

        Assert.AreEqual(1, harness.Host.StartCount);
        var window = harness.Store.CommittedWindow("VIN-1");
        Assert.IsNotNull(window);
        Assert.AreEqual(At(3, 30), window!.Value.Start);
        Assert.AreEqual(At(4, 30), window.Value.End);
    }

    [TestMethod]
    public void TheWindowEndStopsChargingExactlyOnce()
    {
        var harness = new Harness();
        harness.Host.Prices = HourlySeries();
        harness.Controller.Start();
        harness.Settle();
        Assert.AreEqual(1, harness.Host.StartCount);

        harness.Clock.Now = At(4, 30);
        harness.Host.VehicleReading = Reading(state: DomainChargingState.Charging);
        harness.Controller.OnTick();
        harness.Settle();
        harness.Controller.OnTick();
        harness.Settle();

        Assert.AreEqual(1, harness.Host.StopCount);
        Assert.IsNull(harness.Store.CommittedWindow("VIN-1"));
    }

    [TestMethod]
    public void RelaunchInsideTheWindowDoesNotStartAgainAndStillStopsAtTheEnd()
    {
        var harness = new Harness();
        harness.Host.Prices = HourlySeries();
        harness.Controller.Start();
        harness.Settle();
        Assert.AreEqual(1, harness.Host.StartCount);

        // A second process opens at 03:45 with the same persisted window.
        var relaunchedHost = new FakeHost(autoStart: true, keepAwake: true)
        {
            VehicleReading = Reading()
        };
        var relaunched = new Harness(relaunchedHost, harness.Store, At(3, 45));
        relaunched.Host.Prices = HourlySeries();
        relaunched.Controller.Start();
        relaunched.Settle();
        Assert.AreEqual(0, relaunched.Host.StartCount);
        Assert.IsTrue(relaunched.Host.KeepAwakeHeld);

        relaunched.Clock.Now = At(4, 30);
        relaunched.Host.VehicleReading = Reading(state: DomainChargingState.Charging);
        relaunched.Controller.OnTick();
        relaunched.Settle();

        Assert.AreEqual(1, relaunched.Host.StopCount);
        Assert.IsNull(relaunched.Store.CommittedWindow("VIN-1"));
    }

    [TestMethod]
    public void ARefusedStartIsRetriedThenGivenUpAtTheLimit()
    {
        var harness = new Harness();
        harness.Host.Prices = HourlySeries();
        harness.Host.StartOutcomes.Clear();
        for (var index = 0; index < ChargingPlannerController.MaxRefusedSends + 1; index++)
        {
            harness.Host.StartOutcomes.Enqueue(PlannerSendOutcome.Refused);
        }

        harness.Controller.Start();
        harness.Settle();
        for (var index = 0; index < ChargingPlannerController.MaxRefusedSends + 1; index++)
        {
            harness.Controller.OnTick();
            harness.Settle();
        }

        Assert.AreEqual(ChargingPlannerController.MaxRefusedSends, harness.Host.StartCount);
        Assert.IsNull(harness.Store.CommittedWindow("VIN-1"));
    }

    [TestMethod]
    public void ADeferredStartIsRetriedOnTheNextPass()
    {
        var harness = new Harness();
        harness.Host.Prices = HourlySeries();
        harness.Host.StartOutcomes.Clear();
        harness.Host.StartOutcomes.Enqueue(PlannerSendOutcome.Deferred);
        harness.Host.StartOutcomes.Enqueue(PlannerSendOutcome.Sent);

        harness.Controller.Start();
        harness.Settle();
        harness.Controller.OnTick();
        harness.Settle();

        Assert.AreEqual(2, harness.Host.StartCount);
        Assert.IsNotNull(harness.Store.CommittedWindow("VIN-1"));
    }

    [TestMethod]
    public void ARefusedStopIsRetriedThenGivenUpAtTheLimit()
    {
        var harness = new Harness();
        harness.Host.Prices = HourlySeries();
        harness.Controller.Start();
        harness.Settle();
        harness.Host.StopOutcomes.Clear();
        for (var index = 0; index < ChargingPlannerController.MaxRefusedSends + 1; index++)
        {
            harness.Host.StopOutcomes.Enqueue(PlannerSendOutcome.Refused);
        }

        harness.Clock.Now = At(4, 30);
        harness.Host.VehicleReading = Reading(state: DomainChargingState.Charging);
        for (var index = 0; index < ChargingPlannerController.MaxRefusedSends + 1; index++)
        {
            harness.Controller.OnTick();
            harness.Settle();
        }

        Assert.AreEqual(ChargingPlannerController.MaxRefusedSends, harness.Host.StopCount);
        Assert.IsNull(harness.Store.CommittedWindow("VIN-1"));
    }

    [TestMethod]
    public void TheWindowNoticePostsOnceInsideItsLeadTime()
    {
        var harness = new Harness(at: At(3, 30));
        harness.Host.Prices = HourlySeries();
        harness.Controller.Start();
        harness.Settle();
        harness.Controller.OnTick();
        harness.Settle();

        Assert.AreEqual(1, harness.Host.Notices.Count);
        Assert.AreEqual(PlannerNoticeKind.WindowStart, harness.Host.Notices[0].Kind);

        harness.Clock.Now = At(2, 0);
        harness.Controller.OnTick();
        harness.Settle();
        Assert.AreEqual(1, harness.Host.Notices.Count);
    }

    [TestMethod]
    public void KeepAwakeIsHeldWhileAWindowWaitsAndReleasedWhenTheTargetIsMet()
    {
        var harness = new Harness(at: At(0, 0), autoStart: true, keepAwake: true);
        harness.Host.Prices = HourlySeries();
        harness.Controller.Start();
        harness.Settle();
        Assert.IsTrue(harness.Host.KeepAwakeHeld);

        harness.Host.VehicleReading = Reading(battery: 51);
        harness.Controller.OnTick();
        harness.Settle();

        Assert.IsFalse(harness.Host.KeepAwakeHeld);
    }

    [TestMethod]
    public void HomeAssistantOwnershipSuppressesStartAndNotices()
    {
        var harness = new Harness();
        harness.Host.Prices = HourlySeries();
        harness.Host.OwnedVins.Add("VIN-1");

        harness.Controller.Start();
        harness.Settle();

        Assert.AreEqual(0, harness.Host.StartCount);
        Assert.AreEqual(0, harness.Host.Notices.Count);
    }

    [TestMethod]
    public void PricesPublishedNoticePostsOnceForTheDay()
    {
        var harness = new Harness(at: At(15, 0), autoStart: false);
        harness.Host.Prices = HourlySeries(cheapHour: 27);
        harness.Host.PricesFetchedAt = At(14, 20);

        harness.Controller.Start();
        harness.Settle();
        harness.Controller.OnTick();
        harness.Settle();

        Assert.AreEqual(1, harness.Host.Notices.Count(notice =>
            notice.Kind == PlannerNoticeKind.PricesPublished));
    }

    [TestMethod]
    public void DemandCapRefusesAnHourWhoseBaselinePlusChargingCrossesIt()
    {
        var hours = new List<DemandHour>();
        for (var day = 0; day < 4; day++)
        {
            var start = Base.AddDays(day - 5).AddHours(3);
            hours.Add(new DemandHour(start, start.AddHours(1), 4));
        }

        var peaks = new MonthlyDemandPeaks(hours, DemandPeakRule.DistinctDays, At(5));
        var window = new PlannerWindow(Base.AddHours(3), Base.AddHours(4));

        Assert.IsTrue(peaks.Fits(window, 5, 10, Utc));
        Assert.IsFalse(peaks.Fits(window, 5, 8, Utc));

        var missing = new PlannerWindow(Base.AddHours(9), Base.AddHours(10));
        Assert.IsFalse(peaks.Fits(missing, 5, 10, Utc));
    }

    private sealed class Harness
    {
        public Harness(DateTimeOffset? at = null, bool autoStart = true, bool keepAwake = false)
            : this(new FakeHost(autoStart, keepAwake), new MemoryStore(), at ?? At(3, 30))
        {
        }

        public Harness(FakeHost host, MemoryStore store, DateTimeOffset at)
        {
            Host = host;
            Store = store;
            Clock = new FakeClock { Now = at };
            Controller = new ChargingPlannerController(host, store, () => Clock.Now);
            host.Prices = HourlySeries();
        }

        public FakeHost Host { get; }

        public MemoryStore Store { get; }

        public FakeClock Clock { get; }

        public ChargingPlannerController Controller { get; }

        /// <summary>Lets the fire-and-forget evaluation reach its first await and finish.</summary>
        public void Settle()
        {
            for (var index = 0; index < 50; index++)
            {
                if (!Controller.IsEvaluating)
                {
                    return;
                }

                Thread.Sleep(1);
            }
        }
    }

    private sealed class FakeClock
    {
        public DateTimeOffset Now { get; set; }
    }

    private sealed class MemoryStore : IChargingPlannerStateStore
    {
        private readonly Dictionary<string, PlannerWindow> windows = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTimeOffset> notified = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> days = new(StringComparer.Ordinal);

        public PlannerWindow? CommittedWindow(string vin) =>
            windows.TryGetValue(vin, out var window) ? window : null;

        public void SetCommittedWindow(string vin, PlannerWindow? window)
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

        public DateTimeOffset? NotifiedWindowEnd(string vin) =>
            notified.TryGetValue(vin, out var end) ? end : null;

        public void SetNotifiedWindowEnd(string vin, DateTimeOffset? windowEnd)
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

        public int? PricesNotifiedDay(string zone) =>
            days.TryGetValue(zone, out var day) ? day : null;

        public void SetPricesNotifiedDay(string zone, int day) => days[zone] = day;
    }

    private sealed class FakeHost : IChargingPlannerHost
    {
        public FakeHost(bool autoStart, bool keepAwake)
        {
            AutoStartEnabled = autoStart;
            KeepAwakeEnabled = keepAwake;
        }

        public bool Available { get; set; } = true;
        public bool NotificationsEnabled { get; set; } = true;
        public bool WindowNoticeEnabled { get; set; } = true;
        public bool PricesNoticeEnabled { get; set; } = true;
        public bool AutoStartEnabled { get; set; }
        public bool KeepAwakeEnabled { get; set; }
        public int LeadMinutes { get; set; } = 15;
        public TimeZoneInfo HomeZone { get; set; } = TimeZoneInfo.Utc;
        public string PriceZoneKey { get; set; } = "SE3";
        public string Currency { get; set; } = "SEK";
        public string? TargetVin { get; set; }
        public IReadOnlyList<string> ActiveVins { get; set; } = ["VIN-1"];
        private IReadOnlyList<PlannerPriceSlot> prices = [];
        public IReadOnlyList<PlannerPriceSlot> Prices
        {
            get
            {
                PriceReads++;
                return prices;
            }
            set => prices = value;
        }
        public DateTimeOffset? PricesFetchedAt { get; set; }
        public double ChargerPowerKw { get; set; } = 10;
        public double? UsableBatteryCapacityKwh { get; set; } = 100;
        public TimeSpan PriceGranularity { get; set; } = TimeSpan.FromHours(1);

        public PlannerVehicleReading VehicleReading { get; set; } = Reading();

        public HashSet<string> OwnedVins { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Queue<PlannerSendOutcome> StartOutcomes { get; } = new();
        public Queue<PlannerSendOutcome> StopOutcomes { get; } = new();

        public int StartCount { get; private set; }
        public int StopCount { get; private set; }
        public int PriceReads { get; private set; }
        public bool KeepAwakeHeld { get; private set; }
        public List<PlannerNotice> Notices { get; } = [];

        public PlannerVehicleReading? Vehicle(string? vin)
        {
            if (vin is { Length: > 0 } && !string.Equals(vin, VehicleReading.Vin, StringComparison.OrdinalIgnoreCase))
            {
                return VehicleReading with { Vin = vin };
            }

            return VehicleReading;
        }

        public bool HomeAssistantOwns(string vin) => OwnedVins.Contains(vin);

        public Task<PlannerSendOutcome> StartChargingAsync(string vin, CancellationToken cancellationToken)
        {
            StartCount++;
            return Task.FromResult(StartOutcomes.Count > 0
                ? StartOutcomes.Dequeue()
                : PlannerSendOutcome.Sent);
        }

        public Task<PlannerSendOutcome> StopChargingAsync(string vin, CancellationToken cancellationToken)
        {
            StopCount++;
            return Task.FromResult(StopOutcomes.Count > 0
                ? StopOutcomes.Dequeue()
                : PlannerSendOutcome.Sent);
        }

        public void Publish(PlannerNotice notice) => Notices.Add(notice);

        public void UpdateKeepAwake(PlannerWindow? window, bool hold) => KeepAwakeHeld = hold;
    }
}
