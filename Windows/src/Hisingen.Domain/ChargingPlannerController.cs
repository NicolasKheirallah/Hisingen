namespace Hisingen.Domain;

/// <summary>How far a planner command got. A deferred send may be retried immediately.</summary>
public enum PlannerSendOutcome
{
    Sent = 0,
    Deferred = 1,
    Refused = 2
}

/// <summary>What the planner asks the host to publish. The host owns the copy and the banner.</summary>
public enum PlannerNoticeKind
{
    WindowStart = 0,
    PricesPublished = 1
}

/// <summary>
/// One notice, with the data the host needs to format it. Times are absolute; a missing figure
/// stays absent and is never printed as zero.
/// </summary>
public sealed record PlannerNotice(
    PlannerNoticeKind Kind,
    string Vin,
    DateTimeOffset WindowStart,
    DateTimeOffset WindowEnd,
    double? CheapestPricePerKwh = null,
    string Currency = "SEK");

/// <summary>The facts one planning pass reads. A missing reading is null, not a guessed value.</summary>
public sealed record PlannerVehicleReading(
    string Vin,
    double? BatteryPercentage,
    int? TargetPercentage,
    PlannerChargerConnection Connection,
    DomainChargingState ChargingState,
    int? ChargingPowerWatts);

/// <summary>
/// Everything the background controller reads from the app. The controller owns no provider,
/// window, timer or credential; the host supplies the live values and performs the side effects.
/// </summary>
public interface IChargingPlannerHost
{
    /// <summary>True only with the planner feature and a usable price source.</summary>
    bool Available { get; }

    bool NotificationsEnabled { get; }
    bool WindowNoticeEnabled { get; }
    bool PricesNoticeEnabled { get; }
    bool AutoStartEnabled { get; }
    bool KeepAwakeEnabled { get; }
    int LeadMinutes { get; }
    TimeZoneInfo HomeZone { get; }
    string PriceZoneKey { get; }
    string Currency { get; }
    string? TargetVin { get; }
    IReadOnlyList<string> ActiveVins { get; }
    IReadOnlyList<PlannerPriceSlot> Prices { get; }
    DateTimeOffset? PricesFetchedAt { get; }
    double ChargerPowerKw { get; }
    double? UsableBatteryCapacityKwh { get; }
    TimeSpan PriceGranularity { get; }

    PlannerVehicleReading? Vehicle(string? vin);
    bool HomeAssistantOwns(string vin);

    Task<PlannerSendOutcome> StartChargingAsync(string vin, CancellationToken cancellationToken);
    Task<PlannerSendOutcome> StopChargingAsync(string vin, CancellationToken cancellationToken);

    void Publish(PlannerNotice notice);
    void UpdateKeepAwake(PlannerWindow? window, bool hold);
}

/// <summary>The durable half of the planner: the window it committed and the notice latches.</summary>
public interface IChargingPlannerStateStore
{
    PlannerWindow? CommittedWindow(string vin);
    void SetCommittedWindow(string vin, PlannerWindow? window);
    DateTimeOffset? NotifiedWindowEnd(string vin);
    void SetNotifiedWindowEnd(string vin, DateTimeOffset? windowEnd);
    int? PricesNotifiedDay(string zone);
    void SetPricesNotifiedDay(string zone, int day);
}

/// <summary>
/// The opt-in Smart Charging Planner's background driver. A minute tick keeps the plan current,
/// posts the lead-time and prices-published notices, starts charging once inside the committed
/// window when the reader consented, stops it at that window's fixed end, keeps this PC awake
/// only while a window waits or runs, and retries a refused send a bounded number of times.
///
/// Every branch lives in <see cref="ChargingPlannerSupport"/> and
/// <see cref="ChargingPlannerDecisions"/>; this class owns only the persisted state, the send
/// latch and the side effects a fake host can record in a test.
/// </summary>
public sealed class ChargingPlannerController
{
    public const int MaxRefusedSends = 5;

    /// <summary>The cadence of <see cref="OnTick"/> in the app. Cheap: two guards and a cache read.</summary>
    public static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(1);

    private readonly IChargingPlannerHost host;
    private readonly IChargingPlannerStateStore store;
    private readonly Func<DateTimeOffset> now;

    private readonly Dictionary<string, DateTimeOffset> autoStartedWindowStarts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> stopInFlight = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> refusedStartCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> refusedStopCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> gaveUpStartsUntil = new(StringComparer.Ordinal);

    private bool evaluationInProgress;
    private int generation;
    private PlannerWindow? lastPlanWindow;

    public ChargingPlannerController(
        IChargingPlannerHost host,
        IChargingPlannerStateStore store,
        Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(store);
        this.host = host;
        this.store = store;
        this.now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>True while one pass is on the stack; a tick that arrives early is a no-op.</summary>
    public bool IsEvaluating => evaluationInProgress;

    /// <summary>True while the host's minute tick is armed.</summary>
    public bool IsArmed { get; private set; }

    /// <summary>Read by tests: the refused counts the retry guard keeps.</summary>
    public IReadOnlyDictionary<string, int> RefusedStarts => refusedStartCounts;

    public IReadOnlyDictionary<string, int> RefusedStops => refusedStopCounts;

    /// <summary>Arms the tick and evaluates once immediately. A second call while armed is a no-op.</summary>
    public void Start()
    {
        if (IsArmed)
        {
            return;
        }

        IsArmed = true;
        _ = EvaluateAsync();
    }

    /// <summary>Disarms the tick and releases the sleep assertion for a window it can no longer act on.</summary>
    public void Stop()
    {
        generation++;
        IsArmed = false;
        lastPlanWindow = null;
        host.UpdateKeepAwake(null, false);
    }

    /// <summary>Called when feature selection changes.</summary>
    public void Reload()
    {
        Stop();
        if (host.Available)
        {
            Start();
        }
    }

    /// <summary>Fresh vehicle data or a resume from sleep: evaluate ahead of the next minute.</summary>
    public void VehicleStateDidUpdate()
    {
        if (!host.Available || !IsArmed)
        {
            return;
        }

        _ = EvaluateAsync();
    }

    /// <summary>The minute tick. The host owns the timer so the app needs no timer inside Domain.</summary>
    public void OnTick()
    {
        if (!IsArmed)
        {
            return;
        }

        _ = EvaluateAsync();
    }

    /// <summary>Re-asserts sleep prevention without sending anything. Used after a settings change.</summary>
    public void RefreshKeepAwake()
    {
        var at = now();
        var active = FirstActiveCommittedWindow(at)
            ?? (lastPlanWindow is { } planned && planned.End > at ? planned : null);
        if (lastPlanWindow is { } stale && stale.End <= at)
        {
            lastPlanWindow = null;
        }

        var hold = ChargingPlannerDecisions.ShouldPreventSleep(
            active, at, host.AutoStartEnabled, host.KeepAwakeEnabled);
        host.UpdateKeepAwake(active, hold);
    }

    /// <summary>One planning pass. Public so a test can drive it without waiting for the tick.</summary>
    public async Task EvaluateAsync(CancellationToken cancellationToken = default)
    {
        if (!host.Available)
        {
            host.UpdateKeepAwake(null, false);
            return;
        }

        var evaluationGeneration = generation;
        var at = now();
        var initialVin = TargetVin();
        await ReconcileCommittedWindowsAsync(at, evaluationGeneration, cancellationToken)
            .ConfigureAwait(false);
        var active = FirstActiveCommittedWindow(at);
        lastPlanWindow = active;
        ApplySleepPrevention(active, at);

        if (evaluationInProgress)
        {
            return;
        }

        evaluationInProgress = true;
        try
        {
            var prices = host.Prices;
            if (!IsCurrent(evaluationGeneration) || prices.Count == 0)
            {
                return;
            }

            await NotifyPricesPublishedIfDueAsync(prices, at, evaluationGeneration, initialVin, cancellationToken)
                .ConfigureAwait(false);
            if (!IsCurrent(evaluationGeneration))
            {
                return;
            }

            var vehicle = TargetVehicle();
            if (vehicle is null || host.HomeAssistantOwns(vehicle.Vin))
            {
                return;
            }

            var vin = vehicle.Vin;
            var selectedHasCommitted = initialVin is { Length: > 0 }
                && store.CommittedWindow(initialVin) is not null;
            if (selectedHasCommitted || store.CommittedWindow(vin) is not null)
            {
                lastPlanWindow = store.CommittedWindow(vin) ?? active;
                return;
            }

            var energy = host.UsableBatteryCapacityKwh is > 0 and { } capacity
                ? ChargingPlannerSupport.NeededEnergyKwh(
                    vehicle.BatteryPercentage, vehicle.TargetPercentage, capacity)
                : 0d;
            if (energy <= 0.5)
            {
                autoStartedWindowStarts.Remove(vin);
                refusedStartCounts.Remove(vin);
                refusedStopCounts.Remove(vin);
                gaveUpStartsUntil.Remove(vin);
                lastPlanWindow = active;
                return;
            }

            var power = ChargingPlannerSupport.PowerKw(
                vehicle.ChargingPowerWatts,
                vehicle.ChargingState.IsActivelyCharging(),
                host.ChargerPowerKw);
            var plan = ChargingPlanner.CheapestWindow(
                prices, at, energy, power, Granularity());
            if (plan is null)
            {
                lastPlanWindow = active;
                return;
            }

            NotifyWindowStartIfDue(plan.Value, vehicle, at);
            await AutoStartIfDueAsync(plan.Value, vehicle, at, evaluationGeneration, cancellationToken)
                .ConfigureAwait(false);
            if (IsCurrent(evaluationGeneration))
            {
                var committed = store.CommittedWindow(vin);
                lastPlanWindow = committed ?? new PlannerWindow(plan.Value.Start, plan.Value.End);
                host.UpdateKeepAwake(
                    lastPlanWindow,
                    ChargingPlannerDecisions.ShouldPreventSleep(
                        lastPlanWindow, now(), host.AutoStartEnabled, host.KeepAwakeEnabled));
            }
        }
        finally
        {
            evaluationInProgress = false;
        }
    }

    private TimeSpan Granularity() =>
        host.PriceGranularity > TimeSpan.Zero ? host.PriceGranularity : TimeSpan.FromHours(1);

    private void NotifyWindowStartIfDue(
        PlannerChargeWindow plan, PlannerVehicleReading vehicle, DateTimeOffset at)
    {
        if (!host.NotificationsEnabled || !host.WindowNoticeEnabled)
        {
            return;
        }

        var vin = vehicle.Vin;
        if (!ChargingPlannerDecisions.ShouldNotifyWindowStart(
                plan, at, host.LeadMinutes, store.NotifiedWindowEnd(vin)))
        {
            return;
        }

        store.SetNotifiedWindowEnd(vin, plan.End);
        host.Publish(new PlannerNotice(
            PlannerNoticeKind.WindowStart,
            vin,
            plan.Start,
            plan.End,
            plan.AveragePrice,
            host.Currency));
    }

    private Task NotifyPricesPublishedIfDueAsync(
        IReadOnlyList<PlannerPriceSlot> prices,
        DateTimeOffset at,
        int evaluationGeneration,
        string? vin,
        CancellationToken cancellationToken)
    {
        if (!host.NotificationsEnabled || !host.PricesNoticeEnabled || vin is not { Length: > 0 })
        {
            return Task.CompletedTask;
        }

        var horizon = ChargingPlanner.DataHorizonEnd(prices);
        var localNow = TimeZoneInfo.ConvertTime(at, host.HomeZone);
        var tomorrow = DateOnly.FromDateTime(localNow.DateTime).AddDays(1);
        var required = GridTariffZones.ResolveWallTime(
            new DateTime(tomorrow.Year, tomorrow.Month, tomorrow.Day, 0, 0, 0, DateTimeKind.Unspecified),
            host.HomeZone);
        if (horizon is null || horizon < required.AddHours(24))
        {
            return Task.CompletedTask;
        }

        if (host.PricesFetchedAt is not { } fetchedAt
            || DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(fetchedAt, host.HomeZone).DateTime)
                != DateOnly.FromDateTime(localNow.DateTime))
        {
            return Task.CompletedTask;
        }

        var day = (int)(new DateTimeOffset(localNow.Date, localNow.Offset).ToUnixTimeSeconds() / 86_400);
        if (store.PricesNotifiedDay(host.PriceZoneKey) == day)
        {
            return Task.CompletedTask;
        }

        if (!IsCurrent(evaluationGeneration))
        {
            return Task.CompletedTask;
        }

        var tomorrowStart = GridTariffZones.ResolveWallTime(
            new DateTime(tomorrow.Year, tomorrow.Month, tomorrow.Day, 0, 0, 0, DateTimeKind.Unspecified),
            host.HomeZone);
        var tomorrowPrices = prices
            .Where(slot => slot.Start >= tomorrowStart && slot.End > slot.Start)
            .ToArray();
        var cheapest = ChargingPlanner.CheapestWindow(
            tomorrowPrices, tomorrowStart, Math.Max(1, host.ChargerPowerKw),
            Math.Max(1, host.ChargerPowerKw));
        if (cheapest is not { } window)
        {
            return Task.CompletedTask;
        }

        store.SetPricesNotifiedDay(host.PriceZoneKey, day);
        host.Publish(new PlannerNotice(
            PlannerNoticeKind.PricesPublished,
            vin,
            window.Start,
            window.End,
            window.AveragePrice,
            host.Currency));
        return Task.CompletedTask;
    }

    private async Task AutoStartIfDueAsync(
        PlannerChargeWindow plan,
        PlannerVehicleReading vehicle,
        DateTimeOffset at,
        int evaluationGeneration,
        CancellationToken cancellationToken)
    {
        if (!host.AutoStartEnabled || vehicle.BatteryPercentage is not { } battery
            || vehicle.TargetPercentage is not { } target || target <= (int)battery)
        {
            return;
        }

        var vin = vehicle.Vin;
        if (!ChargingPlannerDecisions.ShouldAutoStartCharging(
                plan, at, vehicle.Connection, vehicle.ChargingState))
        {
            return;
        }

        if (autoStartedWindowStarts.TryGetValue(vin, out var started) && started == plan.Start)
        {
            return;
        }

        if (gaveUpStartsUntil.TryGetValue(vin, out var until) && at < until)
        {
            return;
        }

        // Held while the dispatch is in flight so an intervening tile cannot double-send.
        autoStartedWindowStarts[vin] = plan.Start;
        if (!IsCurrent(evaluationGeneration))
        {
            autoStartedWindowStarts.Remove(vin);
            return;
        }

        var outcome = await host.StartChargingAsync(vin, cancellationToken).ConfigureAwait(false);
        switch (outcome)
        {
            case PlannerSendOutcome.Sent:
                refusedStartCounts.Remove(vin);
                gaveUpStartsUntil.Remove(vin);
                store.SetCommittedWindow(vin, new PlannerWindow(plan.Start, plan.End));
                break;
            case PlannerSendOutcome.Refused:
                RefuseStart(vin, plan);
                break;
            default:
                autoStartedWindowStarts.Remove(vin);
                break;
        }
    }

    private void RefuseStart(string vin, PlannerChargeWindow plan)
    {
        var refused = refusedStartCounts.GetValueOrDefault(vin) + 1;
        if (refused < MaxRefusedSends)
        {
            refusedStartCounts[vin] = refused;
            autoStartedWindowStarts.Remove(vin);
            return;
        }

        refusedStartCounts.Remove(vin);
        gaveUpStartsUntil[vin] = plan.End;
        store.SetCommittedWindow(vin, null);
    }

    private async Task ReconcileCommittedWindowsAsync(
        DateTimeOffset at, int evaluationGeneration, CancellationToken cancellationToken)
    {
        foreach (var (vin, window) in CommittedWindows())
        {
            if (at < window.End)
            {
                continue;
            }

            var vehicle = host.Vehicle(vin);
            if (vehicle is not null && ChargingPlannerDecisions.ShouldStopChargingAtWindowEnd(
                    window, at, vehicle.Connection, vehicle.ChargingState))
            {
                await StopAtWindowEndAsync(vin, window, evaluationGeneration, cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }

            var expired = at >= window.End + ChargingPlannerDecisions.StopWindowGrace;
            var disconnected = vehicle?.Connection == PlannerChargerConnection.Disconnected;
            var knownStopped = vehicle is { } current
                && current.ChargingState is not DomainChargingState.Unknown
                && !current.ChargingState.IsActivelyCharging();
            if (expired || disconnected || knownStopped)
            {
                ConsumeWindow(vin);
            }
        }
    }

    private async Task StopAtWindowEndAsync(
        string vin, PlannerWindow window, int evaluationGeneration, CancellationToken cancellationToken)
    {
        if (stopInFlight.TryGetValue(vin, out var inFlight) && inFlight == window.End)
        {
            return;
        }

        stopInFlight[vin] = window.End;
        try
        {
            if (!IsCurrent(evaluationGeneration) || host.HomeAssistantOwns(vin))
            {
                return;
            }

            var outcome = await host.StopChargingAsync(vin, cancellationToken).ConfigureAwait(false);
            if (outcome == PlannerSendOutcome.Refused)
            {
                var refused = refusedStopCounts.GetValueOrDefault(vin) + 1;
                if (refused < MaxRefusedSends)
                {
                    refusedStopCounts[vin] = refused;
                    return;
                }
            }

            if (outcome == PlannerSendOutcome.Deferred)
            {
                return;
            }

            ConsumeWindow(vin);
        }
        finally
        {
            stopInFlight.Remove(vin);
        }
    }

    private void ConsumeWindow(string vin)
    {
        store.SetCommittedWindow(vin, null);
        refusedStopCounts.Remove(vin);
        autoStartedWindowStarts.Remove(vin);
        gaveUpStartsUntil.Remove(vin);
    }

    private void ApplySleepPrevention(PlannerWindow? active, DateTimeOffset at)
    {
        var hold = ChargingPlannerDecisions.ShouldPreventSleep(
            active, at, host.AutoStartEnabled, host.KeepAwakeEnabled);
        host.UpdateKeepAwake(active, hold);
    }

    private PlannerWindow? FirstActiveCommittedWindow(DateTimeOffset at) =>
        CommittedWindows()
            .Where(entry => entry.Window.End > at)
            .OrderBy(entry => entry.Window.Start)
            .Select(entry => (PlannerWindow?)entry.Window)
            .FirstOrDefault();

    private IReadOnlyList<(string Vin, PlannerWindow Window)> CommittedWindows()
    {
        var candidates = new List<string>();
        candidates.AddRange(host.ActiveVins);
        if (host.TargetVin is { Length: > 0 } target)
        {
            candidates.Add(target);
        }

        if (host.Vehicle(null) is { } selected)
        {
            candidates.Add(selected.Vin);
        }

        var result = new List<(string Vin, PlannerWindow Window)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var vin in candidates)
        {
            if (string.IsNullOrWhiteSpace(vin) || !seen.Add(vin) || host.HomeAssistantOwns(vin))
            {
                continue;
            }

            if (store.CommittedWindow(vin) is { } window)
            {
                result.Add((vin, window));
            }
        }

        return result;
    }

    private string? TargetVin() =>
        host.TargetVin is { Length: > 0 } target ? target : host.Vehicle(null)?.Vin;

    private PlannerVehicleReading? TargetVehicle()
    {
        if (host.TargetVin is { Length: > 0 } target)
        {
            return host.Vehicle(target);
        }

        return host.Vehicle(null);
    }

    private bool IsCurrent(int evaluationGeneration) =>
        generation == evaluationGeneration && host.Available;
}
