using Hisingen.App.Platform;
using System.Globalization;
using Hisingen.App.Views.Controls;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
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

/// <summary>A charging command requested from the Plan surface, already carrying its values.</summary>
public sealed record PlanChargingRequest(
    CommandCase Command,
    IReadOnlyDictionary<string, string> Parameters);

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
    PricesArriveLater,
    SpotNotConfigured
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
    PlanReading? ChargerPowerKw = null,
    IReadOnlyList<SavedChargeLocation>? ChargeLocations = null,
    IReadOnlySet<CommandCase>? SupportedCommands = null,
    IReadOnlySet<string>? EnabledFeatures = null,
    PlanSoftwareStatus? Software = null,
    bool? EngineRunning = null);

/// <summary>One place saved on the car, as the car reports it.</summary>
public sealed record SavedChargeLocation(
    string Id, string? Name, int? AmpLimit, int? MinimumCharge, bool OptimisedCharging);

/// <summary>
/// The car's own software reading, already words from the provider decoder. The three action
/// flags answer whether the scheduler would accept a write in this state, never what the app
/// hopes the car will do.
/// </summary>
public sealed record PlanSoftwareStatus(
    string? Version,
    string State,
    DateTimeOffset? ScheduledAt,
    bool CanInstall,
    bool CanSchedule,
    bool CanCancel);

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
    private Func<DateTimeOffset, DepartureAssessment?>? departureEvaluator;
    private bool redactSensitive;
    private string? homeChargerVehicle;
    private FormatPolicy format = CreateFormat();
    private bool applyingChargingValue;
    private bool canStartCharging;
    private bool canStopCharging;
    private bool remoteChargingEnabled;
    private TabComposition composition = TabComposition.Default;
    private TabRef layoutTab = TabRef.Controls;
    private bool composedCardOnly;
    private string planCardOrderSignature = string.Empty;
    private Thickness expandedPagePadding;
    private readonly Dictionary<TabItemId, PortableCardSection> portableSections = [];
    private bool busy;
    private bool sending;
    private CommandCase? sendingCommand;
    private DispatcherQueueTimer? feedbackTimer;
    private int engineRuntimeMinutes = 15;
    private int otaDelayMinutes = 120;

    public PlanPage()
    {
        InitializeComponent();
        expandedPagePadding = PlanPageBody.Padding;
        // The page heading names the planner, so the card's own title is not drawn twice.
        PlanPlannerCard.ShowTitle = false;
        PlanPlannerCard.ShowOpenInPlan = false;
        PlanHomeCharger.SignInRequested += (_, _) => SettingsRequested?.Invoke(this, "homeCharging");
        PlanHomeCharger.ChargeNowRequested += (_, _) => RequestHomeCharger(NowHomeChargerAction.ChargeNow);
        PlanHomeCharger.PauseRequested += (_, _) => RequestHomeCharger(NowHomeChargerAction.Pause);
        PlanHomeCharger.ResumeRequested += (_, _) => RequestHomeCharger(NowHomeChargerAction.Resume);
        PlanHomeCharger.EditPlanRequested += (_, _) => RequestHomeCharger(NowHomeChargerAction.EditPlan);
        CheckTimePicker.SelectedTime = TimeSpan.FromHours(DateTime.Now.Hour);
        DayRuler.NowMinuteProvider = () => 0;
        WireMountedControls();
        WirePlanParityControls();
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
    public event EventHandler<NowReceiptActionRequest>? ReceiptActionRequested;

    public event EventHandler<string>? SettingsRequested;

    public event Action<string, NowHomeChargerAction>? HomeChargerActionRequested;

    /// <summary>Raised when a charging control asks the host to send through CommandAuthority.</summary>
    public event EventHandler<PlanChargingRequest>? ChargingCommandRequested;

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
        PlanHomeCharger.IsSummary = layoutTab.BuiltIn != BuiltInTab.Controls
            && composition.ViewType(TabItemId.VehicleHomeCharger, layoutTab) == CardViewType.Summary;
        PlanHomeCharger.ViewModel = charger ?? new HomeChargerViewModel();
        PlanHomeCharger.Visibility = charger is not null && vehicle is not null
            && Composed(TabItemId.VehicleHomeCharger)
            ? Visibility.Visible : Visibility.Collapsed;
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

    /// <summary>
    /// Applies the saved Controls-tab composition. A card the reader switched off keeps its
    /// state but leaves the page; switching it back on calls the same feed again.
    /// </summary>
    public void ApplyTabComposition(TabComposition composition)
    {
        ArgumentNullException.ThrowIfNull(composition);
        this.composition = composition;
        layoutTab = TabRef.Controls;
        composedCardOnly = false;
        Refresh();
    }

    /// <summary>
    /// Configures the page as the renderer for one card on a tab of the reader's own. The
    /// composition is the caller's copy with only this card placed, so every other Plan section
    /// leaves the page and the card keeps its saved view type.
    /// </summary>
    internal void ApplyComposedLayout(TabRef tab, TabComposition value)
    {
        ArgumentNullException.ThrowIfNull(value);
        layoutTab = tab;
        composition = value;
        composedCardOnly = true;
        Refresh();
    }

    private bool Composed(TabItemId item)
    {
        var canonical = TabCatalog.Canonical(item);
        return composition.Items(layoutTab).Contains(canonical)
            && composition.Shows(canonical, layoutTab);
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
        if (departure is { } chosen)
        {
            readiness = departureEvaluator?.Invoke(chosen) ?? readiness;
        }

        Refresh();
    }

    /// <summary>Applies the domain's departure verdict to the readiness line.</summary>
    public void ApplyReadiness(DepartureAssessment? assessment, string? provenance = null)
    {
        readiness = departureOverride is { } chosen
            ? departureEvaluator?.Invoke(chosen) ?? assessment
            : assessment;
        departureProvenance = provenance;
        Refresh();
    }

    /// <summary>Applies read-only charge and planner figures with their source and fallback.</summary>
    public void ApplyFigures(PlanFigures? applied)
    {
        figures = applied;
        Refresh();
    }

    /// <summary>
    /// Tells Plan which charging override commands the shared authority currently offers. The
    /// page still sends through the host, so capability, consent and freshness checks stay in
    /// one place.
    /// </summary>
    public void ApplyChargingActions(bool startOverride, bool stopOverride)
    {
        canStartCharging = startOverride;
        canStopCharging = stopOverride;
        Refresh();
    }

    /// <summary>Separates the Remote Charging permission from the display-only charging card.</summary>
    public void ApplyChargingFeature(bool enabled)
    {
        remoteChargingEnabled = enabled;
        Refresh();
    }

    /// <summary>
    /// Marks a local schedule save or delete as in flight. The affected rows keep their place but
    /// cannot be pressed twice while the first write is still being stored.
    /// </summary>
    public void ApplyBusy(bool value)
    {
        busy = value;
        RefreshSchedules();
    }

    /// <summary>
    /// Shows the one command the page has just handed to the host. The banner is cleared by the
    /// host's feedback or after the same 45 seconds the shell notices use.
    /// </summary>
    public void SetCommandSending(CommandCase command)
    {
        sending = true;
        sendingCommand = command;
        ShowFeedback(
            Localized("PlanSendingTitle", "Sending to the car"),
            Localized("PlanSendingDetail", "{0} is on its way. This can take a moment.",
                CommandLabel(command)),
            "\uE895");
        Refresh();
    }

    /// <summary>Replaces the sending note with the outcome the host actually observed.</summary>
    public void ApplyCommandFeedback(string? message, bool sent)
    {
        sending = false;
        sendingCommand = null;
        if (string.IsNullOrWhiteSpace(message))
        {
            HideFeedback();
        }
        else
        {
            ShowFeedback(
                sent ? Localized("PlanSentTitle", "Command sent")
                    : Localized("PlanNotSentTitle", "Command not sent"),
                message,
                sent ? "\uE73E" : "\uE7BA");
        }

        Refresh();
    }

    private void ShowFeedback(string title, string? detail, string glyph)
    {
        PlanFeedbackBanner.SetContent(title, detail, null, glyph,
            Localized("Dismiss", "Dismiss"));
        feedbackTimer ??= DispatcherQueue.CreateTimer();
        feedbackTimer.Stop();
        feedbackTimer.Interval = TimeSpan.FromSeconds(45);
        feedbackTimer.IsRepeating = false;
        feedbackTimer.Tick -= OnFeedbackExpired;
        feedbackTimer.Tick += OnFeedbackExpired;
        feedbackTimer.Start();
    }

    private void HideFeedback()
    {
        feedbackTimer?.Stop();
        PlanFeedbackBanner.Hide();
    }

    private void OnFeedbackExpired(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        PlanFeedbackBanner.Hide();
    }

    internal static string CommandLabel(CommandCase command) => command switch
    {
        CommandCase.StartEngine => Localized("PlanCommandStartEngine", "Engine start"),
        CommandCase.StopEngine => Localized("PlanCommandStopEngine", "Engine stop"),
        CommandCase.LockReducedGuard => Localized("PlanCommandReducedGuard", "Reduced guard lock"),
        CommandCase.ScheduleOta => Localized("PlanCommandScheduleOta", "Software schedule"),
        CommandCase.InstallOtaNow => Localized("PlanCommandInstallOta", "Software install"),
        CommandCase.CancelOta => Localized("PlanCommandCancelOta", "Software cancellation"),
        CommandCase.SetChargeTarget => Localized("PlanCommandChargeTarget", "Charge target"),
        CommandCase.SetAmpLimit => Localized("PlanCommandAmpLimit", "Current limit"),
        CommandCase.StartChargingOverride => Localized("PlanCommandChargeNow", "Charge now"),
        CommandCase.StopChargingOverride => Localized("PlanCommandResumeSchedule", "Resume schedule"),
        CommandCase.SetClimateTimer or CommandCase.SetGlobalChargeTimer =>
            Localized("PlanCommandTimer", "Timer update"),
        CommandCase.DeleteClimateTimer =>
            Localized("PlanCommandDeleteTimer", "Timer deletion"),
        _ => command.ToString()
    };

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

    /// <summary>
    /// Lets the host recompute readiness for a reader-chosen departure. Without it the page keeps
    /// the reported verdict only and never pretends a different time was assessed.
    /// </summary>
    public void SetDepartureEvaluator(Func<DateTimeOffset, DepartureAssessment?>? evaluate)
    {
        departureEvaluator = evaluate;
        Refresh();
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
        RefreshPlannerLinks(show == Visibility.Visible);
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
        PlanReceiptCard.Visibility = applied is null || !Composed(TabItemId.VehicleReceipts)
            ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Masks schedule identifiers that can contain a VIN when redaction is on.</summary>
    public void ApplyPrivacyRedaction(bool enabled)
    {
        redactSensitive = enabled;
        RefreshSchedules();
        RefreshSavedLocations();
        RefreshDeletePanel();
    }

    private string HiddenIdentity(string identity) =>
        redactSensitive && identity.Length > 0 ? "••••" : identity;

    /// <summary>
    /// A place name is personal data. Redaction replaces it with the same generic word macOS
    /// uses, so a reader can still tell a saved place apart from a schedule without reading it.
    /// </summary>
    private string DisplayLocationName(string? name)
    {
        if (redactSensitive)
        {
            return Localized("PlanSavedLocationHidden", "Saved place");
        }

        return string.IsNullOrWhiteSpace(name)
            ? Localized("PlanSavedLocationUnnamed", "Unnamed place")
            : name.Trim();
    }

    private void WireMountedControls()
    {
        PlanFeedbackBanner.Dismissed += () => feedbackTimer?.Stop();
        EngineRuntimePicker.SelectionChanged += (_, _) =>
        {
            if (EngineRuntimePicker.SelectedItem is ComboBoxItem { Tag: string tag }
                && int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
            {
                engineRuntimeMinutes = minutes;
                RefreshEngine();
            }
        };
        OtaDelayPicker.SelectionChanged += (_, _) =>
        {
            if (OtaDelayPicker.SelectedItem is ComboBoxItem { Tag: string tag }
                && int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
            {
                otaDelayMinutes = minutes;
            }
        };
        DriverSeatOff.Click += (_, _) => SaveDriverHeat?.Invoke(0);
        DriverSeatLow.Click += (_, _) => SaveDriverHeat?.Invoke(1);
        DriverSeatMedium.Click += (_, _) => SaveDriverHeat?.Invoke(2);
        DriverSeatHigh.Click += (_, _) => SaveDriverHeat?.Invoke(3);
        SteeringOff.Click += (_, _) => SaveWheelHeat?.Invoke(0);
        SteeringOn.Click += (_, _) => SaveWheelHeat?.Invoke(1);
        TemperatureLowerButton.Click += (_, _) => ChangeClimateTemperature(-0.5);
        TemperatureRaiseButton.Click += (_, _) => ChangeClimateTemperature(0.5);
        ChargeTargetSlider.PointerCaptureLost += (_, _) => CommitChargeTarget();
        ChargeTargetSlider.LostFocus += (_, _) => CommitChargeTarget();
        ChargeTargetSlider.KeyUp += (_, _) => CommitChargeTarget();
        CurrentLimitSlider.PointerCaptureLost += (_, _) => CommitCurrentLimit();
        CurrentLimitSlider.LostFocus += (_, _) => CommitCurrentLimit();
        CurrentLimitSlider.KeyUp += (_, _) => CommitCurrentLimit();
        CurrentLimitEdit.Click += async (_, _) => await EditCurrentLimitAsync();
        ChargeNowButton.Click += (_, _) => RequestChargingOverride(start: true);
        ResumeScheduleButton.Click += (_, _) => RequestChargingOverride(start: false);
        AddLocationButton.Click += async (_, _) => await AddChargeLocationAsync();
        PlanPlannerCard.OpenPlanRequested += (_, _) => PlannerOpenPlanRequested?.Invoke(this, EventArgs.Empty);
        PlanReceiptCard.VerifyRequested += (_, _) =>
            RaiseReceipt(NowReceiptAction.Verify);
        PlanReceiptCard.DismissRequested += (_, _) =>
            RaiseReceipt(NowReceiptAction.Dismiss);
        PlanReceiptCard.RetryRequested += (_, _) =>
            RaiseReceipt(NowReceiptAction.Retry);
        PlanReceiptCard.AuthorizeRequested += (_, _) =>
            RaiseReceipt(NowReceiptAction.Authorize);
        PlanReceiptCard.UndoRequested += (_, _) =>
            RaiseReceipt(NowReceiptAction.Undo);
        PlanReceiptCard.DismissFeedbackRequested += (_, _) =>
            RaiseReceipt(NowReceiptAction.DismissFeedback);
    }

    private void RaiseReceipt(NowReceiptAction action) =>
        ReceiptActionRequested?.Invoke(this,
            new NowReceiptActionRequest(action, PlanReceiptCard.ViewModel?.ReceiptId));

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

    private PlacementMode ChargingMode => !Composed(TabItemId.ControlsCharging)
        ? PlacementMode.SwitchedOff
        : !FeatureEnabled(AppFeature.RemoteCharging) && !FeatureEnabled(AppFeature.RemoteSchedules)
            ? PlacementMode.SwitchedOff
            : TabAvailability.Evaluate(
                TabItemId.ControlsCharging, featureEnabled, capability, signedIn,
                reported || schedules.Count > 0 ? PlacementMode.Drawable : PlacementMode.NotReported);

    private bool PlannerFeatureEnabled =>
        FeatureEnabled(AppFeature.SmartChargingPlanner) || featureEnabled;

    private PlacementMode PlannerMode => !Composed(TabItemId.ControlsChargingPlanner)
        ? PlacementMode.SwitchedOff
        : !PlannerFeatureEnabled
            ? PlacementMode.SwitchedOff
            : TabAvailability.Evaluate(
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
        RefreshSavedLocations();
        RefreshFigures();
        RefreshPlanner();
        RefreshEngine();
        RefreshSoftware();
        RefreshClimateVisibility();
        RefreshAccess();
        RefreshWindowsLocate();
        RefreshPortableCards();
        RefreshPlanCardOrder();
        RefreshBanners();
        RefreshError();
        RefreshComposedChrome();
        RefreshPlanParityState();
        RefreshPlanParityFromHost();
    }

    /// <summary>
    /// Applies the shell's current projection to a page mounted as one composed card. This is the
    /// same data the built-in Plan page receives from the host; a missing reading stays null.
    /// </summary>
    internal void ApplyComposedSnapshot(ShellSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var enabled = snapshot.EnabledFeatures;
        ApplyAvailability(
            snapshot.SignedIn,
            enabled.Contains(AppFeatures.Id(AppFeature.ChargingSchedule)) || snapshot.Figures is not null,
            snapshot.Figures is not null,
            snapshot.Figures is not null);
        ApplyChargingFeature(enabled.Contains(AppFeatures.Id(AppFeature.RemoteCharging)));
        var app = Application.Current as App;
        ApplyFormatPolicy(app is null ? CreateFormat() : AppDisplayPreferences.CreateFormatPolicy(app.ComposedPreferences));
        SetDepartureEvaluator(when => app?.AssessDepartureAt(when));
        if (app is { } host)
        {
            ConfigureScheduleActions(
                schedule => host.MayChangePlanSchedule(schedule, false),
                schedule => host.MayChangePlanSchedule(schedule, true));
            if (snapshot.Now.SelectedCarId is { } vehicle)
            {
                SetCommandDispatcher((command, schedule) =>
                    host.EditDepartureScheduleAsync(this, vehicle, command, schedule));
            }

            host.ConfigureComposedPlanClimate(this);
        }

        ApplySchedules(snapshot.Schedules, DateTimeOffset.UtcNow);
        var chargingIntent = snapshot.Now.CommandIntents?.GetValueOrDefault(NowQuickControl.Charging);
        ApplyChargingActions(
            chargingIntent?.Command == CommandCase.StartChargingOverride,
            chargingIntent?.Command == CommandCase.StopChargingOverride);
        ApplyFigures(snapshot.Figures);
        ApplyError(snapshot.Notice);
        ApplyPlanner(snapshot.Planner);
        ApplyHomeCharger(snapshot.HomeCharger, snapshot.Now.SelectedCarId);
        ApplyReceipt(snapshot.Receipt);
        ApplyReadiness(snapshot.Readiness);
        ApplyPrivacyRedaction(snapshot.Now.PrivacyRedaction);
    }

    /// <summary>Hides the page chrome that belongs to the full Plan surface, not to one card.</summary>
    private void RefreshComposedChrome()
    {
        PlanPageBody.Padding = composedCardOnly ? new Thickness(0) : expandedPagePadding;
        PlanColumns.MaxColumns = composedCardOnly ? 1 : 2;
        PlanColumns.MinColumnWidth = composedCardOnly ? 0 : 440;
        PlanColumns.ColumnSpacing = composedCardOnly ? 0 : 48;
        ScheduleSection.Visibility = composedCardOnly ? Visibility.Collapsed : Visibility.Visible;
        PlanFootnote.Visibility = composedCardOnly ? Visibility.Collapsed : Visibility.Visible;
        if (composedCardOnly)
        {
            ErrorPanel.Visibility = Visibility.Collapsed;
            AvailabilityPanel.Visibility = Visibility.Collapsed;
            PlanFeedbackBanner.Visibility = Visibility.Collapsed;
        }

        var showPlannerTitle = composedCardOnly;
        if (PlanPlannerCard.ShowTitle != showPlannerTitle)
        {
            PlanPlannerCard.ShowTitle = showPlannerTitle;
        }
    }

    private void RefreshBanners()
    {
        var show = !composedCardOnly && Composed(TabItemId.ControlsBanners);
        PlanFeedbackBanner.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            HideFeedback();
        }
    }

    /// <summary>
    /// Climate stays on the page only while the reader has both placed it here and kept the
    /// Remote Climate permission on. A hidden card keeps its controls for the next switch-on.
    /// </summary>
    private void RefreshClimateVisibility()
    {
        ClimateSection.Visibility = Composed(TabItemId.ControlsClimate)
            && FeatureEnabled(AppFeature.RemoteClimate)
                ? Visibility.Visible : Visibility.Collapsed;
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
        var chargingPlaced = Composed(TabItemId.ControlsCharging);
        var plannerPlaced = Composed(TabItemId.ControlsChargingPlanner);
        var mode = !IsDrawable(ChargingMode) ? ChargingMode : PlannerMode;
        var show = (chargingPlaced || plannerPlaced)
            && mode is PlacementMode.NotSignedIn or PlacementMode.SwitchedOff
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

        // The host recomputes the verdict for a chosen departure; without provider inputs the
        // page says so instead of borrowing the reported time's verdict.
        ReadinessText.Visibility = departure is not null ? Visibility.Visible : Visibility.Collapsed;
        ReadinessText.Text = departure is null
            ? string.Empty
            : readiness is null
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
            .Select(entry =>
            {
                var label = RulerMarkLabel(entry.Schedule, entry.Start!.Value);
                if (entry.Schedule.Kind is ScheduleKind.GlobalCharging or ScheduleKind.LocationCharging)
                {
                    var from = MinutesFromNow(entry.Start!.Value);
                    var end = ScheduleEnd(entry.Schedule, entry.Start!.Value);
                    var to = end is { } finish ? MinutesFromNow(finish) : Math.Min(from + 60, 1440);
                    if (IsLiveChargingWindow(from, to))
                    {
                        label += LiveChargingBandSuffix();
                    }
                }

                return label;
            })
            .ToList();
        if (ActiveChargingWindow() is { } active)
        {
            spoken.Insert(0,
                RulerMarkLabel(active.Schedule, active.Start) + LiveChargingBandSuffix());
        }

        if (departureOverride is { } chosen)
        {
            spoken.Add(KindText(ScheduleKind.Departure) + " " + format.FormatTime(chosen));
        }

        var text = string.Join(", ", spoken);
        return text.Length == 0
            ? Localized("PlanRulerEmpty", "Nothing scheduled in the next 24 hours")
            : Localized("PlanRulerSummary", "Schedules: {0}", text);
    }

    /// <summary>Minutes from the ruler's left edge, clamped to the next 24 hours.</summary>
    private double MinutesFromNow(DateTimeOffset value) =>
        Math.Clamp((value - referenceNow).TotalMinutes, 0, 1440);

    /// <summary>The next end instant for an onboard charging window, crossing midnight once.</summary>
    private DateTimeOffset? ScheduleEnd(PlanSchedule schedule, DateTimeOffset start)
    {
        if (schedule.EndHour is not int endHour || endHour is < 0 or > 23)
        {
            return null;
        }

        var endMinute = schedule.EndMinute ?? 0;
        if (endMinute is < 0 or > 59)
        {
            return null;
        }

        var localStart = TimeZoneInfo.ConvertTime(start, format.HomeZone);
        var localEnd = localStart.Date.AddHours(endHour).AddMinutes(endMinute);
        if (localEnd <= localStart)
        {
            localEnd = localEnd.AddDays(1);
        }

        var utc = TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(localEnd, DateTimeKind.Unspecified), format.HomeZone);
        return new DateTimeOffset(utc, TimeSpan.Zero);
    }

    private void BuildRuler()
    {
        var marks = new List<PlanRulerMark>();
        foreach (var schedule in schedules)
        {
            var start = PlanTimeline.NextStart(schedule, referenceNow);
            if (start is not { } instant || instant - referenceNow >= TimeSpan.FromHours(24))
            {
                continue;
            }

            var from = MinutesFromNow(instant);
            var label = RulerMarkLabel(schedule, instant);
            if (schedule.Kind is ScheduleKind.GlobalCharging or ScheduleKind.LocationCharging)
            {
                var end = ScheduleEnd(schedule, instant);
                var to = end is { } finish ? MinutesFromNow(finish) : Math.Min(from + 60, 1440);
                if (to <= from)
                {
                    continue;
                }

                var live = IsLiveChargingWindow(from, to);
                marks.Add(new PlanRulerMark(
                    PlanRulerMarkKind.ChargingWindow, from, to,
                    live ? label + LiveChargingBandSuffix() : label,
                    IsLive: live));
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

        if (ActiveChargingWindow() is { } active
            && PlanTimerSync.WindowEnd(active.Schedule, active.Start, format.HomeZone) is { } activeEnd)
        {
            var activeFrom = MinutesFromNow(active.Start);
            var activeTo = MinutesFromNow(activeEnd);
            if (activeTo > activeFrom)
            {
                marks.Add(new PlanRulerMark(
                    PlanRulerMarkKind.ChargingWindow, activeFrom, activeTo,
                    RulerMarkLabel(active.Schedule, active.Start) + LiveChargingBandSuffix(),
                    IsLive: true));
            }
        }

        if (departureOverride is { } chosen)
        {
            marks.Add(new PlanRulerMark(
                PlanRulerMarkKind.Departure, MinutesFromNow(chosen), null,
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
                // Details only reads; a command host is not a precondition for showing them.
                ActionIsEnabled = editable ? CommandsWired && !busy : true,
                IsEdit = editable,
                DeleteEnabled = deletable,
                DeleteIsEnabled = CommandsWired && deletable && !busy,
                DeleteName = Localized("PlanScheduleDelete",
                    "Delete {0} schedule {1}", KindText(schedule.Kind), HiddenIdentity(identity)),
                ActionHelp = editable && !CommandsWired
                    ? Localized("PlanActionNoHost", "Connect a command host to create a schedule")
                    : string.Empty,
                DeleteHelp = CommandsWired
                    ? string.Empty
                    : Localized("PlanActionNoHost", "Connect a command host to create a schedule")
            });
        }

        ScheduleList.ItemsSource = rows;

        // Actions stay visible with a reason so the reader can see what is missing. The dispatcher
        // guard in Dispatch is the only thing that can actually send a write.
        AddScheduleButton.Visibility = Visibility.Visible;
        AddScheduleButton.IsEnabled = CommandsWired && !busy;
        AutomationProperties.SetHelpText(AddScheduleButton, CommandsWired
            ? Localized("PlanAddScheduleHelp", "Create a new schedule")
            : Localized("PlanActionNoHost", "Connect a command host to create a schedule"));
        ScheduleActionAvailability.Text = busy
            ? Localized("PlanSavingSchedule", "Saving the schedule change…")
            : CommandsWired
                ? string.Empty
                : Localized("PlanActionNoHost", "Connect a command host to create a schedule");
        ScheduleActionAvailability.Visibility = busy || !CommandsWired
            ? Visibility.Visible : Visibility.Collapsed;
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
            parts.Add(redactSensitive
                ? Localized("PlanSavedLocationHidden", "Saved place")
                : schedule.LocationName.Trim());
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
        var current = figures?.ChargeCurrentAmps;
        SetReading(
            ChargeCurrentValue,
            current is { Value: { } amps } ? amps.ToString("0.##", CultureInfo.CurrentCulture) + " A" : null,
            "HisValueTextStyle", "PlanMutedValueStyle",
            current is { } limit ? SourceLine(limit) : null);
        var reportedAmps = current is { Value: { } ampsValue } ? ampsValue : (double?)null;
        CurrentLimitSlider.Visibility = reportedAmps is >= 6d and <= 32d
            ? Visibility.Visible : Visibility.Collapsed;

        applyingChargingValue = true;
        try
        {
            if (target is { Value: { } sliderValue })
            {
                ChargeTargetSlider.Value = sliderValue;
            }

            if (reportedAmps is { } limitValue)
            {
                CurrentLimitSlider.Value = limitValue;
            }
        }
        finally
        {
            applyingChargingValue = false;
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
            var button = new RadioButton
            {
                GroupName = "CurrentLimitPresetGroup",
                Style = StyleFor("HisUnderlinedChoiceStyle"),
                IsEnabled = CommandsWired && remoteChargingEnabled && !sending,
                IsChecked = reported,
                Content = reported ? Localized("PlanPresetReported", "{0} · reported", label) : label
            };
            button.Click += (_, _) => RequestCurrentLimit(value);
            CurrentLimitPresets.Children.Add(button);
        }
    }

    /// <summary>
    /// The charging and climate controls keep their place but stay off: Plan has no command for
    /// them in this build, so each one says what is missing rather than sending anything.
    /// </summary>
    private void RefreshDisabledCommands()
    {
        var target = figures?.ChargeTargetPercent?.Value;
        var amps = figures?.ChargeCurrentAmps?.Value;
        var wired = CommandsWired && remoteChargingEnabled && !sending;

        ChargeTargetSlider.IsEnabled = wired && target is >= 50d and <= 100d;
        CurrentLimitSlider.IsEnabled = wired && amps is >= 6d and <= 32d;
        CurrentLimitEdit.IsEnabled = wired && amps is >= 6d and <= 32d;
        ChargeNowButton.IsEnabled = wired && canStartCharging;
        ResumeScheduleButton.IsEnabled = wired && canStopCharging;
        ChargeNowButton.Visibility = canStartCharging ? Visibility.Visible : Visibility.Collapsed;
        ResumeScheduleButton.Visibility = canStopCharging ? Visibility.Visible : Visibility.Collapsed;

        string reason;
        if (!CommandsWired)
        {
            reason = Localized("PlanCommandsUnavailable",
                "Connect a command host to change charging or climate");
        }
        else if (!remoteChargingEnabled)
        {
            reason = Localized("PlanChargingFeatureOff",
                "Remote charging is switched off for this car.");
        }
        else if (!ChargeTargetSlider.IsEnabled && !CurrentLimitSlider.IsEnabled
            && !ChargeNowButton.IsEnabled && !ResumeScheduleButton.IsEnabled)
        {
            reason = Localized("PlanChargingNoAction",
                "No charging change is available from the car's current state.");
        }
        else
        {
            reason = string.Empty;
        }

        AutomationProperties.SetHelpText(ChargeTargetSlider,
            ChargeTargetSlider.IsEnabled ? string.Empty : reason);
        AutomationProperties.SetHelpText(CurrentLimitSlider,
            CurrentLimitSlider.IsEnabled ? string.Empty : reason);
        AutomationProperties.SetHelpText(CurrentLimitEdit,
            CurrentLimitEdit.IsEnabled ? string.Empty : reason);
        AutomationProperties.SetHelpText(ChargeNowButton,
            ChargeNowButton.IsEnabled ? string.Empty : reason);
        AutomationProperties.SetHelpText(ResumeScheduleButton,
            ResumeScheduleButton.IsEnabled ? string.Empty : reason);
        ChargingActionAvailability.Text = reason;
        ChargingActionAvailability.Visibility = reason.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        RefreshClimateAvailability();
    }

    private void CommitChargeTarget()
    {
        if (applyingChargingValue || !CommandsWired || !remoteChargingEnabled
            || !ChargeTargetSlider.IsEnabled)
        {
            return;
        }

        var value = Math.Round(ChargeTargetSlider.Value, MidpointRounding.AwayFromZero);
        var reported = figures?.ChargeTargetPercent?.Value;
        if (reported is { } current && Math.Abs(current - value) < 0.5)
        {
            return;
        }

        if (value is < 50 or > 100 || !CanSendCharging())
        {
            return;
        }

        RaiseCharging(CommandCase.SetChargeTarget, "percent",
            value.ToString(CultureInfo.InvariantCulture));
    }

    private void CommitCurrentLimit()
    {
        if (applyingChargingValue || !CommandsWired || !remoteChargingEnabled
            || !CurrentLimitSlider.IsEnabled)
        {
            return;
        }

        var value = (int)Math.Round(CurrentLimitSlider.Value, MidpointRounding.AwayFromZero);
        var reported = figures?.ChargeCurrentAmps?.Value;
        if (reported is { } current && Math.Abs(current - value) < 0.5)
        {
            return;
        }

        if (value is < 6 or > 32)
        {
            return;
        }

        RequestCurrentLimit(value);
    }

    private async Task EditCurrentLimitAsync()
    {
        if (!CommandsWired || !remoteChargingEnabled || XamlRoot is not { } root)
        {
            return;
        }

        var reported = figures?.ChargeCurrentAmps?.Value;
        var field = new TextBox
        {
            Header = Localized("PlanCurrentLimitEntry", "Current limit (A)"),
            Text = reported is { } amps ? amps.ToString("0", CultureInfo.CurrentCulture) : "16",
            InputScope = new InputScope
            {
                Names = { new InputScopeName { NameValue = InputScopeNameValue.Number } }
            }
        };
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = Localized("PlanCurrentLimitEntry", "Current limit (A)"),
            Content = field,
            PrimaryButtonText = Localized("Save", "Save"),
            CloseButtonText = Localized("Cancel", "Cancel"),
            IsPrimaryButtonEnabled = false
        };
        field.TextChanged += (_, _) =>
            dialog.IsPrimaryButtonEnabled =
            int.TryParse(field.Text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var amps)
            && amps is >= 6 and <= 32;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary
                && int.TryParse(field.Text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var value))
            {
                RequestCurrentLimit(value);
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-current-limit", exception);
        }
    }

    private void RequestCurrentLimit(int amps)
    {
        if (amps is < 6 or > 32 || !CanSendCharging())
        {
            return;
        }

        RaiseCharging(CommandCase.SetAmpLimit, "amps", amps.ToString(CultureInfo.InvariantCulture));
    }

    private void RequestChargingOverride(bool start)
    {
        if (!CanSendCharging())
        {
            return;
        }

        RaiseCharging(start ? CommandCase.StartChargingOverride : CommandCase.StopChargingOverride);
    }

    private bool CanSendCharging()
    {
        var now = DateTimeOffset.UtcNow;
        if (now - lastChargingRequestAt < TimeSpan.FromSeconds(1))
        {
            return false;
        }

        lastChargingRequestAt = now;
        return true;
    }

    private void RaiseCharging(CommandCase command, string? key = null, string? value = null)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        if (key is not null && value is not null)
        {
            parameters[key] = value;
        }

        ChargingCommandRequested?.Invoke(this, new PlanChargingRequest(command, parameters));
    }

    private bool Supports(CommandCase command) =>
        figures?.SupportedCommands?.Contains(command) == true;

    /// <summary>
    /// A permission the reader can switch off. Before the host has supplied the feature set, the
    /// page keeps its old conservative answer instead of inventing a new permission state.
    /// </summary>
    private bool FeatureEnabled(AppFeature feature) =>
        figures?.EnabledFeatures is { } enabled
            ? enabled.Contains(AppFeatures.Id(feature))
            : feature != AppFeature.RemoteCharging || remoteChargingEnabled;

    private void StartEngineClick(object sender, RoutedEventArgs e)
    {
        if (!Supports(CommandCase.StartEngine) || sending)
        {
            return;
        }

        RaiseCharging(CommandCase.StartEngine, "minutes",
            engineRuntimeMinutes.ToString(CultureInfo.InvariantCulture));
    }

    private void StopEngineClick(object sender, RoutedEventArgs e)
    {
        if (!Supports(CommandCase.StopEngine) || sending)
        {
            return;
        }

        RaiseCharging(CommandCase.StopEngine);
    }

    private void ReducedGuardClick(object sender, RoutedEventArgs e)
    {
        if (!Supports(CommandCase.LockReducedGuard) || sending)
        {
            return;
        }

        RaiseCharging(CommandCase.LockReducedGuard);
    }

    private void AccessLockClick(object sender, RoutedEventArgs e)
    {
        if (RaiseNowIntent(NowQuickControl.Locks, CommandCase.Lock))
        {
            return;
        }

        RaiseAccess(CommandCase.Lock);
    }

    private void AccessUnlockClick(object sender, RoutedEventArgs e)
    {
        if (RaiseNowIntent(NowQuickControl.Locks, CommandCase.Unlock))
        {
            return;
        }

        RaiseAccess(CommandCase.Unlock);
    }

    private void AccessTailgateClick(object sender, RoutedEventArgs e)
    {
        var command = Supports(CommandCase.OpenTailgate)
            ? CommandCase.OpenTailgate : CommandCase.CloseTailgate;
        if (RaiseNowIntent(NowQuickControl.Tailgate, command))
        {
            return;
        }

        RaiseAccess(command);
    }

    private void AccessUnlockTrunkClick(object sender, RoutedEventArgs e)
    {
        if (RaiseNowIntent(NowQuickControl.Tailgate, CommandCase.UnlockTrunk))
        {
            return;
        }

        RaiseAccess(CommandCase.UnlockTrunk);
    }

    /// <summary>
    /// Uses the same command intent Now already validated for a quick control. Windows, locks and
    /// locate commands have their own feature permission, so the charging path would misreport it.
    /// </summary>
    private bool RaiseNowIntent(NowQuickControl control, CommandCase command)
    {
        var snapshot = ComposedShellData.Current;
        if (sending || !Supports(command)
            || snapshot?.Now.CommandIntents?.GetValueOrDefault(control) is not { } intent
            || intent.Command != command)
        {
            return false;
        }

        ComposedShellBridge.QuickControl(intent with { VehicleId = snapshot!.Now.SelectedCarId });
        return true;
    }

    private void RaiseAccess(CommandCase command)
    {
        if (!Supports(command) || sending)
        {
            return;
        }

        RaiseCharging(command);
    }

    private void CloseWindowsClick(object sender, RoutedEventArgs e)
    {
        if (!RaiseNowIntent(NowQuickControl.Windows, CommandCase.CloseWindows))
        {
            RaiseLocate(CommandCase.CloseWindows);
        }
    }

    private void FlashLightsClick(object sender, RoutedEventArgs e)
    {
        if (!RaiseNowIntent(NowQuickControl.Locate, CommandCase.FlashLights))
        {
            RaiseLocate(CommandCase.FlashLights);
        }
    }

    private void HonkFlashClick(object sender, RoutedEventArgs e)
    {
        if (!RaiseNowIntent(NowQuickControl.Locate, CommandCase.HonkAndFlash))
        {
            RaiseLocate(CommandCase.HonkAndFlash);
        }
    }

    private void HonkHornClick(object sender, RoutedEventArgs e)
    {
        if (!RaiseNowIntent(NowQuickControl.Locate, CommandCase.HonkHorn))
        {
            RaiseLocate(CommandCase.HonkHorn);
        }
    }

    private void RaiseLocate(CommandCase command)
    {
        if (!Supports(command) || sending)
        {
            return;
        }

        RaiseCharging(command);
    }

    private void ScheduleOtaClick(object sender, RoutedEventArgs e)
    {
        if (!Supports(CommandCase.ScheduleOta) || sending)
        {
            return;
        }

        RaiseCharging(CommandCase.ScheduleOta, "minutes",
            otaDelayMinutes.ToString(CultureInfo.InvariantCulture));
    }

    private void InstallOtaClick(object sender, RoutedEventArgs e)
    {
        if (!Supports(CommandCase.InstallOtaNow) || sending)
        {
            return;
        }

        RaiseCharging(CommandCase.InstallOtaNow);
    }

    private void CancelOtaClick(object sender, RoutedEventArgs e)
    {
        if (!Supports(CommandCase.CancelOta) || sending)
        {
            return;
        }

        RaiseCharging(CommandCase.CancelOta);
    }

    private void PlannerSettingsClick(object sender, RoutedEventArgs e) =>
        SettingsRequested?.Invoke(this, "plannerSettings");

    private void ChargingAlertsClick(object sender, RoutedEventArgs e) =>
        SettingsRequested?.Invoke(this, "plannerAlerts");

    /// <summary>The remote engine card appears only for a car that advertises engine start.</summary>
    private void RefreshEngine()
    {
        var startSupported = Supports(CommandCase.StartEngine);
        var stopSupported = Supports(CommandCase.StopEngine);
        EngineSection.Visibility = Composed(TabItemId.ControlsEngine)
            && (startSupported || stopSupported) && FeatureEnabled(AppFeature.RemoteClimate)
                ? Visibility.Visible : Visibility.Collapsed;
        if (EngineSection.Visibility != Visibility.Visible)
        {
            return;
        }

        var running = figures?.EngineRunning;
        EngineStatusText.Text = running switch
        {
            true => Localized("PlanEngineRunning", "Engine running"),
            false => Localized("PlanEngineStopped", "Engine stopped"),
            _ => Localized("PlanEngineUnknown", "Status unavailable")
        };
        StartEngineButton.Content = Localized("PlanStartEngineButton", "Start engine ({0} min)",
            engineRuntimeMinutes.ToString(CultureInfo.InvariantCulture));
        StartEngineButton.IsEnabled = startSupported && !sending && running != true;
        StopEngineButton.IsEnabled = stopSupported && !sending && running != false;
        StopEngineButton.Visibility = stopSupported ? Visibility.Visible : Visibility.Collapsed;
        EngineRuntimePicker.IsEnabled = startSupported && !sending && running != true;
        AutomationProperties.SetHelpText(StartEngineButton,
            StartEngineButton.IsEnabled ? string.Empty
                : Localized("PlanEngineStartUnavailable",
                    "The engine is already running or remote engine start is unavailable."));
        AutomationProperties.SetHelpText(StopEngineButton,
            StopEngineButton.IsEnabled ? string.Empty
                : Localized("PlanEngineStopUnavailable",
                    "The engine is not reported as running or remote engine stop is unavailable."));
    }

    /// <summary>The software card carries only the writes the scheduler would accept now.</summary>
    private void RefreshSoftware()
    {
        var software = figures?.Software;
        var anyCommand = Supports(CommandCase.ScheduleOta) || Supports(CommandCase.InstallOtaNow)
            || Supports(CommandCase.CancelOta);
        OtaSection.Visibility = Composed(TabItemId.ControlsOta)
            && FeatureEnabled(AppFeature.RemoteOta)
                ? Visibility.Visible : Visibility.Collapsed;
        if (OtaSection.Visibility != Visibility.Visible)
        {
            return;
        }

        var version = software?.Version is { Length: > 0 } name ? name : null;
        OtaStatusText.Text = software is null
            ? Localized("PlanSoftwareUnavailable", "Software status is unavailable for this car.")
            : software.State switch
            {
                "Downloaded" or "Deferred" when version is not null =>
                    Localized("PlanSoftwareReadyVersion", "Software update {0} is ready to install.", version),
                "Downloaded" or "Deferred" =>
                    Localized("PlanSoftwareReady", "A software update is ready to install."),
                "Downloading" =>
                    Localized("PlanSoftwareDownloading", "Downloading a software update…"),
                "Installing" =>
                    Localized("PlanSoftwareInstalling", "Installing a software update…"),
                "Scheduled" when software.ScheduledAt is { } scheduled =>
                    Localized("PlanSoftwareScheduledAt", "Installation is scheduled for {0}.",
                        TimeZoneInfo.ConvertTime(scheduled, format.HomeZone)
                            .ToString("g", CultureInfo.CurrentCulture)),
                "Scheduled" =>
                    Localized("PlanSoftwareScheduled", "An installation is scheduled."),
                "Up to date" =>
                    Localized("PlanSoftwareUpToDate", "The car reports its software is up to date."),
                "Failed" or "Aborted" or "Download failed" =>
                    Localized("PlanSoftwareFailed", "The last software update did not finish."),
                _ => Localized("PlanSoftwareState", "Software status: {0}.", software.State)
            };
        OtaInstallNowButton.Visibility = software?.CanInstall == true
            && Supports(CommandCase.InstallOtaNow) ? Visibility.Visible : Visibility.Collapsed;
        OtaInstallNowButton.IsEnabled = OtaInstallNowButton.Visibility == Visibility.Visible && !sending;
        OtaSchedulePanel.Visibility = software?.CanSchedule == true
            && Supports(CommandCase.ScheduleOta) ? Visibility.Visible : Visibility.Collapsed;
        OtaScheduleButton.IsEnabled = OtaSchedulePanel.Visibility == Visibility.Visible && !sending;
        OtaDelayPicker.IsEnabled = OtaScheduleButton.IsEnabled;
        OtaCancelButton.Visibility = software?.CanCancel == true
            && Supports(CommandCase.CancelOta) ? Visibility.Visible : Visibility.Collapsed;
        OtaCancelButton.IsEnabled = OtaCancelButton.Visibility == Visibility.Visible && !sending;
        OtaActionAvailability.Text = anyCommand
            ? string.Empty
            : Localized("PlanSoftwareNoControl",
                "This car or account does not allow software installs from Hisingen.");
        OtaActionAvailability.Visibility = anyCommand
            ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Access draws its lock actions only when the reader placed it and the feature is on.</summary>
    private void RefreshAccess()
    {
        AccessSection.Visibility = Composed(TabItemId.ControlsAccess)
            && FeatureEnabled(AppFeature.RemoteLocks)
                ? Visibility.Visible : Visibility.Collapsed;
        if (AccessSection.Visibility != Visibility.Visible)
        {
            return;
        }

        var lockSupported = Supports(CommandCase.Lock);
        var unlockSupported = Supports(CommandCase.Unlock);
        var tailgateSupported = Supports(CommandCase.OpenTailgate) || Supports(CommandCase.CloseTailgate);
        var trunkSupported = Supports(CommandCase.UnlockTrunk);
        var guardSupported = Supports(CommandCase.LockReducedGuard);
        AccessLockButton.Visibility = lockSupported ? Visibility.Visible : Visibility.Collapsed;
        AccessUnlockButton.Visibility = unlockSupported ? Visibility.Visible : Visibility.Collapsed;
        AccessTailgateButton.Visibility = tailgateSupported ? Visibility.Visible : Visibility.Collapsed;
        AccessUnlockTrunkButton.Visibility = trunkSupported ? Visibility.Visible : Visibility.Collapsed;
        ReducedGuardButton.Visibility = guardSupported ? Visibility.Visible : Visibility.Collapsed;
        AccessLockButton.IsEnabled = lockSupported && !sending;
        AccessUnlockButton.IsEnabled = unlockSupported && !sending;
        AccessTailgateButton.IsEnabled = tailgateSupported && !sending;
        AccessUnlockTrunkButton.IsEnabled = trunkSupported && !sending;
        ReducedGuardButton.IsEnabled = guardSupported && !sending;

        var any = lockSupported || unlockSupported || tailgateSupported || trunkSupported || guardSupported;
        AccessActionAvailability.Text = any
            ? string.Empty
            : Localized("PlanAccessNoControl",
                "This car or account does not report remote lock controls.");
        AccessActionAvailability.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        AccessStateText.Visibility = Visibility.Collapsed;
    }

    /// <summary>Windows, honk and flash are separate authority cases, so each is offered alone.</summary>
    private void RefreshWindowsLocate()
    {
        WindowsLocateSection.Visibility = Composed(TabItemId.ControlsWindowsLocate)
            && FeatureEnabled(AppFeature.RemoteWindows)
                ? Visibility.Visible : Visibility.Collapsed;
        if (WindowsLocateSection.Visibility != Visibility.Visible)
        {
            return;
        }

        var closeSupported = Supports(CommandCase.CloseWindows);
        var flashSupported = Supports(CommandCase.FlashLights);
        var combinedSupported = Supports(CommandCase.HonkAndFlash);
        var hornSupported = Supports(CommandCase.HonkHorn);
        CloseWindowsButton.Visibility = closeSupported ? Visibility.Visible : Visibility.Collapsed;
        FlashLightsButton.Visibility = flashSupported ? Visibility.Visible : Visibility.Collapsed;
        HonkFlashButton.Visibility = combinedSupported ? Visibility.Visible : Visibility.Collapsed;
        HonkHornButton.Visibility = hornSupported ? Visibility.Visible : Visibility.Collapsed;
        CloseWindowsButton.IsEnabled = closeSupported && !sending;
        FlashLightsButton.IsEnabled = flashSupported && !sending;
        HonkFlashButton.IsEnabled = combinedSupported && !sending;
        HonkHornButton.IsEnabled = hornSupported && !sending;

        var any = closeSupported || flashSupported || combinedSupported || hornSupported;
        WindowsLocateAvailability.Text = any
            ? string.Empty
            : Localized("PlanWindowsLocateNoControl",
                "This car or account does not report window or locate controls.");
        WindowsLocateAvailability.Visibility = any ? Visibility.Collapsed : Visibility.Visible;

        var snapshot = ComposedShellData.Current;
        var windowLines = snapshot?.Now.DetailCards?.GetValueOrDefault(NowCardKind.Openings)?.Lines
            .Where(line => line.Contains("window", StringComparison.OrdinalIgnoreCase))
            .ToArray() ?? [];
        WindowsLocateStateText.Text = windowLines.Length > 0
            ? string.Join(Environment.NewLine, windowLines)
            : Localized("PlanWindowsLocateNoReading", "No window state was reported by the car.");
    }

    /// <summary>
    /// Updates the portable cards a reader can place on Plan. Each reads the same projection the
    /// tab that owns it reads; a card with no reading says so instead of leaving a blank section.
    /// </summary>
    private void RefreshPortableCards()
    {
        foreach (var (item, section) in portableSections)
        {
            RefreshPortableCard(item, section);
        }
    }

    private void RefreshPortableCard(TabItemId item, PortableCardSection section)
    {
        var snapshot = ComposedShellData.Current;
        var summary = composition.ViewType(item, layoutTab) == CardViewType.Summary;
        var entry = TabCatalog.Entry(item);
        section.Root.Visibility = Composed(item) ? Visibility.Visible : Visibility.Collapsed;
        if (!Composed(item))
        {
            return;
        }

        if (snapshot is null)
        {
            section.Set(entry?.Title ?? TabCatalog.Id(item),
                Localized("PlanPortableUnavailable", "The car has not reported this card yet."),
                null, null);
            return;
        }

        if (!snapshot.SignedIn)
        {
            section.Set(entry?.Title ?? TabCatalog.Id(item),
                Localized("PlanPortableSignIn", "Sign in to see this card."),
                null, null);
            return;
        }

        var (heading, lines, link) = PortableContent(item, snapshot);
        section.Set(
            heading ?? entry?.Title ?? TabCatalog.Id(item),
            lines.Count == 0
                ? Localized("PlanPortableNotReported", "Not reported by the car.")
                : string.Join(Environment.NewLine, summary ? lines.Take(1) : lines),
            link,
            entry is null ? null : () => OpenSourceTab(entry.SourceTab));
    }

    private (string? Heading, IReadOnlyList<string> Lines, Uri? Link) PortableContent(
        TabItemId item, ShellSnapshot snapshot)
    {
        var now = snapshot.Now;
        if (PortableDetailKind(item) is { } kind)
        {
            var card = now.DetailCards?.GetValueOrDefault(kind);
            if (card is null)
            {
                return (null, Array.Empty<string>(), null);
            }

            if (kind == NowCardKind.Location && (now.PrivacyRedaction || redactSensitive))
            {
                return (card.Heading,
                    new[]
                    {
                        Localized("PlanPortableLocationHidden",
                            "Location is hidden while privacy redaction is on.")
                    }, null);
            }

            return (card.Heading, card.Lines.Where(line => !string.IsNullOrWhiteSpace(line)).ToArray(),
                kind == NowCardKind.Location ? card.Link : null);
        }

        return item switch
        {
            TabItemId.VehicleHero => (null, HeroLines(now), (Uri?)null),
            TabItemId.VehicleWeather => (null, WeatherLines(now), null),
            TabItemId.VehicleReadiness => (null, ReadinessLines(now), null),
            TabItemId.VehicleAttention => (null, AttentionLines(now), null),
            _ => (null, Array.Empty<string>(), null)
        };
    }

    private static NowCardKind? PortableDetailKind(TabItemId item) => item switch
    {
        TabItemId.VehicleCharging => NowCardKind.Charging,
        TabItemId.VehicleOpenings => NowCardKind.Openings,
        TabItemId.VehicleTyres => NowCardKind.Tyres,
        TabItemId.VehicleLocation => NowCardKind.Location,
        _ => null
    };

    private static IReadOnlyList<string> HeroLines(NowVehicleSnapshot now)
    {
        var lines = new List<string>();
        AddLine(lines, now.ModelTitle);
        AddLine(lines, now.ModelName);
        if (!now.PrivacyRedaction)
        {
            AddLine(lines, now.VehicleIdentityText);
        }

        AddLine(lines, now.BatteryText);
        AddLine(lines, now.RangeText);
        AddLine(lines, now.FreshnessText);
        return lines;
    }

    private static IReadOnlyList<string> WeatherLines(NowVehicleSnapshot now)
    {
        var lines = new List<string>();
        AddLine(lines, now.WeatherTemperatureText);
        AddLine(lines, now.WeatherConditionText);
        AddLine(lines, now.WeatherObservedText);
        return lines;
    }

    private static IReadOnlyList<string> ReadinessLines(NowVehicleSnapshot now)
    {
        var lines = new List<string>();
        AddLine(lines, now.ReadinessText);
        AddLine(lines, now.DepartureText);
        AddLine(lines, now.RangeForecastText);
        AddLine(lines, now.DepartureAdviceText);
        return lines;
    }

    private static IReadOnlyList<string> AttentionLines(NowVehicleSnapshot now)
    {
        var lines = new List<string>();
        AddLine(lines, now.AttentionText);
        AddLine(lines, now.ErrorText);
        return lines;
    }

    private static void AddLine(List<string> lines, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            lines.Add(value.Trim());
        }
    }

    private void OpenSourceTab(BuiltInTab? source)
    {
        if (source is not { } tab)
        {
            return;
        }

        Navigation = Navigation.SelectTab(ViewSurfaces.FromTab(tab));
        NavigateRequested?.Invoke(this, ViewSurfaces.FromTab(tab));
    }

    /// <summary>
    /// Puts the placed Plan cards into the saved order. The page uses the same AdaptiveColumns
    /// panel as the shipped layout, so reordering the children changes document order without
    /// inventing a second layout.
    /// </summary>
    private void RefreshPlanCardOrder()
    {
        PlanHomeCharger.IsSummary = layoutTab.BuiltIn != BuiltInTab.Controls
            && composition.ViewType(TabItemId.VehicleHomeCharger, layoutTab) == CardViewType.Summary;
        var items = composition.VisibleItems(layoutTab).Where(TabCatalog.IsCard).ToArray();
        var signature = layoutTab.StorageKey + "|" + string.Join("|", items.Select(TabCatalog.Id));
        if (string.Equals(signature, planCardOrderSignature, StringComparison.Ordinal))
        {
            return;
        }

        planCardOrderSignature = signature;
        var mapped = new List<UIElement>();
        foreach (var item in items)
        {
            if (CardElement(item) is { } element)
            {
                mapped.Add(element);
            }

            if (item == TabItemId.ControlsCharging)
            {
                mapped.Add(SavedLocationsSection);
                mapped.Add(ChargerScheduleSection);
            }
        }

        foreach (var element in KnownCardElements())
        {
            PlanColumns.Children.Remove(element);
        }

        var index = PlanColumns.Children.IndexOf(ScheduleSection);
        index = index < 0 ? PlanColumns.Children.Count : index + 1;
        foreach (var element in mapped)
        {
            PlanColumns.Children.Insert(index++, element);
        }
    }

    private UIElement? CardElement(TabItemId item) => item switch
    {
        TabItemId.ControlsCharging => ChargingCard,
        TabItemId.ControlsChargingPlanner => PlannerBlock,
        TabItemId.VehicleHomeCharger => PlanHomeCharger,
        TabItemId.VehicleReceipts => PlanReceiptCard,
        TabItemId.ControlsClimate => ClimateSection,
        TabItemId.ControlsEngine => EngineSection,
        TabItemId.ControlsRoutines => RoutinesSection,
        TabItemId.ControlsAccess => AccessSection,
        TabItemId.ControlsWindowsLocate => WindowsLocateSection,
        TabItemId.ControlsOta => OtaSection,
        _ when TabCatalog.PortableCards.Contains(TabCatalog.Canonical(item))
            => PortableSection(item).Root,
        _ => null
    };

    private IEnumerable<UIElement> KnownCardElements()
    {
        yield return ChargingCard;
        yield return PlannerBlock;
        yield return PlanHomeCharger;
        yield return PlanReceiptCard;
        yield return ClimateSection;
        yield return EngineSection;
        yield return RoutinesSection;
        yield return AccessSection;
        yield return WindowsLocateSection;
        yield return OtaSection;
        yield return SavedLocationsSection;
        yield return ChargerScheduleSection;
        foreach (var section in portableSections.Values)
        {
            yield return section.Root;
        }
    }

    private PortableCardSection PortableSection(TabItemId item)
    {
        if (!portableSections.TryGetValue(item, out var section))
        {
            section = new PortableCardSection(item, this);
            portableSections[item] = section;
            RefreshPortableCard(item, section);
        }

        return section;
    }

    /// <summary>One live portable card: a heading, the reported lines and a way to the source tab.</summary>
    private sealed class PortableCardSection
    {
        private readonly TextBlock heading;
        private readonly TextBlock body;
        private readonly HyperlinkButton link;
        private readonly Button open;

        public PortableCardSection(TabItemId item, PlanPage page)
        {
            Root = new StackPanel
            {
                Spacing = 8,
                Visibility = Visibility.Collapsed,
                Tag = item
            };
            heading = new TextBlock
            {
                Style = page.StyleFor("HisSectionHeadingTextStyle"),
                TextWrapping = TextWrapping.Wrap
            };
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
            body = new TextBlock
            {
                Style = page.StyleFor("HisBodyTextStyle"),
                TextWrapping = TextWrapping.Wrap
            };
            link = new HyperlinkButton
            {
                Content = page.LocalizedText("Car.Info.OpenMaps", "Open in Maps"),
                Visibility = Visibility.Collapsed
            };
            open = new Button
            {
                Style = page.StyleFor("HisTextButtonStyle"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Visibility = Visibility.Collapsed
            };
            Root.Children.Add(heading);
            Root.Children.Add(new Rectangle { Style = page.StyleFor("HisHairline") });
            Root.Children.Add(body);
            Root.Children.Add(link);
            Root.Children.Add(open);
        }

        public StackPanel Root { get; }

        public void Set(string title, string text, Uri? target, Action? openSource)
        {
            heading.Text = title;
            body.Text = text;
            link.NavigateUri = target;
            link.Visibility = target is null ? Visibility.Collapsed : Visibility.Visible;
            open.Content = openSource is null ? string.Empty
                : Localized("PlanPortableOpenSource", "Open in the tab that owns this card");
            open.Visibility = openSource is null ? Visibility.Collapsed : Visibility.Visible;
            open.Click -= OnOpen;
            if (openSource is not null)
            {
                open.Click += OnOpen;
                clickAction = openSource;
            }
        }

        private Action? clickAction;

        private void OnOpen(object sender, RoutedEventArgs e) => clickAction?.Invoke();

        private string Localized(string key, string fallback) => PlanPage.Localized(key, fallback);
    }

    private string LocalizedText(string key, string fallback) => Localized(key, fallback);

    private void RefreshPlannerLinks(bool plannerVisible)
    {
        PlannerLinksPanel.Visibility = plannerVisible ? Visibility.Visible : Visibility.Collapsed;
        ChargingAlertsButton.Visibility = figures?.PriceNow?.Value is not null
            || figures?.PriceChart is { Bars.Count: > 0 }
                ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Draws the car's saved places with one action per field. Each action sends exactly one
    /// authority case; nothing is combined into a write the car does not have.
    /// </summary>
    private void RefreshSavedLocations()
    {
        var places = figures?.ChargeLocations;
        var show = places is not null && FeatureEnabled(AppFeature.ChargeLocations)
            && Composed(TabItemId.ControlsCharging);
        SavedLocationsSection.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || places is null)
        {
            SavedLocationList.ItemsSource = null;
            return;
        }

        var wired = CommandsWired && signedIn;
        AddLocationButton.IsEnabled = wired;
        AutomationProperties.SetHelpText(AddLocationButton, wired
            ? Localized("PlanAddLocationHelp", "Save a charge location at the car's current position")
            : Localized("PlanSavedLocationsNoHost", "Connect a command host to edit saved locations"));
        SavedLocationsAvailability.Text = wired
            ? string.Empty
            : Localized("PlanSavedLocationsNoHost", "Connect a command host to edit saved locations");
        SavedLocationsAvailability.Visibility = wired ? Visibility.Collapsed : Visibility.Visible;

        var rows = places.Select(place => SavedLocationRow(place, wired)).ToArray();
        SavedLocationList.ItemsSource = rows;
        SavedLocationsEmpty.Visibility = places.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private UIElement SavedLocationRow(SavedChargeLocation place, bool wired)
    {
        var name = DisplayLocationName(place.Name);
        var details = new List<string>();
        if (place.AmpLimit is { } amps)
        {
            details.Add(string.Format(CultureInfo.CurrentCulture,
                Localized("PlanSavedLocationAmps", "{0} A"), amps));
        }

        if (place.MinimumCharge is { } percent)
        {
            details.Add(string.Format(CultureInfo.CurrentCulture,
                Localized("PlanSavedLocationMinimum", "{0}% minimum"), percent));
        }

        details.Add(place.OptimisedCharging
            ? Localized("PlanSavedLocationOptimisedOn", "Optimised charging on")
            : Localized("PlanSavedLocationOptimisedOff", "Optimised charging off"));

        var label = new TextBlock
        {
            Text = name + " · " + string.Join(" · ", details),
            Style = ResourceStyle("HisBodyTextStyle"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var actions = new NowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 6 };
        actions.Children.Add(LocationActionButton(
            Localized("PlanSavedLocationRename", "Rename…"), wired,
            async () => await RenameChargeLocationAsync(place)));
        actions.Children.Add(LocationActionButton(
            Localized("PlanSavedLocationSetAmps", "Amps…"), wired,
            async () => await SetChargeLocationAmpsAsync(place)));
        actions.Children.Add(LocationActionButton(
            Localized("PlanSavedLocationSetMinimum", "Minimum…"), wired,
            async () => await SetChargeLocationMinimumAsync(place)));
        actions.Children.Add(LocationActionButton(
            place.OptimisedCharging
                ? Localized("PlanSavedLocationDisableOptimised", "Turn optimisation off")
                : Localized("PlanSavedLocationEnableOptimised", "Turn optimisation on"),
            wired,
            () =>
            {
                SendLocationCommand(CommandCase.SetChargeLocationOptimisedCharging,
                    ("id", place.Id), ("enabled", place.OptimisedCharging ? "false" : "true"));
                return Task.CompletedTask;
            }));
        actions.Children.Add(LocationActionButton(
            Localized("PlanSavedLocationDelete", "Delete…"), wired,
            async () => await DeleteChargeLocationAsync(place), destructive: true));

        var row = new StackPanel { Spacing = 6 };
        row.Children.Add(label);
        row.Children.Add(actions);
        AutomationProperties.SetName(row, name);
        return row;
    }

    private static Style? ResourceStyle(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Style : null;

    private Button LocationActionButton(
        string caption, bool enabled, Func<Task> action, bool destructive = false)
    {
        var button = new Button
        {
            Content = caption,
            Style = ResourceStyle("HisTextButtonStyle"),
            IsEnabled = enabled
        };
        if (destructive)
        {
            if (Application.Current.Resources.TryGetValue("HisingenCriticalBrush", out var brush)
                && brush is Microsoft.UI.Xaml.Media.Brush critical)
            {
                button.Foreground = critical;
            }
        }

        button.Click += async (_, _) =>
        {
            try
            {
                await action();
            }
            catch (Exception exception)
            {
                StartupLog.Write("plan-charge-location", exception);
            }
        };
        return button;
    }

    private async Task AddChargeLocationAsync()
    {
        var alias = await PromptTextAsync(
            Localized("PlanAddLocationTitle", "Add this place"),
            Localized("PlanSavedLocationName", "Name"),
            string.Empty, 64);
        if (alias is null)
        {
            return;
        }

        SendLocationCommand(CommandCase.CreateChargeLocationAtCar, ("alias", alias));
    }

    private async Task RenameChargeLocationAsync(SavedChargeLocation place)
    {
        var alias = await PromptTextAsync(
            Localized("PlanRenameLocationTitle", "Rename saved place"),
            Localized("PlanSavedLocationName", "Name"),
            redactSensitive ? string.Empty : place.Name ?? string.Empty, 64);
        if (alias is null)
        {
            return;
        }

        SendLocationCommand(CommandCase.UpdateChargeLocationAlias,
            ("id", place.Id), ("alias", alias));
    }

    private async Task SetChargeLocationAmpsAsync(SavedChargeLocation place)
    {
        var amps = await PromptNumberAsync(
            Localized("PlanLocationAmpsTitle", "Current limit"),
            Localized("PlanSavedLocationAmps", "{0} A"), 6, 32, place.AmpLimit);
        if (amps is { } value)
        {
            SendLocationCommand(CommandCase.UpdateChargeLocationAmpLimit,
                ("id", place.Id), ("amps", value.ToString(CultureInfo.InvariantCulture)));
        }
    }

    private async Task SetChargeLocationMinimumAsync(SavedChargeLocation place)
    {
        var percent = await PromptNumberAsync(
            Localized("PlanLocationMinimumTitle", "Minimum charge"),
            Localized("PlanSavedLocationMinimum", "{0}% minimum"), 0, 100, place.MinimumCharge);
        if (percent is { } value)
        {
            SendLocationCommand(CommandCase.UpdateChargeLocationMinimumSoc,
                ("id", place.Id), ("percent", value.ToString(CultureInfo.InvariantCulture)));
        }
    }

    private async Task DeleteChargeLocationAsync(SavedChargeLocation place)
    {
        if (XamlRoot is not { } root)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = Localized("PlanDeleteLocationTitle", "Delete saved place"),
            Content = string.Format(
                CultureInfo.CurrentCulture,
                Localized("PlanDeleteLocationConfirm",
                    "Delete {0} from the car? This cannot be undone."),
                DisplayLocationName(place.Name)),
            PrimaryButtonText = Localized("Delete", "Delete"),
            CloseButtonText = Localized("Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-delete-location", exception);
            return;
        }

        SendLocationCommand(CommandCase.DeleteChargeLocation, ("id", place.Id));
    }

    private void SendLocationCommand(CommandCase command, params (string Key, string Value)[] parameters)
    {
        if (!CommandsWired || !signedIn)
        {
            return;
        }

        var values = parameters
            .Where(pair => pair.Value.Length > 0)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        ChargingCommandRequested?.Invoke(this, new PlanChargingRequest(command, values));
    }

    private async Task<string?> PromptTextAsync(string title, string header, string initial, int maxLength)
    {
        if (XamlRoot is not { } root)
        {
            return null;
        }

        var field = new TextBox { Header = header, Text = initial, MaxLength = maxLength };
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = field,
            PrimaryButtonText = Localized("Save", "Save"),
            CloseButtonText = Localized("Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(initial)
        };
        field.TextChanged += (_, _) =>
            dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(field.Text);
        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary
                ? field.Text.Trim()
                : null;
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-location-text", exception);
            return null;
        }
    }

    private async Task<int?> PromptNumberAsync(
        string title, string header, int minimum, int maximum, int? initial)
    {
        if (XamlRoot is not { } root)
        {
            return null;
        }

        var field = new NumberBox
        {
            Header = header,
            Minimum = minimum,
            Maximum = maximum,
            Value = initial ?? double.NaN,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = field,
            PrimaryButtonText = Localized("Save", "Save"),
            CloseButtonText = Localized("Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary
                || !double.IsFinite(field.Value))
            {
                return null;
            }

            var value = (int)Math.Round(field.Value, MidpointRounding.AwayFromZero);
            return value >= minimum && value <= maximum ? value : null;
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-location-number", exception);
            return null;
        }
    }

    private DateTimeOffset lastChargingRequestAt = DateTimeOffset.MinValue;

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
            PlanPlannerNotice.SpotNotConfigured => Localized(
                "PlanPlannerStatus.SpotNotConfigured",
                "Add an ENTSO-E token and day-ahead zone in Settings to use spot prices in this market."),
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

        if (row.IsEdit)
        {
            Dispatch(PlanCommand.EditSchedule, schedule);
            return;
        }

        _ = ShowDetailsAsync(schedule);
    }

    /// <summary>
    /// A read-only schedule sheet the page owns. Details used to require a command host even
    /// though they never send anything; the host's own dialog remains for schedules it owns.
    /// </summary>
    private async Task ShowDetailsAsync(PlanSchedule schedule)
    {
        if (XamlRoot is not { } root)
        {
            return;
        }

        var rows = new StackPanel { Spacing = 8, MinWidth = 280 };
        void Row(string label, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            var line = new StackPanel { Spacing = 2 };
            line.Children.Add(new TextBlock
            {
                Text = label,
                Style = ResourceStyle("HisLabelTextStyle")
            });
            line.Children.Add(new TextBlock
            {
                Text = value,
                Style = ResourceStyle("HisBodyTextStyle"),
                TextWrapping = TextWrapping.Wrap
            });
            rows.Children.Add(line);
        }

        var start = PlanTimeline.NextStart(schedule, referenceNow);
        Row(Localized("PlanDetailsTime", "Time"),
            start is { } next ? format.FormatTime(next) : ClockText(schedule));
        Row(Localized("PlanDetailsKind", "Kind"), KindText(schedule.Kind));
        Row(Localized("PlanDetailsState", "State"),
            schedule.IsActive ? Localized("PlanScheduleDetail.On", "On")
                : Localized("PlanScheduleDetail.Off", "Off"));
        Row(Localized("PlanDetailsDays", "Days"),
            schedule.Weekdays is { Count: > 0 } days
                ? string.Join(" ", days.OrderBy(day => (int)day)
                    .Select(day => Localized("PlanWeekday." + day, day.ToString())))
                : schedule.Kind == ScheduleKind.GlobalCharging
                    ? Localized("PlanScheduleDetail.Daily", "Daily")
                    : null);
        Row(Localized("PlanDetailsLocation", "Saved place"),
            redactSensitive ? null : schedule.LocationName);
        Row(Localized("PlanDetailsStored", "Stored on"),
            schedule.Kind == ScheduleKind.Departure && schedule.BackendId is null
                ? Localized("PlanDetailsStoredDevice", "This device")
                : Localized("PlanDetailsStoredVehicle", "The vehicle"));

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = Localized("PlanDetailsTitle", "Schedule details"),
            Content = rows,
            CloseButtonText = Localized("Close", "Close")
        };
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception exception)
        {
            StartupLog.Write("plan-schedule-details", exception);
        }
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

/// <summary>
/// The card sections the Plan surface has a renderer for. The list is the contract between the
/// shipped composition and the page: an item is drawn only when it is placed, and the saved order
/// is the order these sections are arranged in.
/// </summary>
public static class PlanCardSections
{
    public static IReadOnlyList<TabItemId> RenderedItems => TabCatalog.PlanRenderedCards;

    public static bool Draws(TabItemId item) => RenderedItems.Contains(TabCatalog.Canonical(item));
}
