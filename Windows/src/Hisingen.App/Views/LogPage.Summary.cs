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
    private void Refresh()
    {
        SyncChoices();
        UpdateStatePanels();
    }

    private void RefreshSummary()
    {
        var hasData = !isLoading && terminalState == LogPeriodStatus.HasData;
        var emptyPeriod = !isLoading && terminalState == LogPeriodStatus.NothingInRange;
        var hasMeasuredSummary = rangeSessions.Count > 0 || rangeTrips.Count > 0;
        SummaryPanel.Visibility = emptyPeriod || hasData && hasMeasuredSummary
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (SummaryPanel.Visibility != Visibility.Visible)
        {
            return;
        }

        // The summary covers the whole period; the group filter only narrows the lists below it.
        var totals = Totals(rangeSessions, rangeTrips);
        var energy = totals.EnergyKwh;
        var energyUnknown = rangeSessions.Count > 0 && !totals.HasKnownEnergy;
        PeriodFigure.Style = StyleFor(
            energyUnknown || energy <= 0 ? "LogMutedDisplayStyle" : "LogPeriodFigureStyle");
        PeriodFigure.Text = energyUnknown
            ? Text("LogUnavailable", "Unavailable")
            : format.FormatEnergy(energy);
        var sessionCount = rangeSessions.Count;
        var sessions = sessionCount == 1
            ? Text("LogSessionCountOne", "1 session")
            : string.Format(CultureInfo.CurrentCulture, Text("LogSessionCountMany", "{0} sessions"), sessionCount);
        PeriodLabel.Text = Text("LogEnergyLabel.Text", "Energy charged") + " · " + PeriodText + " · " + sessions;

        RefreshComparisons(totals);
        RefreshDailyChart();

        // An empty period names itself and offers the month. The summary stays, so the figure reads as a real zero.
        var noSessions = rangeSessions.Count == 0;
        EmptyPeriodPanel.Visibility = noSessions ? Visibility.Visible : Visibility.Collapsed;
        ShowAllHistoryButton.Visibility = emptyPeriod ? Visibility.Visible : Visibility.Collapsed;
        ShowAllHistoryButton.Content = period == HistoryPeriod.ThirtyDays
            ? Text("LogShowAllHistory.Text", "Show all history")
            : Text("LogShowThisMonth.Text", "Show this month");
    }

    /// <summary>
    /// The three comparisons: this period's figure over the previous calendar month's figure.
    /// A figure that cannot be known reads as unavailable, never as zero.
    /// </summary>
    private void RefreshComparisons(PeriodTotals totals)
    {
        var anchor = period == HistoryPeriod.All ? filterNow : currentRange.End.AddTicks(-1);
        var local = TimeZoneInfo.ConvertTime(anchor, format.HomeZone);
        var previous = new DateTime(local.Year, local.Month, 1).AddMonths(-1);
        var previousKey = previous.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var previousSessions = sessions
            .Where(session => MonthKeyOf(session.StartedAt) == previousKey).ToArray();
        var previousTrips = trips
            .Where(trip => !hiddenTripIds.Contains(trip.Id) && MonthKeyOf(trip.EndedAt) == previousKey).ToArray();
        var last = Totals(previousSessions, previousTrips);
        var monthName = previous.ToString("MMMM", CultureInfo.CurrentCulture);

        SetComparison(CostFigure, CostLabel, totals.Cost is { } cost ? format.FormatCurrency(cost) : null,
            Text("LogCostLabel.Text", "Charging cost"), monthName,
            last.Cost is { } previousCost ? format.FormatCurrency(previousCost) : null);
        SetComparison(RateFigure, RateLabel, totals.AverageRate is { } rate ? format.FormatCurrency(rate) : null,
            Text("LogRateLabel.Text", "Average per kWh"), monthName,
            last.AverageRate is { } previousRate ? format.FormatCurrency(previousRate) : null);
        SetComparison(PerHundredFigure, PerHundredLabel,
            totals.PerHundredKm is { } per ? format.FormatEnergy(per) : null,
            Text("LogPer100Label.Text", "Per 100 km"), monthName,
            last.PerHundredKm is { } previousPer ? format.FormatEnergy(previousPer) : null);
    }

    private void SetComparison(TextBlock figure, TextBlock label, string? value, string title, string monthName, string? previous)
    {
        figure.Style = StyleFor(value is null ? "LogMutedComparisonStyle" : "LogComparisonFigureStyle");
        figure.Text = value ?? Text("LogUnavailable", "Unavailable");
        var previousText = previous ?? Text("LogUnavailable", "Unavailable");
        label.Text = string.Format(CultureInfo.CurrentCulture,
            Text("LogComparisonLabel.Text", "{0} · {1} {2}"), title, monthName, previousText);
    }

    /// <summary>Energy, distance and cost for a set of records. Only priced sessions feed the average rate.</summary>
    private PeriodTotals Totals(IReadOnlyList<HistoryChargingSession> chargeRecords, IReadOnlyList<DetectedTrip> tripRecords)
    {
        var energy = 0d;
        var pricedEnergy = 0d;
        var knownEnergy = false;
        double? cost = null;
        foreach (var session in chargeRecords)
        {
            if (!session.HasKnownEnergy)
            {
                continue;
            }

            var kwh = HistoryInsights.SessionEnergy(session).Kwh;
            knownEnergy = true;
            energy += kwh;
            if (ResolvedCost(session, format.CurrencySymbol) is { } priced)
            {
                cost = (cost ?? 0) + priced.Amount;
                pricedEnergy += Math.Max(0, kwh);
            }
        }

        var distance = tripRecords.Sum(trip => trip.DistanceKm);
        return new PeriodTotals(energy, pricedEnergy, cost, distance, knownEnergy);
    }

    /// <summary>The calendar month of an instant in the reader's zone, as yyyy-MM.</summary>
    private string MonthKeyOf(DateTimeOffset instant) =>
        TimeZoneInfo.ConvertTime(instant, format.HomeZone).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private void RefreshLists()
    {
        // Rows carry the selected flag, so they are rebuilt whenever the selection can have changed.
        BuildRows();
        var hasData = !isLoading && terminalState == LogPeriodStatus.HasData;
        var activityAllowsTrips = activityFilter is "all" or "trips";
        var activityAllowsSessions = activityFilter is "all" or "charging";
        var showTrips = hasData && TripsVisibility == Visibility.Visible && activityAllowsTrips;
        var showSessions = hasData && SessionsVisibility == Visibility.Visible && activityAllowsSessions;

        TripsSection.Visibility = showTrips ? Visibility.Visible : Visibility.Collapsed;
        TripsEmpty.Visibility = visibleTrips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TripItems.ItemsSource = tripRows;
        TripMoreButton.Visibility = visibleTrips.Count > tripsShown ? Visibility.Visible : Visibility.Collapsed;
        TripMoreCount.Text = MoreCount(tripRows.Count, visibleTrips.Count);
        TripSearchCount.Text = MoreCount(visibleTrips.Count, filteredTrips.Count);
        TripRestoreButton.Visibility = hiddenTripIds.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshTripDetail();

        SessionsSection.Visibility = showSessions ? Visibility.Visible : Visibility.Collapsed;
        SessionFilterPanel.Visibility = showSessions && filteredSessions.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        SessionsEmpty.Visibility = visibleSessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionItems.ItemsSource = sessionRows;
        SessionMoreButton.Visibility = visibleSessions.Count > sessionsShown ? Visibility.Visible : Visibility.Collapsed;
        SessionMoreCount.Text = MoreCount(sessionRows.Count, visibleSessions.Count);
        SessionSearchCount.Text = MoreCount(visibleSessions.Count, filteredSessions.Count);
        RefreshSessionDetail();

        // Energy & Fuel, Cabin, Activity and Status have no top-level page records, but their
        // observed sections can hold rows supplied by the host. The empty line says so.
        var recordedGroup = group is HistoryGroup.All or HistoryGroup.Driving or HistoryGroup.Charging;
        var periodRead = terminalState is LogPeriodStatus.HasData or LogPeriodStatus.NothingInRange;
        var showGroupEmpty = !isLoading
            && !showTrips
            && !showSessions
            && !HasVisibleContextRows()
            && (recordedGroup ? hasData : periodRead);
        GroupEmpty.Visibility = showGroupEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool HasVisibleContextRows()
    {
        if (context.Observations.Any(item => currentRange.Contains(item.Timestamp)
            && ObservationMatchesGroup(item.Kind) && ActivityMatches(item.Kind)))
        {
            return true;
        }

        return GroupIncludes(HistoryGroup.All, HistoryGroup.EnergyAndFuel)
                && context.FuelFills.Any(item => currentRange.Contains(item.Date))
            || GroupIncludes(HistoryGroup.All, HistoryGroup.Driving, HistoryGroup.Status)
                && context.OdometerSamples.Any(item => currentRange.Contains(item.Timestamp))
            || GroupIncludes(HistoryGroup.All, HistoryGroup.Status)
                && (context.BatteryHealthReadings.Any(item => currentRange.Contains(item.Timestamp))
                    || context.CommandAudit.Any(item => currentRange.Contains(item.Timestamp))
                    || context.Coverage is not null
                    || !string.IsNullOrWhiteSpace(context.DataConfidenceNote));
    }

    private bool ObservationMatchesGroup(LogObservationKind kind)
    {
        if (group == HistoryGroup.All)
        {
            return true;
        }

        return group switch
        {
            HistoryGroup.Cabin => kind is LogObservationKind.AirCleaning
                or LogObservationKind.AirQuality or LogObservationKind.CabinTemperature,
            HistoryGroup.Status => kind is LogObservationKind.Warning or LogObservationKind.Activity
                or LogObservationKind.Tyre or LogObservationKind.Health or LogObservationKind.Other,
            HistoryGroup.EnergyAndFuel => kind == LogObservationKind.Fuel,
            HistoryGroup.Activity => kind is LogObservationKind.Warning or LogObservationKind.Activity
                or LogObservationKind.Other,
            _ => false
        };
    }

    private bool GroupIncludes(params HistoryGroup[] accepted) =>
        accepted.Contains(group);

    private static string MoreCount(int shown, int total) =>
        string.Format(CultureInfo.CurrentCulture, Text("LogShowMoreCount", "{0} of {1}"), shown, total);

    private void UpdateStatePanels()
    {
        LoadingPanel.Visibility = LoadingVisibility;
        NeverRecordedPanel.Visibility = !isLoading && terminalState == LogPeriodStatus.NeverRecorded
            ? Visibility.Visible
            : Visibility.Collapsed;
        UnreadablePanel.Visibility = !isLoading && terminalState == LogPeriodStatus.Unreadable
            ? Visibility.Visible
            : Visibility.Collapsed;
        RefreshHeaderState();
        RefreshSummary();
        RefreshLists();
        RefreshCharts();
        RefreshObservedSections();
        RefreshExportState();
        RefreshFooter();
    }

    /// <summary>The retention note names the number only when the shell has supplied it.</summary>
    private void RefreshFooter()
    {
        RetentionText.Text = historyRetentionDays is { } days && days > 0
            ? string.Format(CultureInfo.CurrentCulture, Text("LogRetentionNote.Text", "History is kept on this PC for {0} days."), days)
            : Text("LogRetentionNoteUnknown.Text", "History is kept on this PC.");
    }

    private void RefreshHeaderState()
    {
        var read = terminalState is LogPeriodStatus.HasData or LogPeriodStatus.NothingInRange;
        StaleStrip.Visibility = context.Offline || !string.IsNullOrWhiteSpace(context.StaleReason)
            ? Visibility.Visible
            : Visibility.Collapsed;
        StaleStripText.Text = string.IsNullOrWhiteSpace(context.StaleReason)
            ? Text("LogOfflineStrip", "History is offline. Figures are the last readings stored on this device.")
            : context.StaleReason!.Trim();

        var stale = !string.IsNullOrWhiteSpace(context.StaleReason) || context.Offline;
        FreshnessText.Visibility = read && (stale || context.LastRefreshAt is not null)
            ? Visibility.Visible
            : Visibility.Collapsed;
        FreshnessText.Text = context.LastRefreshAt is { } refresh
            ? Text("LogLastChecked", "Last checked: ") + When(refresh)
            : Text("LogFreshnessUnavailable", "Refresh time is not reported by this vehicle.");

        // Only a range that actually reached the cap has hidden rows. Stored totals outside the
        // range say nothing about what this view drew.
        var capped = filteredSamples.Count >= MaxRows
            || rangeTrips.Count >= MaxRows
            || rangeSessions.Count >= MaxRows;
        TruncationNotice.Visibility = capped ? Visibility.Visible : Visibility.Collapsed;
        if (capped)
        {
            TruncationText.Text = string.Format(
                CultureInfo.CurrentCulture,
                Text("LogTruncated", "This view is limited to the newest {0} records of each kind; older rows in the range are not shown."),
                MaxRows);
        }

        var emptyPeriod = !isLoading && terminalState == LogPeriodStatus.NothingInRange;
        EmptyRangeDetail.Visibility = emptyPeriod ? Visibility.Visible : Visibility.Collapsed;
        if (emptyPeriod)
        {
            var outside = samples.Count + trips.Count + sessions.Count;
            EmptyRangeDetail.Text = string.Format(
                CultureInfo.CurrentCulture,
                Text("LogEmptyRangeDetail", "{0} records are stored outside {1}."),
                outside,
                PeriodText);
        }
    }
}
