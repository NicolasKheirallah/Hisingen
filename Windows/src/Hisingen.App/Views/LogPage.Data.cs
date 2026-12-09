using Hisingen.App.Platform;
using System.ComponentModel;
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

public sealed partial class LogPage
{
    /// <summary>Applies telemetry samples to the shared history analytics.</summary>
    public void ApplySamples(IReadOnlyList<TelemetrySample>? values)
    {
        samples = values ?? Array.Empty<TelemetrySample>();
        storeUnreadable = false;
        SyncLoadingWithHost();
        Recompute();
        Refresh();
    }

    /// <summary>Applies inferred trips from the domain's segmentation records, read-only.</summary>
    public void ApplyTrips(IReadOnlyList<DetectedTrip>? values)
    {
        trips = values ?? Array.Empty<DetectedTrip>();
        storeUnreadable = false;
        SyncLoadingWithHost();
        Recompute();
        Refresh();
    }

    /// <summary>Applies charging sessions from the domain records, read-only.</summary>
    public void ApplyChargingSessions(IReadOnlyList<HistoryChargingSession>? values)
    {
        sessions = values ?? Array.Empty<HistoryChargingSession>();
        storeUnreadable = false;
        SyncLoadingWithHost();
        Recompute();
        Refresh();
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

    /// <summary>
    /// Resolves one range for the selected period, filters the snapshot once, and caches the
    /// trend, section list and page rows. Large histories are bounded to the newest records.
    /// </summary>
    private void Recompute()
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
        return new LogSessionRow(
            DayText(session.StartedAt),
            PlaceName(session),
            session.HasKnownEnergy && energy.Kwh > 0 ? format.FormatEnergy(energy.Kwh) : "—",
            time,
            price,
            cost is not null,
            session.Id,
            session.Id == selectedSessionId,
            session.IsActive,
            string.Format(CultureInfo.CurrentCulture,
                Text("LogSessionRowName", "Charging session, {0}, {1}"),
                DayText(session.StartedAt),
                time));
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
