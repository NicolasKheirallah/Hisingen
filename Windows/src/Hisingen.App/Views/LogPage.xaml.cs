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

/// <summary>
/// The evidence-first Log surface. Every readout reads from a snapshot applied through the
/// Apply* methods and filtered once per change; the page never invents a reading or a state.
/// </summary>
public sealed partial class LogPage : Page
{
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
    private IReadOnlyDictionary<string, string> placeNames = new Dictionary<string, string>(StringComparer.Ordinal);

    private IReadOnlyList<LogValueRow> tripRows = Array.Empty<LogValueRow>();
    private IReadOnlyList<LogSessionRow> sessionRows = Array.Empty<LogSessionRow>();

    private HistoryPeriod period = HistoryPeriod.ThirtyDays;
    private HistoryGroup group = HistoryGroup.All;
    private LogPeriodStatus terminalState = LogPeriodStatus.NeverRecorded;
    private bool isLoading = true;
    private bool storeUnreadable;
    private int? historyRetentionDays;
    private readonly string defaultUnreadableReason;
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
    private int exportDataset;
    private ReportCadence reportCadence = ReportCadence.Monthly;
    private int reportPeriodsBack;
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
    private readonly LogChartCard tyrePressureCard = new();
    private readonly LogChartCard airQualityCard = new();
    private readonly LogChartCard cabinTemperatureCard = new();
    private readonly LogChartCard fuelHistoryCard = new();
    private readonly LogChartCard distanceCard = new();
    private readonly LogChartCard odometerCard = new();
    private readonly LogChartCard monthlyMileageCard = new();
    private readonly LogChartCard drivingPatternCard = new();
    private readonly LogChartCard batteryHealthCard = new();
    private readonly LogChartCard sessionCurveCard = new();
    private readonly LogChartCard sessionCurrentCard = new();
    private readonly LogChartCard sessionVoltageCard = new();
    private readonly Dictionary<string, LogObservationSection> observedSections = new(StringComparer.Ordinal);
    private TabComposition composition = TabComposition.Default;
    private ElectricityRatePolicy ratePolicy = NeutralPolicy;
    private double fallbackPricePerKwh;
    private string costCurrency = "SEK";
    private bool priceSlotsAreAllIn;
    private IReadOnlyList<PlannerPriceSlot> priceSlots = [];

    /// <summary>Totals for one set of records. Unknown values stay null; the average uses only priced energy.</summary>
    private sealed record PeriodTotals(
        double EnergyKwh,
        double PricedKwh,
        double? Cost,
        double DistanceKm,
        bool HasKnownEnergy,
        double? DrivingKwhPer100Km,
        string? Currency,
        double? PricedCost = null)
    {
        /// <summary>Cost over priced energy. A priced session with no attributed energy (a charger
        /// total alone) counts toward the cost total, never toward this rate's numerator.</summary>
        public double? AverageRate => PricedCost is { } priced && PricedKwh > 0 ? priced / PricedKwh : null;
    }

    public LogPage()
    {
        InitializeComponent();
        History.HistoryChartRendering.DisplayZone = format.HomeZone;
        History.HistoryChartRendering.DisplayClock = format.EffectiveClock;
        defaultUnreadableReason = UnreadableReason.Text;
        AutomationProperties.SetName(PeriodChoices, Text("LogPeriodFilterLabel.Text", "Period"));
        AutomationProperties.SetName(GroupChoices, Text("LogGroupFilterLabel.Text", "Group"));
        SessionSearchBox.PlaceholderText = Text("LogSessionSearchPlaceholder", "Place or date");
        TripSearchBox.PlaceholderText = Text("LogTripSearchPlaceholder", "Date or distance");
        SessionPlaceLabel.Text = Text("LogFilterPlace", "Place");
        SessionMonthLabel.Text = Text("LogFilterMonth", "Month");
        SessionTimeLabel.Text = Text("LogFilterTime", "Time of day");
        SessionPriceFilterLabel.Text = Text("LogFilterPeakPower", "Peak power");
        CustomRangeFlyout.Closed += (_, _) => SyncChoices();
        BuildNavigationMenus();
        BuildObservedSections();
        AutomationProperties.SetLiveSetting(ExportStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(ExportAvailability, AutomationLiveSetting.Polite);
        AutomationProperties.SetHelpText(ExportBackupButton, Text("LogExportBackupHelp",
            "Writes a full copy of the local databases through the same backup action Settings uses."));
        BuildShareButton();
        SubscribeToHostRefresh();
        ApplyPageSizePreference(reset: true);
        Recompute();
        Refresh();
        Loaded += (_, _) =>
        {
            if (ApplyPageSizePreference(reset: false))
            {
                Recompute();
                Refresh();
            }
        };
    }

    /// <summary>
    /// Attaches a card to its host only when it is not already there. Reassigning the same
    /// ContentControl.Content value makes WinUI try to reparent the element, which throws
    /// "Element is already the child of another element" during a refresh.
    /// </summary>
    private static void AttachOnce(ContentControl host, UIElement content)
    {
        if (!ReferenceEquals(host.Content, content))
        {
            host.Content = content;
        }
    }

    public ViewNavigation Navigation { get; private set; } = ViewNavigation.Initial;

    public event EventHandler<ViewSurface>? NavigateRequested;

    /// <summary>Kept for the shell's wiring. Log no longer carries a Settings link, so it is not raised.</summary>
#pragma warning disable CS0067
    public event EventHandler<string>? SettingsRequested;
#pragma warning restore CS0067

    /// <summary>Raised by the unreadable state's Refresh action so the shell can re-read history.</summary>
    public event EventHandler? HistoryRefreshRequested;

#pragma warning disable CS0067 // Kept for the shell's existing subscriptions; the page persists directly.
    public event EventHandler<ChargingSessionEditArgs>? SessionEditRequested;

    /// <summary>A purpose the reader chose. The host owns persistence; the page only asks.</summary>
    public event EventHandler<(string TripId, string Purpose)>? TripPurposeRequested;

    /// <summary>A hide or restore the reader chose. The host owns persistence; the page only asks.</summary>
    public event EventHandler<(string TripId, bool Hidden)>? TripVisibilityRequested;
#pragma warning restore CS0067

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
        History.HistoryChartRendering.DisplayZone = format.HomeZone;
        History.HistoryChartRendering.DisplayClock = format.EffectiveClock;
        Recompute();
        Refresh();
    }

    /// <summary>
    /// Applies the reader's electricity-rate policy and fixed tariff. Session costs use the same
    /// policy as the planner: a metered charger total wins, then the session's own spot/stored
    /// price, then the fixed tariff.
    /// </summary>
    /// <summary>
    /// Money in the currency the total was actually priced in. When it differs from the configured
    /// display currency the ISO code is shown instead of the configured symbol, so a EUR total is
    /// never labelled as kronor.
    /// </summary>
    private string Money(double amount, string? currency)
    {
        var configured = CurrencyCode.Normalize(format.CurrencySymbol, "SEK");
        var resolved = CurrencyCode.Normalize(currency, configured);
        return CurrencyCode.Same(configured, resolved)
            ? format.FormatCurrency(amount)
            : (format with { CurrencySymbol = resolved }).FormatCurrency(amount);
    }

    public void ApplyCostPolicy(
        ElectricityRatePolicy policy, double fixedPricePerKwh, string? currency = null)
    {
        ratePolicy = policy;
        fallbackPricePerKwh = double.IsFinite(fixedPricePerKwh) && fixedPricePerKwh >= 0
            ? fixedPricePerKwh : 0;
        costCurrency = CurrencyCode.Normalize(currency, format.CurrencySymbol);
        Recompute();
        Refresh();
    }

    public void ApplyPriceSlots(IReadOnlyList<PlannerPriceSlot>? slots, bool allIn = false)
    {
        priceSlots = slots ?? [];
        priceSlotsAreAllIn = allIn || !CurrencyCode.Same(costCurrency, "SEK");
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
        ApplySupplement(CurrentSupplement());
        Recompute();
        Refresh();
    }

    /// <summary>Trips belong to Driving; charging sessions belong to Charging; All shows both.</summary>
    public Visibility TripsVisibility => Composed(TabItemId.HistoryTrips)
        && group is HistoryGroup.All or HistoryGroup.Driving
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SessionsVisibility => Composed(TabItemId.HistoryChargingSessions)
        && group is HistoryGroup.All or HistoryGroup.Charging
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>
    /// Applies the saved Log composition. Sections the reader switched off stay collapsed even
    /// when their period has data; switching one back on is followed by a fresh presentation.
    /// </summary>
    public void ApplyTabComposition(TabComposition composition)
    {
        ArgumentNullException.ThrowIfNull(composition);
        this.composition = composition;
        ApplyPageSizePreference(reset: true);
        Recompute();
        Refresh();
    }

    /// <summary>
    /// A card draws only when the reader placed it on the Log tab and did not switch it off.
    /// Checking the switch alone left removed cards visible; PlanPage gates the same way.
    /// </summary>
    private bool Composed(TabItemId item) => LogCompositionPlan.IsComposed(composition, item);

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
        new(Text("LogGroupCabin.Text", "Cabin"), HistoryGroup.Cabin),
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
}
