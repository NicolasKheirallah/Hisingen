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

/// <summary>One underlined choice in the period or group row.</summary>
public sealed class LogChoice : INotifyPropertyChanged
{
    private bool isSelected;

    public LogChoice(string title, object value)
    {
        Title = title;
        Value = value;
    }

    public string Title { get; }

    public object Value { get; }

    public bool IsSelected => isSelected;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Always notifies, even when the value is unchanged, so a radio button the reader has just
    /// checked without the page accepting the choice is put back to the page's state.
    /// </summary>
    public void SetSelected(bool value)
    {
        isSelected = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
    }
}

/// <summary>
/// A read-only spec row. The figure sits over its label; an optional second figure and label sit
/// at the trailing edge. An empty figure means the reading is unknown and draws as a muted dash.
/// </summary>
public sealed record LogValueRow(string Figure, string Label, string Trailing = "", string TrailingLabel = "", string Key = "")
{
    public Visibility FigureVisibility => Figure.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility MissingVisibility => Figure.Length > 0 ? Visibility.Collapsed : Visibility.Visible;

    public Visibility TrailingVisibility => Trailing.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>One charging session as a table row: date, place, energy, time and price, in that order.</summary>
public sealed record LogSessionRow(
    string Date,
    string Place,
    string Energy,
    string Time,
    string Price,
    bool PriceKnown,
    string Key,
    bool Selected)
{
    public Visibility SelectedVisibility => Selected ? Visibility.Visible : Visibility.Collapsed;

    public Visibility PricedVisibility => PriceKnown ? Visibility.Visible : Visibility.Collapsed;

    public Visibility UnpricedVisibility => PriceKnown ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>
/// The evidence-first Log surface. Every readout reads from a snapshot applied through the
/// Apply* methods and filtered once per change; the page never invents a reading or a state.
/// </summary>
public sealed partial class LogPage : Page
{
    private const int MaxRows = LogPeriodViewState.MaxRows;
    private const int PageSize = 8;
    private static string NotReported => Text("LogNotReported", "Not reported by this vehicle");

    private static readonly ElectricityRatePolicy NeutralPolicy =
        new(ElectricityRateMode.Fixed, 0, 0, IncludesVAT: false);

    private IReadOnlyList<TelemetrySample> samples = Array.Empty<TelemetrySample>();
    private IReadOnlyList<DetectedTrip> trips = Array.Empty<DetectedTrip>();
    private IReadOnlyList<HistoryChargingSession> sessions = Array.Empty<HistoryChargingSession>();

    // Cached filtered view: the range is resolved once per change and every readout reads these.
    private HistoryRange currentRange;
    private DateTimeOffset filterNow = DateTimeOffset.Now;
    private DateTimeOffset? customStart;
    private DateTimeOffset? customEnd;
    private IReadOnlyList<TelemetrySample> filteredSamples = Array.Empty<TelemetrySample>();
    private IReadOnlyList<EfficiencyPoint> trend = Array.Empty<EfficiencyPoint>();
    private IReadOnlyList<DetectedTrip> rangeTrips = Array.Empty<DetectedTrip>();
    private IReadOnlyList<HistoryChargingSession> rangeSessions = Array.Empty<HistoryChargingSession>();
    private IReadOnlyList<DetectedTrip> filteredTrips = Array.Empty<DetectedTrip>();
    private IReadOnlyList<HistoryChargingSession> filteredSessions = Array.Empty<HistoryChargingSession>();
    private IReadOnlyList<DetectedTrip> visibleTrips = Array.Empty<DetectedTrip>();
    private IReadOnlyList<HistoryChargingSession> visibleSessions = Array.Empty<HistoryChargingSession>();

    private IReadOnlyList<LogValueRow> tripRows = Array.Empty<LogValueRow>();
    private IReadOnlyList<LogSessionRow> sessionRows = Array.Empty<LogSessionRow>();

    private HistoryPeriod period = HistoryPeriod.ThirtyDays;
    private HistoryGroup group = HistoryGroup.All;
    private LogPeriodStatus terminalState = LogPeriodStatus.NeverRecorded;
    private bool isLoading;
    private bool storeUnreadable;
    private int? historyRetentionDays;
    private readonly string defaultUnreadableReason;
    private int tripsShown = PageSize;
    private int sessionsShown = PageSize;
    private FormatPolicy format = CreateFormat();

    private readonly List<LogChoice> periodChoices = BuildPeriodChoices();
    private readonly List<LogChoice> groupChoices = BuildGroupChoices();

    // View state only. Purpose and visibility changes ask the host to persist; they never write.
    private readonly HashSet<string> hiddenTripIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> tripPurposes = new(StringComparer.Ordinal);
    private LogHistoryContext context = new();
    private string sessionSearch = string.Empty;
    private string tripSearch = string.Empty;
    private string placeFilter = "all";
    private string monthFilter = "all";
    private string timeFilter = "all";
    private string peakFilter = "all";
    private string activityFilter = "all";
    private int tripSort;
    private int distanceGranularity;
    private int exportScope = 1;
    private int exportFormat;
    private Button? shareButton;
    private CheckBox? shareLocationCheck;
    private string selectedSessionId = string.Empty;
    private string selectedTripId = string.Empty;

    private readonly LogChartCard efficiencyCard = new();
    private readonly LogChartCard monthlyEnergyCard = new();
    private readonly LogChartCard monthlyCostCard = new();
    private readonly LogChartCard peakPowerCard = new();
    private readonly LogChartCard chargingTimeCard = new();
    private readonly LogChartCard locationEnergyCard = new();
    private readonly LogChartCard consumptionTemperatureCard = new();
    private readonly LogChartCard distanceCard = new();
    private readonly LogChartCard odometerCard = new();
    private readonly LogChartCard monthlyMileageCard = new();
    private readonly LogChartCard drivingPatternCard = new();
    private readonly LogChartCard batteryHealthCard = new();
    private readonly LogChartCard sessionCurveCard = new();
    private readonly LogChartCard sessionCurrentCard = new();
    private readonly LogChartCard sessionVoltageCard = new();
    private readonly Dictionary<string, LogObservationSection> observedSections = new(StringComparer.Ordinal);

    /// <summary>Totals for one set of records. Unknown values stay null; the average uses only priced energy.</summary>
    private sealed record PeriodTotals(
        double EnergyKwh,
        double PricedKwh,
        double? Cost,
        double DistanceKm,
        bool HasKnownEnergy)
    {
        public double? AverageRate => Cost is { } total && PricedKwh > 0 ? total / PricedKwh : null;

        public double? PerHundredKm => DistanceKm > 0 && EnergyKwh > 0 ? EnergyKwh / DistanceKm * 100 : null;
    }

    public LogPage()
    {
        InitializeComponent();
        defaultUnreadableReason = UnreadableReason.Text;
        AutomationProperties.SetName(PeriodChoices, Text("LogPeriodFilterLabel.Text", "Period"));
        AutomationProperties.SetName(GroupChoices, Text("LogGroupFilterLabel.Text", "Group"));
        SessionSearchBox.PlaceholderText = Text("LogSessionSearchPlaceholder", "Place or date");
        TripSearchBox.PlaceholderText = Text("LogTripSearchPlaceholder", "Date, distance or place");
        SessionPlaceLabel.Text = Text("LogFilterPlace", "Place");
        SessionMonthLabel.Text = Text("LogFilterMonth", "Month");
        SessionTimeLabel.Text = Text("LogFilterTime", "Time of day");
        SessionPriceFilterLabel.Text = Text("LogFilterPrice", "Price");
        CustomRangeFlyout.Closed += (_, _) => SyncChoices();
        BuildNavigationMenus();
        BuildObservedSections();
        AutomationProperties.SetLiveSetting(ExportStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(ExportAvailability, AutomationLiveSetting.Polite);
        BuildShareButton();
        Recompute();
        Refresh();
    }

    public ViewNavigation Navigation { get; private set; } = ViewNavigation.Initial;

    public event EventHandler<ViewSurface>? NavigateRequested;

    /// <summary>Kept for the shell's wiring. Log no longer carries a Settings link, so it is not raised.</summary>
#pragma warning disable CS0067
    public event EventHandler<string>? SettingsRequested;
#pragma warning restore CS0067

    /// <summary>Raised by the unreadable state's Refresh action so the shell can re-read history.</summary>
    public event EventHandler? HistoryRefreshRequested;

    /// <summary>A purpose the reader chose. The host owns persistence; the page only asks.</summary>
    public event EventHandler<(string TripId, string Purpose)>? TripPurposeRequested;

    /// <summary>A hide or restore the reader chose. The host owns persistence; the page only asks.</summary>
    public event EventHandler<(string TripId, bool Hidden)>? TripVisibilityRequested;

    /// <summary>
    /// The owning window's handle. The file picker needs it; without it exports report that a
    /// window is required instead of silently failing.
    /// </summary>
    public nint WindowHandle { get; set; }

    public IReadOnlyList<LogChoice> PeriodChoiceItems => periodChoices;

    public IReadOnlyList<LogChoice> GroupChoiceItems => groupChoices;

    public IReadOnlyList<LogValueRow> TripRows => tripRows;

    public IReadOnlyList<LogSessionRow> SessionRows => sessionRows;

    /// <summary>
    /// The sample retention the reader chose, in days. The shell supplies it; while it is unset the
    /// footer names no number rather than guessing one.
    /// </summary>
    public int? HistoryRetentionDays
    {
        get => historyRetentionDays;
        set
        {
            historyRetentionDays = value;
            RefreshFooter();
        }
    }

    public bool IsLoading
    {
        get => isLoading;
        set
        {
            if (isLoading == value)
            {
                return;
            }

            isLoading = value;
            UpdateStatePanels();
        }
    }

    public Visibility LoadingVisibility => isLoading ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Applies the locale, units and clock preference before any date or figure is formatted.</summary>
    public void ApplyFormatPolicy(FormatPolicy? policy)
    {
        format = policy ?? CreateFormat();
        Recompute();
        Refresh();
    }

    /// <summary>
    /// Applies optional readings the shell read from the history store. Every member left unset
    /// renders as an explicit absence, never as a fabricated value.
    /// </summary>
    public void ApplyHistoryContext(LogHistoryContext? value)
    {
        context = value ?? new LogHistoryContext();
        Recompute();
        Refresh();
    }

    /// <summary>Trips belong to Driving; charging sessions belong to Charging; All shows both.</summary>
    public Visibility TripsVisibility => group is HistoryGroup.All or HistoryGroup.Driving
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility SessionsVisibility => group is HistoryGroup.All or HistoryGroup.Charging
        ? Visibility.Visible
        : Visibility.Collapsed;

    private static FormatPolicy CreateFormat() =>
        new(LocaleCatalog.Resolve(CultureInfo.CurrentUICulture.Name));

    private static string Text(string key, string fallback) => AppStrings.Get(key, fallback);

    // The five compact labels remain first so the common choices fit; the wider source groups
    // follow and the XAML row scrolls horizontally when a narrow window needs more room.
    private static List<LogChoice> BuildPeriodChoices() =>
    [
        new(Text("LogPeriodWeek.Text", "Week"), HistoryPeriod.SevenDays),
        new(Text("LogPeriodMonth.Text", "Month"), HistoryPeriod.ThirtyDays),
        new(Text("LogPeriodQuarter.Text", "90 days"), HistoryPeriod.NinetyDays),
        new(Text("LogPeriodYear.Text", "Year"), HistoryPeriod.OneYear),
        new(Text("LogPeriodAll.Text", "All"), HistoryPeriod.All),
        new(Text("LogPeriodCustom.Text", "Custom…"), HistoryPeriod.Custom)
    ];

    private static List<LogChoice> BuildGroupChoices() =>
    [
        new(Text("LogGroupAll.Text", "All"), HistoryGroup.All),
        new(Text("LogGroupCharging.Text", "Charging"), HistoryGroup.Charging),
        new(Text("LogGroupDriving.Text", "Driving"), HistoryGroup.Driving),
        new(Text("LogGroupEnergyAndFuel.Text", "Energy & Fuel"), HistoryGroup.EnergyAndFuel),
        new(Text("LogGroupClimate.Text", "Climate"), HistoryGroup.Cabin),
        new(Text("LogGroupActivity.Text", "Activity"), HistoryGroup.Activity),
        new(Text("LogGroupStatus.Text", "Status"), HistoryGroup.Status)
    ];

    /// <summary>The span the figures cover, in the reader's zone. All has no fixed span, so it keeps its name.</summary>
    private string PeriodText
    {
        get
        {
            if (period == HistoryPeriod.All)
            {
                return periodChoices.First(choice => (HistoryPeriod)choice.Value == period).Title;
            }

            var start = TimeZoneInfo.ConvertTime(currentRange.Start, format.HomeZone);
            var last = TimeZoneInfo.ConvertTime(currentRange.End.AddTicks(-1), format.HomeZone);
            return start.ToString("d MMM", CultureInfo.CurrentCulture) + " – "
                + last.ToString("d MMM yyyy", CultureInfo.CurrentCulture);
        }
    }

    private Style StyleFor(string key) =>
        Resources.TryGetValue(key, out var local) && local is Style page
            ? page
            : (Style)Application.Current.Resources[key];

    /// <summary>Applies telemetry samples to the shared history analytics.</summary>
    public void ApplySamples(IReadOnlyList<TelemetrySample>? values)
    {
        samples = values ?? Array.Empty<TelemetrySample>();
        storeUnreadable = false;
        Recompute();
        Refresh();
    }

    /// <summary>Applies inferred trips from the domain's segmentation records, read-only.</summary>
    public void ApplyTrips(IReadOnlyList<DetectedTrip>? values)
    {
        trips = values ?? Array.Empty<DetectedTrip>();
        storeUnreadable = false;
        Recompute();
        Refresh();
    }

    /// <summary>Applies charging sessions from the domain records, read-only.</summary>
    public void ApplyChargingSessions(IReadOnlyList<HistoryChargingSession>? values)
    {
        sessions = values ?? Array.Empty<HistoryChargingSession>();
        storeUnreadable = false;
        Recompute();
        Refresh();
    }

    /// <summary>A read failure is a third state, never an empty history and never a zero reading.</summary>
    public void ApplyHistoryReadError(string? reason)
    {
        storeUnreadable = true;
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
        tripsShown = PageSize;
        sessionsShown = PageSize;

        // The group filter owns whole record kinds, not just the section list. Terminal state
        // stays a statement about the period, so a group with no rows is an empty list, not a
        // false claim that the whole history is empty.
        filteredTrips = TripsVisibility == Visibility.Visible ? rangeTrips : Array.Empty<DetectedTrip>();
        filteredSessions = SessionsVisibility == Visibility.Visible ? rangeSessions : Array.Empty<HistoryChargingSession>();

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
        if (TripCost.EnergyKwh(trip.DistanceKm, trip.AverageConsumption) is { } kwh)
        {
            var energy = new AttributedEnergy(kwh, Attribution.Estimated);
            return new LogValueRow(
                distance,
                when,
                format.FormatEnergy(kwh),
                energy.Label,
                trip.Id);
        }

        return new LogValueRow(
            distance, when + " · " + Text("LogEstimatedDistance", "Estimated Distance"), Key: trip.Id);
    }

    /// <summary>
    /// One table row. The end time comes only from the session's own samples; without them the row
    /// shows the start alone rather than a guessed end.
    /// </summary>
    private LogSessionRow SessionRow(HistoryChargingSession session)
    {
        var energy = HistoryInsights.SessionEnergy(session);
        var cost = ResolvedCost(session, format.CurrencySymbol);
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
            session.Id == selectedSessionId);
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
    private static AttributedCost? ResolvedCost(HistoryChargingSession session, string currency)
    {
        var cost = HistoryInsights.SessionCost(session, NeutralPolicy, fallbackPricePerKwh: 0, currency);
        return cost is { } value && (value.Source == Attribution.Measured || value.Note is null)
            ? value
            : null;
    }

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

    // ------------------------------------------------------------------------ daily energy chart

    /// <summary>
    /// One bar per day of the period, quiet days left empty. A period longer than about three months
    /// is grouped into seven-day bars so the bars stay legible.
    /// </summary>
    private void RefreshDailyChart()
    {
        var chartVisible = FunctionalUxPresentation.IsHistoryChartVisible(
            group, FunctionalUxSectionIds.ChargingHistory,
            rangeSessions.Any(session => session.HasKnownEnergy));
        DailyEnergyChart.Visibility = chartVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!chartVisible)
        {
            DailyEnergyChart.Render(null);
            return;
        }

        HistoryChartSpec? spec = null;
        DateTime startDay;
        DateTime endDay;
        if (period == HistoryPeriod.All)
        {
            if (rangeSessions.Count > 0)
            {
                startDay = rangeSessions.Min(session => TimeZoneInfo.ConvertTime(session.StartedAt, format.HomeZone).Date);
                endDay = rangeSessions.Max(session => TimeZoneInfo.ConvertTime(session.StartedAt, format.HomeZone).Date);
            }
            else
            {
                DailyEnergyChart.Render(null);
                return;
            }
        }
        else
        {
            startDay = TimeZoneInfo.ConvertTime(currentRange.Start, format.HomeZone).Date;
            endDay = TimeZoneInfo.ConvertTime(currentRange.End.AddTicks(-1), format.HomeZone).Date;
        }

        var days = (endDay - startDay).Days + 1;
        if (days > 0)
        {
            var weekly = days > 92;
            var step = weekly ? 7 : 1;
            var buckets = new double[(days + step - 1) / step];
            foreach (var session in rangeSessions)
            {
                if (!session.HasKnownEnergy)
                {
                    continue;
                }

                var offset = (TimeZoneInfo.ConvertTime(session.StartedAt, format.HomeZone).Date - startDay).Days;
                if (offset < 0 || offset >= days)
                {
                    continue;
                }

                buckets[offset / step] += HistoryInsights.SessionEnergy(session).Kwh;
            }

            var points = buckets.Select((value, index) => new HistoryChartPoint(index, value)).ToArray();
            spec = new HistoryChartSpec(
                Text(weekly ? "LogWeeklyEnergyName.Text" : "LogDailyEnergyName.Text",
                    weekly ? "Energy charged per week" : "Energy charged per day"),
                Text(weekly ? "LogWeeklyEnergyCaption.Text" : "LogDailyEnergyCaption.Text",
                    weekly
                        ? "Each bar is the energy charged in seven days from the start of the period."
                        : "Each bar is the energy charged that day. Days without a session are empty."),
                HistoryChartKind.Bars,
                new HistoryChartSeries[] { new(Text("LogEnergyLabel.Text", "Energy charged"), points) },
                Array.Empty<HistoryChartBand>(),
                index => startDay.AddDays(Math.Round(index) * step).ToString("d MMM", CultureInfo.CurrentCulture),
                value => format.FormatEnergy(value),
                string.Join("\n", points.Select(point => startDay.AddDays(Math.Round(point.X) * step)
                    .ToString("d", CultureInfo.CurrentCulture) + " · " + format.FormatEnergy(point.Y))));
        }

        DailyEnergyChart.Render(spec);
    }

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

    private void SelectPeriod(HistoryPeriod selected)
    {
        period = selected;
        Recompute();
        Refresh();
    }

    private void SelectGroup(HistoryGroup selected)
    {
        group = selected;
        Recompute();
        Refresh();
    }

    private void OnPeriodChoiceClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LogChoice { Value: HistoryPeriod selected } } anchor)
        {
            return;
        }

        if (selected == HistoryPeriod.Custom)
        {
            // The range is only chosen once it is applied; the flyout's close puts the row back.
            CustomRangeFlyout.ShowAt(anchor);
            return;
        }

        SelectPeriod(selected);
    }

    private void OnGroupChoiceClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LogChoice { Value: HistoryGroup selected } })
        {
            SelectGroup(selected);
        }
    }

    private void OnCustomRangeOpening(object? sender, object e)
    {
        var now = DateTimeOffset.Now;
        CustomFromPicker.SelectedDate = customStart ?? now.AddDays(-30);
        CustomToPicker.SelectedDate = customEnd ?? now;
        ApplyCustomBounds();
        ValidateCustomRange();
    }

    private void OnCustomDatesChanged(DatePicker sender, DatePickerSelectedValueChangedEventArgs args) =>
        ValidateCustomRange();

    /// <summary>
    /// Bounds come from the stored history rather than a guessed calendar limit. A date outside
    /// the recorded span is refused with a reason; an empty history keeps every date selectable.
    /// </summary>
    private void ApplyCustomBounds()
    {
        var stamps = samples.Select(sample => sample.Timestamp)
            .Concat(trips.Select(trip => trip.EndedAt))
            .Concat(sessions.Select(session => session.StartedAt))
            .ToArray();
        if (stamps.Length == 0)
        {
            return;
        }

        try
        {
            CustomFromPicker.MinYear = TimeZoneInfo.ConvertTime(stamps.Min(), format.HomeZone).DateTime;
            CustomFromPicker.MaxYear = TimeZoneInfo.ConvertTime(stamps.Max(), format.HomeZone).DateTime;
            CustomToPicker.MinYear = CustomFromPicker.MinYear;
            CustomToPicker.MaxYear = CustomFromPicker.MaxYear;
        }
        catch (Exception)
        {
            // Some WinUI builds reject a year outside their supported range; validation still holds.
        }
    }

    /// <summary>A range that ends before it starts shows a muted line and keeps Apply off.</summary>
    private bool ValidateCustomRange()
    {
        var from = CustomFromPicker.SelectedDate;
        var to = CustomToPicker.SelectedDate;
        var ordered = from is null || to is null || from.Value.Date <= to.Value.Date;
        CustomRangeError.Visibility = ordered ? Visibility.Collapsed : Visibility.Visible;
        CustomApplyButton.IsEnabled = ordered && from is not null && to is not null;
        return CustomApplyButton.IsEnabled;
    }

    private void CustomApplyClick(object sender, RoutedEventArgs e)
    {
        if (!ValidateCustomRange())
        {
            return;
        }

        customStart = CustomFromPicker.SelectedDate;
        customEnd = CustomToPicker.SelectedDate;
        SelectPeriod(HistoryPeriod.Custom);
        CustomRangeFlyout.Hide();
    }

    private void RefreshHistoryClick(object sender, RoutedEventArgs e)
    {
        HistoryRefreshRequested?.Invoke(this, EventArgs.Empty);
        Refresh();
    }

    // An empty period offers the month; from the month it widens to all history.
    private void ShowAllHistoryClick(object sender, RoutedEventArgs e) =>
        SelectPeriod(period == HistoryPeriod.ThirtyDays ? HistoryPeriod.All : HistoryPeriod.ThirtyDays);

    private void TripMoreClick(object sender, RoutedEventArgs e)
    {
        tripsShown += PageSize;
        BuildRows();
        Refresh();
    }

    private void SessionMoreClick(object sender, RoutedEventArgs e)
    {
        sessionsShown += PageSize;
        BuildRows();
        Refresh();
    }

    private void OpenNowClick(object sender, RoutedEventArgs e) => Request(ViewSurface.Now);

    private void OpenPlanClick(object sender, RoutedEventArgs e) => Request(ViewSurface.Plan);

    private void Request(ViewSurface surface)
    {
        Navigation = Navigation.SelectTab(surface);
        NavigateRequested?.Invoke(this, surface);
    }

    // ---------------------------------------------------------------- navigation and filters

    private void BuildNavigationMenus()
    {
        SectionJumpBox.ItemsSource = new[]
        {
            new LogChoice(Text("LogJumpOverview", "Overview"), "SummaryPanel"),
            new LogChoice(Text("LogJumpCharts", "Charts"), "ChartsSection"),
            new LogChoice(Text("LogJumpSessions", "Charging sessions"), "SessionsSection"),
            new LogChoice(Text("LogJumpTrips", "Trips"), "TripsSection"),
            new LogChoice(Text("LogJumpObservations", "Observations"), "ObservedSections"),
            new LogChoice(Text("LogJumpExport", "Export"), "ExportSection")
        };
        SectionJumpBox.SelectedIndex = 0;

        TripSortBox.ItemsSource = new[]
        {
            Text("LogSortNewest", "Newest"),
            Text("LogSortDistance", "Distance"),
            Text("LogSortDuration", "Duration")
        };
        TripSortBox.SelectedIndex = 0;

        DistanceGranularityBox.ItemsSource = new[]
        {
            Text("LogGranularityDaily", "Daily"),
            Text("LogGranularityWeekly", "Weekly")
        };
        DistanceGranularityBox.SelectedIndex = 0;

        ActivityFilterBox.ItemsSource = new[]
        {
            Text("LogActivityAll", "All activity"),
            Text("LogGroupCharging.Text", "Charging"),
            Text("LogActivityTrips", "Trips"),
            Text("LogActivityFuel", "Fuel"),
            Text("LogActivityWarnings", "Warnings"),
            Text("LogActivityHealth", "Health"),
            Text("LogActivityCabin", "Cabin"),
            Text("LogActivityOther", "Other")
        };
        ActivityFilterBox.SelectedIndex = 0;

        ExportScopeBox.ItemsSource = new[]
        {
            Text("LogExportSelectedPeriod", "Selected period"),
            Text("LogExportFullHistory", "Full history")
        };
        ExportScopeBox.SelectedIndex = 1;

        ExportFormatBox.ItemsSource = new[] { "CSV", "JSON", "GPX", "Text" };
        ExportFormatBox.SelectedIndex = 0;
    }

    private void BuildObservedSections()
    {
        void Add(string id, ContentControl host, string title)
        {
            var section = new LogObservationSection();
            section.SetContent(title, Array.Empty<LogValueRow>(), NotReported + ".");
            observedSections[id] = section;
            host.Content = section;
        }

        Add("fuel", FuelSection, Text("LogFuelHeading", "Fuel fill-ups"));
        Add("warning", WarningsSection, Text("LogWarningsHeading", "Warnings"));
        Add("air-cleaning", AirCleaningSection, Text("LogAirCleaningHeading", "Air cleaning"));
        Add("activity", ActivitySection, Text("LogActivityHeading", "Activity"));
        Add("battery", BatteryLevelSection, Text("LogBatteryLevelHeading", "Battery level and plugged"));
        Add("tyre", TyrePressureSection, Text("LogTyreHeading", "Tyre pressure"));
        Add("air-quality", AirQualitySection, Text("LogAirQualityHeading", "Air quality"));
        Add("cabin", CabinTemperatureSection, Text("LogCabinTemperatureHeading", "Cabin temperature"));
        Add("other", OtherSection, Text("LogOtherHeading", "Other observations"));
        Add("odometer", OdometerSection, Text("LogOdometerHeading", "Odometer"));
        Add("health", BatteryHealthSection, Text("LogBatteryHealthHeading", "Battery health"));
        Add("audit", AuditSection, Text("LogAuditHeading", "Automation and commands"));
        Add("coverage", CoverageSection, Text("LogCoverageHeading", "Recording coverage"));
        Add("confidence", ConfidenceSection, Text("LogConfidenceHeading", "Data confidence"));
    }

    private void BuildChipSets()
    {
        var places = new List<LogFilterChip> { new("all", Text("LogFilterAll", "All")) };
        foreach (var place in rangeSessions.Select(PlaceName).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal))
        {
            places.Add(new LogFilterChip(place, place));
        }

        var months = new List<LogFilterChip> { new("all", Text("LogFilterAll", "All")) };
        foreach (var key in rangeSessions.Select(MonthKey).Distinct(StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal))
        {
            months.Add(new LogFilterChip(key, MonthTitle(key)));
        }

        var times = new List<LogFilterChip>
        {
            new("all", Text("LogFilterAll", "All")),
            new("day", Text("LogTimeDay", "Daytime")),
            new("night", Text("LogTimeNight", "Night"))
        };
        var prices = new List<LogFilterChip>
        {
            new("all", Text("LogFilterAll", "All")),
            new("low", Text("LogPriceBelowAverage", "At or below average")),
            new("high", Text("LogPriceAboveAverage", "Above average"))
        };
        SessionPlaceChips.ItemsSource = places;
        SessionMonthChips.ItemsSource = months;
        SessionTimeChips.ItemsSource = times;
        SessionPeakChips.ItemsSource = prices;

        if (places.All(chip => chip.Key != placeFilter))
        {
            placeFilter = "all";
        }

        if (months.All(chip => chip.Key != monthFilter))
        {
            monthFilter = "all";
        }

        SyncChips(SessionPlaceChips, placeFilter);
        SyncChips(SessionMonthChips, monthFilter);
        SyncChips(SessionTimeChips, timeFilter);
        SyncChips(SessionPeakChips, peakFilter);
    }

    private static void SyncChips(ItemsControl control, string selected)
    {
        var chips = control.ItemsSource as IEnumerable<LogFilterChip> ?? Array.Empty<LogFilterChip>();
        foreach (var chip in chips)
        {
            chip.SetSelected(chip.Key == selected);
        }
    }

    private IReadOnlyList<HistoryChargingSession> FilterSessions(IReadOnlyList<HistoryChargingSession> source)
    {
        var average = AverageSessionPrice();
        return source.Where(session =>
        {
            if (sessionSearch.Length > 0)
            {
                var haystack = When(session.StartedAt) + " " + (session.LocationName ?? string.Empty)
                    + " " + (session.HasKnownEnergy
                        ? format.FormatEnergy(HistoryInsights.SessionEnergy(session).Kwh)
                        : string.Empty);
                if (!haystack.Contains(sessionSearch, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            if (placeFilter != "all" && PlaceName(session) != placeFilter)
            {
                return false;
            }

            if (monthFilter != "all" && MonthKey(session) != monthFilter)
            {
                return false;
            }

            if (timeFilter != "all" && TimeOfDay(session) != timeFilter)
            {
                return false;
            }

            if (peakFilter is "low" or "high")
            {
                if (SessionPricePerKwh(session) is not { } price)
                {
                    return false;
                }

                if (peakFilter == "high" && !(price > average))
                {
                    return false;
                }

                if (peakFilter == "low" && price > average)
                {
                    return false;
                }
            }

            return true;
        }).ToArray();
    }

    private double AverageSessionPrice()
    {
        var prices = rangeSessions.Select(SessionPricePerKwh).Where(value => value is not null)
            .Select(value => value!.Value).ToArray();
        return prices.Length == 0 ? 0 : prices.Average();
    }

    private static double? SessionPricePerKwh(HistoryChargingSession session)
    {
        if (ResolvedCost(session, "kr") is not { } cost)
        {
            return null;
        }

        var energy = HistoryInsights.SessionEnergy(session).Kwh;
        return energy > 0 ? cost.Amount / energy : null;
    }

    private static string PlaceName(HistoryChargingSession session) =>
        string.IsNullOrWhiteSpace(session.LocationName)
            ? Text("LogUnknownLocation", "Unknown location")
            : session.LocationName!.Trim();

    private string MonthKey(HistoryChargingSession session)
    {
        var local = TimeZoneInfo.ConvertTime(session.StartedAt, format.HomeZone);
        return local.Year.ToString("0000", CultureInfo.InvariantCulture) + "-"
            + local.Month.ToString("00", CultureInfo.InvariantCulture);
    }

    private static string MonthTitle(string key)
    {
        if (DateTimeOffset.TryParseExact(key, "yyyy-MM", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var stamp))
        {
            return stamp.ToString("MMM yyyy", CultureInfo.CurrentCulture);
        }

        return key;
    }

    private string TimeOfDay(HistoryChargingSession session)
    {
        var hour = TimeZoneInfo.ConvertTime(session.StartedAt, format.HomeZone).Hour;
        return hour >= 6 && hour < 22 ? "day" : "night";
    }

    private IReadOnlyList<DetectedTrip> FilterTrips(IReadOnlyList<DetectedTrip> source)
    {
        if (tripSearch.Length == 0)
        {
            return source;
        }

        return source.Where(trip =>
        {
            var haystack = When(trip.EndedAt) + " " + format.FormatDistance(trip.DistanceKm) + " "
                + (tripPurposes.TryGetValue(trip.Id, out var purpose) ? purpose : string.Empty);
            return haystack.Contains(tripSearch, StringComparison.OrdinalIgnoreCase);
        }).ToArray();
    }

    private IReadOnlyList<DetectedTrip> SortTrips(IReadOnlyList<DetectedTrip> source) => tripSort switch
    {
        1 => source.OrderByDescending(trip => trip.DistanceKm).ThenByDescending(trip => trip.EndedAt).ToArray(),
        2 => source.OrderByDescending(trip => trip.EndedAt - trip.StartedAt)
            .ThenByDescending(trip => trip.EndedAt).ToArray(),
        _ => source.OrderByDescending(trip => trip.EndedAt).ToArray()
    };

    // --------------------------------------------------------------------- selected row details

    private static Microsoft.UI.Xaml.Media.Brush PageBrush(string key)
    {
        try
        {
            if (Application.Current.Resources.TryGetValue(key, out var resource)
                && resource is Microsoft.UI.Xaml.Media.Brush brush)
            {
                return brush;
            }
        }
        catch (Exception)
        {
            // A page can be built before the theme service applies its brushes.
        }

        return new Microsoft.UI.Xaml.Media.SolidColorBrush(
            Windows.UI.Color.FromArgb(255, 102, 102, 102));
    }

    private static UIElement DetailBlock(LogValueRow row)
    {
        var grid = new Grid { ColumnSpacing = 16, Padding = new Microsoft.UI.Xaml.Thickness(0, 6, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160, GridUnitType.Pixel) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock
        {
            Text = row.Label,
            FontSize = 13,
            Foreground = PageBrush("HisingenMutedBrush"),
            TextWrapping = TextWrapping.Wrap
        };
        var value = new TextBlock
        {
            Text = row.Figure.Length > 0 ? row.Figure : NotReported,
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap
        };
        var trailing = new TextBlock
        {
            Text = row.Trailing,
            FontSize = 12,
            TextAlignment = TextAlignment.Right,
            TextWrapping = TextWrapping.Wrap
        };
        grid.Children.Add(label);
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);
        Grid.SetColumn(trailing, 2);
        grid.Children.Add(trailing);
        AutomationProperties.SetName(grid, row.Label + ": " + value.Text);
        return grid;
    }

    /// <summary>The total price leads the selected session; its caption says where the rate came from.</summary>
    private void RefreshSessionPrice(DateTimeOffset started, double kwh, AttributedCost? cost)
    {
        var day = DayText(started);
        if (cost is not { } priced)
        {
            SessionPriceFigure.Style = StyleFor("LogSessionPriceMutedStyle");
            SessionPriceFigure.Text = Text("LogUnavailable", "Unavailable");
            SessionPriceLabel.Text = Text("LogNotPriced", "Not priced") + " · " + day;
            return;
        }

        var currency = format with { CurrencySymbol = priced.Currency };
        SessionPriceFigure.Style = StyleFor("HisDisplayFigureTextStyle");
        SessionPriceFigure.Text = currency.FormatCurrency(priced.Amount);
        var measured = priced.Source == Attribution.Measured;
        if (kwh > 0)
        {
            // Measured by the charger, or labelled as an estimate: the average names its source either way.
            SessionPriceLabel.Text = string.Format(CultureInfo.CurrentCulture,
                Text(measured ? "LogSessionPriceMeasured.Text" : "LogSessionPriceEstimated.Text",
                    measured
                        ? "{0} per kWh average · measured by the charger · {1}"
                        : "{0} per kWh average · Estimated Cost · {1}"),
                currency.FormatCurrency(priced.Amount / kwh),
                day);
        }
        else
        {
            SessionPriceLabel.Text = (measured
                ? Text("LogSessionMeasuredOnly.Text", "Measured by the charger")
                : Text("LogEstimatedCost", "Estimated Cost")) + " · " + day;
        }
    }

    private void RefreshSessionDetail()
    {
        var session = filteredSessions.FirstOrDefault(item => item.Id == selectedSessionId);
        SessionDetailPanel.Visibility = session is null ? Visibility.Collapsed : Visibility.Visible;
        if (session is null)
        {
            return;
        }

        var energy = HistoryInsights.SessionEnergy(session);
        var detail = context.SessionDetails.FirstOrDefault(item => item.SessionId == session.Id);
        var cost = ResolvedCost(session, format.CurrencySymbol);
        RefreshSessionPrice(session.StartedAt, energy.Kwh, cost);
        RefreshSessionChart(session, detail, energy.Kwh, cost);
        var rows = new List<LogValueRow>
        {
            new(session.HasKnownEnergy && energy.Kwh > 0 ? format.FormatEnergy(energy.Kwh) : string.Empty, energy.Label),
            new(detail?.PeakPowerKw is { } peak
                    ? peak.ToString("0.0", CultureInfo.CurrentCulture) + " kW"
                    : string.Empty,
                Text("LogPeakPower", "Peak power")),
            new(detail?.PercentAdded is { } added
                    ? added.ToString("0.0", CultureInfo.CurrentCulture) + " %"
                    : string.Empty,
                Text("LogChargeAdded", "Charge added")),
            new(detail?.Note ?? string.Empty, Text("LogNoteLabel", "Note")),
            new(detail?.OverstayFee is { } fee
                ? format.FormatCurrency(fee) + (string.IsNullOrWhiteSpace(detail.Currency) ? string.Empty : " " + detail.Currency)
                : string.Empty, Text("LogOverstayFee", "Overstay fee")),
            new(detail?.Anomalies is { Count: > 0 } anomalies ? string.Join(" · ", anomalies) : string.Empty,
                Text("LogAnomalies", "Anomalies"))
        };
        SessionDetailRows.ItemsSource = rows.Select(DetailBlock).ToArray();
        RefreshSessionCurve(session, detail);
        RefreshSessionElectricalCurves(session, detail);
    }

    /// <summary>
    /// Power as one line and the price per kWh as a stepped line, both from the session's own samples.
    /// The dashed line is the session's average by energy; the shaded band is the cheapest hours.
    /// A series the charger did not report is left out and its legend hidden.
    /// </summary>
    private void RefreshSessionChart(HistoryChargingSession session, LogSessionDetail? detail, double kwh, AttributedCost? cost)
    {
        var chargeSamples = (detail?.Samples ?? Array.Empty<LogChargeSample>())
            .OrderBy(sample => sample.Timestamp).ToArray();
        var power = chargeSamples
            .Where(sample => sample.PowerKw is { } kw && double.IsFinite(kw))
            .Select(sample => new SessionChartPoint(
                (sample.Timestamp - session.StartedAt).TotalMinutes, sample.PowerKw!.Value))
            .ToArray();
        var price = chargeSamples
            .Where(sample => sample.PricePerKwh is { } value && double.IsFinite(value))
            .Select(sample => new SessionChartPoint(
                (sample.Timestamp - session.StartedAt).TotalMinutes, sample.PricePerKwh!.Value))
            .ToArray();
        var bands = (detail?.CheapestSlots ?? Array.Empty<HistoryChartBand>())
            .Where(band => band.To > band.From)
            .Select(band => ClipBand(session, band.From, band.To))
            .OfType<SessionChartBand>()
            .ToArray();
        var duration = SessionDurationMinutes(session, chargeSamples);

        // The average is the session's own cost over its energy, the figure the price label shows.
        double? average = cost is { } priced && kwh > 0 ? priced.Amount / kwh : null;
        var hasChart = power.Length > 0 || price.Length > 0;
        var chartName = Text("LogSessionChartName.Text", "Charging power and price during the session");
        var chartText = string.Join("\n", chargeSamples
            .Select(sample =>
            {
                var fields = new List<string> { ClockText(sample.Timestamp) };
                if (sample.PowerKw is { } kw && double.IsFinite(kw))
                {
                    fields.Add(kw.ToString("0.#", CultureInfo.CurrentCulture) + " kW");
                }

                if (sample.PricePerKwh is { } perKwh && double.IsFinite(perKwh))
                {
                    fields.Add(format.FormatCurrency(perKwh) + "/kWh");
                }

                return fields.Count > 1 ? string.Join(" · ", fields) : string.Empty;
            })
            .Where(line => line.Length > 0));
        SessionChartSummary.Text = hasChart ? chartName : NotReported + ".";
        SessionChartTextAlternative.Text = hasChart && chartText.Length > 0
            ? chartText
            : Text("LogChartNoText", "No readings to list.");
        SessionChartTextButton.Visibility = hasChart && chartText.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        SessionPowerPriceChart.Render(hasChart
            ? new SessionChartData(
                chartName,
                chartName,
                duration,
                power,
                price,
                price.Length > 0 ? average : null,
                bands,
                minutes => ClockText(session.StartedAt.AddMinutes(minutes)),
                chartText,
                value => value.ToString("0.#", CultureInfo.CurrentCulture) + " kW",
                value => format.FormatCurrency(value) + "/kWh")
            : null);
        SetSessionChartTextMode(false);

        SessionPowerLegend.Visibility = power.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionPowerLegend.Text = power.Length > 0
            ? string.Format(CultureInfo.CurrentCulture, Text("LogPowerLegend.Text", "Power up to {0}"),
                power.Max(point => point.Value).ToString("0.#", CultureInfo.CurrentCulture) + " kW")
            : string.Empty;
        SessionPriceLegend.Visibility = price.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionPriceLegend.Text = Text("LogPriceLegend.Text", "Price per kWh, dashed line is the average by energy");
        SessionBandLegend.Visibility = bands.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionBandLegend.Text = Text("LogBandLegend.Text", "Shaded: cheapest hours");
    }

    private void OnSessionChartTextClick(object sender, RoutedEventArgs e) =>
        SetSessionChartTextMode(SessionChartTextScroller.Visibility == Visibility.Collapsed);

    private void SetSessionChartTextMode(bool show)
    {
        var hasText = SessionChartTextButton.Visibility == Visibility.Visible;
        var showText = show && hasText;
        SessionChartTextScroller.Visibility = showText ? Visibility.Visible : Visibility.Collapsed;
        SessionChartTextScroller.IsTabStop = showText;
        SessionPowerPriceChart.Visibility = hasText && !showText ? Visibility.Visible : Visibility.Collapsed;
        var label = Text(
            showText ? "LogChartViewChart" : "LogChartViewText",
            showText ? "View as chart" : "View as text");
        SessionChartTextButton.Content = label;
        AutomationProperties.SetName(SessionChartTextButton, label);
        AutomationProperties.SetHelpText(SessionChartTextButton, SessionChartSummary.Text);
        AutomationProperties.SetName(SessionChartTextScroller, SessionChartSummary.Text);
    }

    private void RefreshSessionCurve(HistoryChargingSession session, LogSessionDetail? detail)
    {
        SessionCurveCard.Content = sessionCurveCard;
        var samples = detail?.Samples ?? Array.Empty<LogChargeSample>();
        var ordered = samples
            .OrderBy(sample => sample.Timestamp)
            .ToArray();
        var soc = ordered.Where(sample => sample.StateOfChargePercent is { } value && double.IsFinite(value))
            .Select(sample => new HistoryChartPoint(
                (sample.Timestamp - session.StartedAt).TotalMinutes,
                sample.StateOfChargePercent!.Value,
                sample.Timestamp)).ToArray();
        var bands = new List<HistoryChartBand>();
        if (detail?.CheapestSlots is { Count: > 0 } slots)
        {
            foreach (var slot in slots)
            {
                if (ClipBand(session, slot.From, slot.To) is { } clipped)
                {
                    bands.Add(new HistoryChartBand(
                        clipped.From, clipped.To, slot.Label));
                }
            }
        }

        bands.AddRange(PausedBands(ordered, session.StartedAt, SessionDurationMinutes(session, ordered)));
        var spec = soc.Length == 0
            ? null
            : new HistoryChartSpec(
                string.Format(
                    CultureInfo.CurrentCulture,
                    Text("LogChargeLevelFor", "Charge level for {0}"),
                    When(session.StartedAt)),
                Text("LogChargeLevelCaption",
                    "State of charge is drawn only from samples reported for this session. Paused bands are shaded."),
                HistoryChartKind.Line,
                new HistoryChartSeries[] { new(Text("LogStateOfCharge", "State of charge (%)"), soc) },
                bands,
                minutes => minutes.ToString("0", CultureInfo.CurrentCulture) + " min",
                percent => percent.ToString("0", CultureInfo.CurrentCulture) + " %",
                string.Join("\n", soc.Select(point => When(point.Timestamp!.Value) + " · "
                    + point.Y.ToString("0", CultureInfo.CurrentCulture) + " %")),
                MaxGapX: 15,
                XAxisLabel: Text("LogChartAxisElapsed", "Elapsed"),
                YAxisLabel: Text("LogChartAxisCharge", "Charge"));
        sessionCurveCard.SetContent(
            Text("LogSessionCurveHeading", "Charge level"),
            spec is null
                ? NotReported + "."
                : Text("LogSessionCurveNote", "Only reported samples are drawn; gaps stay open."),
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshSessionElectricalCurves(HistoryChargingSession session, LogSessionDetail? detail)
    {
        var samples = (detail?.Samples ?? Array.Empty<LogChargeSample>())
            .OrderBy(sample => sample.Timestamp)
            .ToArray();
        SetSessionMetricCard(
            SessionCurrentCard,
            sessionCurrentCard,
            session,
            samples,
            sample => sample.CurrentAmps,
            "A",
            Text("LogSessionCurrentTitle", "Charging current"),
            Text("LogSessionCurrentSeries", "Current"));
        SetSessionMetricCard(
            SessionVoltageCard,
            sessionVoltageCard,
            session,
            samples,
            sample => sample.VoltageVolts,
            "V",
            Text("LogSessionVoltageTitle", "Charging voltage"),
            Text("LogSessionVoltageSeries", "Voltage"));
    }

    private void SetSessionMetricCard(
        ContentControl host,
        LogChartCard card,
        HistoryChargingSession session,
        IReadOnlyList<LogChargeSample> samples,
        Func<LogChargeSample, double?> select,
        string unit,
        string title,
        string seriesTitle)
    {
        host.Content = card;
        var points = samples
            .Where(sample => select(sample) is { } value && double.IsFinite(value))
            .Select(sample => new HistoryChartPoint(
                (sample.Timestamp - session.StartedAt).TotalMinutes,
                select(sample)!.Value,
                sample.Timestamp))
            .ToArray();
        HistoryChartSpec? spec = points.Length == 0
            ? null
            : new HistoryChartSpec(
                title,
                Text("LogSessionElectricalCaption",
                    "Only the values reported during this charging session are drawn."),
                HistoryChartKind.Line,
                new HistoryChartSeries[] { new(seriesTitle, points, MaxGapX: 15) },
                Array.Empty<HistoryChartBand>(),
                minutes => minutes.ToString("0", CultureInfo.CurrentCulture) + " min",
                value => value.ToString("0.#", CultureInfo.CurrentCulture) + " " + unit,
                string.Join("\n", points.Select(point =>
                    When(point.Timestamp!.Value) + " · "
                    + point.Y.ToString("0.#", CultureInfo.CurrentCulture) + " " + unit)),
                MaxGapX: 15,
                XAxisLabel: Text("LogChartAxisElapsed", "Elapsed"),
                YAxisLabel: unit);
        card.SetContent(
            title,
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
        host.Visibility = spec is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static double SessionDurationMinutes(
        HistoryChargingSession session,
        IReadOnlyList<LogChargeSample> samples)
    {
        var end = session.EndedAt ?? (samples.Count > 0 ? samples[^1].Timestamp : session.StartedAt);
        return end > session.StartedAt ? (end - session.StartedAt).TotalMinutes : 0;
    }

    private static SessionChartBand? ClipBand(
        HistoryChargingSession session,
        double from,
        double to)
    {
        var clippedFrom = Math.Max(from, 0);
        var clippedTo = session.EndedAt is { } end
            ? Math.Min(to, (end - session.StartedAt).TotalMinutes)
            : to;
        return clippedTo > clippedFrom
            ? new SessionChartBand(clippedFrom, clippedTo)
            : null;
    }

    private static IReadOnlyList<HistoryChartBand> PausedBands(
        IReadOnlyList<LogChargeSample> samples,
        DateTimeOffset startedAt,
        double durationMinutes)
    {
        var bands = new List<HistoryChartBand>();
        string? label = null;
        var from = 0d;
        foreach (var sample in samples)
        {
            var minute = (sample.Timestamp - startedAt).TotalMinutes;
            if (sample.IsPaused && label is null)
            {
                label = Text("LogPausedBand", "Paused");
                from = minute;
            }
            else if (!sample.IsPaused && label is not null)
            {
                bands.Add(new HistoryChartBand(from, minute, label));
                label = null;
            }
        }

        if (label is not null)
        {
            bands.Add(new HistoryChartBand(from, Math.Max(from + 1, durationMinutes), label));
        }

        return bands;
    }

    private void RefreshTripDetail()
    {
        var trip = filteredTrips.FirstOrDefault(item => item.Id == selectedTripId);
        TripDetailPanel.Visibility = trip is null ? Visibility.Collapsed : Visibility.Visible;
        if (trip is null)
        {
            return;
        }

        var duration = trip.EndedAt - trip.StartedAt;
        var speed = duration.TotalHours > 0 ? trip.DistanceKm / duration.TotalHours : (double?)null;
        var rows = new List<LogValueRow>
        {
            new(format.FormatDistance(trip.DistanceKm), Text("LogDistanceLabel", "Distance")),
            new(When(trip.StartedAt) + " – " + When(trip.EndedAt), Text("LogPeriodLabel", "Period")),
            new(duration.TotalMinutes.ToString("0", CultureInfo.CurrentCulture) + " min",
                Text("LogDurationLabel", "Duration")),
            new(speed is { } kmh ? kmh.ToString("0", CultureInfo.CurrentCulture) + " km/h" : string.Empty,
                Text("LogAverageSpeed", "Average speed")),
            new(trip.AmbientTemperatureCelsius is { } temp ? format.FormatTemperature(temp) : string.Empty,
                Text("LogAmbientTemperature", "Ambient temperature")),
            new(TripCost.EnergyKwh(trip.DistanceKm, trip.AverageConsumption) is { } kwh
                    ? format.FormatEnergy(kwh)
                    : string.Empty,
                Text("LogEstimatedEnergy", "Estimated energy")),
            new(tripPurposes.TryGetValue(trip.Id, out var purpose) ? purpose : string.Empty,
                Text("LogPurposeLabel", "Purpose"))
        };
        TripDetailRows.ItemsSource = rows.Select(DetailBlock).ToArray();

        var purposes = new[]
        {
            ("Commute", Text("LogPurposeCommute", "Commute")),
            ("Errand", Text("LogPurposeErrand", "Errand")),
            ("Leisure", Text("LogPurposeLeisure", "Leisure")),
            ("Business", Text("LogPurposeBusiness", "Business"))
        }.Select(item => new LogFilterChip(item.Item1, item.Item2)).ToArray();
        TripPurposeChoices.ItemsSource = purposes;
        foreach (var chip in purposes)
        {
            chip.SetSelected(chip.Key == tripPurposes.GetValueOrDefault(trip.Id));
        }

        var hasCoordinates = trip.StartLatitude is { } lat && trip.StartLongitude is { } lon
            && Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180;
        TripMapButton.Visibility = hasCoordinates && context.LocationConsent
            ? Visibility.Visible
            : Visibility.Collapsed;
        TripPurposeNote.Visibility = tripPurposes.ContainsKey(trip.Id) ? Visibility.Visible : Visibility.Collapsed;
        TripPurposeNote.Text = Text("LogPurposePending", "The host has been asked to save this purpose.");
    }

    // --------------------------------------------------------------------------------- charts

    private void RefreshCharts()
    {
        var hasData = !isLoading && terminalState == LogPeriodStatus.HasData;
        var chargingGroup = group is HistoryGroup.All or HistoryGroup.Charging;
        var drivingGroup = group is HistoryGroup.All or HistoryGroup.Driving;
        var energyGroup = group is HistoryGroup.All or HistoryGroup.EnergyAndFuel;
        var statusGroup = group is HistoryGroup.All or HistoryGroup.Status;
        var peakData = filteredSessions.Any(session =>
            context.SessionDetails.Any(detail =>
                detail.SessionId == session.Id && detail.PeakPowerKw is > 0));
        var knownEnergy = filteredSessions.Where(session => session.HasKnownEnergy).ToArray();
        var odometer = HistoryInsights.OdometerTrend(
            FunctionalUxPresentation.FilterHistoryRange(
                context.OdometerSamples, currentRange, sample => sample.Timestamp));
        var temperatureConsumption = filteredSamples.Any(sample =>
            sample.AverageConsumption is not null
            && !string.Equals(sample.AverageConsumptionUnit, "l", StringComparison.Ordinal)
            && sample.AmbientTemperatureCelsius is not null);
        var peakVisible = hasData && chargingGroup && peakData;
        var chargingTimeVisible = hasData && chargingGroup && knownEnergy.Length > 0;
        var consumptionTemperatureVisible = hasData && energyGroup && temperatureConsumption;
        var efficiencyVisible = FunctionalUxPresentation.IsHistoryChartVisible(
            group, FunctionalUxSectionIds.Efficiency, hasData && trend.Count > 0);
        var monthlyVisible = FunctionalUxPresentation.IsHistoryChartVisible(
            group, FunctionalUxSectionIds.MonthlyCharging, hasData && knownEnergy.Length > 0);
        var monthlyCostVisible = hasData && chargingGroup
            && filteredSessions.Any(session => ResolvedCost(session, format.CurrencySymbol) is not null);
        var locationEnergyVisible = hasData && chargingGroup
            && filteredSessions.Any(session =>
                session.HasKnownEnergy && !string.IsNullOrWhiteSpace(session.LocationName));
        var distanceVisible = FunctionalUxPresentation.IsHistoryChartVisible(
            group, FunctionalUxSectionIds.Distance, hasData
                && (odometer.Count > 1 || rangeTrips.Count > 0));
        var odometerVisible = hasData && drivingGroup && odometer.Count > 1;
        var monthlyMileageVisible = hasData && drivingGroup && HistoryInsights.MonthlyMileage(
            odometer, format.HomeZone).Count > 0;
        var drivingVisible = FunctionalUxPresentation.IsHistoryChartVisible(
            group, FunctionalUxSectionIds.DrivingPatterns, hasData && rangeTrips.Count >= 4);
        var batteryHealthVisible = hasData && statusGroup
            && context.BatteryHealthReadings.Any(reading => currentRange.Contains(reading.Timestamp));
        ChartsSection.Visibility =
            efficiencyVisible || monthlyVisible || peakVisible || chargingTimeVisible
                || consumptionTemperatureVisible || distanceVisible || odometerVisible
                || monthlyCostVisible || locationEnergyVisible || monthlyMileageVisible
                || drivingVisible || batteryHealthVisible
                ? Visibility.Visible
                : Visibility.Collapsed;
        MonthlyEnergyChartCard.Visibility = monthlyVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        MonthlyCostChartCard.Visibility = monthlyCostVisible ? Visibility.Visible : Visibility.Collapsed;
        LocationEnergyChartCard.Visibility = locationEnergyVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        EfficiencyChartCard.Visibility = efficiencyVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        PeakPowerChartCard.Visibility = peakVisible ? Visibility.Visible : Visibility.Collapsed;
        ChargingTimeChartCard.Visibility = chargingTimeVisible ? Visibility.Visible : Visibility.Collapsed;
        ConsumptionTemperatureChartCard.Visibility = consumptionTemperatureVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        DistanceChartControls.Visibility = distanceVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        DistanceChartCard.Visibility = distanceVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        OdometerChartCard.Visibility = odometerVisible ? Visibility.Visible : Visibility.Collapsed;
        MonthlyMileageChartCard.Visibility = monthlyMileageVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        DrivingPatternChartCard.Visibility = drivingVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        BatteryHealthChartCard.Visibility = batteryHealthVisible ? Visibility.Visible : Visibility.Collapsed;
        if (ChartsSection.Visibility != Visibility.Visible)
        {
            return;
        }

        EfficiencyChartCard.Content = efficiencyCard;
        MonthlyEnergyChartCard.Content = monthlyEnergyCard;
        MonthlyCostChartCard.Content = monthlyCostCard;
        LocationEnergyChartCard.Content = locationEnergyCard;
        DistanceChartCard.Content = distanceCard;
        PeakPowerChartCard.Content = peakPowerCard;
        ChargingTimeChartCard.Content = chargingTimeCard;
        ConsumptionTemperatureChartCard.Content = consumptionTemperatureCard;
        OdometerChartCard.Content = odometerCard;
        MonthlyMileageChartCard.Content = monthlyMileageCard;
        DrivingPatternChartCard.Content = drivingPatternCard;
        BatteryHealthChartCard.Content = batteryHealthCard;

        if (efficiencyVisible)
        {
            RefreshEfficiencyChart();
        }

        if (monthlyVisible)
        {
            RefreshMonthlyEnergyChart();
        }

        if (monthlyCostVisible)
        {
            RefreshMonthlyCostChart();
        }

        if (peakVisible)
        {
            RefreshPeakPowerChart();
        }

        if (chargingTimeVisible)
        {
            RefreshChargingTimeChart();
        }

        if (locationEnergyVisible)
        {
            RefreshLocationEnergyChart();
        }

        if (consumptionTemperatureVisible)
        {
            RefreshConsumptionTemperatureChart();
        }

        if (distanceVisible)
        {
            RefreshDistanceChart();
        }

        if (odometerVisible)
        {
            RefreshOdometerChart();
        }

        if (monthlyMileageVisible)
        {
            RefreshMonthlyMileageChart();
        }

        if (drivingVisible)
        {
            RefreshDrivingPatternChart();
        }

        if (batteryHealthVisible)
        {
            RefreshBatteryHealthChart();
        }
    }

    private void RefreshEfficiencyChart()
    {
        var ordered = trend.OrderBy(point => point.Timestamp).ToArray();
        HistoryChartSpec? spec = null;
        var caption = Text("LogEfficiencyChartCaption",
            "The heavy line is a five-point average; the light line is each reported reading.");
        if (ordered.Length > 0)
        {
            var first = ordered[0].Timestamp;
            var reported = ordered.Select(point => new HistoryChartPoint(
                (point.Timestamp - first).TotalDays, point.KwhPer100Km, point.Timestamp)).ToArray();
            var smoothedValues = Statistics.MovingAverage(reported.Select(point => point.Y).ToArray(), 5);
            var smoothed = smoothedValues.Select((value, index) => new HistoryChartPoint(
                reported[index].X, value, reported[index].Timestamp)).ToArray();
            var slope = HistoryInsights.EfficiencyTrendSlopePerDay(trend);
            if (slope is not null)
            {
                caption += " " + string.Format(CultureInfo.CurrentCulture,
                    Text("LogEfficiencySlope", "Trend: {0:+0.00;-0.00;0.00} kWh/100 km per day."), slope);
            }

            spec = new HistoryChartSpec(
                Text("LogEfficiencyTrend", "Efficiency trend"),
                caption,
                HistoryChartKind.Line,
                new HistoryChartSeries[]
                {
                    new(Text("LogSeriesReported", "Reported"), reported, Dashed: true, SquareMarker: true),
                    new(Text("LogSeriesAverage", "5-point average"), smoothed)
                },
                Array.Empty<HistoryChartBand>(),
                days => days.ToString("0", CultureInfo.CurrentCulture) + " d",
                value => value.ToString("0.0", CultureInfo.CurrentCulture) + " kWh/100 km",
                string.Join("\n", ordered.Select(point => When(point.Timestamp) + " · "
                    + point.KwhPer100Km.ToString("0.0", CultureInfo.CurrentCulture) + " kWh/100 km")),
                MaxGapX: 3,
                XAxisLabel: Text("LogChartAxisDate", "Days"),
                YAxisLabel: Text("LogChartAxisEfficiency", "kWh / 100 km"));
        }
        else
        {
            caption = NotReported + ".";
        }

        efficiencyCard.SetContent(Text("LogEfficiencyHeading", "Efficiency"), caption, spec, spec?.DataTableText ?? string.Empty);
    }

    private void RefreshMonthlyEnergyChart()
    {
        var months = filteredSessions
            .Where(session => session.HasKnownEnergy)
            .GroupBy(MonthKey)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => (Key: group.Key,
                Energy: group.Sum(session => HistoryInsights.SessionEnergy(session).Kwh)))
            .Where(entry => entry.Energy > 0)
            .ToArray();
        HistoryChartSpec? spec = null;
        if (months.Length > 0)
        {
            var points = months.Select((entry, index) =>
                new HistoryChartPoint(index, entry.Energy)).ToArray();
            var labels = months.ToDictionary(entry => (double)Array.IndexOf(months, entry), entry => MonthTitle(entry.Key));
            spec = new HistoryChartSpec(
                Text("LogChargingEnergyByMonth", "Charging energy by month"),
                Text("LogMonthlyEnergyCaption", "Metered energy outranks the car's estimate; both carry their source label."),
                HistoryChartKind.Bars,
                new HistoryChartSeries[]
                {
                    new(Text("LogSeriesEnergy", "Energy charged"), points)
                },
                Array.Empty<HistoryChartBand>(),
                index => labels.TryGetValue(Math.Round(index), out var label) ? label : string.Empty,
                value => format.FormatEnergy(value),
                string.Join("\n", months.Select(entry => MonthTitle(entry.Key) + " · " + format.FormatEnergy(entry.Energy))),
                XAxisLabel: Text("LogChartAxisMonth", "Month"),
                YAxisLabel: Text("LogChartAxisEnergy", "Energy"));
        }

        monthlyEnergyCard.SetContent(
            Text("LogMonthlyEnergyHeading", "Charging by month"),
            spec is null
                ? NotReported + "."
                : Text("LogMonthlyEnergySummary",
                    "Energy is summed from sessions in the selected period."),
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshMonthlyCostChart()
    {
        var priced = filteredSessions
            .Select(session => (Session: session, Cost: ResolvedCost(session, format.CurrencySymbol)))
            .Where(entry => entry.Cost is not null)
            .Select(entry => (entry.Session, Cost: entry.Cost!.Value))
            .ToArray();
        var currencyGroup = priced
            .GroupBy(entry => entry.Cost.Currency, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => string.Equals(
                group.Key, format.CurrencySymbol, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(group => group.Count())
            .FirstOrDefault();
        HistoryChartSpec? spec = null;
        var currencyFormat = format;
        if (currencyGroup is not null)
        {
            currencyFormat = format with { CurrencySymbol = currencyGroup.Key };
            var months = currencyGroup
                .GroupBy(entry => MonthKey(entry.Session))
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => (Key: group.Key, Cost: group.Sum(entry => entry.Cost.Amount)))
                .ToArray();
            if (months.Length > 0)
            {
                var points = months.Select((entry, index) =>
                    new HistoryChartPoint(index, entry.Cost)).ToArray();
                var omittedCurrencies = priced
                    .Select(entry => entry.Cost.Currency)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(currency => !string.Equals(currency, currencyGroup.Key, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                var caption = Text("LogMonthlyCostCaption",
                    "Only resolved session costs are included; unmapped or fallback-priced sessions are excluded.");
                if (omittedCurrencies.Length > 0)
                {
                    caption += " " + string.Format(
                        CultureInfo.CurrentCulture,
                        Text("LogMonthlyCostOtherCurrencies",
                            "This chart shows {0}; other currencies are listed separately in the data table below."),
                        currencyGroup.Key);
                }

                var dataRows = months.Select(entry =>
                    MonthTitle(entry.Key) + " · " + currencyFormat.FormatCurrency(entry.Cost)).ToList();
                if (omittedCurrencies.Length > 0)
                {
                    dataRows.Add(string.Empty);
                    dataRows.Add(Text("LogMonthlyCostOtherCurrencyHeading", "Other currencies"));
                    dataRows.AddRange(priced
                        .Where(entry => omittedCurrencies.Contains(
                            entry.Cost.Currency, StringComparer.OrdinalIgnoreCase))
                        .GroupBy(entry => (MonthKey(entry.Session), entry.Cost.Currency))
                        .OrderBy(group => group.Key.Item1, StringComparer.Ordinal)
                        .ThenBy(group => group.Key.Currency, StringComparer.Ordinal)
                        .Select(group => MonthTitle(group.Key.Item1) + " · "
                            + (format with { CurrencySymbol = group.Key.Currency })
                                .FormatCurrency(group.Sum(entry => entry.Cost.Amount))));
                }

                spec = new HistoryChartSpec(
                    Text("LogMonthlyCostChartName", "Charging cost by month"),
                    caption,
                    HistoryChartKind.Bars,
                    new HistoryChartSeries[]
                    {
                        new(currencyGroup.Key, points)
                    },
                    Array.Empty<HistoryChartBand>(),
                    index =>
                    {
                        var position = (int)Math.Round(index);
                        return position >= 0 && position < months.Length
                            ? MonthTitle(months[position].Key)
                            : string.Empty;
                    },
                    value => currencyFormat.FormatCurrency(value),
                    string.Join("\n", dataRows),
                    XAxisLabel: Text("LogChartAxisMonth", "Month"),
                    YAxisLabel: Text("LogChartAxisCost", "Cost"));
            }
        }

        monthlyCostCard.SetContent(
            Text("LogMonthlyCostChartTitle", "Cost by month"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshPeakPowerChart()
    {
        var details = context.SessionDetails
            .Where(detail => detail.PeakPowerKw is > 0)
            .GroupBy(detail => detail.SessionId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.Max(detail => detail.PeakPowerKw!.Value),
                StringComparer.Ordinal);
        var sessions = filteredSessions
            .Where(session => details.ContainsKey(session.Id))
            .OrderBy(session => session.StartedAt)
            .ToArray();
        var points = sessions.Select((session, index) =>
            new HistoryChartPoint(index, details[session.Id], session.StartedAt)).ToArray();
        HistoryChartSpec? spec = points.Length == 0
            ? null
            : new HistoryChartSpec(
                Text("LogPeakPowerChartName", "Peak charging power"),
                Text("LogPeakPowerChartCaption", "Highest reported vehicle charging power for each session."),
                HistoryChartKind.Points,
                new HistoryChartSeries[]
                {
                    new(Text("LogPeakPower", "Peak power"), points,
                        MarkerShape: HistoryChartMarkerShape.Diamond)
                },
                Array.Empty<HistoryChartBand>(),
                index =>
                {
                    var position = (int)Math.Round(index);
                    return position >= 0 && position < sessions.Length
                        ? DayText(sessions[position].StartedAt)
                        : string.Empty;
                },
                value => value.ToString("0.#", CultureInfo.CurrentCulture) + " kW",
                string.Join("\n", sessions.Select(session =>
                    When(session.StartedAt) + " · " + details[session.Id].ToString(
                        "0.#", CultureInfo.CurrentCulture) + " kW")),
                XAxisLabel: Text("LogChartAxisSession", "Session"),
                YAxisLabel: "kW");
        peakPowerCard.SetContent(
            Text("LogPeakPowerChartTitle", "Peak power by session"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshChargingTimeChart()
    {
        const int bucketHours = 3;
        const int bucketCount = 24 / bucketHours;
        var energy = new double[bucketCount];
        foreach (var session in filteredSessions.Where(session => session.HasKnownEnergy))
        {
            var local = TimeZoneInfo.ConvertTime(session.StartedAt, format.HomeZone);
            energy[local.Hour / bucketHours] += HistoryInsights.SessionEnergy(session).Kwh;
        }

        var points = energy.Select((value, index) =>
            new HistoryChartPoint(index, value)).ToArray();
        var hasData = points.Any(point => point.Y > 0);
        var labels = Enumerable.Range(0, bucketCount)
            .Select(index => $"{index * bucketHours:00}–{(index + 1) * bucketHours:00}")
            .ToArray();
        HistoryChartSpec? spec = hasData
            ? new HistoryChartSpec(
                Text("LogChargingTimeChartName", "Energy by time of day"),
                Text("LogChargingTimeChartCaption", "Charging energy grouped into three-hour local-time windows."),
                HistoryChartKind.Bars,
                new HistoryChartSeries[] { new(Text("LogEnergyLabel.Text", "Energy charged"), points) },
                Array.Empty<HistoryChartBand>(),
                index =>
                {
                    var position = (int)Math.Round(index);
                    return position >= 0 && position < labels.Length ? labels[position] : string.Empty;
                },
                value => format.FormatEnergy(value),
                string.Join("\n", labels.Select((label, index) =>
                    label + " · " + format.FormatEnergy(energy[index]))),
                XAxisLabel: Text("LogChartAxisLocalTime", "Local time"),
                YAxisLabel: Text("LogChartAxisEnergy", "Energy"))
            : null;
        chargingTimeCard.SetContent(
            Text("LogChargingTimeChartTitle", "When the car charges"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshLocationEnergyChart()
    {
        var locations = filteredSessions
            .Where(session => session.HasKnownEnergy && !string.IsNullOrWhiteSpace(session.LocationName))
            .GroupBy(session => session.LocationName!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => new
            {
                Name = group.First().LocationName!.Trim(),
                SessionCount = group.Count(),
                Energy = group.Sum(session => HistoryInsights.SessionEnergy(session).Kwh)
            })
            .OrderByDescending(location => location.Energy)
            .ThenBy(location => location.Name, StringComparer.Ordinal)
            .ToArray();
        HistoryChartSpec? spec = null;
        if (locations.Length > 0)
        {
            var points = locations.Select((location, index) =>
                new HistoryChartPoint(index, location.Energy)).ToArray();
            spec = new HistoryChartSpec(
                Text("LogLocationEnergyChartName", "Charging energy by location"),
                Text("LogLocationEnergyCaption",
                    "Energy from sessions with a reported location, ranked from the highest total."),
                HistoryChartKind.Bars,
                new HistoryChartSeries[]
                {
                    new(Text("LogSeriesEnergy", "Energy charged"), points)
                },
                Array.Empty<HistoryChartBand>(),
                index =>
                {
                    var position = (int)Math.Round(index);
                    if (position < 0 || position >= locations.Length)
                    {
                        return string.Empty;
                    }

                    var name = locations[position].Name;
                    return name.Length <= 14 ? name : name[..13] + "…";
                },
                value => format.FormatEnergy(value),
                string.Join("\n", locations.Select(location =>
                    string.Format(
                        CultureInfo.CurrentCulture,
                        Text("LogLocationEnergyRow", "{0} · {1} · {2} sessions"),
                        location.Name,
                        format.FormatEnergy(location.Energy),
                        location.SessionCount))),
                XAxisLabel: Text("LogChartAxisLocation", "Location"),
                YAxisLabel: Text("LogChartAxisEnergy", "Energy"));
        }

        locationEnergyCard.SetContent(
            Text("LogLocationEnergyChartTitle", "Energy by location"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshConsumptionTemperatureChart()
    {
        var points = filteredSamples
            .Where(sample => sample.AverageConsumption is > 0
                && !string.Equals(sample.AverageConsumptionUnit, "l", StringComparison.Ordinal)
                && sample.AmbientTemperatureCelsius is { } temperature
                && double.IsFinite(temperature))
            .Select(sample => new HistoryChartPoint(
                sample.AmbientTemperatureCelsius!.Value,
                sample.AverageConsumption!.Value,
                sample.Timestamp))
            .OrderBy(point => point.X)
            .ToArray();
        HistoryChartSpec? spec = points.Length == 0
            ? null
            : new HistoryChartSpec(
                Text("LogConsumptionTemperatureChartName", "Consumption and temperature"),
                Text("LogConsumptionTemperatureChartCaption",
                    "One point per reported electric-consumption reading. The vertical and horizontal positions use the reported values."),
                HistoryChartKind.Points,
                new HistoryChartSeries[]
                {
                    new(Text("LogConsumptionSeries", "Reported consumption"), points,
                        MarkerShape: HistoryChartMarkerShape.Circle)
                },
                Array.Empty<HistoryChartBand>(),
                value => format.FormatTemperature(value),
                value => value.ToString("0.0", CultureInfo.CurrentCulture) + " kWh/100 km",
                string.Join("\n", points.Select(point =>
                    When(point.Timestamp!.Value) + " · " + format.FormatTemperature(point.X) + " · "
                    + point.Y.ToString("0.0", CultureInfo.CurrentCulture) + " kWh/100 km")),
                XAxisLabel: Text("LogChartAxisTemperature", "Temperature"),
                YAxisLabel: Text("LogChartAxisConsumption", "Consumption"));
        consumptionTemperatureCard.SetContent(
            Text("LogConsumptionTemperatureChartTitle", "Consumption by temperature"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshDistanceChart()
    {
        var weekly = distanceGranularity == 1;
        var rangeOdometer = FunctionalUxPresentation.FilterHistoryRange(
            context.OdometerSamples, currentRange, sample => sample.Timestamp);
        IReadOnlyList<OdometerPoint> odometer = rangeOdometer.Count > 1
            ? HistoryInsights.OdometerTrend(rangeOdometer)
            : Array.Empty<OdometerPoint>();
        var buckets = new Dictionary<DateTimeOffset, double>();
        string source;
        if (odometer.Count > 1)
        {
            for (var index = 1; index < odometer.Count; index++)
            {
                var delta = odometer[index].OdometerKm - odometer[index - 1].OdometerKm;
                if (!(delta > 0))
                {
                    continue;
                }

                var bucket = BucketStart(odometer[index].Timestamp, weekly);
                buckets[bucket] = buckets.GetValueOrDefault(bucket) + delta;
            }

            source = Text("LogDistanceFromOdometer", "Distance is the positive change between reported odometer readings.");
        }
        else
        {
            foreach (var trip in filteredTrips)
            {
                var bucket = BucketStart(trip.EndedAt, weekly);
                buckets[bucket] = buckets.GetValueOrDefault(bucket) + trip.DistanceKm;
            }

            source = Text("LogDistanceFromTrips", "Distance is the sum of inferred trips; it is not a provider odometer log.");
        }

        var ordered = buckets.OrderBy(entry => entry.Key).ToArray();
        HistoryChartSpec? spec = null;
        if (ordered.Length > 0)
        {
            var first = ordered[0].Key;
            var points = ordered.Select(entry =>
                new HistoryChartPoint((entry.Key - first).TotalDays, entry.Value)).ToArray();
            spec = new HistoryChartSpec(
                Text("LogDistanceOverTime", "Distance over time"),
                source,
                HistoryChartKind.Bars,
                new HistoryChartSeries[]
                {
                    new(weekly
                        ? Text("LogWeeklyDistance", "Weekly distance")
                        : Text("LogDailyDistance", "Daily distance"), points)
                },
                Array.Empty<HistoryChartBand>(),
                days => first.AddDays(days).ToString(weekly ? "MMM d" : "d MMM", CultureInfo.CurrentCulture),
                value => format.FormatDistance(value),
                string.Join("\n", ordered.Select(entry => entry.Key.ToString("d", CultureInfo.CurrentCulture)
                    + " · " + format.FormatDistance(entry.Value))),
                XAxisLabel: Text("LogChartAxisDate", "Date"),
                YAxisLabel: Text("LogChartAxisDistance", "Distance"));
        }

        distanceCard.SetContent(
            Text("LogDistanceHeading", "Distance over time"),
            spec is null ? NotReported + "." : source,
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshOdometerChart()
    {
        var points = HistoryInsights.OdometerTrend(
                FunctionalUxPresentation.FilterHistoryRange(
                    context.OdometerSamples, currentRange, sample => sample.Timestamp))
            .OrderBy(point => point.Timestamp)
            .ToArray();
        var first = points.Length > 0 ? points[0].Timestamp : DateTimeOffset.MinValue;
        var chartPoints = points.Select(point =>
            new HistoryChartPoint((point.Timestamp - first).TotalDays, point.OdometerKm, point.Timestamp)).ToArray();
        HistoryChartSpec? spec = points.Length < 2
            ? null
            : new HistoryChartSpec(
                Text("LogOdometerChartName", "Odometer progression"),
                Text("LogOdometerChartCaption",
                    "Reported odometer readings. Gaps and resets stay open instead of being connected."),
                HistoryChartKind.Line,
                new HistoryChartSeries[]
                {
                    new(Text("LogOdometerSeries", "Odometer"), chartPoints, MaxGapX: 14)
                },
                Array.Empty<HistoryChartBand>(),
                days => first.AddDays(days).ToString("d MMM", CultureInfo.CurrentCulture),
                value => format.FormatDistance(value),
                string.Join("\n", points.Select(point =>
                    When(point.Timestamp) + " · " + format.FormatDistance(point.OdometerKm))),
                MaxGapX: 14,
                XAxisLabel: Text("LogChartAxisDate", "Date"),
                YAxisLabel: Text("LogChartAxisDistance", "Distance"));
        odometerCard.SetContent(
            Text("LogOdometerChartTitle", "Odometer"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshMonthlyMileageChart()
    {
        var odometer = HistoryInsights.OdometerTrend(
            FunctionalUxPresentation.FilterHistoryRange(
                context.OdometerSamples, currentRange, sample => sample.Timestamp));
        var months = HistoryInsights.MonthlyMileage(odometer, format.HomeZone);
        var points = months.Select((month, index) =>
            new HistoryChartPoint(index, month.DistanceKm, month.Month)).ToArray();
        HistoryChartSpec? spec = points.Length == 0
            ? null
            : new HistoryChartSpec(
                Text("LogMonthlyMileageChartName", "Monthly mileage"),
                Text("LogMonthlyMileageChartCaption",
                    "Positive changes between reported odometer readings, attributed to the later reading's local month."),
                HistoryChartKind.Bars,
                new HistoryChartSeries[] { new(Text("LogMonthlyMileageSeries", "Distance"), points) },
                Array.Empty<HistoryChartBand>(),
                index =>
                {
                    var position = (int)Math.Round(index);
                    return position >= 0 && position < months.Count
                        ? months[position].Month.ToString("MMM yyyy", CultureInfo.CurrentCulture)
                        : string.Empty;
                },
                value => format.FormatDistance(value),
                string.Join("\n", months.Select(month =>
                    month.Month.ToString("MMMM yyyy", CultureInfo.CurrentCulture)
                    + " · " + format.FormatDistance(month.DistanceKm))),
                XAxisLabel: Text("LogChartAxisMonth", "Month"),
                YAxisLabel: Text("LogChartAxisDistance", "Distance"));
        monthlyMileageCard.SetContent(
            Text("LogMonthlyMileageChartTitle", "Mileage by month"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private DateTimeOffset BucketStart(DateTimeOffset stamp, bool weekly)
    {
        var local = TimeZoneInfo.ConvertTime(stamp, format.HomeZone);
        var day = new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, local.Offset);
        if (!weekly)
        {
            return day;
        }

        while (day.DayOfWeek != DayOfWeek.Monday)
        {
            day = day.AddDays(-1);
        }

        return day;
    }

    private void RefreshDrivingPatternChart()
    {
        var counts = new int[24];
        foreach (var trip in rangeTrips.Where(trip =>
                     !hiddenTripIds.Contains(trip.Id) && currentRange.Contains(trip.EndedAt)))
        {
            var local = TimeZoneInfo.ConvertTime(trip.StartedAt, format.HomeZone);
            counts[local.Hour]++;
        }

        var points = counts.Select((count, index) => new HistoryChartPoint(index, count)).ToArray();
        var spec = rangeTrips.Count == 0
            ? null
            : new HistoryChartSpec(
                Text("LogDrivingPattern", "Driving pattern"),
                Text("LogDrivingPatternCaption",
                    "Departure counts are grouped by the hour they begin in the reader's local time."),
                HistoryChartKind.Bars,
                new HistoryChartSeries[]
                {
                    new(Text("LogTripsSeries", "Trips"), points)
                },
                Array.Empty<HistoryChartBand>(),
                index => index is >= 0 and < 24 ? ((int)Math.Round(index)).ToString("00", CultureInfo.InvariantCulture) : string.Empty,
                value => value.ToString("0", CultureInfo.CurrentCulture),
                string.Join("\n", counts.Select((count, index) =>
                    index.ToString("00", CultureInfo.InvariantCulture) + ":00 · "
                    + count + " " + Text("LogTripsUnit", "trips"))),
                XAxisLabel: Text("LogChartAxisHour", "Departure hour"),
                YAxisLabel: Text("LogTripsUnit", "Trips"));
        drivingPatternCard.SetContent(
            Text("LogDrivingPatternHeading", "Driving pattern"),
            spec is null
                ? NotReported + "."
                : Text("LogDrivingPatternSummary", "When trips begin, grouped by local hour."),
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    private void RefreshBatteryHealthChart()
    {
        var readings = context.BatteryHealthReadings
            .Where(reading => currentRange.Contains(reading.Timestamp))
            .OrderBy(reading => reading.Timestamp)
            .ToArray();
        var first = readings.Length > 0 ? readings[0].Timestamp : DateTimeOffset.MinValue;
        var points = readings.Select(reading =>
            new HistoryChartPoint(
                (reading.Timestamp - first).TotalDays,
                reading.Value,
                reading.Timestamp)).ToArray();
        var unit = readings.Select(reading => reading.Unit)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "%";
        HistoryChartSpec? spec = points.Length == 0
            ? null
            : new HistoryChartSpec(
                Text("LogBatteryHealthChartName", "Battery health trend"),
                Text("LogBatteryHealthChartCaption",
                    "Reported health and state-of-health readings over the selected period."),
                HistoryChartKind.Line,
                new HistoryChartSeries[]
                {
                    new(Text("LogBatteryHealthSeries", "Battery health"), points, MaxGapX: 90)
                },
                Array.Empty<HistoryChartBand>(),
                days => first.AddDays(days).ToString("d MMM", CultureInfo.CurrentCulture),
                value => value.ToString("0.#", CultureInfo.CurrentCulture) + " " + unit,
                string.Join("\n", readings.Select(reading =>
                    When(reading.Timestamp) + " · "
                    + reading.Value.ToString("0.#", CultureInfo.CurrentCulture)
                    + " " + reading.Unit)),
                MaxGapX: 90,
                XAxisLabel: Text("LogChartAxisDate", "Date"),
                YAxisLabel: unit);
        batteryHealthCard.SetContent(
            Text("LogBatteryHealthChartTitle", "Battery health"),
            spec?.Description ?? NotReported + ".",
            spec,
            spec?.DataTableText ?? string.Empty);
    }

    // ------------------------------------------------------------- observations and audit rows

    private void RefreshObservedSections()
    {
        var observations = context.Observations
            .Where(item => currentRange.Contains(item.Timestamp)
                && ObservationMatchesGroup(item.Kind)
                && ActivityMatches(item.Kind))
            .OrderByDescending(item => item.Timestamp)
            .ToArray();
        var observedBySection = new Dictionary<string, List<LogValueRow>>(StringComparer.Ordinal);
        foreach (var kind in Enum.GetValues<LogObservationKind>())
        {
            var rows = observations.Where(item => item.Kind == kind)
                .Select(item => new LogValueRow(
                    item.Value ?? string.Empty,
                    When(item.Timestamp) + " · " + item.Title,
                    item.Note ?? string.Empty))
                .ToList();
            var id = SectionId(kind);
            observedBySection[id] = rows;
            if (id is "fuel" or "health")
            {
                // Both sections also carry store records; set them once below with both sources
                // concatenated so neither the observation nor the meter row is overwritten.
                continue;
            }

            SetObserved(id, rows.ToArray());
        }

        var fills = context.FuelFills.Where(item => currentRange.Contains(item.Date))
            .OrderByDescending(item => item.Date).ToArray();
        var fuelRows = fills.Select(fill => new LogValueRow(
            fill.Liters.ToString("0.0", CultureInfo.CurrentCulture) + " L",
            When(fill.Date) + " · Fuel fill",
            fill.OdometerKm is { } odo ? format.FormatDistance(odo) : string.Empty)).ToList();
        foreach (var economy in HistoryInsights.FuelEconomyBetweenFills(fills))
        {
            fuelRows.Add(new LogValueRow(
                economy.LitersPer100Km.ToString("0.0", CultureInfo.CurrentCulture) + " L/100 km",
                When(economy.Date) + " · Fuel economy",
                format.FormatCurrency(economy.PricePerLiter) + "/L"));
        }

        var showFuel = GroupIncludes(HistoryGroup.All, HistoryGroup.EnergyAndFuel);
        SetObserved("fuel", showFuel
            ? observedBySection.GetValueOrDefault("fuel", new List<LogValueRow>())
                .Concat(fuelRows).ToArray()
            : Array.Empty<LogValueRow>());

        IReadOnlyList<OdometerPoint> odometer = context.OdometerSamples
            .Where(item => currentRange.Contains(item.Timestamp))
            .ToArray() is { Length: > 1 } readings
                ? HistoryInsights.OdometerTrend(readings)
                : Array.Empty<OdometerPoint>();
        var odometerRows = odometer.Select(point =>
            new LogValueRow(format.FormatDistance(point.OdometerKm), When(point.Timestamp))).ToList();
        if (HistoryInsights.DistanceCovered(odometer) is { } covered)
        {
            odometerRows.Add(new LogValueRow(format.FormatDistance(covered), "Distance covered"));
        }

        if (HistoryInsights.AverageKmPerDay(odometer) is { } perDay)
        {
            odometerRows.Add(new LogValueRow(format.FormatDistance(perDay), "Average per day"));
        }

        SetObserved("odometer", GroupIncludes(HistoryGroup.All, HistoryGroup.Driving, HistoryGroup.Status)
            ? odometerRows.ToArray()
            : Array.Empty<LogValueRow>());

        var healthRows = context.BatteryHealthReadings.Where(item => currentRange.Contains(item.Timestamp))
            .OrderByDescending(item => item.Timestamp)
            .Select(item => new LogValueRow(
                item.Value.ToString("0.0", CultureInfo.CurrentCulture) + " " + item.Unit,
                When(item.Timestamp),
                item.Note ?? string.Empty));
        var showHealth = GroupIncludes(HistoryGroup.All, HistoryGroup.Status);
        SetObserved("health", showHealth
            ? observedBySection.GetValueOrDefault("health", new List<LogValueRow>())
                .Concat(healthRows).ToArray()
            : Array.Empty<LogValueRow>());

        var audit = context.CommandAudit.Where(item => currentRange.Contains(item.Timestamp))
            .OrderByDescending(item => item.Timestamp).ToArray();
        var auditRows = new List<LogValueRow>();
        if (audit.Length > 0)
        {
            var successes = audit.Count(item => item.Outcome.Equals("success", StringComparison.OrdinalIgnoreCase));
            var latencies = audit.Where(item => item.LatencyMs is { } value && double.IsFinite(value))
                .Select(item => item.LatencyMs!.Value).ToArray();
            auditRows.Add(new LogValueRow(
                successes + " / " + audit.Length,
                Text("LogAuditSuccessRate", "Success rate")));
            if (latencies.Length > 0)
            {
                auditRows.Add(new LogValueRow(
                    latencies.Average().ToString("0", CultureInfo.CurrentCulture) + " ms",
                    Text("LogAuditLatency", "Average latency")));
            }

            auditRows.AddRange(audit.Take(5).Select(item => new LogValueRow(
                item.Outcome,
                When(item.Timestamp) + " · " + item.Command,
                item.Failure ?? string.Empty)));
        }

        SetObserved("audit", GroupIncludes(HistoryGroup.All, HistoryGroup.Status)
            ? auditRows.ToArray()
            : Array.Empty<LogValueRow>());

        if (GroupIncludes(HistoryGroup.All, HistoryGroup.Status) && context.Coverage is { } coverage)
        {
            SetObserved("coverage", new[]
            {
                new LogValueRow(When(coverage.From), Text("LogCoverageFrom", "From")),
                new LogValueRow(When(coverage.To), Text("LogCoverageTo", "To")),
                new LogValueRow(coverage.SampledDays + " / " + coverage.ExpectedDays,
                    Text("LogCoverageDays", "Days with readings")),
                new LogValueRow(coverage.ConfidenceNote ?? string.Empty,
                    Text("LogCoverageNote", "Note"))
            });
        }
        else
        {
            SetObserved("coverage", Array.Empty<LogValueRow>());
        }

        SetObserved("confidence", !GroupIncludes(HistoryGroup.All, HistoryGroup.Status)
            || string.IsNullOrWhiteSpace(context.DataConfidenceNote)
            ? Array.Empty<LogValueRow>()
            : new LogValueRow[] { new(context.DataConfidenceNote!, Text("LogConfidenceNote", "Note")) });
    }

    private static string SectionId(LogObservationKind kind) => kind switch
    {
        LogObservationKind.Fuel => "fuel",
        LogObservationKind.Warning => "warning",
        LogObservationKind.AirCleaning => "air-cleaning",
        LogObservationKind.Activity => "activity",
        LogObservationKind.Tyre => "tyre",
        LogObservationKind.AirQuality => "air-quality",
        LogObservationKind.CabinTemperature => "cabin",
        LogObservationKind.Health => "health",
        _ => "other"
    };

    private bool ActivityMatches(LogObservationKind kind) => activityFilter switch
    {
        "fuel" => kind == LogObservationKind.Fuel,
        "warnings" => kind == LogObservationKind.Warning,
        "health" => kind == LogObservationKind.Health,
        "cabin" => kind is LogObservationKind.AirCleaning or LogObservationKind.AirQuality
            or LogObservationKind.CabinTemperature,
        "activity" => kind is LogObservationKind.Activity or LogObservationKind.Warning,
        "other" => kind is LogObservationKind.Tyre or LogObservationKind.Other,
        "charging" or "trips" => false,
        _ => true
    };

    private void SetObserved(string id, IReadOnlyList<LogValueRow> rows)
    {
        if (!observedSections.TryGetValue(id, out var section))
        {
            return;
        }

        section.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rows.Count > 0)
        {
            section.SetContent(string.IsNullOrEmpty(section.Title) ? id : section.Title, rows, string.Empty);
        }
    }

    // ----------------------------------------------------------------------------- exports

    private void RefreshExportState()
    {
        ExportSection.Visibility = !isLoading && terminalState == LogPeriodStatus.HasData
            ? Visibility.Visible
            : Visibility.Collapsed;
        var rows = BuildExportRows(exportScope == 1);
        var unavailable = rows.Count == 0
            ? Text("LogExportNoRows", "No trips with a known vehicle identity are available to export.")
            : WindowHandle == 0
                ? Text("LogExportNoWindow", "A window is needed before a file can be chosen.")
                : string.Empty;
        ExportSaveButton.IsEnabled = unavailable.Length == 0;
        AutomationProperties.SetHelpText(ExportSaveButton, unavailable);
        ExportAvailability.Text = unavailable;
        ExportAvailability.Visibility = unavailable.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExportLocationNote.Text = context.LocationConsent
            ? Text("LogExportLocationIncluded", "Precise coordinates will be included because location sharing is allowed.")
            : Text("LogExportLocationNote", "Precise coordinates are excluded until location sharing is allowed.");
    }

    private static string ExportLabel(int index) => index switch
    {
        1 => Text("LogExportJsonLabel", "JSON document"),
        2 => Text("LogExportGpxLabel", "GPX track"),
        3 => Text("LogExportTextLabel", "Text document"),
        _ => Text("LogExportCsvLabel", "CSV document")
    };

    private static string ExportExtension(int index) => index switch
    {
        1 => ".json",
        2 => ".gpx",
        3 => ".txt",
        _ => ".csv"
    };

    private static HistoryExportFormat ExportFormatFromIndex(int index) => index switch
    {
        1 => HistoryExportFormat.Json,
        2 => HistoryExportFormat.Gpx,
        3 => HistoryExportFormat.Text,
        _ => HistoryExportFormat.Csv
    };

    private IReadOnlyList<HistoryExportRow> BuildExportRows(bool fullHistory)
    {
        IReadOnlyList<DetectedTrip> source = fullHistory
            ? trips.Where(trip => !hiddenTripIds.Contains(trip.Id)).OrderByDescending(trip => trip.EndedAt).ToArray()
            : filteredTrips;
        var rows = new List<HistoryExportRow>();
        foreach (var trip in source)
        {
            var vin = string.IsNullOrWhiteSpace(context.Vin) ? trip.Vin : context.Vin!;
            if (string.IsNullOrWhiteSpace(vin))
            {
                continue;
            }

            rows.Add(new HistoryExportRow(
                trip.Id,
                vin,
                trip.StartedAt,
                trip.EndedAt,
                trip.DistanceKm,
                trip.AverageConsumption,
                trip.AmbientTemperatureCelsius,
                trip.StartLatitude,
                trip.StartLongitude,
                trip.EndLatitude,
                trip.EndLongitude,
                provenance: "vehicle",
                isEstimate: true));
        }

        return rows;
    }

    private PeriodReportInput BuildPeriodReportInput()
    {
        var reportTrips = filteredTrips.Select(trip => new PeriodReportTrip(
            trip.EndedAt,
            trip.DistanceKm,
            TripCost.EnergyKwh(trip.DistanceKm, trip.AverageConsumption))).ToArray();
        var charges = filteredSessions
            .Where(session => session.HasKnownEnergy)
            .Select(session => new PeriodReportCharge(
                session.StartedAt,
                HistoryInsights.SessionEnergy(session).Kwh,
                ResolvedCost(session, format.CurrencySymbol)?.Amount))
            .ToArray();
        var reportPeriod = new ReportPeriod(
            ReportCadence.Weekly,
            currentRange.Start,
            currentRange.End);
        return new PeriodReportInput(
            VehicleName: string.IsNullOrWhiteSpace(context.VehicleName) ? "Hisingen" : context.VehicleName!.Trim(),
            Vin: context.Vin ?? string.Empty,
            Period: reportPeriod,
            Trips: reportTrips,
            Charges: charges,
            Maintenance: Array.Empty<MaintenanceEntry>(),
            OdometerStartKm: null,
            OdometerEndKm: null,
            Depreciation: null,
            DepreciationBasis: null,
            CurrencySymbol: format.CurrencySymbol,
            DistanceUnit: format.DistanceUnit,
            GeneratedAt: DateTimeOffset.Now,
            Redacted: true);
    }

    private void Notice(string message)
    {
        ExportStatus.Text = message;
        ExportStatus.Visibility = Visibility.Visible;
    }

    private async void OnExportSaveClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var fullHistory = exportScope == 1;
            var rows = BuildExportRows(fullHistory);
            if (rows.Count == 0)
            {
                Notice(Text("LogExportNoRows", "No trips with a known vehicle identity are available to export."));
                return;
            }

            var request = new HistoryExportRequest(
                fullHistory ? HistoryExportScope.FullHistory : HistoryExportScope.SelectedPeriod,
                fullHistory ? null : new HistoryExportPeriod(currentRange.Start, currentRange.End.AddTicks(-1)),
                context.LocationConsent,
                ExportFormatFromIndex(exportFormat),
                redactVin: true,
                generatedAt: DateTimeOffset.Now,
                string.IsNullOrWhiteSpace(context.VehicleName) ? "Hisingen" : context.VehicleName!.Trim());
            var content = new HistoryExporter(request).Export(rows);
            var name = "hisingen-history-" + DateTimeOffset.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var (done, error) = await HistoryExportService.SaveAsync(
                WindowHandle, name, ExportLabel(exportFormat), ExportExtension(exportFormat), content);
            Notice(error ?? (done
                ? string.Format(CultureInfo.CurrentCulture,
                    Text("LogExportSaved", "Saved {0} trips."), rows.Count)
                : Text("LogExportCancelled", "No file was chosen.")));
        }
        catch (Exception)
        {
            Notice(Text("LogExportFailed", "The export could not be written."));
        }
    }

    private async void OnExportCopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var (done, error) = await HistoryExportService.CopyAsync(
                VehiclePeriodReport.SummaryText(BuildPeriodReportInput()));
            Notice(error ?? (done
                ? Text("LogSummaryCopied", "Period summary copied.")
                : Text("LogSummaryCopyFailed", "The summary could not be copied.")));
        }
        catch (Exception)
        {
            Notice(Text("LogSummaryCopyFailed", "The summary could not be copied."));
        }
    }

    /// <summary>
    /// The share action sits beside Save and Copy. It is built here so the Log markup keeps its
    /// export row and this addition stays inside the Log page.
    /// </summary>
    private void BuildShareButton()
    {
        if (shareButton is not null || ExportCopyButton.Parent is not Panel actions)
        {
            return;
        }

        var button = new Button
        {
            Content = Text("LogExportShare", "Share…")
        };
        if (Application.Current?.Resources.TryGetValue("HisOutlinedButtonStyle", out var style) is true
            && style is Microsoft.UI.Xaml.Style outlined)
        {
            button.Style = outlined;
        }

        AutomationProperties.SetName(button, Text("LogExportShareName", "Share period report"));
        button.Click += OnShareClick;
        actions.Children.Add(button);
        shareButton = button;
    }

    /// <summary>The newest trip with a reported start position; unknown readings stay absent.</summary>
    private ShareLocation? LatestPreciseLocation()
    {
        foreach (var trip in filteredTrips.OrderByDescending(trip => trip.EndedAt))
        {
            if (trip.StartLatitude is { } latitude && trip.StartLongitude is { } longitude)
            {
                return new ShareLocation(latitude, longitude);
            }
        }

        return null;
    }

    private async void OnShareClick(object sender, RoutedEventArgs e)
    {
        shareLocationCheck = null;
        if (XamlRoot is null || WindowHandle == 0)
        {
            Notice(Text("LogShareNoWindow", "A window is needed before sharing."));
            return;
        }

        // Privacy redaction wins over saved location consent; the page never raises it.
        var redacted = (Application.Current as App)?.PrivacyRedactionEnabled ?? true;
        var allowed = context.LocationConsent && !redacted;
        var location = allowed ? LatestPreciseLocation() : null;
        var canOfferLocation = allowed && location is { } place && place.IsPrecise;

        try
        {
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new TextBlock
            {
                Text = canOfferLocation
                    ? Text("Log.Share.BodyLocation",
                        "The share sheet receives this period report with the VIN withheld. Precise location stays off unless you select it below.")
                    : Text("Log.Share.Body",
                        "The share sheet receives this period report with the VIN withheld. Precise location is not shared."),
                TextWrapping = TextWrapping.Wrap
            });
            if (canOfferLocation)
            {
                shareLocationCheck = new CheckBox
                {
                    Content = Text("Log.Share.IncludeLocation", "Include precise location from the newest trip"),
                    IsChecked = false
                };
                AutomationProperties.SetName(shareLocationCheck,
                    Text("Log.Share.IncludeLocation", "Include precise location from the newest recorded trip"));
                content.Children.Add(shareLocationCheck);
            }

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = Text("Log.Share.Title", "Share period report"),
                Content = content,
                PrimaryButtonText = Text("Log.Share.Confirm", "Share"),
                CloseButtonText = Text("Log.Share.Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };

            // Closing the dialog, or a dialog that cannot open, is a refusal. Nothing is shared.
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            var includeLocation = shareLocationCheck?.IsChecked == true;
            var payload = SharePayloadBuilder.BuildPeriodReport(
                BuildPeriodReportInput(), includeLocation, includeLocation ? location : null);
            var (done, error) = ShareService.Share(payload, WindowHandle);
            Notice(error ?? (done
                ? Text("Log.Share.Opened", "The share sheet is open.")
                : Text("Log.Share.Failed", "The share sheet could not be opened.")));
        }
        catch (Exception exception)
        {
            StartupLog.Write("log-share", exception);
            Notice(Text("Log.Share.Failed", "The share sheet could not be opened."));
        }
        finally
        {
            shareLocationCheck = null;
        }
    }

    // ---------------------------------------------------------------------------- interactions

    private void OnSectionJumpChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SectionJumpBox.SelectedItem is not LogChoice { Value: string name }
            || FindName(name) is not FrameworkElement element)
        {
            return;
        }

        ScrollTo(element);
    }

    private void ScrollTo(FrameworkElement element)
    {
        var position = element.TransformToVisual(RootScrollViewer)
            .TransformPoint(new Windows.Foundation.Point(0, 0));
        RootScrollViewer.ChangeView(
            null,
            Math.Max(0, RootScrollViewer.VerticalOffset + position.Y - 8),
            null,
            NowMotion.ReducedMotionPreferred);
    }

    /// <summary>The footer's Export history link goes to the export section, the same as the jump list.</summary>
    private void OnFooterExportClick(object sender, RoutedEventArgs e) => ScrollTo(ExportSection);

    private void OnActivityFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        activityFilter = ActivityFilterBox.SelectedIndex switch
        {
            1 => "charging",
            2 => "trips",
            3 => "fuel",
            4 => "warnings",
            5 => "health",
            6 => "cabin",
            7 => "other",
            _ => "all"
        };
        Refresh();
    }

    private void OnDistanceGranularityChanged(object sender, SelectionChangedEventArgs e)
    {
        distanceGranularity = DistanceGranularityBox.SelectedIndex;
        RefreshCharts();
    }

    private void OnSessionSearchChanged(object sender, TextChangedEventArgs e)
    {
        sessionSearch = SessionSearchBox.Text.Trim();
        Recompute();
        Refresh();
    }

    private void OnTripSearchChanged(object sender, TextChangedEventArgs e)
    {
        tripSearch = TripSearchBox.Text.Trim();
        Recompute();
        Refresh();
    }

    private void OnSessionSearchClear(object sender, RoutedEventArgs e) => SessionSearchBox.Text = string.Empty;

    private void OnTripSearchClear(object sender, RoutedEventArgs e) => TripSearchBox.Text = string.Empty;

    private void OnSessionPlaceChipClick(object sender, RoutedEventArgs e) =>
        SelectChip(sender, ref placeFilter);

    private void OnSessionMonthChipClick(object sender, RoutedEventArgs e) =>
        SelectChip(sender, ref monthFilter);

    private void OnSessionTimeChipClick(object sender, RoutedEventArgs e) =>
        SelectChip(sender, ref timeFilter);

    private void OnSessionPeakChipClick(object sender, RoutedEventArgs e) =>
        SelectChip(sender, ref peakFilter);

    private void SelectChip(object sender, ref string selected)
    {
        if (sender is not FrameworkElement { DataContext: LogFilterChip chip })
        {
            return;
        }

        selected = chip.Key == selected || chip.Key == "all" ? "all" : chip.Key;
        Recompute();
        Refresh();
    }

    private void OnTripSortChanged(object sender, SelectionChangedEventArgs e)
    {
        tripSort = TripSortBox.SelectedIndex;
        Recompute();
        Refresh();
    }

    private void OnExportScopeChanged(object sender, SelectionChangedEventArgs e)
    {
        exportScope = ExportScopeBox.SelectedIndex;
        RefreshExportState();
    }

    private void OnExportFormatChanged(object sender, SelectionChangedEventArgs e) =>
        exportFormat = ExportFormatBox.SelectedIndex;

    private void OnSessionRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LogSessionRow row } && row.Key.Length > 0)
        {
            selectedSessionId = row.Key;
            RefreshLists();
        }
    }

    private void OnSessionDetailClose(object sender, RoutedEventArgs e)
    {
        selectedSessionId = string.Empty;
        RefreshLists();
    }

    private void OnTripRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LogValueRow row } && row.Key.Length > 0)
        {
            selectedTripId = row.Key;
            RefreshLists();
        }
    }

    private void OnTripPurposeClick(object sender, RoutedEventArgs e)
    {
        if (selectedTripId.Length == 0
            || sender is not FrameworkElement { DataContext: LogFilterChip chip })
        {
            return;
        }

        tripPurposes[selectedTripId] = chip.Key;
        TripPurposeRequested?.Invoke(this, (selectedTripId, chip.Key));
        RefreshLists();
    }

    private async void OnTripMapClick(object sender, RoutedEventArgs e)
    {
        if (!context.LocationConsent
            || filteredTrips.FirstOrDefault(trip => trip.Id == selectedTripId) is not
            { StartLatitude: { } latitude, StartLongitude: { } longitude })
        {
            return;
        }

        var url = string.Format(
            CultureInfo.InvariantCulture,
            "https://www.openstreetmap.org/?mlat={0}&mlon={1}#map=14/{0}/{1}",
            latitude,
            longitude);
        try
        {
            var opened = await Windows.System.Launcher.LaunchUriAsync(new Uri(url));
            if (!opened)
            {
                Notice(Text("LogMapOpenFailed", "The map could not be opened."));
            }
        }
        catch (Exception)
        {
            Notice(Text("LogMapOpenFailed", "The map could not be opened."));
        }
    }

    private void OnTripHideClick(object sender, RoutedEventArgs e)
    {
        if (selectedTripId.Length == 0)
        {
            return;
        }

        hiddenTripIds.Add(selectedTripId);
        TripVisibilityRequested?.Invoke(this, (selectedTripId, true));
        selectedTripId = string.Empty;
        Recompute();
        Refresh();
    }

    private void OnTripRestoreClick(object sender, RoutedEventArgs e)
    {
        foreach (var id in hiddenTripIds.ToArray())
        {
            TripVisibilityRequested?.Invoke(this, (id, false));
        }

        hiddenTripIds.Clear();
        Recompute();
        Refresh();
    }
}
