using Hisingen.App.Platform;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Hisingen.App.Views.History;
using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Export;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views;

/// <summary>
/// Memoizes the trend computations the summary cards share or repeat on every refresh. No
/// history fingerprint reaches the Log page, so — like <see cref="SessionPeakAnomalyCache"/> —
/// the invalidation key is the input list's reference identity plus its count: the host applies
/// a new list when history changes (and, since the core reader hands out its cached lists
/// read-only, steady-state refreshes now present the same references), while a changed count
/// catches growth in place. Each trend owns one slot, so the cache is bounded by construction
/// and a miss simply overwrites. Only trends with more than one consumer, or recomputed on
/// every refresh from the same applied list, are memoized here: the full-history odometer trend
/// (lifetime card), the combustion trend and seasonal efficiency over the applied samples, and
/// the driving consumption over the period trips (emissions and consumption cards).
/// </summary>
internal sealed class LogTrendMemo
{
    private readonly Func<IReadOnlyList<OdometerSample>, IReadOnlyList<OdometerPoint>> odometerTrend;
    private readonly Func<IReadOnlyList<TelemetrySample>, IReadOnlyList<EfficiencyPoint>> combustionTrend;
    private readonly Func<IReadOnlyList<TelemetrySample>, HistoryInsights.SeasonalEfficiency> seasonalEfficiency;
    private readonly Func<IReadOnlyList<DetectedTrip>, double?> drivingKwhPer100Km;

    private IReadOnlyList<OdometerSample>? odometerSamples;
    private int odometerSampleCount = -1;
    private IReadOnlyList<OdometerPoint>? odometerResult;

    private IReadOnlyList<TelemetrySample>? combustionSamples;
    private int combustionSampleCount = -1;
    private IReadOnlyList<EfficiencyPoint>? combustionResult;

    private IReadOnlyList<TelemetrySample>? seasonalSamples;
    private int seasonalSampleCount = -1;
    private HistoryInsights.SeasonalEfficiency? seasonalResult;

    private IReadOnlyList<DetectedTrip>? drivingTrips;
    private int drivingTripCount = -1;
    private double? drivingResult;

    public LogTrendMemo()
        : this(
            HistoryInsights.OdometerTrend,
            HistoryInsights.CombustionConsumptionTrend,
            HistoryInsights.SeasonalEfficiencyFrom,
            HistoryInsights.DrivingKwhPer100Km)
    {
    }

    internal LogTrendMemo(
        Func<IReadOnlyList<OdometerSample>, IReadOnlyList<OdometerPoint>> odometerTrend,
        Func<IReadOnlyList<TelemetrySample>, IReadOnlyList<EfficiencyPoint>> combustionTrend,
        Func<IReadOnlyList<TelemetrySample>, HistoryInsights.SeasonalEfficiency> seasonalEfficiency,
        Func<IReadOnlyList<DetectedTrip>, double?> drivingKwhPer100Km)
    {
        ArgumentNullException.ThrowIfNull(odometerTrend);
        ArgumentNullException.ThrowIfNull(combustionTrend);
        ArgumentNullException.ThrowIfNull(seasonalEfficiency);
        ArgumentNullException.ThrowIfNull(drivingKwhPer100Km);
        this.odometerTrend = odometerTrend;
        this.combustionTrend = combustionTrend;
        this.seasonalEfficiency = seasonalEfficiency;
        this.drivingKwhPer100Km = drivingKwhPer100Km;
    }

    public IReadOnlyList<OdometerPoint> OdometerTrend(IReadOnlyList<OdometerSample>? samples)
    {
        var current = samples ?? Array.Empty<OdometerSample>();
        if (!ReferenceEquals(odometerSamples, current) || odometerSampleCount != current.Count)
        {
            odometerSamples = current;
            odometerSampleCount = current.Count;
            odometerResult = odometerTrend(current);
        }

        return odometerResult!;
    }

    public IReadOnlyList<EfficiencyPoint> CombustionTrend(IReadOnlyList<TelemetrySample>? samples)
    {
        var current = samples ?? Array.Empty<TelemetrySample>();
        if (!ReferenceEquals(combustionSamples, current) || combustionSampleCount != current.Count)
        {
            combustionSamples = current;
            combustionSampleCount = current.Count;
            combustionResult = combustionTrend(current);
        }

        return combustionResult!;
    }

    public HistoryInsights.SeasonalEfficiency SeasonalEfficiency(IReadOnlyList<TelemetrySample>? samples)
    {
        var current = samples ?? Array.Empty<TelemetrySample>();
        if (!ReferenceEquals(seasonalSamples, current) || seasonalSampleCount != current.Count)
        {
            seasonalSamples = current;
            seasonalSampleCount = current.Count;
            seasonalResult = seasonalEfficiency(current);
        }

        return seasonalResult!;
    }

    public double? DrivingKwhPer100Km(IReadOnlyList<DetectedTrip>? trips)
    {
        var current = trips ?? Array.Empty<DetectedTrip>();
        if (!ReferenceEquals(drivingTrips, current) || drivingTripCount != current.Count)
        {
            drivingTrips = current;
            drivingTripCount = current.Count;
            drivingResult = drivingKwhPer100Km(current);
        }

        return drivingResult;
    }
}

public sealed partial class LogPage
{
    private readonly LogTrendMemo trendMemo = new();
    private bool historyRefreshQueued;
    private int historyRefreshGeneration;

    /// <summary>Applies telemetry samples to the shared history analytics.</summary>
    public void ApplySamples(IReadOnlyList<TelemetrySample>? values)
    {
        samples = values ?? Array.Empty<TelemetrySample>();
        storeUnreadable = false;
        SyncLoadingWithHost();
        QueueHistoryRefresh();
    }

    /// <summary>Applies inferred trips from the domain's segmentation records, read-only.</summary>
    public void ApplyTrips(IReadOnlyList<DetectedTrip>? values)
    {
        trips = values ?? Array.Empty<DetectedTrip>();
        storeUnreadable = false;
        SyncLoadingWithHost();
        QueueHistoryRefresh();
    }

    /// <summary>Applies charging sessions from the domain records, read-only.</summary>
    public void ApplyChargingSessions(IReadOnlyList<HistoryChargingSession>? values)
    {
        sessions = values ?? Array.Empty<HistoryChargingSession>();
        storeUnreadable = false;
        SyncLoadingWithHost();
        QueueHistoryRefresh();
    }

    /// <summary>
    /// Applies all three history collections in the public methods' order, then performs the
    /// single recompute and refresh the three separate applies would otherwise repeat.
    /// </summary>
    internal void ApplyHistorySnapshot(
        IReadOnlyList<TelemetrySample>? sampleValues,
        IReadOnlyList<DetectedTrip>? tripValues,
        IReadOnlyList<HistoryChargingSession>? sessionValues)
    {
        samples = sampleValues ?? Array.Empty<TelemetrySample>();
        trips = tripValues ?? Array.Empty<DetectedTrip>();
        sessions = sessionValues ?? Array.Empty<HistoryChargingSession>();
        storeUnreadable = false;
        SyncLoadingWithHost();
        FlushHistoryRefresh();
    }

    /// <summary>
    /// Coalesces the applies a host makes together in one turn into one recompute. The fields
    /// are already updated when this returns, so a recompute another entry point runs in the
    /// same turn reads the new collections; without a dispatcher the refresh runs at once.
    /// </summary>
    private void QueueHistoryRefresh()
    {
        if (historyRefreshQueued)
        {
            return;
        }

        historyRefreshQueued = true;
        var generation = ++historyRefreshGeneration;
        if (DispatcherQueue is { } queue && queue.TryEnqueue(() => RunQueuedHistoryRefresh(generation)))
        {
            return;
        }

        RunQueuedHistoryRefresh(generation);
    }

    private void RunQueuedHistoryRefresh(int generation)
    {
        if (generation != historyRefreshGeneration)
        {
            return;
        }

        historyRefreshQueued = false;
        Recompute();
        Refresh();
    }

    private void FlushHistoryRefresh()
    {
        historyRefreshGeneration++;
        historyRefreshQueued = false;
        Recompute();
        Refresh();
    }

    private void InvalidateQueuedHistoryRefresh()
    {
        historyRefreshGeneration++;
        historyRefreshQueued = false;
    }

    /// <summary>A read failure is a third state, never an empty history and never a zero reading.</summary>
    public void ApplyHistoryReadError(string? reason)
    {
        storeUnreadable = true;
        isLoading = false;
        StopRefreshWatchdog();
        UnreadableReason.Text = string.IsNullOrWhiteSpace(reason)
            ? defaultUnreadableReason
            : reason.Trim();
        InvalidateQueuedHistoryRefresh();
        Recompute();
        Refresh();
    }

    /// <summary>Puts every choice's checked state back to what the page has selected.</summary>
    private void SyncChoices()
    {
        foreach (var choice in periodChoices)
        {
            choice.SetSelected((HistoryPeriod)choice.Value == period);
        }

        foreach (var choice in groupChoices)
        {
            choice.SetSelected((HistoryGroup)choice.Value == group);
        }
    }

    // Recompute runs on every queued history refresh, usually in a few milliseconds for a
    // small history; logging every run would flood the log and bury the slow runs that freeze
    // the panel. Only runs strictly over this threshold are logged, with the collection sizes
    // so a slow run can be told apart from a large history.
    internal const long RecomputeLogThresholdMs = 50;

    /// <summary>Whether a recompute of <paramref name="elapsedMilliseconds"/> earns a log line.</summary>
    internal static bool ShouldLogRecomputeDuration(long elapsedMilliseconds) =>
        elapsedMilliseconds > RecomputeLogThresholdMs;

    /// <summary>Times <see cref="RecomputeCore"/>; over-threshold runs are logged, never thrown from.</summary>
    private void Recompute()
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            RecomputeCore();
        }
        finally
        {
            var elapsedMs = stopwatch.ElapsedMilliseconds;
            if (ShouldLogRecomputeDuration(elapsedMs))
            {
                try
                {
                    StartupLog.Info(
                        "log-recompute",
                        FormattableString.Invariant(
                            $"durationMs={elapsedMs} samples={samples.Count} trips={trips.Count} sessions={sessions.Count}"));
                }
                catch (Exception)
                {
                    // Timing must never add a failure to the recompute path.
                }
            }
        }
    }

    /// <summary>
    /// Resolves one range for the selected period, filters the snapshot once, and caches the
    /// trend, section list and page rows. Large histories are bounded to the newest records.
    /// </summary>
    private void RecomputeCore()
    {
        filterNow = DateTimeOffset.Now;
        var state = LogPeriodViewState.Create(
            period.Range(filterNow, customStart, customEnd), samples, trips, sessions, hiddenTripIds, storeUnreadable);
        currentRange = state.Range;
        filteredSamples = state.Samples;
        rangeTrips = state.Trips;
        rangeSessions = state.Sessions;
        trend = state.Trend;
        terminalState = ResolveTerminalState(state.Status);
        tripsShown = tripPageSize;
        sessionsShown = sessionPageSize;

        // The group filter owns whole record kinds, not just the section list. Terminal state
        // stays a statement about the period, so a group with no rows is an empty list, not a
        // false claim that the whole history is empty.
        filteredTrips = TripsVisibility == Visibility.Visible ? rangeTrips : Array.Empty<DetectedTrip>();
        filteredSessions = SessionsVisibility == Visibility.Visible ? rangeSessions : Array.Empty<HistoryChargingSession>();
        placeNames = HistoryInsights.GroupedChargingLocationNames(
            rangeSessions, context.SavedLocations);

        BuildChipSets();
        visibleSessions = FilterSessions(filteredSessions);
        visibleTrips = SortTrips(FilterTrips(filteredTrips));
        BuildRows();
    }

    private LogPeriodStatus ResolveTerminalState(LogPeriodStatus storeStatus)
    {
        if (storeStatus is LogPeriodStatus.HasData or LogPeriodStatus.Unreadable)
        {
            return storeStatus;
        }

        var hasContextRecord = context.Observations.Count > 0
            || context.OdometerSamples.Count > 0
            || context.FuelFills.Count > 0
            || context.BatteryHealthReadings.Count > 0
            || context.CommandAudit.Count > 0;
        var hasContextInRange = context.Observations.Any(item => currentRange.Contains(item.Timestamp))
            || context.OdometerSamples.Any(item => currentRange.Contains(item.Timestamp))
            || context.FuelFills.Any(item => currentRange.Contains(item.Date))
            || context.BatteryHealthReadings.Any(item => currentRange.Contains(item.Timestamp))
            || context.CommandAudit.Any(item => currentRange.Contains(item.Timestamp));
        return hasContextInRange
            ? LogPeriodStatus.HasData
            : hasContextRecord ? LogPeriodStatus.NothingInRange : storeStatus;
    }

    /// <summary>Date and time in the reader's culture, with the hour cycle from the format policy.</summary>
    private string When(DateTimeOffset instant)
    {
        var local = TimeZoneInfo.ConvertTime(instant, format.HomeZone);
        var clock = format.EffectiveClock == ClockCycle.TwelveHour ? "h:mm tt" : "HH:mm";
        return local.ToString("d", CultureInfo.CurrentCulture) + " " + local.ToString(clock, CultureInfo.CurrentCulture);
    }

    private void BuildRows()
    {
        tripRows = visibleTrips
            .Take(tripsShown)
            .Select(TripRow)
            .ToArray();
        sessionRows = visibleSessions
            .Take(sessionsShown)
            .Select(SessionRow)
            .ToArray();
    }

    private LogValueRow TripRow(DetectedTrip trip)
    {
        var distance = format.FormatDistance(trip.DistanceKm);
        var when = When(trip.EndedAt);
        var accessibleName = string.Format(CultureInfo.CurrentCulture,
            Text("LogTripRowName", "Trip, {0}, {1}"), when, distance);
        if (TripCost.EnergyKwh(trip.DistanceKm, trip.AverageConsumption) is { } kwh)
        {
            var energy = new AttributedEnergy(kwh, Attribution.Estimated);
            return new LogValueRow(
                distance,
                when,
                format.FormatEnergy(kwh),
                energy.Label,
                trip.Id,
                accessibleName);
        }

        return new LogValueRow(
            distance, when + " · " + Text("LogEstimatedDistance", "Estimated Distance"),
            Key: trip.Id, AccessibleName: accessibleName);
    }

    /// <summary>
    /// One table row. The end time comes only from the session's own samples; without them the row
    /// shows the start alone rather than a guessed end.
    /// </summary>
    private LogSessionRow SessionRow(HistoryChargingSession session)
    {
        var energy = HistoryInsights.SessionEnergy(session);
        var cost = ResolvedCost(session, costCurrency);
        // A session without a usable price says so rather than leaving the column blank.
        var price = cost is { } priced
            ? (format with { CurrencySymbol = priced.Currency }).FormatCurrency(priced.Amount)
            : Text("LogNotPriced", "Not priced");
        var detail = context.SessionDetails.FirstOrDefault(item => item.SessionId == session.Id);
        var lastSample = detail?.Samples is { Count: > 0 } chargeSamples
            ? chargeSamples.Max(sample => sample.Timestamp)
            : (DateTimeOffset?)null;
        var time = (session.EndedAt ?? lastSample) is { } stop && stop > session.StartedAt
            ? ClockText(session.StartedAt) + "–" + ClockText(stop)
            : ClockText(session.StartedAt);
        var hasEnergy = session.HasKnownEnergy && energy.Kwh > 0;
        var figure = hasEnergy
            ? format.FormatEnergy(energy.Kwh)
            : Text("LogUnavailable", "Unavailable");
        // The 72px cell cannot carry the full attribution label, so a sample-derived figure
        // gets the short visible suffix here and the full label in the accessible name (and
        // the detail panel), never a metered claim.
        var energyText = hasEnergy && IsSampleDerivedEnergy(session)
            ? figure + " " + Text("LogEnergyEstimatedShort", "est.")
            : figure;
        var accessibleName = string.Format(CultureInfo.CurrentCulture,
                Text("LogSessionRowName", "Charging session, {0}, {1}"),
                DayText(session.StartedAt),
                time)
            + (hasEnergy ? " · " + figure + " · " + energy.Label : string.Empty);
        return new LogSessionRow(
            DayText(session.StartedAt),
            PlaceName(session),
            energyText,
            time,
            price,
            cost is not null,
            session.Id,
            session.Id == selectedSessionId,
            session.IsActive,
            accessibleName);
    }

    private string DayText(DateTimeOffset instant) =>
        TimeZoneInfo.ConvertTime(instant, format.HomeZone).ToString("ddd d MMM", CultureInfo.CurrentCulture);

    private string ClockText(DateTimeOffset instant)
    {
        var local = TimeZoneInfo.ConvertTime(instant, format.HomeZone);
        var clock = format.EffectiveClock == ClockCycle.TwelveHour ? "h:mm tt" : "HH:mm";
        return local.ToString(clock, CultureInfo.CurrentCulture);
    }

    /// <summary>Uses only the domain's pricing resolution; no price is invented for a session.</summary>
    private AttributedCost? ResolvedCost(HistoryChargingSession session, string currency)
    {
        var cost = HistoryInsights.SessionCost(session, ratePolicy, fallbackPricePerKwh, currency);
        return cost is { } value
            && (value.Source == Attribution.Measured || value.Note is null || fallbackPricePerKwh > 0)
            ? value
            : null;
    }
}
