using Hisingen.App.Platform;
using System.Globalization;
using Hisingen.App.Views.Controls;
using Hisingen.Domain;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Hisingen.App.Views;

/// <summary>Write actions the Plan surface can ask a host to dispatch through CommandAuthority.</summary>
public enum PlanCommand
{
    AddSchedule,
    EditSchedule,
    ViewDetails,
    DeleteSchedule,
    Retry
}

/// <summary>One reported reading plus the source that produced it and any fallback used.</summary>
public readonly record struct PlanReading(
    double? Value,
    string Source,
    bool UsedFallback = false,
    string? FallbackReason = null);

/// <summary>A reported instant plus its provenance, used for the cheapest charging window.</summary>
public readonly record struct PlanTimeReading(
    DateTimeOffset? Value,
    string Source,
    bool UsedFallback = false,
    string? FallbackReason = null);

/// <summary>The three planner statuses the source surface can report.</summary>
public enum PlanPlannerNotice
{
    None,
    PricesUnavailable,
    ChargeLongerThanOutlook,
    PricesArriveLater
}

/// <summary>Read-only planner and charging figures. Nothing here fabricates a value.</summary>
public sealed record PlanFigures(
    PlanReading? ChargeTargetPercent = null,
    PlanReading? ChargeCurrentAmps = null,
    PlanTimeReading? CheapestWindowStart = null,
    PlanTimeReading? CheapestWindowEnd = null,
    PlanReading? PlannedAveragePrice = null,
    PlanReading? PriceNow = null,
    PlanPlannerNotice Notice = PlanPlannerNotice.None,
    string? NoticeArgument = null,
    ChargingPlannerPriceChart? PriceChart = null,
    double? EstimatedCost = null,
    double? EstimatedSavings = null,
    bool UsesModelCapacity = false,
    string? PriceUnit = null,
    PlanReading? ClimateTemperatureCelsius = null,
    int? DriverSeatHeatingLevel = null,
    int? SteeringWheelHeatingLevel = null,
    PlanReading? ChargerPowerKw = null);

/// <summary>One schedule row, keyed by the domain identity so display order cannot rename it.</summary>
public sealed class PlanScheduleRow
{
    public string Identity { get; init; } = string.Empty;
    public string TimeText { get; init; } = string.Empty;
    public string KindText { get; init; } = string.Empty;
    public string DetailText { get; init; } = string.Empty;
    public string ActionLabel { get; init; } = string.Empty;
    public string ActionName { get; init; } = string.Empty;
    public bool ActionEnabled { get; init; }
    public bool ActionIsEnabled { get; init; }
    public bool IsEdit { get; init; }
    public bool DeleteEnabled { get; init; }
    public bool DeleteIsEnabled { get; init; }
    public string DeleteName { get; init; } = string.Empty;
    public string ActionHelp { get; init; } = string.Empty;
    public string DeleteHelp { get; init; } = string.Empty;

    /// <summary>Kind and detail on one muted line under the time.</summary>
    public string SummaryText => string.IsNullOrWhiteSpace(DetailText)
        ? KindText
        : KindText + " · " + DetailText;

    /// <summary>What a screen reader announces for the row: time, kind and detail.</summary>
    public string AutomationName => TimeText + ", " + SummaryText;

    public Visibility ActionVisibility => ActionEnabled ? Visibility.Visible : Visibility.Collapsed;

    public Visibility DeleteVisibility => DeleteEnabled ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>
/// The time-first Plan surface. Every figure goes through the shared availability gate and the
/// domain format policy. Write actions stay hidden until a host supplies a dispatcher that
/// reaches CommandAuthority, so the page never presents an action it cannot perform.
/// </summary>
public sealed partial class PlanPage : Page
{
    private static readonly IReadOnlyList<PlanSchedule> NoSchedules = [];

    private readonly Dictionary<string, PlanSchedule> scheduleByIdentity = new(StringComparer.Ordinal);

    private IReadOnlyList<PlanSchedule> schedules = NoSchedules;
    private DateTimeOffset referenceNow = DateTimeOffset.UtcNow;
    private bool schedulesUnavailable;
    private bool isLoading;
    private bool isCharging;
    private bool timerUpdateQueued;
    private bool signedIn;
    private bool featureEnabled = true;
    private bool capability;
    private bool reported;
    private DateTimeOffset? departureOverride;
    private DepartureAssessment? readiness;
    private ChargingPlannerViewModel? planner;
    private ChargingPlannerViewModel? emptyPlanner;
    private string? departureProvenance;
    private PlanFigures? figures;
    private string? errorReason;
    private PlanSchedule? pendingDelete;
    private Func<PlanCommand, PlanSchedule?, Task>? dispatcher;
    private Func<PlanSchedule, bool>? canEdit;
    private Func<PlanSchedule, bool>? canDelete;
    private Func<Task<bool>>? ownerVerification;
    private bool redactSensitive;
    private string? homeChargerVehicle;
    private FormatPolicy format = CreateFormat();

    public PlanPage()
    {
        InitializeComponent();
        // The page heading names the planner, so the card's own title is not drawn twice.
        PlanPlannerCard.ShowTitle = false;
        PlanPlannerCard.ShowOpenInPlan = false;
        PlanHomeCharger.SignInRequested += (_, _) => SettingsRequested?.Invoke(this, "homeCharging");
        PlanHomeCharger.ChargeNowRequested += (_, _) => RequestHomeCharger(NowHomeChargerAction.ChargeNow);
        PlanHomeCharger.PauseRequested += (_, _) => RequestHomeCharger(NowHomeChargerAction.Pause);
        PlanHomeCharger.ResumeRequested += (_, _) => RequestHomeCharger(NowHomeChargerAction.Resume);
        CheckTimePicker.SelectedTime = TimeSpan.FromHours(DateTime.Now.Hour);
        DayRuler.NowMinuteProvider = () => ClockMinute(DateTimeOffset.UtcNow);
        WireMountedControls();
        AutomationProperties.SetLiveSetting(ScheduleActionAvailability, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(ChargingActionAvailability, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(ClimateActionAvailability, AutomationLiveSetting.Polite);
        Refresh();
    }

    public ViewNavigation Navigation { get; private set; } = ViewNavigation.Initial;

    public event EventHandler<ViewSurface>? NavigateRequested;

    /// <summary>The mounted planner card's Open in Plan row asks for navigation.</summary>
    public event EventHandler? PlannerOpenPlanRequested;

    /// <summary>An action on the mounted receipt card, for the host to authorize.</summary>
    public event EventHandler<NowReceiptAction>? ReceiptActionRequested;

    public event EventHandler<string>? SettingsRequested;

    public event Action<string, NowHomeChargerAction>? HomeChargerActionRequested;

    private void RequestHomeCharger(NowHomeChargerAction action)
    {
        if (homeChargerVehicle is { } vehicle)
        {
            HomeChargerActionRequested?.Invoke(vehicle, action);
        }
    }

    public void ApplyHomeCharger(HomeChargerViewModel? charger, string? vehicle)
    {
        homeChargerVehicle = vehicle;
        PlanHomeCharger.ViewModel = charger ?? new HomeChargerViewModel();
        PlanHomeCharger.Visibility = charger is not null && vehicle is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    public IReadOnlyList<PlanSchedule> Schedules => schedules;

    /// <summary>True only after a host supplies a dispatcher backed by CommandAuthority.</summary>
    public bool CommandsWired => dispatcher is not null;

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
            Refresh();
        }
    }

    public Visibility LoadingVisibility => isLoading ? Visibility.Visible : Visibility.Collapsed;

    public Visibility EmptyVisibility =>
        isLoading || schedules.Count > 0 ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Applies the locale and clock preference before any time is formatted.</summary>
    public void ApplyFormatPolicy(FormatPolicy? policy)
    {
        format = policy ?? CreateFormat();
        PlanPlannerCard.ApplyFormatPolicy(format);
        DayRuler.SetClockCycle(format.EffectiveClock);
        CheckTimePicker.ClockIdentifier = format.EffectiveClock == ClockCycle.TwelveHour
            ? "12HourClock"
            : "24HourClock";
        Refresh();
    }

    /// <summary>Applies the shared gate's facts; each card then draws only when it is drawable.</summary>
    public void ApplyAvailability(bool isSignedIn, bool isFeatureEnabled, bool isCapability, bool isReported)
    {
        signedIn = isSignedIn;
        featureEnabled = isFeatureEnabled;
        capability = isCapability;
        reported = isReported;
        Refresh();
    }

    /// <summary>Applies schedules and their next starts. A null list means unavailable, not empty.</summary>
    public void ApplySchedules(
        IReadOnlyList<PlanSchedule>? applied,
        DateTimeOffset now,
        bool charging = false,
        bool timerUpdatePending = false)
    {
        schedulesUnavailable = applied is null;
        schedules = applied ?? NoSchedules;
        referenceNow = now;
        isCharging = charging;
        timerUpdateQueued = timerUpdatePending;
        isLoading = false;
        Refresh();
    }

    /// <summary>A reader-picked departure stays in the panel; it is never sent to the car.</summary>
    public void ApplyDepartureOverride(DateTimeOffset? departure)
    {
        departureOverride = departure;
        Refresh();
    }

    /// <summary>Applies the domain's departure verdict to the readiness line.</summary>
    public void ApplyReadiness(DepartureAssessment? assessment, string? provenance = null)
    {
        readiness = assessment;
        departureProvenance = provenance;
        Refresh();
    }

    /// <summary>Applies read-only charge and planner figures with their source and fallback.</summary>
    public void ApplyFigures(PlanFigures? applied)
    {
        figures = applied;
        Refresh();
    }

    /// <summary>Applies a notice with a reason and a retry action. Null clears it.</summary>
    public void ApplyError(string? reason)
    {
        errorReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        Refresh();
    }

    /// <summary>
    /// Wires write actions. The host owns the CommandAuthority and the verifier/transport behind
    /// it; until this is called every action stays disabled with a visible reason.
    /// </summary>
    public void SetCommandDispatcher(Func<PlanCommand, PlanSchedule?, Task>? value)
    {
        dispatcher = value;
        Refresh();
    }

    /// <summary>Declares which schedules a host can edit or delete before it wires dispatch.</summary>
    public void ConfigureScheduleActions(
        Func<PlanSchedule, bool>? mayEdit,
        Func<PlanSchedule, bool>? mayDelete)
    {
        canEdit = mayEdit;
        canDelete = mayDelete;
        Refresh();
    }

    /// <summary>
    /// Supplies the host's owner-verification callback. With no callback a write is allowed to
    /// proceed only through the dispatcher's own authority; a callback that declines stops the
    /// write before it reaches the dispatcher.
    /// </summary>
    public void SetOwnerVerification(Func<Task<bool>>? verify)
    {
        ownerVerification = verify;
    }

    /// <summary>Feeds the mounted planner card from the host projection. Null shows the empty message.</summary>
    public void ApplyPlanner(ChargingPlannerViewModel? applied)
    {
        planner = applied;
        Refresh();
    }

    /// <summary>
    /// The planner section draws whenever the reader has not switched it off, so a missing plan
    /// reads as the card's empty message rather than the section vanishing. The card's own "Open in
    /// Plan" row is hidden here because the reader is already on Plan.
    /// </summary>
    private void RefreshPlanner()
    {
        emptyPlanner ??= new ChargingPlannerViewModel { IsEmpty = true };
        var model = planner ?? emptyPlanner;
        var target = figures?.ChargeTargetPercent is { Value: { } percent }
            ? percent.ToString("0", CultureInfo.CurrentCulture) + "%"
            : null;
        model.EstimatedCostLabelText = target is null
            ? string.Empty
            : Localized("PlanEstimatedCostTo", "Estimated cost to {0}", target);
        model.ChartFootnoteText = model.PriceChart is { Bars.Count: > 0 } chart
            ? Localized(
                "PlanChartFootnote",
                "{0}. Now at {1}.",
                model.PricePerUnit,
                FormatChartTime(chart, referenceNow))
            : string.Empty;
        if (!ReferenceEquals(PlanPlannerCard.ViewModel, model))
        {
            PlanPlannerCard.ViewModel = model;
        }

        PlanPlannerCard.ReducedMotion = !NowMotion.AnimationsEnabled;
        var show = PlannerMode != PlacementMode.SwitchedOff ? Visibility.Visible : Visibility.Collapsed;
        PlanPlannerCard.Visibility = show;
        PlannerHeading.Visibility = show;
    }

    private string FormatChartTime(ChargingPlannerPriceChart chart, DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, chart.TimeZone).ToString(
            format.EffectiveClock == ClockCycle.TwelveHour ? "hh:mm tt" : "HH:mm",
            CultureInfo.InvariantCulture);

    /// <summary>Feeds the mounted receipt card. No receipt hides the card; nothing is inferred.</summary>
    public void ApplyReceipt(CommandReceiptViewModel? applied)
    {
        PlanReceiptCard.ViewModel = applied ?? new CommandReceiptViewModel();
        PlanReceiptCard.ReducedMotion = !NowMotion.AnimationsEnabled;
        PlanReceiptCard.Visibility = applied is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Masks schedule identifiers that can contain a VIN when redaction is on.</summary>
    public void ApplyPrivacyRedaction(bool enabled)
    {
        redactSensitive = enabled;
        RefreshSchedules();
        RefreshDeletePanel();
    }

    private string HiddenIdentity(string identity) =>
        redactSensitive && identity.Length > 0 ? "••••" : identity;

    private void WireMountedControls()
    {
        DriverSeatOff.Click += (_, _) => SaveDriverHeat?.Invoke(0);
        DriverSeatLow.Click += (_, _) => SaveDriverHeat?.Invoke(1);
        DriverSeatMedium.Click += (_, _) => SaveDriverHeat?.Invoke(2);
        DriverSeatHigh.Click += (_, _) => SaveDriverHeat?.Invoke(3);
        SteeringOff.Click += (_, _) => SaveWheelHeat?.Invoke(0);
        SteeringOn.Click += (_, _) => SaveWheelHeat?.Invoke(1);
        TemperatureLowerButton.Click += (_, _) => ChangeClimateTemperature(-0.5);
        TemperatureRaiseButton.Click += (_, _) => ChangeClimateTemperature(0.5);
        PlanPlannerCard.OpenPlanRequested += (_, _) => PlannerOpenPlanRequested?.Invoke(this, EventArgs.Empty);
        PlanReceiptCard.VerifyRequested += (_, _) =>
            ReceiptActionRequested?.Invoke(this, NowReceiptAction.Verify);
        PlanReceiptCard.DismissRequested += (_, _) =>
            ReceiptActionRequested?.Invoke(this, NowReceiptAction.Dismiss);
        PlanReceiptCard.RetryRequested += (_, _) =>
            ReceiptActionRequested?.Invoke(this, NowReceiptAction.Retry);
        PlanReceiptCard.AuthorizeRequested += (_, _) =>
            ReceiptActionRequested?.Invoke(this, NowReceiptAction.Authorize);
        PlanReceiptCard.UndoRequested += (_, _) =>
            ReceiptActionRequested?.Invoke(this, NowReceiptAction.Undo);
        PlanReceiptCard.DismissFeedbackRequested += (_, _) =>
            ReceiptActionRequested?.Invoke(this, NowReceiptAction.DismissFeedback);
    }

    private static FormatPolicy CreateFormat() =>
        new(LocaleCatalog.Resolve(CultureInfo.CurrentUICulture.Name));

    private Style StyleFor(string key) =>
        Resources.TryGetValue(key, out var local) && local is Style page
            ? page
            : (Style)Application.Current.Resources[key];

    /// <summary>
    /// Writes a reading into a figure. A missing reading is a muted dash in the figure's own size,
    /// announced as not reported, and the reading's source moves into a tooltip.
    /// </summary>
    private void SetReading(TextBlock block, string? text, string style, string mutedStyle, string? source = null)
    {
        var missing = string.IsNullOrWhiteSpace(text);
        block.Style = StyleFor(missing ? mutedStyle : style);
        block.Text = missing ? "—" : text!;
        AutomationProperties.SetHelpText(block, missing ? AvailabilityReason(TabEditorReason.NotReported) : string.Empty);
        ToolTipService.SetToolTip(block, string.IsNullOrWhiteSpace(source) ? null : source);
    }

    private static string Localized(string key, string fallback) =>
        Format(key, fallback, []);

    private static string Localized(string key, string fallbackTemplate, object? argument) =>
        Format(key, fallbackTemplate, argument is null ? [] : new object?[] { argument });

    private static string Localized(string key, string fallbackTemplate, object? first, object? second) =>
        Format(key, fallbackTemplate, new object?[] { first, second });

    private static string Format(string key, string fallbackTemplate, object?[] arguments)
    {
        if (AppStrings.Find(key) is { } value)
        {
            try
            {
                return arguments.Length == 0
                    ? value
                    : string.Format(CultureInfo.CurrentCulture, value, arguments);
            }
            catch (FormatException)
            {
                // A malformed translation falls back to the English template.
            }
        }

        return arguments.Length == 0
            ? fallbackTemplate
            : string.Format(CultureInfo.CurrentCulture, fallbackTemplate, arguments);
    }

    private PlacementMode ChargingMode => TabAvailability.Evaluate(
        TabItemId.ControlsCharging, featureEnabled, capability, signedIn,
        reported || schedules.Count > 0 ? PlacementMode.Drawable : PlacementMode.NotReported);

    private PlacementMode PlannerMode => TabAvailability.Evaluate(
        TabItemId.ControlsChargingPlanner, featureEnabled, capability, signedIn,
        reported || figures is not null ? PlacementMode.Drawable : PlacementMode.NotReported);

    private static string ReasonToken(PlacementMode mode) => mode switch
    {
        PlacementMode.NotSignedIn => TabEditorReason.NotSignedIn,
        PlacementMode.SwitchedOff => TabEditorReason.SwitchedOff,
        PlacementMode.Unsupported => TabEditorReason.Unsupported,
        _ => TabEditorReason.NotReported
    };

    private void Refresh()
    {
        RefreshStatePanel();
        RefreshAvailability();
        RefreshDeparture();
        BuildRuler();
        RefreshSchedules();
        RefreshFigures();
        RefreshPlanner();
        RefreshError();
    }

    private void RefreshStatePanel()
    {
        var titleKey = "PlanStateTitle." + (isLoading ? "Loading"
            : schedulesUnavailable ? "Unavailable"
            : schedules.Count == 0 ? "NoSchedules" : string.Empty);
        var show = isLoading || schedulesUnavailable || schedules.Count == 0;
        StatePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            return;
        }

        StateTitle.Text = Localized(titleKey, isLoading ? "Loading schedules"
            : schedulesUnavailable ? "Schedules unavailable" : "No schedules");
        StateReason.Text = schedulesUnavailable && !isLoading
            ? AvailabilityReason(ReasonToken(PlacementMode.NotReported))
            : string.Empty;
        StateReason.Visibility = StateReason.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshAvailability()
    {
        var mode = !IsDrawable(ChargingMode) ? ChargingMode : PlannerMode;
        var show = mode is PlacementMode.NotSignedIn or PlacementMode.SwitchedOff
            or PlacementMode.Unsupported or PlacementMode.NotReported;
        AvailabilityPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        AvailabilityNote.Text = show
            ? AvailabilityReason(ReasonToken(mode))
            : string.Empty;
    }

    private static bool IsDrawable(PlacementMode mode) => mode == PlacementMode.Drawable;

    private static string AvailabilityReason(string token) => token switch
    {
        TabEditorReason.NotSignedIn => Localized("PlanAvailability.not-signed-in",
            "Sign in to see these figures."),
        TabEditorReason.SwitchedOff => Localized("PlanAvailability.switched-off",
            "This card is switched off in Settings."),
        TabEditorReason.Unsupported => Localized("PlanAvailability.unsupported",
            "This car does not report this capability."),
        _ => Localized("PlanAvailability.not-reported", "Not reported by the car.")
    };

    private (DateTimeOffset? Time, bool IsDeparture) DepartureTime()
    {
        if (departureOverride is { } chosen)
        {
            return (chosen, false);
        }

        var departures = schedules
            .Where(schedule => schedule.Kind == ScheduleKind.Departure)
            .Select(schedule => PlanTimeline.NextStart(schedule, referenceNow))
            .Where(start => start.HasValue)
            .Select(start => start!.Value)
            .OrderBy(start => start)
            .ToArray();
        if (departures.Length > 0)
        {
            return (departures[0], true);
        }

        // A different timer can still fill the header, but it must not be named a departure.
        return (schedules
            .Select(schedule => PlanTimeline.NextStart(schedule, referenceNow))
            .Where(start => start.HasValue)
            .Select(start => (DateTimeOffset?)start!.Value)
            .OrderBy(start => start)
            .FirstOrDefault(), false);
    }

    private void RefreshDeparture()
    {
        var (departure, isReportedDeparture) = DepartureTime();
        var source = departureProvenance
            ?? (departureOverride is not null
                ? Localized("PlanDepartureSource.Checked", "Checked time · not sent to the car")
                : isReportedDeparture
                    ? Localized("PlanDepartureSource.Reported", "Next reported departure")
                    : Localized("PlanDepartureSource.Timer", "Next reported timer"));
        SetReading(
            DepartureTimeText,
            departure is { } when ? format.FormatTime(when) : null,
            "PlanDepartureTimeStyle",
            "PlanMutedDepartureStyle",
            departure is null ? null : source);

        // The muted source line names where the departure came from; the day sits under the time.
        DepartureSourceText.Text = departure is null ? string.Empty : source;
        DepartureSourceText.Visibility = departure is null ? Visibility.Collapsed : Visibility.Visible;
        DepartureDayText.Text = departure is { } day ? DayText(day) : string.Empty;
        DepartureDayText.Visibility = departure is null ? Visibility.Collapsed : Visibility.Visible;
        ClearCheckButton.Visibility = departureOverride is null ? Visibility.Collapsed : Visibility.Visible;

        // A readiness verdict is computed for the reported departure. A local check never inherits
        // that verdict for a different time, because this page has no provider inputs to recalculate it.
        ReadinessText.Visibility = departure is not null ? Visibility.Visible : Visibility.Collapsed;
        ReadinessText.Text = departure is null
            ? string.Empty
            : departureOverride is not null || readiness is null
                ? Localized("PlanReadiness.NotReported", "No departure readiness reported.")
                : Localized("PlanReadiness." + readiness.Value.Code, FallbackReadiness(readiness.Value.Code));
        NoDeparturePanel.Visibility = departure is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private string DayText(DateTimeOffset value)
    {
        var local = TimeZoneInfo.ConvertTime(value, format.HomeZone).Date;
        var today = TimeZoneInfo.ConvertTime(referenceNow, format.HomeZone).Date;
        if (local == today)
        {
            return Localized("PlanDayToday", "Today");
        }

        if (local == today.AddDays(1))
        {
            return Localized("PlanDayTomorrow", "Tomorrow");
        }

        return local.ToString("d", CultureInfo.CurrentCulture);
    }

    internal static string FallbackReadiness(DepartureAssessmentCode code) => code switch
    {
        DepartureAssessmentCode.FinishesBeforeDeparture => "Charging finishes before departure",
        DepartureAssessmentCode.FinishesAfterDeparture => "Charging finishes after departure",
        DepartureAssessmentCode.TargetReached => "Charge target already reached",
        DepartureAssessmentCode.ChargingEstimateUnavailable => "Charging estimate unavailable",
        DepartureAssessmentCode.CableDisconnected => "Cable disconnected",
        DepartureAssessmentCode.ConnectionFault => "Charger connection fault",
        DepartureAssessmentCode.ChargingFault => "Charging fault",
        DepartureAssessmentCode.ChargingScheduled => "Waiting for the scheduled charge",
        DepartureAssessmentCode.SmartChargingPaused => "Smart charging paused",
        DepartureAssessmentCode.ChargingComplete => "Charging complete",
        DepartureAssessmentCode.Discharging => "The car is discharging",
        DepartureAssessmentCode.IdleWithCableConnected => "Idle with the cable connected",
        DepartureAssessmentCode.Idle => "Idle",
        DepartureAssessmentCode.ActiveChargingWithPower => "Charging toward the target",
        DepartureAssessmentCode.ActiveChargingWithoutPower => "Charging, no power reported",
        DepartureAssessmentCode.EstimateNeedsNewReading => "A newer charging reading is needed",
        DepartureAssessmentCode.FutureDepartureRequired => "Choose a future departure",
        DepartureAssessmentCode.FreshBatteryAndTargetRequired => "Battery and target readings are needed",
        _ => "Readiness unavailable"
    };

    private string RulerSummary()
    {
        var spoken = schedules
            .Select(schedule => (Schedule: schedule, Start: PlanTimeline.NextStart(schedule, referenceNow)))
            .Where(entry => entry.Start is { } start
                && start >= referenceNow
                && start - referenceNow < TimeSpan.FromHours(24))
            .Select(entry => RulerMarkLabel(entry.Schedule, entry.Start!.Value))
            .ToList();
        if (departureOverride is { } chosen)
        {
            spoken.Add(KindText(ScheduleKind.Departure) + " " + format.FormatTime(chosen));
        }

        var text = string.Join(", ", spoken);
        return text.Length == 0
            ? Localized("PlanRulerEmpty", "Nothing scheduled in the next 24 hours")
            : Localized("PlanRulerSummary", "Schedules: {0}", text);
    }

    /// <summary>
    /// Minutes since midnight on the clock that <see cref="FormatPolicy.FormatTime"/> prints, so a
    /// mark on the ruler sits where the time beside it says.
    /// </summary>
    private double ClockMinute(DateTimeOffset value)
    {
        var clock = TimeZoneInfo.ConvertTime(value, format.HomeZone);
        return clock.Hour * 60 + clock.Minute + clock.Second / 60.0;
    }

    private static bool InsideWindow(double minute, double start, double end) =>
        end > start ? minute >= start && minute < end : minute >= start || minute < end;

    private void BuildRuler()
    {
        var marks = new List<PlanRulerMark>();
        var nowMinute = ClockMinute(referenceNow);
        foreach (var schedule in schedules)
        {
            var start = PlanTimeline.NextStart(schedule, referenceNow);
            if (start is not { } instant || instant - referenceNow >= TimeSpan.FromHours(24))
            {
                continue;
            }

            var from = ClockMinute(instant);
            var label = RulerMarkLabel(schedule, instant);
            if (schedule.Kind is ScheduleKind.GlobalCharging or ScheduleKind.LocationCharging)
            {
                // An end clock at or before the start clock belongs to the following day.
                var to = schedule.EndHour is { } endHour
                    ? endHour * 60 + (schedule.EndMinute ?? 0)
                    : from + 60;
                to %= 1440;
                marks.Add(new PlanRulerMark(
                    PlanRulerMarkKind.ChargingWindow, from, to, label,
                    IsLive: isCharging && InsideWindow(nowMinute, from, to)));
            }
            else
            {
                marks.Add(new PlanRulerMark(
                    schedule.Kind == ScheduleKind.Departure
                        ? PlanRulerMarkKind.Departure
                        : PlanRulerMarkKind.ClimateTimer,
                    from, null, label));
            }
        }

        if (departureOverride is { } chosen)
        {
            marks.Add(new PlanRulerMark(
                PlanRulerMarkKind.Departure, ClockMinute(chosen), null,
                KindText(ScheduleKind.Departure) + " " + format.FormatTime(chosen)));
        }

        // The ruler always draws its track and hour labels; an empty day shows no marks rather than no ruler.
        DayRuler.Visibility = Visibility.Visible;
        DayRuler.SetClockCycle(format.EffectiveClock);
        DayRuler.SetSummary(RulerSummary());
        DayRuler.SetMarks(marks);
    }

    private string RulerMarkLabel(PlanSchedule schedule, DateTimeOffset start)
    {
        var label = KindText(schedule.Kind) + " " + format.FormatTime(start);
        if (schedule.Kind is not (ScheduleKind.GlobalCharging or ScheduleKind.LocationCharging))
        {
            return label;
        }

        var end = RulerWindowEnd(schedule, start);
        return label + "–" + format.FormatTime(end);
    }

    private DateTimeOffset RulerWindowEnd(PlanSchedule schedule, DateTimeOffset start)
    {
        var localStart = TimeZoneInfo.ConvertTime(start, format.HomeZone);
        if (schedule.EndHour is not { } endHour)
        {
            return start.AddHours(1);
        }

        var endMinute = endHour * 60 + (schedule.EndMinute ?? 0);
        var startMinute = localStart.Hour * 60 + localStart.Minute;
        var dayOffset = endMinute / 1440;
        var endClock = endMinute % 1440;
        var day = localStart.Date.AddDays(dayOffset);
        if (endClock <= startMinute && dayOffset == 0)
        {
            day = day.AddDays(1);
        }

        return GridTariffZones.ResolveWallTime(
            new DateTime(
                day.Year,
                day.Month,
                day.Day,
                endClock / 60,
                endClock % 60,
                0,
                DateTimeKind.Unspecified),
            format.HomeZone);
    }

    private void RefreshSchedules()
    {
        scheduleByIdentity.Clear();
        var rows = new List<PlanScheduleRow>();
        for (var index = 0; index < schedules.Count; index++)
        {
            var schedule = schedules[index];
            var identity = PlanTimeline.Identity(schedule);
            scheduleByIdentity[identity] = schedule;
            var start = PlanTimeline.NextStart(schedule, referenceNow);
            var editable = canEdit?.Invoke(schedule) == true;
            var deletable = canDelete?.Invoke(schedule) == true;
            var actionName = Localized(editable
                    ? "PlanScheduleAction.Edit"
                    : "PlanScheduleAction.Details",
                editable ? "Edit {0}" : "Details for {0}", KindText(schedule.Kind));
            rows.Add(new PlanScheduleRow
            {
                Identity = identity,
                TimeText = start is { } instant ? format.FormatTime(instant) : ClockText(schedule),
                KindText = KindText(schedule.Kind),
                DetailText = DetailText(schedule, start),
                ActionLabel = Localized(editable ? "PlanEditAction" : "PlanDetailsAction",
                    editable ? "Edit" : "Details"),
                ActionName = actionName,
                ActionEnabled = true,
                ActionIsEnabled = CommandsWired,
                IsEdit = editable,
                DeleteEnabled = deletable,
                DeleteIsEnabled = CommandsWired && deletable,
                DeleteName = Localized("PlanScheduleDelete",
                    "Delete {0} schedule {1}", KindText(schedule.Kind), HiddenIdentity(identity)),
                ActionHelp = CommandsWired
                    ? actionName
                    : Localized("PlanActionNoHost", "Connect a command host to create a schedule"),
                DeleteHelp = CommandsWired
                    ? string.Empty
                    : Localized("PlanActionNoHost", "Connect a command host to create a schedule")
            });
        }

        ScheduleList.ItemsSource = rows;

        // Actions stay visible with a reason so the reader can see what is missing. The dispatcher
        // guard in Dispatch is the only thing that can actually send a write.
        AddScheduleButton.Visibility = Visibility.Visible;
        AddScheduleButton.IsEnabled = CommandsWired;
        AutomationProperties.SetHelpText(AddScheduleButton, CommandsWired
            ? Localized("PlanAddScheduleHelp", "Create a new schedule")
            : Localized("PlanActionNoHost", "Connect a command host to create a schedule"));
        ScheduleActionAvailability.Text = CommandsWired
            ? string.Empty
            : Localized("PlanActionNoHost", "Connect a command host to create a schedule");
        ScheduleActionAvailability.Visibility = CommandsWired ? Visibility.Collapsed : Visibility.Visible;
        QueuedNote.Visibility = timerUpdateQueued ? Visibility.Visible : Visibility.Collapsed;
        RefreshDeletePanel();
    }

    private string ClockText(PlanSchedule schedule)
    {
        if (schedule.StartHour is not { } hour)
        {
            return Localized("PlanFigureUnavailable", "Unavailable");
        }

        var local = TimeZoneInfo.ConvertTime(referenceNow, format.HomeZone).Date;
        var clock = GridTariffZones.ResolveWallTime(
            new DateTime(
                local.Year,
                local.Month,
                local.Day,
                hour,
                schedule.StartMinute ?? 0,
                0,
                DateTimeKind.Unspecified),
            format.HomeZone);
        return format.FormatTime(clock);
    }

    private static string KindText(ScheduleKind kind)
    {
        var raw = kind switch
        {
            ScheduleKind.GlobalCharging => "Charging",
            ScheduleKind.LocationCharging => "Location charging",
            ScheduleKind.Departure => "Departure",
            ScheduleKind.Climate => "Climate",
            _ => "Schedule"
        };
        return Localized("PlanScheduleKind." + kind, raw);
    }

    private string DetailText(PlanSchedule schedule, DateTimeOffset? start)
    {
        var parts = new List<string>();
        if (!schedule.IsActive)
        {
            parts.Add(Localized("PlanScheduleDetail.Off", "Off"));
        }

        if (schedule.Kind == ScheduleKind.GlobalCharging && schedule.Weekdays is not { Count: > 0 })
        {
            parts.Add(Localized("PlanScheduleDetail.Daily", "Daily"));
        }
        else if (schedule.Weekdays is { Count: > 0 } weekdays)
        {
            parts.Add(string.Join(" ", weekdays.OrderBy(day => (int)day).Select(day =>
                Localized("PlanWeekday." + day, day.ToString()))));
        }

        if (start is { } instant)
        {
            parts.Add(DayText(instant));
        }
        else if (schedule.OneShotDate is { } once)
        {
            parts.Add(once.LocalDateTime.ToString("d", CultureInfo.CurrentCulture));
        }

        if (!string.IsNullOrWhiteSpace(schedule.LocationName))
        {
            parts.Add(schedule.LocationName!);
        }

        return string.Join(" · ", parts);
    }

    private void RefreshDeletePanel()
    {
        var show = pendingDelete is not null;
        var wasVisible = DeletePanel.Visibility == Visibility.Visible;
        DeletePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (pendingDelete is not { } pending)
        {
            return;
        }

        DeletePrompt.Text = Localized("PlanDeleteConfirm",
            "Delete {0} schedule {1}?",
            KindText(pending.Kind), HiddenIdentity(PlanTimeline.Identity(pending)));
        DeleteAcceptButton.IsEnabled = CommandsWired;
        AutomationProperties.SetHelpText(DeleteAcceptButton, CommandsWired
            ? string.Empty
            : Localized("PlanActionNoHost", "Connect a command host to create a schedule"));

        // The panel sits below the list; move keyboard focus to the always-available way out.
        if (show && !wasVisible)
        {
            DeleteCancelButton.Focus(FocusState.Programmatic);
        }
    }

    private void RefreshFigures()
    {
        // The section stays up for missing or signed-out readings, which show as dashes and the
        // availability note; only a card the reader switched off leaves the page.
        ChargingCard.Visibility = ChargingMode != PlacementMode.SwitchedOff
            ? Visibility.Visible : Visibility.Collapsed;

        var target = figures?.ChargeTargetPercent;
        SetReading(
            ChargeTargetValue,
            target is { Value: { } percent } ? percent.ToString("0", CultureInfo.CurrentCulture) + "%" : null,
            "HisValueTextStyle", "PlanMutedValueStyle",
            target is { } reading ? SourceLine(reading) : null);
        // The slider draws only a reported target inside its range; it never stands in for a missing one.
        ChargeTargetSlider.Visibility = target is { Value: { } targetValue } && targetValue is >= 50d and <= 100d
            ? Visibility.Visible : Visibility.Collapsed;
        if (target is { Value: { } sliderValue })
        {
            ChargeTargetSlider.Value = sliderValue;
        }

        var current = figures?.ChargeCurrentAmps;
        SetReading(
            ChargeCurrentValue,
            current is { Value: { } amps } ? amps.ToString("0.##", CultureInfo.CurrentCulture) + " A" : null,
            "HisValueTextStyle", "PlanMutedValueStyle",
            current is { } limit ? SourceLine(limit) : null);
        var reportedAmps = current is { Value: { } ampsValue } ? ampsValue : (double?)null;
        CurrentLimitSlider.Visibility = reportedAmps is >= 6d and <= 32d
            ? Visibility.Visible : Visibility.Collapsed;
        if (reportedAmps is { } limitValue)
        {
            CurrentLimitSlider.Value = limitValue;
        }

        RefreshCurrentLimitPresets(reportedAmps);
        RefreshDisabledCommands();

        // The climate rows show what the car reports; an unreported setting marks no choice.
        ClimateTemperatureValue.Text = (savedClimateTemperature ?? figures?.ClimateTemperatureCelsius?.Value) is { } degrees
            ? format.FormatTemperature(degrees)
            : Localized("PlanFigureUnavailable", "Unavailable");
        var seat = SaveDriverHeat is null ? figures?.DriverSeatHeatingLevel : driverHeat;
        DriverSeatOff.IsChecked = seat == 0;
        DriverSeatLow.IsChecked = seat == 1;
        DriverSeatMedium.IsChecked = seat == 2;
        DriverSeatHigh.IsChecked = seat == 3;
        var wheel = SaveWheelHeat is null ? figures?.SteeringWheelHeatingLevel : wheelHeat;
        SteeringOff.IsChecked = wheel == 0;
        SteeringOn.IsChecked = wheel is > 0;

        var status = PlannerStatus(figures);
        PlannerStatusPanel.Visibility = PlannerMode == PlacementMode.Drawable && status is not null
            ? Visibility.Visible : Visibility.Collapsed;
        PlannerStatusText.Text = status ?? string.Empty;
    }

    /// <summary>
    /// The presets, with the reported limit marked. A reported value that is not a preset is not
    /// added, so the marked choice is always one the reader can see.
    /// </summary>
    private void RefreshCurrentLimitPresets(double? reportedAmps)
    {
        CurrentLimitPresets.Children.Clear();
        var values = new SortedSet<int> { 6, 10, 13, 16, 32 };
        if (reportedAmps is { } amps && amps == Math.Round(amps) && amps is >= 6d and <= 32d)
        {
            values.Add((int)amps);
        }

        foreach (var value in values)
        {
            var reported = reportedAmps is { } reportedValue && Math.Abs(reportedValue - value) < 0.001;
            var label = value.ToString(CultureInfo.InvariantCulture) + " A";
            CurrentLimitPresets.Children.Add(new RadioButton
            {
                GroupName = "CurrentLimitPresetGroup",
                Style = StyleFor("HisUnderlinedChoiceStyle"),
                IsEnabled = false,
                IsChecked = reported,
                Content = reported ? Localized("PlanPresetReported", "{0} · reported", label) : label
            });
        }
    }

    /// <summary>
    /// The charging and climate controls keep their place but stay off: Plan has no command for
    /// them in this build, so each one says what is missing rather than sending anything.
    /// </summary>
    private void RefreshDisabledCommands()
    {
        var reason = Localized("PlanCommandsUnavailable",
            "Connect a command host to change charging or climate");
        FrameworkElement[] controls =
        [
            ChargeTargetSlider, CurrentLimitSlider, CurrentLimitEdit, ChargeNowButton,
            ResumeScheduleButton
        ];
        foreach (var control in controls)
        {
            AutomationProperties.SetHelpText(control, reason);
        }

        ChargingActionAvailability.Text = reason;
        ChargingActionAvailability.Visibility = Visibility.Visible;
        RefreshClimateAvailability();
    }

    private int? driverHeat;
    private int? wheelHeat;
    private Action<int>? SaveDriverHeat;
    private Action<int>? SaveWheelHeat;

    internal void ConfigureClimateHeat(int? driver, int? wheel, Action<int>? saveDriver, Action<int>? saveWheel)
    {
        driverHeat = driver;
        wheelHeat = wheel;
        SaveDriverHeat = saveDriver;
        SaveWheelHeat = saveWheel;
        DriverSeatOff.IsEnabled = DriverSeatLow.IsEnabled = DriverSeatMedium.IsEnabled = DriverSeatHigh.IsEnabled = saveDriver is not null;
        SteeringOff.IsEnabled = SteeringOn.IsEnabled = saveWheel is not null;
        DriverHeatLabel.Text = saveDriver is null ? Localized("PlanDriverSeatLabel.Text", "Driver seat")
            : Localized("PlanNextDriverHeat", "Driver seat for next climate start");
        WheelHeatLabel.Text = saveWheel is null ? Localized("PlanSteeringLabel.Text", "Steering wheel")
            : Localized("PlanNextWheelHeat", "Steering wheel for next climate start");
        RefreshClimateAvailability();
    }

    private double? savedClimateTemperature;
    private Action<double>? saveClimateTemperature;

    internal void ConfigureClimateTemperature(double? temperature, Action<double>? save)
    {
        savedClimateTemperature = temperature;
        saveClimateTemperature = save;
        ClimateTemperatureLabel.Text = temperature.HasValue
            ? Localized("PlanNextClimateTemperature", "Temperature for next climate start")
            : Localized("PlanClimateTemperature.Text", "Climate temperature");
        TemperatureLowerButton.IsEnabled = save is not null && temperature > 16;
        TemperatureRaiseButton.IsEnabled = save is not null && temperature < 30;
        RefreshClimateAvailability();
    }

    private void RefreshClimateAvailability()
    {
        var hasEveryChoice = saveClimateTemperature is not null
            && SaveDriverHeat is not null
            && SaveWheelHeat is not null;
        ClimateActionAvailability.Text = hasEveryChoice
            ? string.Empty
            : Localized("PlanClimateChoicesUnavailable",
                "Some choices are not available for this car or command account.");
        ClimateActionAvailability.Visibility = hasEveryChoice ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ChangeClimateTemperature(double step)
    {
        if (savedClimateTemperature is { } degrees && saveClimateTemperature is { } save)
        {
            save(Math.Clamp(degrees + step, 16, 30));
        }
    }

    private static string NotReported() =>
        Localized("PlanFigureSource.NotReported", "Source: not reported");

    private static string SourceLine(PlanReading reading) => SourceLine(
        reading.Source, reading.UsedFallback, reading.FallbackReason);

    private static string SourceLine(PlanTimeReading reading) => SourceLine(
        reading.Source, reading.UsedFallback, reading.FallbackReason);

    private static string SourceLine(string source, bool usedFallback, string? fallbackReason)
    {
        var line = string.IsNullOrWhiteSpace(source)
            ? NotReported()
            : Localized("PlanFigureSourceFormat", "Source: {0}", source);
        return usedFallback
            ? line + " · " + Localized("PlanFigureFallback", "Fallback: {0}",
                fallbackReason ?? Localized("PlanFallbackUnknown", "unavailable"))
            : line;
    }

    /// <summary>The planner's one notice, or null when it has nothing to say.</summary>
    private static string? PlannerStatus(PlanFigures? applied)
    {
        if (applied is null || applied.Notice == PlanPlannerNotice.None)
        {
            return null;
        }

        return applied.Notice switch
        {
            PlanPlannerNotice.PricesUnavailable => applied.PriceChart is { Bars.Count: > 0 }
                ? Localized(
                    "PlanPlannerStatus.CurrentUnavailable",
                    "No price for the current time; available prices are shown below")
                : Localized(
                    "PlanPlannerStatus.PricesUnavailable", "Prices unavailable right now"),
            PlanPlannerNotice.ChargeLongerThanOutlook =>
                string.IsNullOrWhiteSpace(applied.NoticeArgument)
                    ? Localized(
                        "PlanPlannerStatus.ChargeTooLong",
                        "A charge this long is outside the price outlook")
                    : Localized(
                        "PlanPlannerStatus.ChargeLongerThanOutlook",
                        "A {0} charge is longer than the price outlook", applied.NoticeArgument),
            PlanPlannerNotice.PricesArriveLater =>
                string.IsNullOrWhiteSpace(applied.NoticeArgument)
                    ? Localized(
                        "PlanPlannerStatus.TomorrowPending",
                        "Tomorrow's prices are not published yet")
                    : Localized(
                        "PlanPlannerStatus.PricesArriveLater",
                        "Tomorrow's prices arrive after {0}", applied.NoticeArgument),
            _ => null
        };
    }

    private void RefreshError()
    {
        var show = errorReason is not null;
        ErrorPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ErrorReasonText.Text = errorReason ?? string.Empty;
        AutomationProperties.SetHelpText(RetryButton, CommandsWired
            ? Localized("PlanRetryHelp", "Request schedules again")
            : Localized("PlanActionNoHost", "Connect a command host to create a schedule"));
        RetryButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        RetryButton.IsEnabled = CommandsWired;
    }

    private void OnEscapeAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (pendingDelete is null)
        {
            return;
        }

        pendingDelete = null;
        RefreshDeletePanel();
        args.Handled = true;
    }

    /// <summary>
    /// Keeps a checked time in the panel. It is the next occurrence of the picked clock time and is
    /// never sent to the car.
    /// </summary>
    private void CheckTimeClick(object sender, RoutedEventArgs e)
    {
        if (CheckTimePicker.SelectedTime is not { } picked)
        {
            return;
        }

        var local = TimeZoneInfo.ConvertTime(referenceNow, format.HomeZone);
        var wall = local.Date.Add(picked);
        var candidate = GridTariffZones.ResolveWallTime(wall, format.HomeZone);
        if (candidate <= referenceNow)
        {
            candidate = GridTariffZones.ResolveWallTime(wall.AddDays(1), format.HomeZone);
        }

        departureOverride = candidate;
        CheckAnotherLink.Flyout?.Hide();
        Refresh();
    }

    private void ClearCheckClick(object sender, RoutedEventArgs e)
    {
        departureOverride = null;
        CheckAnotherLink.Flyout?.Hide();
        Refresh();
    }

    private void OpenNowClick(object sender, RoutedEventArgs e) => Request(ViewSurface.Now);

    private void OpenLogClick(object sender, RoutedEventArgs e) => Request(ViewSurface.Log);

    private void Request(ViewSurface surface)
    {
        Navigation = Navigation.SelectTab(surface);
        NavigateRequested?.Invoke(this, surface);
    }

    internal void FocusSchedules()
    {
        AddScheduleButton.StartBringIntoView();
        AddScheduleButton.Focus(FocusState.Programmatic);
    }

    private void AddScheduleClick(object sender, RoutedEventArgs e) =>
        Dispatch(PlanCommand.AddSchedule, null);

    private void RetryClick(object sender, RoutedEventArgs e) =>
        Dispatch(PlanCommand.Retry, null);

    private void ScheduleActionClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PlanScheduleRow row
            || !scheduleByIdentity.TryGetValue(row.Identity, out var schedule))
        {
            return;
        }

        Dispatch(row.IsEdit ? PlanCommand.EditSchedule : PlanCommand.ViewDetails, schedule);
    }

    private void ScheduleDeleteClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PlanScheduleRow row
            || !scheduleByIdentity.TryGetValue(row.Identity, out var schedule))
        {
            return;
        }

        pendingDelete = schedule;
        RefreshDeletePanel();
    }

    private void ConfirmDeleteClick(object sender, RoutedEventArgs e)
    {
        var pending = pendingDelete;
        pendingDelete = null;
        RefreshDeletePanel();
        if (pending is not null)
        {
            Dispatch(PlanCommand.DeleteSchedule, pending);
        }
    }

    private void CancelDeleteClick(object sender, RoutedEventArgs e)
    {
        pendingDelete = null;
        RefreshDeletePanel();
    }

    private void Dispatch(PlanCommand command, PlanSchedule? schedule)
    {
        if (dispatcher is null)
        {
            return;
        }

        _ = DispatchAsync(command, schedule);
    }

    private async Task DispatchAsync(PlanCommand command, PlanSchedule? schedule)
    {
        if (dispatcher is null)
        {
            ApplyError(Localized("PlanActionNoHost", "Connect a command host to create a schedule"));
            return;
        }

        try
        {
            if (ownerVerification is not null && !await ownerVerification())
            {
                ApplyError(Localized("PlanOwnerVerificationNeeded",
                    "Owner verification was not completed. Nothing was sent."));
                return;
            }

            await dispatcher(command, schedule);
        }
        catch (Exception)
        {
            ApplyError(Localized("PlanCommandFailed", "The action could not be sent."));
        }
    }
}
