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
        // An open warning that predates the range is still true of the car; it is not an empty
        // period, and the warning timeline below carries it.
        var emptyPeriod = !isLoading && terminalState == LogPeriodStatus.NothingInRange
            && !HasOpenWarning();
        // Cabin/Status cards are built from observations and health records, not sessions or
        // trips, so their groups need the summary panel even in a period with neither.
        var hasMeasuredSummary = rangeSessions.Count > 0 || rangeTrips.Count > 0
            || group is HistoryGroup.Cabin or HistoryGroup.Status or HistoryGroup.Activity;
        // A group whose records are not the period's charging summary hides the headline and
        // comparisons instead of leaving "Energy charged" over Cabin, Activity or Status lists;
        // Driving keeps a distance headline. Its scoped cards still draw in the summary panel.
        var groupHasHeadline = group is HistoryGroup.All or HistoryGroup.Charging
            or HistoryGroup.Driving or HistoryGroup.EnergyAndFuel;
        SummaryPanel.Visibility = Composed(TabItemId.HistoryOverview)
            && (emptyPeriod || hasData && hasMeasuredSummary)
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (SummaryPanel.Visibility != Visibility.Visible)
        {
            return;
        }

        SummaryHeadline.Visibility = groupHasHeadline
            ? Visibility.Visible
            : Visibility.Collapsed;

        // The summary covers the whole period; its headline follows the chosen group while the
        // cards below are scoped to the same group.
        var totals = Totals(rangeSessions, rangeTrips);
        if (group == HistoryGroup.Driving)
        {
            PeriodFigure.Style = StyleFor(
                totals.DistanceKm <= 0 ? "LogMutedDisplayStyle" : "LogPeriodFigureStyle");
            PeriodFigure.Text = format.FormatDistance(totals.DistanceKm);
            var tripCount = rangeTrips.Count;
            var trips = tripCount == 1
                ? Text("LogTripCountOne", "1 trip")
                : string.Format(CultureInfo.CurrentCulture, Text("LogTripCountMany", "{0} trips"), tripCount);
            PeriodLabel.Text = Text("LogDistanceSummaryLabel.Text", "Distance driven")
                + " · " + PeriodText + " · " + trips;
        }
        else
        {
            var energy = totals.EnergyKwh;
            var energyUnknown = rangeSessions.Count > 0 && !totals.HasKnownEnergy;
            PeriodFigure.Style = StyleFor(
                energyUnknown || energy <= 0 ? "LogMutedDisplayStyle" : "LogPeriodFigureStyle");
            PeriodFigure.Text = energyUnknown
                ? Text("LogUnavailable", "Unavailable")
                : EnergyFigureWithProvenance(format.FormatEnergy(energy), rangeSessions);
            var sessionCount = rangeSessions.Count;
            var sessions = sessionCount == 1
                ? Text("LogSessionCountOne", "1 session")
                : string.Format(CultureInfo.CurrentCulture, Text("LogSessionCountMany", "{0} sessions"), sessionCount);
            PeriodLabel.Text = Text("LogEnergyLabel.Text", "Energy charged") + " · " + PeriodText + " · " + sessions;
            // A total over only the sessions that reported energy would read as the whole period.
            if (!energyUnknown
                && PartialEnergyNote(
                    rangeSessions.Count(session => !session.HasKnownEnergy), rangeSessions.Count,
                    Text("LogEnergyPartialNote",
                        "{0} of {1} sessions have no energy reading and are not in this total.")) is { } partial)
            {
                PeriodLabel.Text += " · " + partial;
            }

            // The split is the same pure calculation the trends total uses, so home and public
            // energy cannot disagree with the figure above them.
            if (HistoryInsights.HomePublicCostSplit(
                    rangeSessions, ratePolicy, fallbackPricePerKwh, costCurrency) is { } split
                && split.TotalSessionCount > 0)
            {
                var splitFormat = string.IsNullOrWhiteSpace(split.Currency)
                    ? format
                    : format with { CurrencySymbol = split.Currency };
                static string Bucket(ChargingCostSplit.Bucket bucket, FormatPolicy money, FormatPolicy energyFormat) =>
                    energyFormat.FormatEnergy(bucket.EnergyKwh) + " (" + money.FormatCurrency(bucket.Amount) + ")";
                PeriodLabel.Text += " · " + string.Format(
                    CultureInfo.CurrentCulture,
                    Text("LogHomePublicSplit", "Home {0} · Public {1}"),
                    Bucket(split.Home, splitFormat, format),
                    Bucket(split.PublicCharging, splitFormat, format));
            }
        }

        RefreshComparisons(totals);
        RefreshDailyChart();

        // An empty period names itself in the group's own terms and offers the month. The summary
        // stays, so its figure reads as a real zero rather than a missing card.
        var noGroupRecords = group == HistoryGroup.Driving
            ? rangeTrips.Count == 0
            : rangeSessions.Count == 0;
        EmptyPeriodTitle.Text = group == HistoryGroup.Driving
            ? Text("LogNoTripsPeriod", "No trips in this period.")
            : Text("LogNoSessions", "No charging sessions in this period.");
        EmptyPeriodPanel.Visibility = groupHasHeadline && noGroupRecords
            ? Visibility.Visible : Visibility.Collapsed;
        ShowAllHistoryButton.Visibility = groupHasHeadline && emptyPeriod
            ? Visibility.Visible : Visibility.Collapsed;
        ShowAllHistoryButton.Content = period == HistoryPeriod.ThirtyDays
            ? Text("LogShowAllHistory.Text", "Show all history")
            : Text("LogShowThisMonth.Text", "Show this month");
        RefreshSummaryCards();
    }

    /// <summary>
    /// The three comparisons: this period's figure over the equal-length period immediately
    /// before it. Comparing a partial period against a whole calendar month made every figure
    /// look like a collapse; equal spans keep the comparison honest.
    /// </summary>
    private void RefreshComparisons(PeriodTotals totals)
    {
        var span = period == HistoryPeriod.All
            ? TimeSpan.Zero
            : currentRange.Duration;
        var previousStart = span > TimeSpan.Zero ? currentRange.Start - span : currentRange.Start;
        var previousEnd = currentRange.Start;
        var previousSessions = span > TimeSpan.Zero
            ? sessions.Where(session => session.StartedAt >= previousStart && session.StartedAt < previousEnd).ToArray()
            : Array.Empty<HistoryChargingSession>();
        var previousTrips = span > TimeSpan.Zero
            ? trips.Where(trip => !hiddenTripIds.Contains(trip.Id)
                && trip.EndedAt >= previousStart && trip.EndedAt < previousEnd).ToArray()
            : Array.Empty<DetectedTrip>();
        var last = Totals(previousSessions, previousTrips);
        var previousLabel = span > TimeSpan.Zero
            ? DateRangeLabel(previousStart, previousEnd)
            : Text("LogNoPreviousPeriod", "no earlier period");

        var hasComparablePrior = span > TimeSpan.Zero;
        SetComparison(CostFigure, CostLabel,
            totals.Cost is { } cost ? Money(cost, totals.Currency) : null,
            Text("LogCostLabel.Text", "Charging cost"), previousLabel,
            last.Cost is { } previousCost ? Money(previousCost, last.Currency) : null,
            hasComparablePrior);
        SetComparison(RateFigure, RateLabel,
            totals.AverageRate is { } rate ? Money(rate, totals.Currency) : null,
            Text("LogRateLabel.Text", "Average per kWh"), previousLabel,
            last.AverageRate is { } previousRate ? Money(previousRate, last.Currency) : null,
            hasComparablePrior);
        SetComparison(PerHundredFigure, PerHundredLabel,
            totals.DrivingKwhPer100Km is { } per ? format.FormatConsumption(per) : null,
            Text("LogConsumptionPer100Label.Text", "Driving consumption"), previousLabel,
            last.DrivingKwhPer100Km is { } previousPer ? format.FormatConsumption(previousPer) : null,
            hasComparablePrior);
    }

    private string DateRangeLabel(DateTimeOffset start, DateTimeOffset end)
    {
        var homeStart = TimeZoneInfo.ConvertTime(start, format.HomeZone);
        var homeEnd = TimeZoneInfo.ConvertTime(end.AddTicks(-1), format.HomeZone);
        return homeStart.ToString("d MMM", CultureInfo.CurrentCulture) + " – "
            + homeEnd.ToString("d MMM yyyy", CultureInfo.CurrentCulture);
    }

    private void SetComparison(TextBlock figure, TextBlock label, string? value, string title,
        string previousPeriod, string? previous, bool hasComparablePrior)
    {
        figure.Style = StyleFor(value is null ? "LogMutedComparisonStyle" : "LogComparisonFigureStyle");
        figure.Text = value ?? Text("LogUnavailable", "Unavailable");
        label.Text = BuildComparisonLabel(
            Text("LogComparisonLabel.Text", "{0} · {1}: {2}"),
            title, previousPeriod, previous,
            Text("LogUnavailable", "Unavailable"), hasComparablePrior);
    }

    /// <summary>
    /// Comparison sublabel. With no comparable prior period (the All range, which has no equal
    /// span before it) the sublabel is the title alone: appending "no earlier period:
    /// Unavailable" under a valid current figure read as a broken comparison.
    /// </summary>
    internal static string BuildComparisonLabel(
        string format, string title, string previousPeriod, string? previous,
        string unavailableText, bool hasComparablePrior)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(previousPeriod);
        ArgumentNullException.ThrowIfNull(unavailableText);
        return hasComparablePrior
            ? string.Format(CultureInfo.CurrentCulture, format, title, previousPeriod,
                previous ?? unavailableText)
            : title;
    }

    /// <summary>
    /// Sample-derived energy: the session's stored source is the power integration and its
    /// attributed energy is still Estimated (a wallbox total would have outranked it).
    /// </summary>
    internal static bool IsSampleDerivedEnergy(HistoryChargingSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return string.Equals(session.EnergySource, "observedPowerIntegration", StringComparison.Ordinal)
            && HistoryInsights.SessionEnergy(session).Source == Attribution.Estimated;
    }

    /// <summary>
    /// The sentence that qualifies an energy total built from only some of a period's sessions, or
    /// null when every session reported energy (or none did, which the headline shows as unavailable).
    /// </summary>
    internal static string? PartialEnergyNote(int unknownEnergySessions, int totalSessions, string format)
    {
        ArgumentNullException.ThrowIfNull(format);
        return unknownEnergySessions > 0 && unknownEnergySessions < totalSessions
            ? string.Format(CultureInfo.CurrentCulture, format, unknownEnergySessions, totalSessions)
            : null;
    }

    /// <summary>Whether any included session carries sample-derived energy.</summary>
    internal static bool IncludesSampleDerivedEnergy(IEnumerable<HistoryChargingSession> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        return sessions.Any(IsSampleDerivedEnergy);
    }

    /// <summary>
    /// The formatted figure with the Domain attribution label the detail panel shows, when any
    /// included session's energy was derived from samples rather than measured.
    /// </summary>
    internal static string EnergyFigureWithProvenance(
        string formattedEnergy, IEnumerable<HistoryChargingSession> sessions)
    {
        ArgumentNullException.ThrowIfNull(formattedEnergy);
        ArgumentNullException.ThrowIfNull(sessions);
        var derived = sessions.FirstOrDefault(IsSampleDerivedEnergy);
        return derived is null
            ? formattedEnergy
            : formattedEnergy + " · " + HistoryInsights.SessionEnergy(derived).Label;
    }

    /// <summary>Energy, distance and cost for a set of records. Only priced sessions feed the average rate.</summary>
    private PeriodTotals Totals(IReadOnlyList<HistoryChargingSession> chargeRecords, IReadOnlyList<DetectedTrip> tripRecords)
    {
        var energy = 0d;
        var pricedEnergy = 0d;
        var knownEnergy = false;
        double? cost = null;
        double? pricedCost = null;
        string? currency = null;
        var mixedCurrency = false;
        foreach (var session in chargeRecords)
        {
            var kwh = HistoryInsights.SessionEnergy(session).Kwh;
            if (!session.HasKnownEnergy && session.WallboxCost is null)
            {
                continue;
            }

            if (session.HasKnownEnergy)
            {
                knownEnergy = true;
                energy += kwh;
            }

            if (ResolvedCost(session, costCurrency) is { } priced)
            {
                var normalized = CurrencyCode.Normalize(priced.Currency, costCurrency);
                if (currency is null)
                {
                    currency = normalized;
                }
                else if (!CurrencyCode.Same(currency, normalized))
                {
                    mixedCurrency = true;
                }

                cost = (cost ?? 0) + priced.Amount;
                if (kwh > 0)
                {
                    pricedCost = (pricedCost ?? 0) + priced.Amount;
                    pricedEnergy += kwh;
                }
            }
        }

        if (mixedCurrency)
        {
            cost = null;
            currency = null;
            pricedCost = null;
        }

        var distance = tripRecords.Sum(trip => trip.DistanceKm);
        return new PeriodTotals(energy, pricedEnergy, cost, distance, knownEnergy,
            HistoryInsights.DrivingKwhPer100Km(tripRecords), currency, pricedCost);
    }

    private void RefreshLists()
    {
        // Rows carry the selected flag, so they are rebuilt whenever the selection can have changed.
        BuildRows();
        var hasData = !isLoading && terminalState == LogPeriodStatus.HasData;
        var showTrips = hasData && TripsVisibility == Visibility.Visible;
        var showSessions = hasData && SessionsVisibility == Visibility.Visible;

        TripsSection.Visibility = showTrips ? Visibility.Visible : Visibility.Collapsed;
        var filteringTrips = tripSearch.Length > 0;
        TripsEmpty.Text = filteringTrips
            ? Text("LogNoMatchingTrips", "No trips match this search.")
            : Text("LogNoTrips", "No trips in this period.");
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
        var filteringSessions = sessionSearch.Length > 0 || placeFilter != "all"
            || monthFilter != "all" || timeFilter != "all" || peakFilter != "all";
        SessionsEmpty.Text = filteringSessions
            ? Text("LogNoMatchingSessions", "No charging sessions match these filters.")
            : Text("LogNoSessions", "No charging sessions in this period.");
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
        if (context.Observations.Any(item => (currentRange.Contains(item.Timestamp)
                || IsOpenWarningInPeriod(item))
            && ObservationMatchesGroup(item.Kind) && ActivityMatches(item.Kind)))
        {
            return true;
        }

        return GroupIncludes(HistoryGroup.All, HistoryGroup.EnergyAndFuel)
                && context.FuelFills.Any(item => currentRange.Contains(item.Date))
            || GroupIncludes(HistoryGroup.All, HistoryGroup.Driving, HistoryGroup.Status)
                && context.OdometerSamples.Any(item => currentRange.Contains(item.Timestamp))
            || GroupIncludes(HistoryGroup.All, HistoryGroup.Status)
                && (context.BatteryHealthReadings.Count > 0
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
                or LogObservationKind.Tyre or LogObservationKind.Health or LogObservationKind.Other
                or LogObservationKind.Battery,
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
        PeriodPickerPanel.Visibility = Composed(TabItemId.HistoryPeriodPicker)
            ? Visibility.Visible
            : Visibility.Collapsed;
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
        RefreshReport();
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
        // A descriptive freshness line is not a stale warning. Offline is the explicit state; an
        // old reading is treated the same way so a cached snapshot does not look current.
        var staleByAge = context.LastRefreshAt is { } lastReading
            && DateTimeOffset.Now - lastReading > TimeSpan.FromMinutes(10);
        var offline = context.Offline || staleByAge;
        StaleStrip.Visibility = read && offline ? Visibility.Visible : Visibility.Collapsed;
        StaleStripText.Text = !string.IsNullOrWhiteSpace(context.StaleReason)
            ? context.StaleReason!.Trim()
            : staleByAge && !context.Offline
                ? Text("LogStaleStrip", "These readings are older than ten minutes. Refresh to check the car again.")
                : Text("LogOfflineStrip", "History is offline. Figures are the last readings stored on this device.");

        FreshnessText.Visibility = read && (offline || context.LastRefreshAt is not null)
            ? Visibility.Visible
            : Visibility.Collapsed;
        FreshnessText.Text = context.LastRefreshAt is { } refresh
            ? Text("LogLastChecked", "Last checked: ") + When(refresh)
            : context.StaleReason?.Trim() ?? Text("LogFreshnessUnavailable",
                "Refresh time is not reported by this vehicle.");

        // The stored range is no longer truncated at 3,000 rows. Page sizes bound what is drawn,
        // so a large range must not claim that older rows were silently dropped.
        TruncationNotice.Visibility = Visibility.Collapsed;

        var emptyPeriod = !isLoading && terminalState == LogPeriodStatus.NothingInRange
            && !HasOpenWarning();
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
