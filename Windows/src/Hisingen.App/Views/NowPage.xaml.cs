using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.App.Views.Controls;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Refresh;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;

namespace Hisingen.App.Views;

/// <summary>
/// The extra lines a control card can write beyond its state. Each stays null when the car did
/// not report it, and the card then omits that line.
/// </summary>
/// <param name="SubText">A line under the state, such as "18 min remaining".</param>
/// <param name="Verb">What pressing the card does, such as "Unlock". Null when it offers no action.</param>
/// <param name="IsActive">True while the card is running (climate, charging, air cleaning).</param>
/// <param name="CanEditLimit">True when a limit card offers its pencil.</param>
/// <param name="IsLocked">The reported lock state, independent of whether a command is available.</param>
/// <param name="NumericValue">The reported limit value, for the accessibility range action.</param>
public sealed record NowControlDetail(
    string? SubText = null,
    string? Verb = null,
    bool IsActive = false,
    bool CanEditLimit = false,
    bool? IsLocked = null,
    double? NumericValue = null)
{
    /// <summary>
    /// The projection's own reason no intent was offered (consent, feature, profile support),
    /// already localized by the host. The page shows it verbatim instead of a generic fallback.
    /// </summary>
    public string? BlockReason { get; init; }
}

public sealed record NowChargingMetric(ChargingStat Stat, string Label, string Value);

/// <summary>One point on the live charging curve. A missing power value is not zero.</summary>
public sealed record NowChargingCurvePoint(
    DateTimeOffset At, double BatteryPercentage, double? PowerKilowatts = null);

/// <summary>One completed or active session under the charging card's history.</summary>
public sealed record NowChargingSessionRow(
    DateTimeOffset StartedAt,
    string EnergyText,
    string? CostText,
    string DurationText);

public sealed record NowChargingDetail(
    string? Status,
    double? BatteryPercentage,
    string? BatteryText,
    int? TargetPercentage,
    string? TargetText,
    IReadOnlyList<NowChargingMetric> Metrics,
    string? LastSessionText,
    string? ScheduleVerdict = null,
    string? TimeToFullText = null,
    string? EnergyBreakdownText = null,
    string? BottleneckText = null,
    string? CostToTargetText = null,
    string? TargetSourceText = null,
    IReadOnlyList<NowChargingCurvePoint>? Curve = null,
    IReadOnlyList<NowChargingSessionRow>? History = null)
{
    /// <summary>When the curved session started, so a last-known curve can say which session it was.</summary>
    public DateTimeOffset? CurveSessionStartedAt { get; init; }
}

/// <summary>One clickable exception row and the Car or Plan surface that explains it.</summary>
public sealed record NowDetailRow(
    string Text,
    string? AnchorId = null,
    bool IsWarning = false,
    ViewSurface Destination = ViewSurface.Car);

/// <summary>One panel on the opening schematic and its chip grid.</summary>
public sealed record NowOpeningReading(
    string Key, string Label, DomainOpeningState State, bool IsOpen);

public sealed record NowOpeningsDetail(
    IReadOnlyList<NowOpeningReading> Readings,
    bool? Locked,
    bool? TailgateLocked)
{
    /// <summary>
    /// The selected car's reported model name, when the producer knows it. The openings
    /// schematic chooses its silhouette spec from it exactly as macOS
    /// <c>VehicleOutlineSpec.spec(for:)</c> does (Polestar 3/4 own specs, everything else
    /// the Polestar 2 fallback); null or unrecognised stays on that fallback.
    /// </summary>
    public string? ModelName { get; init; }

    /// <summary>Panels the car reported with a known state, out of every panel the card carries.</summary>
    public int ReportedCount => Readings.Count(reading => reading.State != DomainOpeningState.Unknown);

    /// <summary>Every panel in the detail, reported or not. "All closed" needs all of them closed.</summary>
    public int TotalCount => Readings.Count;
}

/// <summary>
/// Which per-model silhouette spec an openings schematic draws. Mirrors macOS
/// <c>VehicleOutlineSpec.spec(for:)</c>: Polestar 3 and Polestar 4 have their own specs and
/// everything else — Polestar 1, 2, 5, 6, every Volvo, and an unrecognised or absent model —
/// keeps the Polestar 2 outline that shipped first.
/// </summary>
internal enum OpeningsSchematicSpec
{
    Polestar2,
    Polestar3,
    Polestar4
}

/// <summary>
/// The Windows side of macOS <c>VehicleOutlineSpec</c> for the openings schematics: which
/// model's outline a reported model name selects, the asset geometry each spec carries, and
/// how that geometry contain-fits the fixed 260x92 canvas. The numbers are the macOS specs'
/// own (asset natural sizes, content-box heights, wheel centres and radius fractions);
/// <c>PolestarOutlines.AssetFor</c> is the existing Windows model-name rule, extended with
/// the <c>ps3</c>/<c>ps4</c> and spelled-out forms macOS's <c>VehicleModelFamily</c> name
/// heuristics also recognise. A Volvo name never falls through to a Polestar spec, matching
/// macOS.
/// </summary>
internal static class OpeningsSchematicSpecs
{
    /// <summary>The Polestar 2 asset's ink height every other silhouette is matched against.</summary>
    internal const double ReferenceContentHeight = 0.6738;

    public static OpeningsSchematicSpec ForModel(string? modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName))
        {
            return OpeningsSchematicSpec.Polestar2;
        }

        if (PolestarOutlines.AssetFor(modelName) is { } asset)
        {
            if (asset == "Polestar3silhouette.svg")
            {
                return OpeningsSchematicSpec.Polestar3;
            }

            if (asset == "Polestar4silhouette.svg")
            {
                return OpeningsSchematicSpec.Polestar4;
            }

            return OpeningsSchematicSpec.Polestar2;
        }

        var normalized = modelName.ToLowerInvariant().Replace('-', ' ').Replace('_', ' ');
        if (normalized.Contains("volvo", StringComparison.Ordinal))
        {
            return OpeningsSchematicSpec.Polestar2;
        }

        var compact = normalized.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (compact.Contains("ps3", StringComparison.Ordinal)
            || (compact.Contains("polestar", StringComparison.Ordinal)
                && normalized.Contains("three", StringComparison.Ordinal)))
        {
            return OpeningsSchematicSpec.Polestar3;
        }

        if (compact.Contains("ps4", StringComparison.Ordinal)
            || (compact.Contains("polestar", StringComparison.Ordinal)
                && normalized.Contains("four", StringComparison.Ordinal)))
        {
            return OpeningsSchematicSpec.Polestar4;
        }

        return OpeningsSchematicSpec.Polestar2;
    }

    /// <summary>
    /// One spec's asset geometry: its SVG viewBox size, the height of the slice of the asset
    /// the vehicle's ink occupies (which drives <c>contentScale</c>), and the canonical model
    /// name <c>CarArtwork</c> resolves to that spec's own SVG file. Unknown models never reach
    /// here: <see cref="ForModel"/> already mapped them to the Polestar 2 spec, whose asset
    /// macOS draws for every other model.
    /// </summary>
    internal static (double NaturalWidth, double NaturalHeight, double ContentHeight, string ArtworkModelName)
        Geometry(OpeningsSchematicSpec spec) => spec switch
        {
            OpeningsSchematicSpec.Polestar3 => (2172, 724, 0.9266, "Polestar 3"),
            OpeningsSchematicSpec.Polestar4 => (2103, 748, 0.8250, "Polestar 4"),
            _ => (1645, 769, 0.6738, "Polestar 2")
        };

    /// <summary>
    /// Where the spec's fitted image sits in the 260x92 canvas, mirroring macOS
    /// <c>OutlineGeometry</c>: the asset contain-fits the canvas by its aspect ratio, then
    /// shrinks by <c>contentScale</c> (never above 1) so every model's ink lands at the same
    /// on-screen height as the Polestar 2's, centred on both axes.
    /// </summary>
    internal static (double ImageWidth, double ImageHeight, double OriginX, double OriginY)
        Fit(OpeningsSchematicSpec spec)
    {
        var (naturalWidth, naturalHeight, contentHeight, _) = Geometry(spec);
        var aspectRatio = naturalWidth / naturalHeight;
        double fittedWidth;
        double fittedHeight;
        if (260d / 92d > aspectRatio)
        {
            fittedHeight = 92;
            fittedWidth = 92 * aspectRatio;
        }
        else
        {
            fittedWidth = 260;
            fittedHeight = 260 / aspectRatio;
        }

        var contentScale = contentHeight > 0
            ? Math.Min(1, ReferenceContentHeight / contentHeight)
            : 1;
        var imageWidth = fittedWidth * contentScale;
        var imageHeight = fittedHeight * contentScale;
        return (imageWidth, imageHeight, (260d - imageWidth) / 2, (92d - imageHeight) / 2);
    }
}

/// <summary>One tyre corner: a measured pressure, an iTPMS warning, or both.</summary>
public sealed record NowTyreReading(
    string Key,
    string Label,
    double? PressureKpa,
    double? ReferenceKpa,
    NowTyreWarning? Warning,
    string? WarningText)
{
    public string? PressureText { get; init; }
    public string? ReferenceText { get; init; }
    public bool NeedsAttention => Warning is
        NowTyreWarning.Low or NowTyreWarning.VeryLow or NowTyreWarning.High or NowTyreWarning.SensorFault;
}

/// <summary>The four corners plus the summary and temperature note the tyre card writes.</summary>
public sealed record NowTyresDetail(
    IReadOnlyList<NowTyreReading> Readings,
    string? Summary,
    string? TemperatureNote,
    bool WarningLevelOnly);

/// <summary>Location fields the card may draw. Withheld means screenshot privacy hid them.</summary>
public sealed record NowLocationDetail(
    double Latitude,
    double Longitude,
    string? Address,
    double? AltitudeMeters,
    double? AccuracyMeters,
    double? HeadingDegrees,
    double? SpeedKmh,
    bool? ParkingBrake,
    string? Gear,
    DateTimeOffset? ReportedAt,
    bool Withheld)
{
    /// <summary>Why no address is drawn (lookup off, unavailable, or still finding), when none is.</summary>
    public string? AddressUnavailableText { get; init; }
    public string? SpeedText { get; init; }
    public string? HeadingText { get; init; }
    public string? AltitudeText { get; init; }
    public string? AccuracyText { get; init; }
    public string? ReportedText { get; init; }
}

/// <summary>
/// One vehicle state supplied by the host at a single instant. Text arrives already formatted by
/// the domain display policy. A field left null is missing, not zero: it draws as "Unavailable".
/// </summary>
public sealed record NowVehicleSnapshot(
    NowPlacementContext Placement,
    IReadOnlySet<NowFeatureFlag>? EnabledFeatures = null,
    IReadOnlyList<NowQuickControl>? ChosenControls = null,
    IReadOnlySet<NowCapability>? Capabilities = null,
    bool SupportsTrunkControl = false,
    DomainChargingState ChargingState = DomainChargingState.Unknown,
    string? ChargingStateText = null,
    double? BatteryPercentage = null,
    int? ChargeTargetPercentage = null,
    string? BatteryText = null,
    string? RangeText = null,
    string? ReadinessText = null,
    string? RangeForecastText = null,
    string? DepartureAdviceText = null,
    string? WeatherTemperatureText = null,
    string? WeatherConditionText = null,
    string? WeatherObservedText = null,
    string? AttentionText = null,
    string? ModelName = null,
    string? ModelTitle = null,
    string? FreshnessText = null,
    string? ErrorText = null,
    IReadOnlyDictionary<NowQuickControl, string>? ControlStates = null,
    bool IsLoading = false,
    bool IsSignedIn = false,
    bool IsCached = false,
    bool IsOffline = false,
    bool IsStale = false,
    bool CommandsBusy = false,
    bool ReducedMotion = false,
    IReadOnlyDictionary<NowQuickControl, NowControlDetail>? ControlDetails = null,
    string? VehicleIdentityText = null,
    ChargingPlannerViewModel? Planner = null,
    HomeChargerViewModel? HomeCharger = null,
    CommandReceiptViewModel? Receipt = null,
    IReadOnlyList<CommandReceiptViewModel>? Receipts = null,
    bool PrivacyRedaction = false,
    Uri? VehicleImage = null,
    IReadOnlyDictionary<NowCardKind, NowDetailCard>? DetailCards = null,
    IReadOnlyList<CompactCar>? Cars = null,
    string? SelectedCarId = null,
    IReadOnlyDictionary<NowQuickControl, string>? ControlFeedback = null,
    IReadOnlySet<NowQuickControl>? SendingControls = null,
    IReadOnlySet<NowQuickControl>? AwaitingControls = null,
    IReadOnlyDictionary<NowQuickControl, NowCommandRequest>? CommandIntents = null,
    IReadOnlyList<TabItemId>? Layout = null,
    IReadOnlySet<TabItemId>? SummaryCards = null,
    string? DepartureText = null,
    string? LatestChargingSessionText = null,
    string? CommandDiscoveryError = null,
    NowVehiclePresentation? Presentation = null);

public sealed record NowDetailCard(string Heading, IReadOnlyList<string> Lines, ViewSurface? Destination = null,
    Uri? Link = null, bool HasReading = true, NowChargingDetail? Charging = null,
    IReadOnlyList<NowDetailRow>? Rows = null, NowOpeningsDetail? Openings = null,
    NowTyresDetail? Tyres = null, NowLocationDetail? Location = null);

/// <summary>
/// The Appearance choices that move the title and badges. Text is already formatted by the
/// domain presentation policy; the page only decides where each supplied value belongs.
/// </summary>
public sealed record NowVehiclePresentation(
    string Title,
    string? ModelBadge = null,
    string? RegistrationBadge = null,
    string ModelBadgePosition = "inline-header",
    string RegistrationBadgePosition = "below-greeting",
    string ReadingsPosition = "below",
    string FirstReading = "battery")
{
    /// <summary>Already formatted greeting line ("Hi, {first name}"), or null when it must not
    /// draw (feature off, redacted, or no name reported). PII: the page re-checks redaction
    /// before drawing it.</summary>
    public string? Greeting { get; init; }
}

/// <summary>A tile's intent for the shell to dispatch. The view never sends a command itself.</summary>
public sealed record NowCommandRequest(
    NowQuickControl Control,
    CommandCase Command,
    IReadOnlyDictionary<string, string> Parameters,
    bool RequiresValue,
    string? VehicleId = null,
    IntegerRange? NumericRange = null,
    bool RequiresConfirmation = false)
{
    /// <summary>The reader's limit step at projection time; the UIA range action steps by the same amount.</summary>
    public LimitStep? Step { get; init; }
}

/// <summary>The home-charger actions a mounted card can ask the shell to perform.</summary>
public enum NowHomeChargerAction
{
    SignIn, ChargeNow, Pause, Resume, EditPlan, OpenPlan
}

/// <summary>The receipt actions a mounted card can ask the shell to perform.</summary>
public enum NowReceiptAction
{
    Verify, Dismiss, Retry, Authorize, Undo, DismissFeedback
}

/// <summary>One receipt action together with the receipt it was raised for.</summary>
public readonly record struct NowReceiptActionRequest(NowReceiptAction Action, string? ReceiptId);

/// <summary>
/// Now surface. The figures, the charge line and every control go through the shared placement
/// gate, so a reading the car did not report stays "Unavailable" instead of becoming a zero or a
/// stale value. The page never sends a command: it raises requests for the shell to handle.
/// </summary>
public sealed partial class NowPage : Page
{
    private static readonly IReadOnlySet<NowFeatureFlag> AllFeatures = new HashSet<NowFeatureFlag>
    {
        NowFeatureFlag.VehicleImage,
        NowFeatureFlag.ChargingDetails,
        NowFeatureFlag.VehicleHealth,
        NowFeatureFlag.ExteriorStatus,
        NowFeatureFlag.TyreAndWarnings,
        NowFeatureFlag.VehicleWeather,
        NowFeatureFlag.VehicleLocation,
        NowFeatureFlag.ChargingSchedule,
        NowFeatureFlag.SmartChargingPlanner,
        NowFeatureFlag.RemoteClimate,
        NowFeatureFlag.RemotePreCleaning,
        NowFeatureFlag.RemoteCharging,
        NowFeatureFlag.RemoteLocks,
        NowFeatureFlag.RemoteWindows,
        NowFeatureFlag.RemoteHonkFlash
    };

    private static readonly IReadOnlySet<NowCapability> NoCapabilities = new HashSet<NowCapability>();
    private static readonly NowPlacementContext NoPlacement = new(null, default(NowCardTelemetry), false);

    private readonly Dictionary<NowQuickControl, NowControlCard> controlCards = new();

    private NowVehicleSnapshot? snapshot;
    private NowVehiclePresentation? presentation;
    private string firstReading = "battery";
    private bool reducedMotion;
    private bool redactSensitive;
    private Storyboard? refreshCue;
    private long lastRefreshCueTick;
    private string? lastGarageKey;
    private string? lastAttentionKey;
    private string? lastWeatherSignature;
    private string? lastStageBadgeKey;
    private NowChargingCard? lastChargingCardView;
    private string? lastChargingCardKey;
    private readonly TextBlock? emptyMessage;
    private readonly string emptyDefaultText = string.Empty;

    public NowPage()
    {
        InitializeComponent();
        emptyMessage = EmptyPanel.Children.OfType<TextBlock>().FirstOrDefault();
        emptyDefaultText = emptyMessage?.Text ?? string.Empty;
        WireControls();
        WireMountedCards();
        Render();
        Unloaded += (_, _) => refreshCue?.Stop();
    }

    public event EventHandler<ViewSurface>? NavigateRequested;

    public event EventHandler<string>? SettingsRequested;

    /// <summary>The shell owns command authority; tapping a card only asks it to act.</summary>

    /// <summary>
    /// Preferred command entry point for the shell. Carries the command case, any parameters the
    /// car actually reported and whether a value still has to be chosen. When nobody subscribes,
    /// </summary>
    public event EventHandler<NowCommandRequest>? CommandRequested;
    public event EventHandler<string>? CarSelected;

    /// <summary>The pencil on a limit card asks the shell to open the number field.</summary>
    public event EventHandler<NowQuickControl>? LimitEditRequested;

    /// <summary>The mounted planner card's Open in Plan row asks for navigation.</summary>
    public event EventHandler? PlannerOpenPlanRequested;

    /// <summary>An action on the mounted home-charger card, for the host to authorize.</summary>
    public event EventHandler<NowHomeChargerAction>? HomeChargerActionRequested;

    /// <summary>An action on a mounted receipt card, for the host to authorize.</summary>
    public event EventHandler<NowReceiptActionRequest>? ReceiptActionRequested;

    public ViewNavigation Navigation { get; private set; } = ViewNavigation.Initial;

    public NowVehicleSnapshot? Snapshot => snapshot;

    /// <summary>Stops ambient action-card motion while the expanded window is hidden.</summary>
    public void SetAmbientMotionAllowed(bool allowed)
    {
        foreach (var card in controlCards.Values)
        {
            card.SetAmbientMotionAllowed(allowed);
        }
    }

    /// <summary>Updates the sending cue without replaying the page refresh transition.</summary>
    public void SetControlSending(NowQuickControl control, bool sending)
    {
        if (snapshot is null || !controlCards.TryGetValue(control, out var card))
        {
            return;
        }

        var values = snapshot.SendingControls?.ToHashSet() ?? new HashSet<NowQuickControl>();
        if (sending)
        {
            values.Add(control);
        }
        else
        {
            values.Remove(control);
        }

        snapshot = snapshot with { SendingControls = values.Count == 0 ? null : values };
        card.SetSending(sending);
    }

    /// <summary>The single host entry point. A null snapshot is the no-car state, not zero readings.</summary>
    public void ApplySnapshot(NowVehicleSnapshot? value)
    {
        snapshot = value;
        reducedMotion = value?.ReducedMotion ?? false;
        var redactionChanged = redactSensitive != (value?.PrivacyRedaction ?? false);
        redactSensitive = value?.PrivacyRedaction ?? false;
        if (redactionChanged)
        {
            renderedDetails.Remove(TabItemId.VehicleLocation);
        }

        Render();
        PlayRefreshCue();
    }

    /// <summary>Shows the refresh error in the empty state, or restores the default line when there is none.</summary>
    private void SetEmptyMessage(string error)
    {
        if (emptyMessage is not null)
        {
            emptyMessage.Text = error.Length > 0 ? error : emptyDefaultText;
        }
    }

    private void WireControls()
    {
        Register(NowQuickControl.Locks, LocksCard, "NowIconLocks");
        Register(NowQuickControl.Climate, ClimateCard, "NowIconClimate");
        Register(NowQuickControl.Charging, ChargingCard, "NowIconCharging");
        Register(NowQuickControl.ChargeLimit, ChargeLimitCard, "NowIconChargeLimit");
        Register(NowQuickControl.CurrentLimit, CurrentLimitCard, "NowIconCurrentLimit");
        Register(NowQuickControl.AirCleaning, AirCleaningCard, "NowIconAirCleaning");
        Register(NowQuickControl.Windows, WindowsCard, "NowIconWindows");
        Register(NowQuickControl.Locate, LocateCard, "NowIconHonkFlash");
        Register(NowQuickControl.Tailgate, TailgateCard, "NowIconTailgate");

        AutomationProperties.SetName(
            ControlsGrid, Text("NowControlsHeading.AutomationProperties.Name", "Controls"));

        AutomationProperties.SetName(WeatherButton, Text("NowWeatherButtonLabel.Text", "Weather"));
        AutomationProperties.SetHelpText(WeatherButton, Text("NowWeatherHeading.Text", "Ambient conditions"));
        AutomationProperties.SetName(PlanRow, Text("NowDepartureLabel.Text", "Departure"));
        AutomationProperties.SetHelpText(PlanRow, Text("OpenInPlanButton.AutomationProperties.HelpText", "Open the Plan page"));
        AutomationProperties.SetName(LogRow, Text("NowLatestSessionLabel.Text", "Latest Charging Session"));
        AutomationProperties.SetHelpText(LogRow, Text("NowOpenLogLabel.Text", "Open Log"));
        AutomationProperties.SetName(BatteryRow, Text("NowBatteryDiagnosticsLabel.Text", "Battery Diagnostics"));
        AutomationProperties.SetHelpText(BatteryRow, Text("NowBatteryDiagnosticsDetail.Text", "Health and cell readings"));
        AutomationProperties.SetName(SettingsRow, Text("NowOpenSettingsLabel.Text", "Open Settings"));
        AutomationProperties.SetHelpText(SettingsRow, Text("NowOpenSettingsLabel.Text", "Open Settings"));
        AutomationProperties.SetName(EmptySettingsRow, Text("NowOpenSettingsLabel.Text", "Open Settings"));
        AutomationProperties.SetHelpText(EmptySettingsRow, Text("Account", "Add a car in Account settings"));
    }

    private void Register(NowQuickControl control, NowControlCard card, string iconKey)
    {
        controlCards[control] = card;
        card.Tag = control;
        card.SetShown(false);
        card.Configure(iconKey);
        card.AdjustRequested += (_, value) => AdjustControl(control, value);
    }

    /// <summary>
    /// Subscribes to the three reusable cards. Every action is forwarded as an event; no card is
    /// given a provider, a command authority or a sign-in flow of its own.
    /// </summary>
    private void WireMountedCards()
    {
        PlannerCard.OpenPlanRequested += (_, _) => PlannerOpenPlanRequested?.Invoke(this, EventArgs.Empty);

        HomeChargerCardView.SignInRequested += (_, _) =>
            HomeChargerActionRequested?.Invoke(this, NowHomeChargerAction.SignIn);
        HomeChargerCardView.ChargeNowRequested += (_, _) =>
            HomeChargerActionRequested?.Invoke(this, NowHomeChargerAction.ChargeNow);
        HomeChargerCardView.PauseRequested += (_, _) =>
            HomeChargerActionRequested?.Invoke(this, NowHomeChargerAction.Pause);
        HomeChargerCardView.ResumeRequested += (_, _) =>
            HomeChargerActionRequested?.Invoke(this, NowHomeChargerAction.Resume);
        HomeChargerCardView.EditPlanRequested += (_, _) =>
            HomeChargerActionRequested?.Invoke(this, NowHomeChargerAction.EditPlan);
        HomeChargerCardView.OpenPlanRequested += (_, _) =>
            HomeChargerActionRequested?.Invoke(this, NowHomeChargerAction.OpenPlan);

        WireReceiptCard(ReceiptCard);
    }

    private void WireReceiptCard(CommandReceiptCard card)
    {
        card.VerifyRequested += (_, _) => RaiseReceipt(card, NowReceiptAction.Verify);
        card.DismissRequested += (_, _) => RaiseReceipt(card, NowReceiptAction.Dismiss);
        card.RetryRequested += (_, _) => RaiseReceipt(card, NowReceiptAction.Retry);
        card.AuthorizeRequested += (_, _) => RaiseReceipt(card, NowReceiptAction.Authorize);
        card.UndoRequested += (_, _) => RaiseReceipt(card, NowReceiptAction.Undo);
        card.DismissFeedbackRequested += (_, _) => RaiseReceipt(card, NowReceiptAction.DismissFeedback);
    }

    /// <summary>True when the already-mounted extra receipt cards carry the incoming receipts, in order.</summary>
    internal static bool ReceiptIdsMatch(IEnumerable<string?> existingIds, IEnumerable<string?> incomingIds)
    {
        var existing = existingIds.ToArray();
        var incoming = incomingIds.ToArray();
        return existing.Length == incoming.Length
            && existing.Zip(incoming).All(pair => string.Equals(pair.First, pair.Second, StringComparison.Ordinal));
    }

    private void RaiseReceipt(CommandReceiptCard card, NowReceiptAction action) =>
        ReceiptActionRequested?.Invoke(this, new NowReceiptActionRequest(
            action, card.ViewModel?.ReceiptId));

    /// <summary>Feeds the mounted planner card from the host projection. Null hides the card.</summary>
    public void ApplyPlanner(ChargingPlannerViewModel? applied)
    {
        PlannerCard.ViewModel = applied ?? new ChargingPlannerViewModel();
        PlannerCard.ReducedMotion = reducedMotion;
        var features = snapshot?.EnabledFeatures;
        var hasElectricRange = snapshot?.Placement.Vehicle?.HasElectricRange == true;
        var allowed = features?.Contains(NowFeatureFlag.SmartChargingPlanner) == true
            || (hasElectricRange && features?.Contains(NowFeatureFlag.ChargingDetails) == true);
        PlannerCard.Visibility = Visible(applied is not null && allowed);
    }

    /// <summary>Feeds the mounted home-charger card. Null hides the card; values come from the host.</summary>
    public void ApplyHomeCharger(HomeChargerViewModel? applied)
    {
        HomeChargerCardView.IsSummary = snapshot?.SummaryCards?.Contains(TabItemId.VehicleHomeCharger) == true;
        HomeChargerCardView.ViewModel = applied ?? new HomeChargerViewModel();
        HomeChargerCardView.ReducedMotion = reducedMotion;
        HomeChargerCardView.Visibility = Visible(applied is not null);
    }

    /// <summary>
    /// Feeds the mounted receipt cards. The first receipt uses the fixed card; further receipts
    /// get their own cards in order. No receipt hides the group; nothing is inferred.
    /// </summary>
    public void ApplyReceipts(IReadOnlyList<CommandReceiptViewModel>? applied)
    {
        var receipts = applied ?? Array.Empty<CommandReceiptViewModel>();
        ReceiptCard.ViewModel = receipts.Count > 0 ? receipts[0] : new CommandReceiptViewModel();
        ReceiptCard.ReducedMotion = reducedMotion;
        ReceiptCard.Visibility = Visible(receipts.Count > 0);
        // Reuse the extra receipt card elements across snapshots (agent 77): re-creating
        // them per projection churned the tree and re-wired events for the same receipts.
        var extras = receipts.Skip(1).ToArray();
        var existingExtras = ExtraReceiptCards.Children.OfType<CommandReceiptCard>().ToArray();
        if (ReceiptIdsMatch(existingExtras.Select(card => card.ViewModel?.ReceiptId),
                extras.Select(receipt => receipt.ReceiptId)))
        {
            for (var index = 0; index < extras.Length; index++)
            {
                existingExtras[index].ViewModel = extras[index];
                existingExtras[index].ReducedMotion = reducedMotion;
            }
        }
        else
        {
            ExtraReceiptCards.Children.Clear();
            foreach (var receipt in extras)
            {
                var card = new CommandReceiptCard
                {
                    ViewModel = receipt,
                    ReducedMotion = reducedMotion
                };
                WireReceiptCard(card);
                ExtraReceiptCards.Children.Add(card);
            }
        }

        var show = receipts.Count > 0;
        ReceiptGroup.Visibility = Visible(show);
        ExtraReceiptCards.Visibility = Visible(receipts.Count > 1);
    }

    /// <summary>
    /// Applies the stored privacy choice. Only vehicle-identity text is masked; a missing identity
    /// stays hidden, and no coordinate or plate is invented to fill the row.
    /// </summary>
    public void ApplyPrivacyRedaction(bool enabled)
    {
        redactSensitive = enabled;
        renderedDetails.Remove(TabItemId.VehicleLocation);
        RenderIdentity();
        RenderGreeting();
        if (snapshot is { } current)
        {
            RenderDetailCards(current, current.EnabledFeatures ?? AllFeatures);
            RenderGarage(current);
        }
    }

    /// <summary>Redraws every field from the current snapshot. No figure survives a stale gate.</summary>
    private void Render()
    {
        var current = snapshot;
        var placement = current?.Placement ?? NoPlacement;
        var features = current?.EnabledFeatures ?? AllFeatures;
        var hasVehicle = placement.Vehicle is { HasSelectedVehicle: true };
        var loading = current?.IsLoading == true;
        var stale = current is { IsCached: true } or { IsOffline: true } or { IsStale: true };
        var error = current?.ErrorText?.Trim() ?? string.Empty;

        LoadingRow.Visibility = Visible(loading);
        EmptyPanel.Visibility = Visible(!loading && !hasVehicle);
        VehiclePanel.Visibility = Visible(hasVehicle);

        if (!hasVehicle)
        {
            // The vehicle panel holds the error notice, so with no selected car the refresh error
            // goes into the empty state's message rather than being hidden with the panel.
            SetEmptyMessage(error);
        }

        if (current is null || !hasVehicle)
        {
            ApplyPlanner(null);
            ApplyHomeCharger(null);
            ApplyReceipts(null);
            return;
        }

        var hero = Placed(current, TabItemId.VehicleHero);
        RenderVehicleImage(hero && features.Contains(NowFeatureFlag.VehicleImage),
            current.VehicleImage, current.ModelName);
        var battery = current.BatteryText is { } batteryText
            ? SurfaceReadouts.Ready(batteryText) : SurfaceReadouts.Unavailable("not-reported");
        var range = current.RangeText is { } rangeText
            ? SurfaceReadouts.Ready(rangeText) : SurfaceReadouts.Unavailable("not-reported");
        HeroFigures.Visibility = Visible(hero && FunctionalUxPresentation.ShowsEnergyHero(
            current.Placement.Vehicle, battery.HasValue, range.HasValue));
        HeroIdentity.Visibility = Visible(hero);

        ApplyHeroPresentation(current.Presentation);
        var titleText = current.Presentation?.Title?.Trim();
        ModelTitle.Text = titleText is { Length: > 0 }
            ? titleText
            : current.ModelTitle?.Trim() is { Length: > 0 } fallbackTitle
                ? fallbackTitle
                : current.ModelName?.Trim() ?? string.Empty;
        ModelTitle.Visibility = Visible(ModelTitle.Text.Length > 0);
        RenderIdentity();
        RenderGreeting();

        FreshnessLine.Text = ComposeFreshness(current);
        FreshnessLine.Visibility = Visible(FreshnessLine.Text.Length > 0);

        // "Reported" is the normal state and draws nothing; only a reason the reader must see is written.
        var reason = NowStatusPresentation.ComputeReason(current, placement, features);
        StatusLine.Text = ShowsStatusLine(reason) ? StatusText(reason) : string.Empty;
        StatusLine.Visibility = Visible(StatusLine.Text.Length > 0);

        ErrorText.Text = current.ErrorText?.Trim() ?? string.Empty;
        ErrorNotice.Visibility = Visible(ErrorText.Text.Length > 0);

        var attention = SurfaceReadouts.FromNowCard(
            NowCardKind.Attention, placement, features, current.AttentionText);
        // The departure row names the next departure; with none reported it keeps the plain label.
        DepartureTitle.Text = current.DepartureText?.Trim() is { Length: > 0 } departure
            ? departure
            : Text("NowDepartureLabel.Text", "Departure");
        LatestSessionLine.Text = current.LatestChargingSessionText?.Trim() is { Length: > 0 } session
            ? session
            : Unavailable();
        RenderAttention(current, attention);

        var batteryAllowed = current.Placement.Vehicle?.HasElectricRange == true || battery.HasValue;
        BatteryFigurePanel.Visibility = Visible(batteryAllowed);
        ApplyFigureColumns();
        ApplyFigure(
            BatteryFigure, BatteryStateText, battery,
            Text("NowBatteryLabel.Text", "Battery"), current.IsLoading);
        ApplyFigure(
            RangeFigure, RangeStateText, range,
            Text("NowRangeLabel.Text", "Estimated Range"), current.IsLoading);

        RenderChargeRule(current, battery, stale);

        // The readiness line is the departure row's second line; an unreported check reads "Unavailable".
        var readiness = SurfaceReadouts.FromNowCard(
            NowCardKind.Readiness, placement, features, current.ReadinessText);
        ReadinessLine.Text = readiness.HasValue ? readiness.Value! : Unavailable();
        ReadinessLine.Visibility = Visibility.Visible;
        var outlook = string.Join(" · ", new[]
        {
            current.RangeForecastText?.Trim(),
            current.DepartureAdviceText?.Trim()
        }.Where(part => !string.IsNullOrWhiteSpace(part)));
        OutlookLine.Text = outlook;
        OutlookLine.Visibility = Visible(outlook.Length > 0);

        var weather = SurfaceReadouts.FromNowCard(
            NowCardKind.Weather, placement, features, current.WeatherTemperatureText);
        var weatherAvailability = NowCardKind.Weather.PlacementAvailability(features, current.Placement);
        WeatherButton.Visibility = Visible(current.SelectedCarId is not null
            && Placed(current, TabItemId.VehicleWeather)
            && weatherAvailability is NowCardAvailability.Drawable or NowCardAvailability.NotReported);
        WeatherBlock.Visibility = WeatherButton.Visibility;
        WeatherTemperature.Text = FigureText(weather);
        RenderWeatherReadout(current, weather.HasValue);
        AutomationProperties.SetName(
            WeatherButton, Text("NowWeatherButtonLabel.Text", "Weather") + ", " + WeatherTemperature.Text);

        RenderControls(current, features);
        RenderDetailCards(current, features);
        RenderGarage(current);
        TopRow.Visibility = Visible(GarageScroll.Visibility == Visibility.Visible);

        // The projection owns the reusable cards' values; the page only mounts them.
        ApplyPlanner(Placed(current, TabItemId.ControlsChargingPlanner) ? current.Planner : null);
        ApplyHomeCharger(Placed(current, TabItemId.VehicleHomeCharger) ? current.HomeCharger : null);
        ApplyReceipts(Placed(current, TabItemId.VehicleReceipts)
            ? current.Receipts ?? (current.Receipt is { } one ? new[] { one } : null)
            : null);
    }

    private static Style? NowStyle(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Style : null;

    /// <summary>
    /// One attention row per proved finding. Each row opens the Car section that explains it; an
    /// unrecognised line still lands on the Car page instead of disappearing.
    /// </summary>
    private void RenderAttention(NowVehicleSnapshot current, SurfaceReadout attention)
    {
        var show = attention.HasValue && Placed(current, TabItemId.VehicleAttention);
        AttentionNotice.Visibility = Visible(show);
        if (!show)
        {
            AttentionRows.Children.Clear();
            lastAttentionKey = null;
            return;
        }

        var exceptionAlarm = current.DetailCards?.GetValueOrDefault(NowCardKind.Exceptions)?.Rows
            ?.Any(row => row.AnchorId == "openings"
                && row.Text.Contains(NowAttentionPresentation.Label(NowAttentionKind.Alarm), StringComparison.OrdinalIgnoreCase)) == true;
        // Skip rebuilding identical rows on every projection (agent 77): the mounted
        // buttons already carry exactly this text and alarm dedupe.
        var attentionKey = (current.AttentionText ?? string.Empty) + "\u001f" + exceptionAlarm;
        if (attentionKey == lastAttentionKey && AttentionRows.Children.Count > 0)
        {
            return;
        }

        AttentionRows.Children.Clear();
        var openLabel = Text("NowAttentionOpenCarLabel.Text", "Open in Car");
        foreach (var row in NowAttentionPresentation.Decode(current.AttentionText))
        {
            if (exceptionAlarm
                && row.Text.Contains(NowAttentionPresentation.Label(NowAttentionKind.Alarm), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var content = new Grid { ColumnSpacing = 8 };
            content.ColumnDefinitions.Add(new ColumnDefinition());
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.Children.Add(new TextBlock
            {
                Text = row.Text,
                Style = NowStyle("HisBodyTextStyle"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            });
            var arrow = new FontIcon
            {
                Glyph = "\uE76C",
                FontSize = 14,
                MirroredWhenRightToLeft = true,
                Foreground = BrushFor("HisingenMutedBrush", Colors.Gray),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(arrow, 1);
            content.Children.Add(arrow);

            var button = new Button
            {
                Style = NowStyle("HisTextButtonStyle"),
                MinHeight = 32,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = content
            };
            AutomationProperties.SetName(button, row.Text + ", " + openLabel);
            AutomationProperties.SetHelpText(button, openLabel);
            var anchor = row.AnchorId;
            button.Click += (_, _) => RequestCarAnchor(anchor);
            AttentionRows.Children.Add(button);
        }

        if (AttentionRows.Children.Count == 0)
        {
            AttentionNotice.Visibility = Visibility.Collapsed;
            lastAttentionKey = null;
        }
        else
        {
            lastAttentionKey = attentionKey;
        }
    }

    private void RequestCarAnchor(string? anchorId)
    {
        Navigation = Navigation.SelectTab(ViewSurface.Car, anchorId);
        NavigateRequested?.Invoke(this, ViewSurface.Car);
        if (anchorId is { Length: > 0 } anchor && Application.Current is App app)
        {
            app.OpenCarSection(anchor);
        }
    }

    private void RenderDetailCards(NowVehicleSnapshot current, IReadOnlySet<NowFeatureFlag> features)
    {
        // The car chips lead the page. Readiness and weather are composition cards too, so they
        // mount below in the reader's saved order rather than in fixed rows.
        var mounted = new Dictionary<TabItemId, UIElement>
        {
            [TabItemId.VehicleHero] = HeroBlock,
            [TabItemId.VehicleReadiness] = PlanRow,
            [TabItemId.VehicleWeather] = WeatherBlock,
            [TabItemId.VehicleAttention] = AttentionNotice,
            [TabItemId.VehicleHomeCharger] = HomeChargerCardView,
            [TabItemId.VehicleReceipts] = ReceiptGroup,
            [TabItemId.ControlsChargingPlanner] = PlannerCard
        };
        var activeDetails = new HashSet<TabItemId>();
        foreach (var (kind, card) in current.DetailCards ?? new Dictionary<NowCardKind, NowDetailCard>())
        {
            var item = CardItem(kind);
            var availability = kind.PlacementAvailability(features, current.Placement);
            if (!Placed(current, item) || availability is not (NowCardAvailability.Drawable or NowCardAvailability.NotReported))
            {
                continue;
            }

            var summary = current.SummaryCards?.Contains(item) == true;
            activeDetails.Add(item);
            if (renderedDetails.TryGetValue(item, out var previous) && previous.Summary == summary
                && previous.Card.Heading == card.Heading && previous.Card.Destination == card.Destination
                && previous.Card.Link == card.Link
                && previous.Card.HasReading == card.HasReading
                && previous.Card.Lines.SequenceEqual(card.Lines)
                && SameCharging(previous.Card.Charging, card.Charging)
                && SameRows(previous.Card.Rows, card.Rows)
                && SameOpenings(previous.Card.Openings, card.Openings)
                && SameTyres(previous.Card.Tyres, card.Tyres)
                && SameLocation(previous.Card.Location, card.Location))
            {
                if (previous.Panel.Children.OfType<NowChargingCard>().FirstOrDefault() is { } charging)
                {
                    ApplyChargingCard(charging, card, summary, current);
                }

                mounted[item] = previous.Panel;
                continue;
            }

            var panel = new StackPanel { Spacing = 4 };
            if (kind == NowCardKind.Charging && card.Charging is not null && card.HasReading)
            {
                var charging = new NowChargingCard();
                var destination = DetailDestination(card, summary, kind);
                if (destination is { } target)
                {
                    charging.OpenRequested += (_, _) => Request(target);
                }

                ApplyChargingCard(charging, card, summary, current);
                panel.Children.Add(charging);
                AddCardFreshness(panel, card, summary);
            }
            else
            {
                AddDetailHeading(panel, card.Heading);
                if (card.Rows is { Count: > 0 })
                {
                    AddExceptionRows(panel, card.Rows);
                }
                else if (card.Openings is { } openings)
                {
                    AddOpeningsCard(panel, openings, summary);
                }
                else if (card.Tyres is { } tyres)
                {
                    AddTyresCard(panel, tyres, summary);
                }
                else if (card.Location is { } location)
                {
                    AddLocationCard(panel, location, summary, card.Link);
                }
                else if (card.Lines.Count > 0)
                {
                    panel.Children.Add(new ItemsControl
                    {
                        // A tab stop with no automation peer read as an unnamed window pane.
                        IsTabStop = false,
                        ItemsSource = summary ? card.Lines.Take(1).ToArray() : card.Lines.ToArray(),
                        ItemsPanel = DetailLinesPanel("DetailLinesPanel", "detail lines panel"),
                        ItemTemplate = DetailLineTemplate("DetailLineTemplate", "detail line template")
                    });
                }

                AddCardFreshness(panel, card, summary);

                if (DetailDestination(card, summary, kind) is { } destination)
                {
                    // A place to go is a navigation row; the outlined button is for a button that acts.
                    var button = new Button
                    {
                        Style = NowStyle("HisNavigationRowStyle"),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        Content = DestinationLabel(destination)
                    };
                    button.Click += (_, _) => Request(destination);
                    panel.Children.Add(button);
                }

                if (!summary && card.Link is { } link && card.Location is null)
                {
                    panel.Children.Add(new HyperlinkButton
                    {
                        Content = Text("Car.Info.OpenMaps", "Open in Maps"),
                        NavigateUri = link
                    });
                }
            }

            mounted[item] = panel;
            renderedDetails[item] = (card, summary, panel);
        }

        foreach (var removed in renderedDetails.Keys.Where(item => !activeDetails.Contains(item)).ToArray())
        {
            renderedDetails.Remove(removed);
        }

        var ordered = new List<UIElement>();
        var seen = new HashSet<UIElement>(ReferenceEqualityComparer.Instance);
        void Add(UIElement view)
        {
            if (seen.Add(view))
            {
                ordered.Add(view);
            }
        }

        Add(TopRow);
        Add(ErrorNotice);
        if (!Placed(current, TabItemId.VehicleHero))
        {
            Add(ControlsGrid);
        }

        foreach (var item in current.Layout ?? TabComposition.Default.VisibleItems(TabRef.Vehicle))
        {
            if (mounted.TryGetValue(item, out var view))
            {
                Add(view);
            }

            if (item == TabItemId.VehicleHero)
            {
                Add(ControlsGrid);
            }
        }

        Add(FooterNavigation);
        var children = VehiclePanel.Children;
        if (children.Count == ordered.Count
            && children.SequenceEqual(ordered, ReferenceEqualityComparer.Instance))
        {
            return;
        }

        // Rebuild the panel order in one pass. UIElementCollection.Insert is unreliable for an
        // element that is already parented; clearing first detaches every child and Add reattaches
        // it in the requested order. The sequence check above keeps an unchanged layout untouched.
        children.Clear();
        foreach (var view in ordered)
        {
            children.Add(view);
        }
    }

    private void ApplyChargingCard(
        NowChargingCard view,
        NowDetailCard card,
        bool summary,
        NowVehicleSnapshot current)
    {
        if (card.Charging is not { } charging)
        {
            return;
        }

        var destination = DetailDestination(card, summary, NowCardKind.Charging);
        var destinationLabel = destination is not null ? DestinationLabel(destination.Value) : null;
        var batteryLabel = Text("NowBatteryLabel.Text", "Battery");
        var progressLabel = Text("ChargingMiniPanelChargeLine.AutomationProperties.Name", "Charging progress");
        var live = current.ChargingState.IsActivelyCharging()
            && !current.IsCached && !current.IsOffline && !current.IsStale;
        var stale = current.IsCached || current.IsOffline || current.IsStale;
        // The reused charging panel carries the same detail (SameCharging at the call
        // site); skip re-applying identical inputs to the same view (agent 77).
        var applyKey = string.Join("\u001f", summary, live, stale, reducedMotion, card.Heading,
            destinationLabel ?? string.Empty, batteryLabel, progressLabel);
        if (ReferenceEquals(view, lastChargingCardView) && applyKey == lastChargingCardKey)
        {
            return;
        }

        lastChargingCardView = view;
        lastChargingCardKey = applyKey;
        view.Apply(
            card.Heading,
            charging,
            summary,
            live,
            stale,
            reducedMotion,
            destinationLabel,
            batteryLabel,
            progressLabel);
    }

    private void AddDetailHeading(StackPanel panel, string heading)
    {
        var block = new TextBlock { Text = heading, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetHeadingLevel(block, AutomationHeadingLevel.Level2);
        if (Application.Current.Resources.TryGetValue("HisSectionHeadingTextStyle", out var style))
        {
            block.Style = style as Style;
        }

        panel.Children.Add(block);
    }

    /// <summary>
    /// The producer's appended "Reported {age}" line (App.Now's Add appends it last when the
    /// card carries a report time), or null when the last line is anything else. Only the last
    /// line qualifies, so a genuine row that merely starts with the same word is never taken
    /// for the freshness line.
    /// </summary>
    internal static string? CardReportedLine(IReadOnlyList<string> lines)
    {
        var prefix = Text("NowObserved", "Reported {0}").Replace("{0}", string.Empty).TrimEnd();
        for (var index = lines.Count - 1; index >= 0; index--)
        {
            var trimmed = lines[index]?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                continue;
            }

            return (trimmed == prefix || trimmed.StartsWith(prefix + " ", StringComparison.Ordinal))
                && !string.Equals(trimmed, Text("NowExceptionReported", "Reported by the car"), StringComparison.Ordinal)
                    ? trimmed
                    : null;
        }

        return null;
    }

    /// <summary>
    /// The per-card freshness line a structured renderer must surface. Location carries its age
    /// in ReportedText (drawn by the full card, missed by the summary card's early return);
    /// the other structured cards carry it as the last plain line, which their renderers
    /// otherwise ignore. Plain-lines cards return null: they already draw every line.
    /// </summary>
    internal static string? CardFreshnessText(NowDetailCard card, bool summary)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.Location is not null)
        {
            return summary && card.Location.ReportedText?.Trim() is { Length: > 0 } observed
                ? observed
                : null;
        }

        if (card.Rows is { Count: > 0 } || card.Openings is not null || card.Tyres is not null
            || card.Charging is not null)
        {
            return CardReportedLine(card.Lines);
        }

        return null;
    }

    private void AddCardFreshness(StackPanel panel, NowDetailCard card, bool summary)
    {
        var text = CardFreshnessText(card, summary);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        panel.Children.Add(new TextBlock
        {
            Text = text,
            Style = NowStyle("HisLabelTextStyle"),
            TextWrapping = TextWrapping.Wrap
        });
    }

    private void AddExceptionRows(StackPanel panel, IReadOnlyList<NowDetailRow> rows)
    {
        foreach (var row in rows)
        {
            var openLabel = row.Destination == ViewSurface.Plan
                ? Text("NowOpenPlanLabel.Text", "Open Plan")
                : Text("NowAttentionOpenCarLabel.Text", "Open in Car");
            var content = new Grid { ColumnSpacing = 8 };
            content.ColumnDefinitions.Add(new ColumnDefinition());
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var rowText = new TextBlock
            {
                Text = row.Text,
                Style = NowStyle("HisBodyTextStyle"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (row.IsWarning)
            {
                rowText.Foreground = BrushFor("HisingenWarningBrush", Colors.DarkOrange);
            }

            content.Children.Add(rowText);
            var arrow = new FontIcon
            {
                Glyph = "\uE76C",
                FontSize = 14,
                MirroredWhenRightToLeft = true,
                Foreground = BrushFor("HisingenMutedBrush", Colors.Gray),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(arrow, 1);
            content.Children.Add(arrow);
            var button = new Button
            {
                Style = NowStyle("HisTextButtonStyle"),
                MinHeight = 32,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = content
            };
            AutomationProperties.SetName(button, row.Text + ", " + openLabel);
            AutomationProperties.SetHelpText(button, openLabel);
            var captured = row;
            button.Click += (_, _) => RequestRow(captured);
            panel.Children.Add(button);
        }
    }

    private void RequestRow(NowDetailRow row)
    {
        if (row.Destination == ViewSurface.Plan)
        {
            Navigation = Navigation.SelectTab(ViewSurface.Plan, row.AnchorId);
            NavigateRequested?.Invoke(this, ViewSurface.Plan);
            return;
        }

        RequestCarAnchor(row.AnchorId);
    }

    private void AddOpeningsCard(StackPanel panel, NowOpeningsDetail detail, bool summary)
    {
        // Reported panels only, from the domain enum: an unreported panel is never drawn as
        // closed, and a card with no reported panel says so instead of claiming "all closed".
        var reported = detail.Readings
            .Where(reading => reading.State != DomainOpeningState.Unknown).ToArray();
        var summaryInfo = NowOpeningsPresentation.Summarize(
            detail.Readings.Select(reading => reading.State), detail.Locked);
        var (status, warning) = summaryInfo.Verdict switch
        {
            NowOpeningsVerdict.Open => (string.Format(CultureInfo.CurrentCulture,
                Text("NowOpeningsOpenCount", "{0} open"), summaryInfo.OpenCount), true),
            NowOpeningsVerdict.NotReported =>
                (Text("NowStatusNotReported.Text", "Not reported"), false),
            NowOpeningsVerdict.PartiallyReported => (string.Format(CultureInfo.CurrentCulture,
                Text("NowOpeningsPartial", "{0} closed · some not reported"),
                summaryInfo.ClosedCount), false),
            NowOpeningsVerdict.AllClosedLocked =>
                (Text("NowOpeningsAllLocked", "All closed & locked"), false),
            _ => (Text("NowOpeningsAllClosed", "All closed"), false)
        };
        panel.Children.Add(StatusBlock(status, warning));

        if (reported.Length > 0)
        {
            panel.Children.Add(OpeningsSchematic(reported, detail.ModelName));

            if (!summary)
            {
                var chips = new StackPanel { Spacing = 4 };
                for (var index = 0; index < reported.Length; index += 2)
                {
                    var row = new Grid { ColumnSpacing = 4 };
                    row.ColumnDefinitions.Add(new ColumnDefinition());
                    row.ColumnDefinitions.Add(new ColumnDefinition());
                    var first = OpeningChip(reported[index]);
                    Grid.SetColumn(first, 0);
                    row.Children.Add(first);
                    if (index + 1 < reported.Length)
                    {
                        var second = OpeningChip(reported[index + 1]);
                        Grid.SetColumn(second, 1);
                        row.Children.Add(second);
                    }

                    chips.Children.Add(row);
                }

                panel.Children.Add(chips);
            }
        }

        if (detail.TailgateLocked is { } tailgateLocked)
        {
            panel.Children.Add(StatusBlock(
                tailgateLocked
                    ? Text("NowTailgateLocked", "Tailgate locked")
                    : Text("NowTailgateUnlocked", "Tailgate unlocked"),
                !tailgateLocked));
        }
    }

    /// <summary>
    /// The side-profile schematic: the macOS app's own silhouette and panel geometry, drawn
    /// inside Windows' doors. The spec is the selected model's own outline, chosen exactly
    /// as macOS <c>VehicleOutlineSpec.spec(for:)</c> chooses: Polestar 3 and 4 draw their own
    /// traced zones over their own SVG assets, and every other model (including an unknown
    /// or absent one) keeps the Polestar 2 outline that shipped first. Its body is the same
    /// SVG asset rendered through <see cref="CarArtwork"/>. One profile answers for both
    /// sides of the car (macOS <c>zoneOpenings</c>): a door or window zone draws when either
    /// side's reading was reported and takes the warning fill when either side is open or
    /// ajar. Windows reports one combined flap key, <c>tankLid</c>, where macOS has separate
    /// charge-lid and fuel-flap readings, so the charge-lid zone answers to <c>tankLid</c>.
    /// An opening the car did not report draws nothing; the chips below carry every panel's
    /// text. The Viewbox scales the fixed canvas to the card width instead of clipping it
    /// at narrow panel sizes.
    /// </summary>
    private UIElement OpeningsSchematic(IReadOnlyList<NowOpeningReading> reported, string? modelName)
    {
        var byKey = new Dictionary<string, NowOpeningReading>(StringComparer.Ordinal);
        foreach (var reading in reported)
        {
            byKey.TryAdd(reading.Key, reading);
        }

        if (CarArtwork.IsUtilityBody(modelName))
        {
            return UtilityOpeningsSchematic(byKey, reported);
        }

        var canvas = new Canvas
        {
            Width = 260,
            Height = 92
        };
        AutomationProperties.SetAccessibilityView(canvas, AccessibilityView.Raw);

        // Coordinate conversion, mirroring macOS OutlineGeometry in the 260x92 canvas: the
        // model's asset contain-fits by its aspect ratio, then shrinks by the spec's
        // contentScale so every model's ink lands at the Polestar 2's on-screen height,
        // centred on both axes (OpeningsSchematicSpecs.Fit). Every macOS 0...1 silhouette
        // point (u, v) then lands at (origin + u*imageWidth, origin + v*imageHeight),
        // exactly as OutlineGeometry.point places it. For the Polestar 2 fallback that is
        // the 1645x769 asset contain-fit by height: 92 tall, 196.80 wide, at x = 31.60.
        var spec = OpeningsSchematicSpecs.ForModel(modelName);
        var (_, _, _, artworkModelName) = OpeningsSchematicSpecs.Geometry(spec);
        var (imageWidth, imageHeight, imageOriginX, imageOriginY) = OpeningsSchematicSpecs.Fit(spec);

        (double X, double Y) Point(double u, double v) =>
            (imageOriginX + u * imageWidth, imageOriginY + v * imageHeight);

        (double Left, double Top, double Width, double Height) Frame(
            double centerU, double centerV, double widthFraction, double heightFraction) =>
            (imageOriginX + (centerU - widthFraction / 2) * imageWidth,
                imageOriginY + (centerV - heightFraction / 2) * imageHeight,
                widthFraction * imageWidth,
                heightFraction * imageHeight);

        // The model's own SVG body (facing right), the same outline the macOS app templates.
        // CarArtwork names itself for the hero picture; this schematic is named as a whole
        // below, so the body stays silent inside it and the panels remain the only drawing.
        var body = new CarArtwork
        {
            ModelName = artworkModelName,
            Width = imageWidth,
            Height = imageHeight
        };
        Canvas.SetLeft(body, imageOriginX);
        Canvas.SetTop(body, imageOriginY);
        AutomationProperties.SetName(body, string.Empty);
        AutomationProperties.SetAccessibilityView(body, AccessibilityView.Raw);
        canvas.Children.Add(body);

        void Zone(string[] keys, PathGeometry geometry)
        {
            var anyReported = false;
            var anyOpen = false;
            foreach (var key in keys)
            {
                if (byKey.TryGetValue(key, out var reading))
                {
                    anyReported = true;
                    anyOpen |= NowOpeningsPresentation.IsOpen(reading.State);
                }
            }

            if (!anyReported)
            {
                return;
            }

            canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = geometry,
                // At rest a panel is only a faint outline over the car's own line art (macOS draws
                // nothing); an open one takes the warning wash and edge.
                Stroke = anyOpen
                    ? BrushFor("HisingenWarningBrush", Colors.DarkOrange)
                    : BrushFor("HisingenHairlineBrush", Colors.LightGray),
                StrokeThickness = anyOpen ? 1.5 : 1,
                Fill = anyOpen ? BrushFor("HisingenWarningWashBrush", Colors.Transparent) : null
            });
        }

        // The Polestar 2 fallback spec: frame centre/size fractions are its spec's, and each
        // contour is that zone's SwiftUI contour shape, both in VehicleOutline.swift. The
        // provider's flap is tankLid (fuel or charge flap), so the charge-lid zone answers
        // to that one key.
        if (spec == OpeningsSchematicSpec.Polestar2)
        {
            var hood = Frame(0.8094, 0.4135, 0.2369, 0.1040);
            Zone(["hood"], HoodContourGeometry(hood.Left, hood.Top, hood.Width, hood.Height));
            var tailgate = Frame(0.1383, 0.4129, 0.2064, 0.3906);
            Zone(["tailgate"], TailgateContourGeometry(tailgate.Left, tailgate.Top, tailgate.Width, tailgate.Height));
            var frontDoor = Frame(0.5830, 0.5416, 0.2183, 0.3108);
            Zone(["frontLeftDoor", "frontRightDoor"],
                FrontDoorContourGeometry(frontDoor.Left, frontDoor.Top, frontDoor.Width, frontDoor.Height));
            var rearDoor = Frame(0.3632, 0.5299, 0.2075, 0.3181);
            Zone(["rearLeftDoor", "rearRightDoor"],
                RearDoorContourGeometry(rearDoor.Left, rearDoor.Top, rearDoor.Width, rearDoor.Height));
            var frontWindow = Frame(0.5638, 0.2900, 0.2401, 0.1820);
            Zone(["frontLeftWindow", "frontRightWindow"],
                FrontWindowContourGeometry(frontWindow.Left, frontWindow.Top, frontWindow.Width, frontWindow.Height));
            var rearWindow = Frame(0.3565, 0.2776, 0.2097, 0.1599);
            Zone(["rearLeftWindow", "rearRightWindow"],
                RearWindowContourGeometry(rearWindow.Left, rearWindow.Top, rearWindow.Width, rearWindow.Height));
            var sunroof = Frame(0.4246, 0.1850, 0.3240, 0.0468);
            Zone(["sunroof"], RoundedRectGeometry(sunroof.Left, sunroof.Top, sunroof.Width, sunroof.Height, 4));
            var chargeLid = Frame(0.2040, 0.3979, 0.0553, 0.0650);
            Zone(["tankLid"], RoundedRectGeometry(chargeLid.Left, chargeLid.Top, chargeLid.Width, chargeLid.Height, 3));
        }
        else if (spec == OpeningsSchematicSpec.Polestar3)
        {
            Zone(["hood"], TracedGeometry(imageOriginX, imageOriginY, imageWidth, imageHeight,
                Mv(0.7106, 0.3067), Cv(0.8522, 0.3517, 0.7617, 0.315, 0.81, 0.3283), Cv(0.9461, 0.4467, 0.8889, 0.3717, 0.9206, 0.405), Ln(0.9506, 0.46), Ln(0.9467, 0.4733), Cv(0.85, 0.385, 0.9189, 0.435, 0.8878, 0.405), Cv(0.7139, 0.34, 0.8094, 0.3633, 0.7617, 0.3483), Ln(0.6933, 0.335), Ln(0.6822, 0.3183), Cl()));
            Zone(["tailgate"], TracedGeometry(imageOriginX, imageOriginY, imageWidth, imageHeight,
                Mv(0.0694, 0.1267), Qd(0.1506, 0.1033, 0.1167, 0.095), Ln(0.1211, 0.17), Ln(0.0989, 0.2317), Ln(0.0806, 0.3), Ln(0.1061, 0.3183), Ln(0.1217, 0.3767), Ln(0.1072, 0.43), Ln(0.0806, 0.4617), Ln(0.04, 0.3983), Ln(0.0389, 0.31), Ln(0.0794, 0.2983), Ln(0.0861, 0.1917), Qd(0.0694, 0.1267, 0.0828, 0.1583), Cl()));
            Zone(["frontLeftDoor", "frontRightDoor"], TracedGeometry(imageOriginX, imageOriginY, imageWidth, imageHeight,
                Mv(0.4767, 0.3083), Cv(0.6656, 0.3267, 0.5367, 0.3133, 0.6, 0.3183), Cv(0.6911, 0.3967, 0.6783, 0.3367, 0.6872, 0.3617), Cv(0.695, 0.5983, 0.695, 0.445, 0.6956, 0.5217), Cv(0.6917, 0.6917, 0.6944, 0.6367, 0.6933, 0.6717), Ln(0.4794, 0.6917), Cv(0.4778, 0.4983, 0.48, 0.63, 0.4789, 0.5633), Cv(0.4722, 0.315, 0.4767, 0.4283, 0.4744, 0.3633), Cl()));
            Zone(["rearLeftDoor", "rearRightDoor"], TracedGeometry(imageOriginX, imageOriginY, imageWidth, imageHeight,
                Mv(0.2544, 0.3083), Cv(0.455, 0.3033, 0.3133, 0.29, 0.3833, 0.2917), Cv(0.465, 0.53, 0.4589, 0.37, 0.4628, 0.4483), Cv(0.4672, 0.6917, 0.4667, 0.59, 0.4678, 0.645), Ln(0.3078, 0.6917), Cv(0.2922, 0.5383, 0.305, 0.6383, 0.3, 0.5833), Cv(0.2606, 0.4467, 0.2844, 0.4933, 0.2739, 0.4633), Cv(0.2533, 0.33, 0.255, 0.405, 0.2528, 0.3633), Cv(0.2544, 0.3083, 0.2533, 0.3183, 0.2539, 0.3133), Cl()));
            Zone(["frontLeftWindow", "frontRightWindow"], TracedGeometry(imageOriginX, imageOriginY, imageWidth, imageHeight,
                Mv(0.4544, 0.08), Qd(0.5472, 0.1, 0.5044, 0.0817), Ln(0.6294, 0.2267), Ln(0.6211, 0.2967), Ln(0.4778, 0.2933), Cl()));
            Zone(["rearLeftWindow", "rearRightWindow"], TracedGeometry(imageOriginX, imageOriginY, imageWidth, imageHeight,
                Mv(0.1972, 0.1333), Ln(0.3, 0.0733), Ln(0.2817, 0.2467), Ln(0.245, 0.2667), Qd(0.2022, 0.225, 0.2244, 0.255), Ln(0.1833, 0.185), Cl(), Mv(0.3106, 0.0867), Qd(0.4322, 0.0783, 0.3711, 0.075), Ln(0.4417, 0.2933), Ln(0.3189, 0.28), Qd(0.2817, 0.2467, 0.2978, 0.2733), Cl()));
            Zone(["sunroof"], TracedGeometry(imageOriginX, imageOriginY, imageWidth, imageHeight,
                Mv(0.26, 0.0607), Ln(0.3, 0.0507), Ln(0.34, 0.044), Ln(0.38, 0.0407), Ln(0.42, 0.0407), Ln(0.46, 0.044), Ln(0.5, 0.0507), Ln(0.54, 0.0673), Ln(0.575, 0.094), Ln(0.575, 0.126), Ln(0.54, 0.0993), Ln(0.5, 0.0827), Ln(0.46, 0.076), Ln(0.42, 0.0727), Ln(0.38, 0.0727), Ln(0.34, 0.076), Ln(0.3, 0.0827), Ln(0.26, 0.0927), Cl()));
            var chargeLid = Frame(0.1791, 0.3593, 0.0491, 0.0715);
            Zone(["tankLid"], RoundedRectGeometry(chargeLid.Left, chargeLid.Top, chargeLid.Width, chargeLid.Height, 3));
        }
        else
        {
            Zone(["hood"], TracedGeometry(imageOriginX, imageOriginY, imageWidth, imageHeight,
                Mv(0.7175, 0.3146), Qd(0.8337, 0.3339, 0.7806, 0.3111), Qd(0.9237, 0.4077, 0.8825, 0.355), Ln(0.9025, 0.42), Qd(0.8037, 0.3726, 0.8544, 0.3814), Qd(0.73, 0.3726, 0.7631, 0.3656), Qd(0.7175, 0.3146, 0.7262, 0.3339), Cl()));
            Zone(["tailgate"], TracedGeometry(imageOriginX, imageOriginY, imageWidth, imageHeight,
                Mv(0.0387, 0.2953), Qd(0.1206, 0.3234, 0.0781, 0.3005), Ln(0.0981, 0.3814), Ln(0.1319, 0.4833), Ln(0.0881, 0.5202), Qd(0.0663, 0.4341, 0.0788, 0.471), Ln(0.0338, 0.4165), Ln(0.0338, 0.3339), Qd(0.0387, 0.2953, 0.0356, 0.3128), Cl()));
            Zone(["frontLeftDoor", "frontRightDoor"], TracedGeometry(imageOriginX, imageOriginY, imageWidth, imageHeight,
                Mv(0.4881, 0.3234), Ln(0.7013, 0.3163), Qd(0.7238, 0.4077, 0.7212, 0.3357), Ln(0.7212, 0.7575), Ln(0.4981, 0.7575), Qd(0.4975, 0.5167, 0.4988, 0.6257), Qd(0.4881, 0.3234, 0.4963, 0.3919), Cl()));
            Zone(["rearLeftDoor", "rearRightDoor"], TracedGeometry(imageOriginX, imageOriginY, imageWidth, imageHeight,
                Mv(0.2531, 0.2759), Ln(0.2863, 0.2689), Qd(0.4619, 0.3111, 0.3756, 0.3005), Ln(0.4831, 0.3199), Qd(0.4919, 0.5026, 0.49, 0.3796), Ln(0.4925, 0.7575), Ln(0.2919, 0.7575), Qd(0.2881, 0.6573, 0.2919, 0.6995), Qd(0.2694, 0.5641, 0.2819, 0.5923), Qd(0.2531, 0.536, 0.2625, 0.5483), Cl()));
            Zone(["frontLeftWindow", "frontRightWindow"], TracedGeometry(imageOriginX, imageOriginY, imageWidth, imageHeight,
                Mv(0.4894, 0.1142), Qd(0.6031, 0.1582, 0.5519, 0.1142), Qd(0.6994, 0.3023, 0.6512, 0.2004), Ln(0.5069, 0.3023), Ln(0.4913, 0.1142), Cl()));
            Zone(["rearLeftWindow", "rearRightWindow"], TracedGeometry(imageOriginX, imageOriginY, imageWidth, imageHeight,
                Mv(0.2169, 0.2267), Qd(0.2694, 0.1424, 0.2338, 0.1757), Qd(0.3094, 0.1178, 0.2888, 0.1248), Ln(0.2831, 0.2566), Qd(0.2169, 0.2267, 0.2506, 0.2443), Cl(), Mv(0.3144, 0.1178), Qd(0.455, 0.1142, 0.3775, 0.1002), Ln(0.4612, 0.3005), Qd(0.2881, 0.2601, 0.3719, 0.2917), Cl()));
            Zone(["sunroof"], TracedGeometry(imageOriginX, imageOriginY, imageWidth, imageHeight,
                Mv(0.25, 0.1344), Ln(0.3, 0.1126), Ln(0.35, 0.1001), Ln(0.4, 0.0908), Ln(0.45, 0.0877), Ln(0.5, 0.0908), Ln(0.55, 0.1063), Ln(0.6, 0.1437), Ln(0.6, 0.1797), Ln(0.55, 0.1423), Ln(0.5, 0.1268), Ln(0.45, 0.1237), Ln(0.4, 0.1268), Ln(0.35, 0.1361), Ln(0.3, 0.1486), Ln(0.25, 0.1704), Cl()));
            var chargeLid = Frame(0.1714, 0.367, 0.0519, 0.0822);
            Zone(["tankLid"], RoundedRectGeometry(chargeLid.Left, chargeLid.Top, chargeLid.Width, chargeLid.Height, 3));
        }

        // Wheels ring the tires the asset itself draws: centres and the radius fraction of
        // the image height are the model's own spec wheel centres (Polestar 2: 0.8036/0.2304
        // at 0.6710 with radius 0.13135, so each ring is 2*0.13135*92 = 24.17 across;
        // Polestar 3: 0.8178/0.2089 at 0.7167, radius 0.24167; Polestar 4: 0.8400/0.2019 at
        // 0.6819, radius 0.20211), and each ring stays circular at any canvas width.
        var (frontWheelU, wheelV, rearWheelU, wheelRadiusFraction) = spec switch
        {
            OpeningsSchematicSpec.Polestar3 => (0.8178, 0.7167, 0.2089, 0.24167),
            OpeningsSchematicSpec.Polestar4 => (0.8400, 0.6819, 0.2019, 0.20211),
            _ => (0.8036, 0.6710, 0.2304, 0.13135)
        };
        var wheelRadius = wheelRadiusFraction * imageHeight;
        foreach (var wheelU in new[] { frontWheelU, rearWheelU })
        {
            var center = Point(wheelU, wheelV);
            var wheel = new Ellipse
            {
                Width = wheelRadius * 2,
                Height = wheelRadius * 2,
                Stroke = BrushFor("HisingenHairlineBrush", Colors.LightGray),
                StrokeThickness = 1
            };
            Canvas.SetLeft(wheel, center.X - wheelRadius);
            Canvas.SetTop(wheel, center.Y - wheelRadius);
            canvas.Children.Add(wheel);
        }

        var view = new Viewbox
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = canvas
        };
        AutomationProperties.SetName(view,
            string.Join("; ", reported.Select(reading =>
                reading.Label + ": " + OpeningStateText(reading.State))));
        return view;
    }

    /// <summary>
    /// The upright-tailed Volvos' schematic: their own body outline and panels, so the drawing
    /// matches the hero picture instead of showing a saloon.
    /// </summary>
    private Viewbox UtilityOpeningsSchematic(
        Dictionary<string, NowOpeningReading> byKey, IReadOnlyList<NowOpeningReading> reported)
    {
        var canvas = new Canvas { Width = 1000, Height = 410 };
        AutomationProperties.SetAccessibilityView(canvas, AccessibilityView.Raw);
        var body = new UtilityOutline { Width = 1000, Height = 410 };
        AutomationProperties.SetAccessibilityView(body, AccessibilityView.Raw);
        canvas.Children.Add(body);
        foreach (var (keys, data) in CarArtwork.UtilityZones)
        {
            if (!keys.Any(byKey.ContainsKey))
            {
                continue;
            }

            var open = keys.Any(key => byKey.TryGetValue(key, out var reading)
                && NowOpeningsPresentation.IsOpen(reading.State));
            canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data),
                Stroke = open
                    ? BrushFor("HisingenWarningBrush", Colors.DarkOrange)
                    : BrushFor("HisingenHairlineBrush", Colors.LightGray),
                StrokeThickness = open ? 6 : 3,
                Fill = open ? BrushFor("HisingenWarningWashBrush", Colors.Transparent) : null
            });
        }

        var view = new Viewbox
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = canvas
        };
        AutomationProperties.SetName(view,
            string.Join("; ", reported.Select(reading => reading.Label + ": " + OpeningStateText(reading.State))));
        return view;
    }

    // The macOS Polestar 2 contour shapes (VehicleOutline.swift), ported as fractions of each
    // zone's frame rectangle: the front of the car is at the right, as macOS draws it. The Car
    // page XAML carries the same paths as literal data converted into the same 260x92 canvas.
    // The Polestar 3/4 zones are absolute traced commands instead; see TracedGeometry below.
    // Windows outlines every reported panel where macOS shows only open or hovered zones, so the
    // hood, tailgate and sunroof fractions are refit to the Polestar 2 asset's own silhouette
    // (measured from polestar_outline.svg): macOS's approximations protruded past the nose slope,
    // the rear bodywork and the wheel arch, which only shows once every panel is outlined. Hood
    // and tailgate frames, doors, windows and wheels keep the macOS spec numbers exactly. The
    // tailgate tip fraction sits further in than the first refit (agent 119): at 0.04 the point
    // still landed on the rear lamp's outer edge in the asset scanlines.

    private static Windows.Foundation.Point ContourPoint(
        double left, double top, double width, double height, double fractionX, double fractionY) =>
        new(left + fractionX * width, top + fractionY * height);

    private static PathGeometry ClosedGeometry(PathFigure figure)
    {
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }

    private static PathGeometry HoodContourGeometry(double left, double top, double width, double height)
    {
        var figure = new PathFigure
        {
            StartPoint = ContourPoint(left, top, width, height, 0, 0),
            IsClosed = true
        };
        figure.Segments.Add(new QuadraticBezierSegment
        {
            Point1 = ContourPoint(left, top, width, height, 0.65, 0.25),
            Point2 = ContourPoint(left, top, width, height, 1, 0.80)
        });
        figure.Segments.Add(new LineSegment { Point = ContourPoint(left, top, width, height, 1, 1) });
        figure.Segments.Add(new LineSegment { Point = ContourPoint(left, top, width, height, 0, 1) });
        return ClosedGeometry(figure);
    }

    private static PathGeometry TailgateContourGeometry(double left, double top, double width, double height)
    {
        var figure = new PathFigure
        {
            StartPoint = ContourPoint(left, top, width, height, 1, 0),
            IsClosed = true
        };
        figure.Segments.Add(new LineSegment { Point = ContourPoint(left, top, width, height, 1, 0.80) });
        figure.Segments.Add(new LineSegment { Point = ContourPoint(left, top, width, height, 0.20, 0.80) });
        figure.Segments.Add(new QuadraticBezierSegment
        {
            Point1 = ContourPoint(left, top, width, height, 0.08, 0.80),
            Point2 = ContourPoint(left, top, width, height, 0.08, 0.55)
        });
        figure.Segments.Add(new QuadraticBezierSegment
        {
            Point1 = ContourPoint(left, top, width, height, 0.25, 0.23),
            Point2 = ContourPoint(left, top, width, height, 0.75, 0.05)
        });
        return ClosedGeometry(figure);
    }

    private static PathGeometry FrontDoorContourGeometry(double left, double top, double width, double height)
    {
        var figure = new PathFigure
        {
            StartPoint = ContourPoint(left, top, width, height, 0, 0),
            IsClosed = true
        };
        figure.Segments.Add(new LineSegment { Point = ContourPoint(left, top, width, height, 1, 0) });
        figure.Segments.Add(new LineSegment { Point = ContourPoint(left, top, width, height, 1, 0.88) });
        figure.Segments.Add(new QuadraticBezierSegment
        {
            Point1 = ContourPoint(left, top, width, height, 1, 1),
            Point2 = ContourPoint(left, top, width, height, 0.82, 1)
        });
        figure.Segments.Add(new LineSegment { Point = ContourPoint(left, top, width, height, 0.08, 1) });
        figure.Segments.Add(new QuadraticBezierSegment
        {
            Point1 = ContourPoint(left, top, width, height, 0, 1),
            Point2 = ContourPoint(left, top, width, height, 0, 0.90)
        });
        return ClosedGeometry(figure);
    }

    private static PathGeometry RearDoorContourGeometry(double left, double top, double width, double height)
    {
        var figure = new PathFigure
        {
            StartPoint = ContourPoint(left, top, width, height, 0, 0),
            IsClosed = true
        };
        figure.Segments.Add(new LineSegment { Point = ContourPoint(left, top, width, height, 1, 0) });
        figure.Segments.Add(new LineSegment { Point = ContourPoint(left, top, width, height, 1, 0.90) });
        figure.Segments.Add(new QuadraticBezierSegment
        {
            Point1 = ContourPoint(left, top, width, height, 1, 1),
            Point2 = ContourPoint(left, top, width, height, 0.90, 1)
        });
        figure.Segments.Add(new LineSegment { Point = ContourPoint(left, top, width, height, 0.22, 1) });
        figure.Segments.Add(new QuadraticBezierSegment
        {
            Point1 = ContourPoint(left, top, width, height, 0.08, 0.85),
            Point2 = ContourPoint(left, top, width, height, 0, 0.65)
        });
        return ClosedGeometry(figure);
    }

    private static PathGeometry FrontWindowContourGeometry(double left, double top, double width, double height)
    {
        var figure = new PathFigure
        {
            StartPoint = ContourPoint(left, top, width, height, 0, 0.05),
            IsClosed = true
        };
        figure.Segments.Add(new LineSegment { Point = ContourPoint(left, top, width, height, 0.58, 0) });
        figure.Segments.Add(new QuadraticBezierSegment
        {
            Point1 = ContourPoint(left, top, width, height, 0.88, 0.45),
            Point2 = ContourPoint(left, top, width, height, 1, 1)
        });
        figure.Segments.Add(new LineSegment { Point = ContourPoint(left, top, width, height, 0, 1) });
        return ClosedGeometry(figure);
    }

    private static PathGeometry RearWindowContourGeometry(double left, double top, double width, double height)
    {
        var figure = new PathFigure
        {
            StartPoint = ContourPoint(left, top, width, height, 0, 0.72),
            IsClosed = true
        };
        figure.Segments.Add(new QuadraticBezierSegment
        {
            Point1 = ContourPoint(left, top, width, height, 0.12, 0.28),
            Point2 = ContourPoint(left, top, width, height, 0.35, 0.04)
        });
        figure.Segments.Add(new LineSegment { Point = ContourPoint(left, top, width, height, 1, 0) });
        figure.Segments.Add(new LineSegment { Point = ContourPoint(left, top, width, height, 1, 1) });
        figure.Segments.Add(new LineSegment { Point = ContourPoint(left, top, width, height, 0, 1) });
        return ClosedGeometry(figure);
    }

    /// <summary>The sunroof and charge-lid contours: rounded rectangles of 4pt and 3pt corners.</summary>
    private static PathGeometry RoundedRectGeometry(
        double left, double top, double width, double height, double corner)
    {
        var radius = Math.Min(corner, Math.Min(width, height) / 2);
        var figure = new PathFigure
        {
            StartPoint = new Windows.Foundation.Point(left + radius, top),
            IsClosed = true
        };
        figure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(left + width - radius, top) });
        figure.Segments.Add(new QuadraticBezierSegment
        {
            Point1 = new Windows.Foundation.Point(left + width, top),
            Point2 = new Windows.Foundation.Point(left + width, top + radius)
        });
        figure.Segments.Add(new LineSegment
        {
            Point = new Windows.Foundation.Point(left + width, top + height - radius)
        });
        figure.Segments.Add(new QuadraticBezierSegment
        {
            Point1 = new Windows.Foundation.Point(left + width, top + height),
            Point2 = new Windows.Foundation.Point(left + width - radius, top + height)
        });
        figure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(left + radius, top + height) });
        figure.Segments.Add(new QuadraticBezierSegment
        {
            Point1 = new Windows.Foundation.Point(left, top + height),
            Point2 = new Windows.Foundation.Point(left, top + height - radius)
        });
        figure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(left, top + radius) });
        figure.Segments.Add(new QuadraticBezierSegment
        {
            Point1 = new Windows.Foundation.Point(left, top),
            Point2 = new Windows.Foundation.Point(left + radius, top)
        });
        return ClosedGeometry(figure);
    }

    // The Polestar 3/4 traced zones (VehicleOutline.swift OutlinePath commands), ported as
    // absolute 0...1 silhouette fractions: Mv/Ln/Qd/Cv/Cl are the macOS .move/.line/.quad/
    // .curve/.close commands, with the endpoint first and the controls after it, exactly as
    // the Swift tables write them. TracedGeometry maps them into the canvas image frame the
    // same way macOS OutlinePath.path(in:) does, one PathFigure per subpath. The Car page
    // XAML carries the same conversions as literal path data in the same 260x92 canvas.

    private readonly record struct TracedCommand(
        char Op, double X, double Y, double C1X, double C1Y, double C2X, double C2Y);

    private static TracedCommand Mv(double x, double y) => new('M', x, y, 0, 0, 0, 0);

    private static TracedCommand Ln(double x, double y) => new('L', x, y, 0, 0, 0, 0);

    private static TracedCommand Qd(double x, double y, double cx, double cy) =>
        new('Q', x, y, cx, cy, 0, 0);

    private static TracedCommand Cv(double x, double y, double c1x, double c1y, double c2x, double c2y) =>
        new('C', x, y, c1x, c1y, c2x, c2y);

    private static TracedCommand Cl() => new('Z', 0, 0, 0, 0, 0, 0);

    private static PathGeometry TracedGeometry(
        double originX, double originY, double imageWidth, double imageHeight,
        params TracedCommand[] commands)
    {
        Windows.Foundation.Point Point(double u, double v) =>
            new(originX + u * imageWidth, originY + v * imageHeight);

        var geometry = new PathGeometry();
        PathFigure? figure = null;
        foreach (var command in commands)
        {
            switch (command.Op)
            {
                case 'M':
                    figure = new PathFigure { StartPoint = Point(command.X, command.Y) };
                    geometry.Figures.Add(figure);
                    break;
                case 'L' when figure is not null:
                    figure.Segments.Add(new LineSegment { Point = Point(command.X, command.Y) });
                    break;
                case 'Q' when figure is not null:
                    figure.Segments.Add(new QuadraticBezierSegment
                    {
                        Point1 = Point(command.C1X, command.C1Y),
                        Point2 = Point(command.X, command.Y)
                    });
                    break;
                case 'C' when figure is not null:
                    figure.Segments.Add(new BezierSegment
                    {
                        Point1 = Point(command.C1X, command.C1Y),
                        Point2 = Point(command.C2X, command.C2Y),
                        Point3 = Point(command.X, command.Y)
                    });
                    break;
                case 'Z' when figure is not null:
                    figure.IsClosed = true;
                    figure = null;
                    break;
            }
        }

        return geometry;
    }

    private Border OpeningChip(NowOpeningReading reading)
    {
        var open = NowOpeningsPresentation.IsOpen(reading.State);
        var border = new Border
        {
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(1),
            BorderBrush = open
                ? BrushFor("HisingenWarningBrush", Colors.DarkOrange)
                : BrushFor("HisingenHairlineBrush", Colors.LightGray),
            Background = open
                ? BrushFor("HisingenWarningWashBrush", Colors.Transparent)
                : BrushFor("HisingenCanvasBrush", Colors.Transparent)
        };
        border.Child = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock
                {
                    Text = reading.Label,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = open
                        ? BrushFor("HisingenWarningBrush", Colors.DarkOrange)
                        : BrushFor("HisingenInkBrush", Colors.Black)
                },
                new TextBlock
                {
                    Text = OpeningStateText(reading.State),
                    FontSize = 11,
                    Opacity = 0.82,
                    Foreground = open
                        ? BrushFor("HisingenWarningBrush", Colors.DarkOrange)
                        : BrushFor("HisingenInkBrush", Colors.Black)
                }
            }
        };
        AutomationProperties.SetName(border, reading.Label + ", " + OpeningStateText(reading.State));
        return border;
    }

    private string OpeningStateText(DomainOpeningState state) => state switch
    {
        DomainOpeningState.Open => Text("NowOpeningOpen", "Open"),
        DomainOpeningState.Closed => Text("NowOpeningClosed", "Closed"),
        DomainOpeningState.Ajar => Text("NowOpeningAjar", "Ajar"),
        _ => Text("NowStatusNotReported.Text", "Not reported")
    };

    private TextBlock StatusBlock(string text, bool warning)
    {
        var block = new TextBlock
        {
            Text = text,
            Style = NowStyle("HisBodyTextStyle"),
            TextWrapping = TextWrapping.Wrap
        };
        if (warning)
        {
            block.Foreground = BrushFor("HisingenWarningBrush", Colors.DarkOrange);
        }

        return block;
    }

    private void AddTyresCard(StackPanel panel, NowTyresDetail detail, bool summary)
    {
        var warning = detail.Readings.Any(reading => reading.NeedsAttention);
        panel.Children.Add(StatusBlock(detail.Summary ?? string.Empty, warning));
        if (detail.WarningLevelOnly)
        {
            panel.Children.Add(new TextBlock
            {
                Text = Text("NowTyreITpmsNote",
                    "This vehicle's indirect TPMS reports a warning level per tyre, not an exact pressure reading."),
                Style = NowStyle("HisLabelTextStyle"),
                TextWrapping = TextWrapping.Wrap
            });
        }

        if (!string.IsNullOrWhiteSpace(detail.TemperatureNote))
        {
            panel.Children.Add(new TextBlock
            {
                Text = detail.TemperatureNote,
                Style = NowStyle("HisLabelTextStyle"),
                TextWrapping = TextWrapping.Wrap
            });
        }

        var schematic = new Grid
        {
            ColumnSpacing = 8,
            RowSpacing = 6,
            Margin = new Thickness(0, 4, 0, 4)
        };
        schematic.ColumnDefinitions.Add(new ColumnDefinition());
        schematic.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        schematic.ColumnDefinitions.Add(new ColumnDefinition());
        schematic.RowDefinitions.Add(new RowDefinition());
        schematic.RowDefinitions.Add(new RowDefinition());

        var body = new Border
        {
            BorderBrush = BrushFor("HisingenHairlineBrush", Colors.LightGray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Background = BrushFor("HisingenStudioBrush", Colors.Transparent),
            MinHeight = 44,
            Margin = new Thickness(4, 2, 4, 2),
            Child = new FontIcon
            {
                Glyph = "\uE804",
                FontSize = 22,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = BrushFor("HisingenMutedBrush", Colors.Gray)
            }
        };
        Grid.SetColumn(body, 1);
        Grid.SetRow(body, 0);
        Grid.SetRowSpan(body, 2);
        schematic.Children.Add(body);

        void Place(string key, int row, int column)
        {
            var reading = detail.Readings.FirstOrDefault(item => item.Key == key);
            var pill = TyrePill(reading);
            Grid.SetRow(pill, row);
            Grid.SetColumn(pill, column);
            schematic.Children.Add(pill);
        }

        Place("frontLeft", 0, 0);
        Place("frontRight", 0, 2);
        Place("rearLeft", 1, 0);
        Place("rearRight", 1, 2);
        panel.Children.Add(schematic);
    }

    private Border TyrePill(NowTyreReading? reading)
    {
        var attention = reading?.NeedsAttention == true;
        var status = reading is null
            ? Text("NowStatusNotReported.Text", "Not reported")
            : reading.PressureText ?? reading.WarningText ?? Text("NowStatusNotReported.Text", "Not reported");
        var reference = reading?.ReferenceText is { Length: > 0 } target
            ? string.Format(CultureInfo.CurrentCulture, Text("NowTyrePillTarget", "Target {0}"), target)
            : null;
        var border = new Border
        {
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(1),
            BorderBrush = attention
                ? BrushFor("HisingenWarningBrush", Colors.DarkOrange)
                : BrushFor("HisingenHairlineBrush", Colors.LightGray),
            Background = attention
                ? BrushFor("HisingenWarningWashBrush", Colors.Transparent)
                : BrushFor("HisingenCanvasBrush", Colors.Transparent)
        };
        var content = new StackPanel { Spacing = 2 };
        content.Children.Add(new TextBlock
        {
            Text = reading?.Label ?? string.Empty,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap
        });
        var statusBlock = new TextBlock
        {
            Text = status,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        if (attention)
        {
            statusBlock.Foreground = BrushFor("HisingenWarningBrush", Colors.DarkOrange);
        }

        content.Children.Add(statusBlock);
        if (reference is not null)
        {
            content.Children.Add(new TextBlock
            {
                Text = reference,
                FontSize = 10,
                Opacity = 0.8,
                TextWrapping = TextWrapping.Wrap
            });
        }

        if (reading?.WarningText is { Length: > 0 } warning && reading.PressureText is not null)
        {
            var warningBlock = new TextBlock
            {
                Text = warning,
                FontSize = 10,
                TextWrapping = TextWrapping.Wrap
            };
            if (attention)
            {
                warningBlock.Foreground = BrushFor("HisingenWarningBrush", Colors.DarkOrange);
            }

            content.Children.Add(warningBlock);
        }

        border.Child = content;
        AutomationProperties.SetName(border,
            (reading?.Label ?? Text("NowTyresHeading", "Tyre status")) + ", " + status);
        return border;
    }

    /// <summary>
    /// "Moving now" needs a fresh report behind the speed: an old or undated reading is
    /// last-seen, never a live motion claim.
    /// </summary>
    internal static bool LocationIsMoving(double? speedKmh, bool fresh) =>
        fresh && speedKmh is > 3;

    private void AddLocationCard(StackPanel panel, NowLocationDetail detail, bool summary, Uri? link)
    {
        if (detail.Withheld || redactSensitive)
        {
            panel.Children.Add(new TextBlock
            {
                Text = Text("NowLocationWithheld", "Hidden by screenshot privacy"),
                Style = NowStyle("HisBodyTextStyle"),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        // Both "Parked here" and "Moving now" need a fresh timestamp behind them: a reading
        // older than the freshness window is last-seen, and an undated reading makes no
        // parked or moving claim at all.
        var fresh = detail.ReportedAt is { } reportedAt
            && VehicleFreshness.IsFresh(reportedAt, isCached: false, DateTimeOffset.UtcNow);
        var moving = LocationIsMoving(detail.SpeedKmh, fresh);
        var stale = detail.ReportedAt is not null && !fresh;
        var lastSeen = Text("NowLocationLastSeen", "Last seen here");
        var status = moving
            ? Text("NowLocationMoving", "Moving now")
            : fresh
                ? Text("NowLocationParked", "Parked here")
                : (detail.ReportedText is { Length: > 0 } observedText
                    ? lastSeen + " · " + observedText : lastSeen);
        panel.Children.Add(StatusBlock(status, moving || stale));
        if (!string.IsNullOrWhiteSpace(detail.Address))
        {
            panel.Children.Add(new TextBlock
            {
                Text = detail.Address.Trim(),
                Style = NowStyle("HisBodyTextStyle"),
                TextWrapping = TextWrapping.Wrap
            });
        }
        else if (!string.IsNullOrWhiteSpace(detail.AddressUnavailableText))
        {
            panel.Children.Add(new TextBlock
            {
                Text = detail.AddressUnavailableText.Trim(),
                Style = NowStyle("HisLabelTextStyle"),
                TextWrapping = TextWrapping.Wrap
            });
        }

        void AddMapActions()
        {
            if (link is null)
            {
                return;
            }

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 16,
                Margin = new Thickness(0, 2, 0, 0)
            };
            actions.Children.Add(new HyperlinkButton
            {
                Content = Text("Car.Info.OpenMaps", "Open in Maps"),
                NavigateUri = link,
                Padding = new Thickness(0, 4, 0, 4)
            });
            actions.Children.Add(new HyperlinkButton
            {
                Content = Text("NowLocationGoogleMaps", "Google Maps"),
                NavigateUri = new Uri(FormattableString.Invariant(
                    $"https://maps.google.com/?q={detail.Latitude:0.000000},{detail.Longitude:0.000000}")),
                Padding = new Thickness(0, 4, 0, 4)
            });
            panel.Children.Add(actions);
        }

        if (summary)
        {
            AddMapActions();
            return;
        }

        var coordinateRow = new Grid { ColumnSpacing = 8 };
        coordinateRow.ColumnDefinitions.Add(new ColumnDefinition());
        coordinateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var coordinates = new TextBlock
        {
            Text = string.Format(CultureInfo.InvariantCulture,
                Text("Parity.NowGps", "GPS: {0:0.00000}, {1:0.00000}"),
                detail.Latitude, detail.Longitude),
            Style = NowStyle("HisLabelTextStyle"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        coordinateRow.Children.Add(coordinates);
        var copy = new Button
        {
            Content = new FontIcon { Glyph = "\uE8C8", FontSize = 14 },
            Style = NowStyle("HisTextButtonStyle"),
            Padding = new Thickness(6, 2, 6, 2),
            MinWidth = 32,
            MinHeight = 32
        };
        AutomationProperties.SetName(copy, Text("NowLocationCopyCoordinates", "Copy coordinates"));
        AutomationProperties.SetHelpText(copy, Text("NowLocationCopyCoordinates", "Copy coordinates"));
        copy.Click += (_, _) => CopyCoordinates(detail.Latitude, detail.Longitude);
        Grid.SetColumn(copy, 1);
        coordinateRow.Children.Add(copy);
        panel.Children.Add(coordinateRow);

        if (detail.ReportedText is { Length: > 0 } observed && status != observed)
        {
            panel.Children.Add(new TextBlock
            {
                Text = observed,
                Style = NowStyle("HisLabelTextStyle"),
                TextWrapping = TextWrapping.Wrap
            });
        }

        void AddRow(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                panel.Children.Add(new TextBlock
                {
                    Text = text,
                    Style = NowStyle("HisLabelTextStyle"),
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }

        AddRow(detail.SpeedText is { Length: > 0 } speed
            ? string.Format(CultureInfo.CurrentCulture, Text("NowLocationSpeedLabel", "Speed {0}"), speed) : null);
        AddRow(detail.HeadingText is { Length: > 0 } heading
            ? string.Format(CultureInfo.CurrentCulture, Text("NowLocationHeadingLabel", "Heading {0}"), heading) : null);
        AddRow(detail.AltitudeText is { Length: > 0 } altitude
            ? string.Format(CultureInfo.CurrentCulture, Text("NowLocationAltitudeLabel", "Altitude {0}"), altitude) : null);
        AddRow(detail.AccuracyText is { Length: > 0 } accuracy
            ? string.Format(CultureInfo.CurrentCulture, Text("NowLocationAccuracyLabel", "Accuracy {0}"), accuracy) : null);
        AddRow(detail.ParkingBrake == true ? Text("NowLocationBrakeSet", "Parking brake set") : null);
        AddRow(detail.Gear is { Length: > 0 } gear
            ? string.Format(CultureInfo.CurrentCulture, Text("NowLocationGear", "Gear {0}"), gear) : null);

        AddMapActions();
    }

    private void CopyCoordinates(double latitude, double longitude)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(FormattableString.Invariant($"{latitude:0.000000}, {longitude:0.000000}"));
            Clipboard.SetContent(package);
        }
        catch (Exception exception)
        {
            StartupLog.Write("now-copy-coordinates", exception);
        }
    }

    private static ViewSurface? DetailDestination(NowDetailCard card, bool summary, NowCardKind kind) =>
        card.Destination ?? (summary && kind is NowCardKind.Openings or NowCardKind.Location ? ViewSurface.Car : null);

    private static string DestinationLabel(ViewSurface destination) => destination switch
    {
        ViewSurface.Log => Text("NowOpenLogLabel.Text", "Open Log"),
        ViewSurface.Car => Text("NowAttentionOpenCarLabel.Text", "Open in Car"),
        _ => Text("NowOpenPlanLabel.Text", "Open Plan")
    };

    private static bool SameCharging(NowChargingDetail? left, NowChargingDetail? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        return left is not null && right is not null
            && left.Status == right.Status
            && left.BatteryPercentage == right.BatteryPercentage
            && left.BatteryText == right.BatteryText
            && left.TargetPercentage == right.TargetPercentage
            && left.TargetText == right.TargetText
            && left.LastSessionText == right.LastSessionText
            && left.ScheduleVerdict == right.ScheduleVerdict
            && left.TimeToFullText == right.TimeToFullText
            && left.EnergyBreakdownText == right.EnergyBreakdownText
            && left.BottleneckText == right.BottleneckText
            && left.CostToTargetText == right.CostToTargetText
            && left.TargetSourceText == right.TargetSourceText
            && left.Metrics.SequenceEqual(right.Metrics)
            && (left.Curve ?? []).SequenceEqual(right.Curve ?? [])
            && left.CurveSessionStartedAt == right.CurveSessionStartedAt
            && (left.History ?? []).SequenceEqual(right.History ?? []);
    }

    private static bool SameRows(IReadOnlyList<NowDetailRow>? left, IReadOnlyList<NowDetailRow>? right) =>
        (left is null && right is null) || (left is not null && right is not null && left.SequenceEqual(right));

    private static bool SameOpenings(NowOpeningsDetail? left, NowOpeningsDetail? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null || left.Locked != right.Locked
            || left.TailgateLocked != right.TailgateLocked || left.Readings.Count != right.Readings.Count)
        {
            return false;
        }

        return left.Readings.Zip(right.Readings).All(pair =>
            pair.First.Key == pair.Second.Key && pair.First.Label == pair.Second.Label
            && pair.First.State == pair.Second.State && pair.First.IsOpen == pair.Second.IsOpen);
    }

    private static bool SameTyres(NowTyresDetail? left, NowTyresDetail? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null || left.Summary != right.Summary
            || left.TemperatureNote != right.TemperatureNote
            || left.WarningLevelOnly != right.WarningLevelOnly
            || left.Readings.Count != right.Readings.Count)
        {
            return false;
        }

        return left.Readings.Zip(right.Readings).All(pair =>
            pair.First.Key == pair.Second.Key && pair.First.Label == pair.Second.Label
            && pair.First.PressureKpa == pair.Second.PressureKpa
            && pair.First.ReferenceKpa == pair.Second.ReferenceKpa
            && pair.First.Warning == pair.Second.Warning
            && pair.First.WarningText == pair.Second.WarningText
            && pair.First.PressureText == pair.Second.PressureText
            && pair.First.ReferenceText == pair.Second.ReferenceText);
    }

    private static bool SameLocation(NowLocationDetail? left, NowLocationDetail? right) =>
        left == right;

    private ItemsPanelTemplate DetailLinesPanel(string key, string fallback) =>
        (ItemsPanelTemplate)Resources[key];

    private DataTemplate DetailLineTemplate(string key, string fallback) =>
        (DataTemplate)Resources[key];

    private readonly Dictionary<TabItemId, (NowDetailCard Card, bool Summary, StackPanel Panel)> renderedDetails = [];

    private static bool Placed(NowVehicleSnapshot current, TabItemId item) => current.Layout?.Contains(item) ?? true;

    private static TabItemId CardItem(NowCardKind kind) => kind.VehicleItem();

    private void RenderGarage(NowVehicleSnapshot current)
    {
        if (!Placed(current, TabItemId.VehicleSwitcher) || current.Cars is not { Count: > 1 } cars)
        {
            GarageCars.Children.Clear();
            lastGarageKey = null;
            GarageScroll.Visibility = Visibility.Collapsed;
            return;
        }

        // Identical garage on every projection: keep the mounted buttons (agent 77).
        var garageKey = (current.SelectedCarId ?? string.Empty) + "\u001f" + redactSensitive
            + "\u001f" + string.Join("\u001e", cars.Select(car => car.Id + "\u001d" + car.Name));
        if (garageKey == lastGarageKey && GarageCars.Children.Count == cars.Count)
        {
            GarageScroll.Visibility = Visibility.Visible;
            return;
        }

        lastGarageKey = garageKey;
        GarageCars.Children.Clear();

        // Car names are text links: the chosen one in ink over a 2pt underline, the rest muted.
        foreach (var car in cars)
        {
            var isSelected = car.Id == current.SelectedCarId;
            var button = new Button
            {
                Content = redactSensitive && car.Name.Length == 17
                    ? Text("NowVehicleLabel", "Vehicle") : car.Name,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0, 0, 0, 2),
                BorderBrush = isSelected ? BrushFor("HisingenInkBrush", Colors.Black)
                    : new SolidColorBrush(Colors.Transparent),
                Foreground = isSelected ? BrushFor("HisingenInkBrush", Colors.Black)
                    : BrushFor("HisingenMutedBrush", Colors.Gray),
                Padding = new Thickness(0, 8, 0, 6),
                MinWidth = 32,
                CornerRadius = new CornerRadius(0),
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.Normal
            };
            if (isSelected)
            {
                AutomationProperties.SetItemStatus(button, Text("NowVehicleSelected", "Selected"));
            }

            button.Click += (_, _) =>
            {
                if (!isSelected)
                {
                    CarSelected?.Invoke(this, car.Id);
                }
            };
            GarageCars.Children.Add(button);
        }

        GarageScroll.Visibility = Visibility.Visible;
    }

    /// <summary>The render and its shadow grow with the column, within a readable height.</summary>
    private void OnVehicleStageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Width == e.PreviousSize.Width)
        {
            return;
        }

        VehicleStage.Height = Math.Clamp(e.NewSize.Width * 0.42d, 180d, 360d);
        VehicleShadow.Width = e.NewSize.Width * 0.72d;
    }

    /// <summary>
    /// The paired figures become a vertical spec stack before either one is compressed. The same
    /// layout decision also accounts for the system text scale.
    /// </summary>
    private void OnHeroFigureGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        if (width <= 0)
        {
            return;
        }

        var textScale = Math.Max(1d, NowMotion.TextScaleFactor);
        var stacked = width < 480d * textScale;
        var fontSize = stacked ? 44d : width < 620d * textScale ? 48d : 56d;

        HeroFigureGrid.ColumnSpacing = stacked ? 0d : 24d;
        HeroFigureGrid.RowSpacing = stacked ? 16d : 0d;
        ApplyFigureColumns(stacked);

        BatteryFigure.FontSize = fontSize;
        BatteryFigure.LineHeight = fontSize * 1.08d;
        RangeFigure.FontSize = fontSize;
        RangeFigure.LineHeight = fontSize * 1.08d;
    }

    /// <summary>Draws the car straight on the canvas: its render, or the model's outline without one.
    /// The area is left out when neither applies or the reader switched the picture off.</summary>
    private void RenderVehicleImage(bool show, Uri? image, string? modelName)
    {
        VehicleRender.ModelName = show ? modelName : null;
        VehicleRender.Image = show ? image : null;
        VehicleStage.Visibility = VehicleRender.Visibility;
        // The shadow grounds a photographic render; the line drawing stands without one.
        VehicleShadow.Visibility = Visible(VehicleRender.Image is not null);
    }

    /// <summary>The rule is 2 DIP, drawn only from a reported percentage. The target tick is a
    /// separate 2 DIP mark; neither is drawn when the reading is absent.</summary>
    private void RenderChargeRule(NowVehicleSnapshot current, SurfaceReadout battery, bool stale)
    {
        var hasFill = battery.HasValue && current.BatteryPercentage is not null;
        ChargeRule.Visibility = Visible(hasFill);
        if (!hasFill)
        {
            return;
        }

        var percent = Clamp(current.BatteryPercentage);
        ChargeFillColumn.Width = new GridLength(percent, GridUnitType.Star);
        ChargeRestColumn.Width = new GridLength(100d - percent, GridUnitType.Star);
        ChargeFill.Fill = BrushFor(
            stale ? "HisingenMutedBrush"
                : current.ChargingState.IsActivelyCharging() ? "HisingenLiveBrush" : "HisingenInkBrush",
            Colors.Transparent);

        var target = current.ChargeTargetPercentage;
        // The target tick is drawn only while the car is charging towards it.
        var charging = current.ChargingState.IsActivelyCharging();
        TargetTrack.Visibility = Visible(target is not null && charging);
        if (target is { } value && charging)
        {
            var tick = Clamp(value);
            TargetBeforeColumn.Width = new GridLength(tick, GridUnitType.Star);
            TargetAfterColumn.Width = new GridLength(100d - tick, GridUnitType.Star);
            TargetLabel.Text = string.Format(
                CultureInfo.CurrentCulture,
                Text("NowTargetLabel.Text", "Target {0}%"),
                value);
        }
        else
        {
            TargetLabel.Text = string.Empty;
        }
    }

    /// <summary>
    /// Every catalogued control draws, chosen first in the reader's saved order. A control that
    /// cannot act still draws as a disabled reading with its reason, never silently absent; only
    /// <see cref="NowQuickControls.Applicable"/> controls with a command intent can send, and no
    /// command is sent from a blocked tile.
    /// </summary>
    private void RenderControls(NowVehicleSnapshot current, IReadOnlySet<NowFeatureFlag> features)
    {
        var capabilities = current.Capabilities ?? NoCapabilities;
        var chosen = current.ChosenControls ?? NowQuickControls.All;
        var catalog = NowQuickControls.Catalog(
            chosen,
            features,
            current.Placement.Vehicle is { HasElectricRange: true },
            capabilities,
            current.SupportsTrunkControl);
        // The grid arranges its child collection in order; move the cards to match the catalog
        // order instead of leaving the XAML declaration order.
        var target = 0;
        foreach (var entry in catalog)
        {
            if (!controlCards.TryGetValue(entry.Control, out var card)
                || !ControlsGrid.Children.Contains(card))
            {
                continue;
            }

            var currentIndex = ControlsGrid.Children.IndexOf(card);
            if (currentIndex != target)
            {
                ControlsGrid.Children.RemoveAt(currentIndex);
                ControlsGrid.Children.Insert(target, card);
            }

            target++;
        }

        var applicable = catalog.Where(entry => entry.IsApplicable)
            .Select(entry => entry.Control).ToHashSet();
        var visibleCount = 0;
        var entranceIndex = 0;

        var notReported = Text("NowStatusNotReported.Text", "Not reported");
        foreach (var entry in catalog)
        {
            var control = entry.Control;
            var card = controlCards[control];
            var draws = entry.Availability == NowQuickControlAvailability.Available;
            visibleCount++;

            NowControlDetail? detail = null;
            current.ControlDetails?.TryGetValue(control, out detail);

            var title = Title(control);
            var reason = BlockReason(control, current, entry);
            var hasIntent = current.CommandIntents?.ContainsKey(control) == true
                && !current.CommandsBusy;
            if (draws && !hasIntent)
            {
                reason = current.CommandsBusy
                    ? Text("NowControlCommandPending",
                        "Another vehicle command is still pending. Check its status before trying again.")
                    : current.CommandDiscoveryError ?? (
                    control == NowQuickControl.Charging && current.ChargingState.IsActivelyCharging()
                        ? Text("NowControlChargingNeedsOverride",
                            "Charging follows the car's schedule. Resume is available after a remote charge override.")
                        : current.IsCached || current.IsOffline || current.IsStale
                            ? Text("NowControlNeedsFreshReading", "Refresh the car to use this control")
                            : detail?.BlockReason is { Length: > 0 } projectedReason
                                ? projectedReason
                                : !features.Contains(control.Feature())
                                    ? Text("NowControlHelp.switched-off", "Switched off in Settings")
                                    : !current.IsSignedIn
                                        ? Text("NowControlHelp.not-signed-in", "Sign in to use this control")
                                        : Text("NowControlNeedsAuthorizationOrReading",
                                            "Check remote command authorization and the car's latest reading"));
            }
            var active = draws && !current.IsCached && !current.IsOffline && !current.IsStale && !current.CommandsBusy && ((detail?.IsActive ?? false)
                || (control == NowQuickControl.Charging
                    && current.ChargingState.IsActivelyCharging()));
            var canEdit = draws && (detail?.CanEditLimit ?? false)
                && current.CommandIntents?.ContainsKey(control) == true
                && control is NowQuickControl.ChargeLimit or NowQuickControl.CurrentLimit;
            var icon = control == NowQuickControl.Locks ? NowLockGlyph.For(detail?.IsLocked) : null;
            var symbolMotion = active
                ? control switch
                {
                    NowQuickControl.Climate => NowControlMotion.Spin,
                    NowQuickControl.Charging or NowQuickControl.AirCleaning => NowControlMotion.Breathe,
                    _ => NowControlMotion.Still
                }
                : NowControlMotion.Still;
            card.Apply(
                title,
                ControlStateText(control, current),
                notReported,
                current.ControlFeedback?.GetValueOrDefault(control) ?? (draws ? detail?.SubText : null),
                draws ? detail?.Verb : null,
                reason,
                active,
                canEdit,
                draws && hasIntent
                    ? HelpFor(control, current, features, applicable)
                    : reason ?? Text("NowControlHelp.not-reported", "Not reported by the car"),
                string.Format(CultureInfo.CurrentCulture, Text("NowEditLimit.Text", "Edit {0}"), title),
                reducedMotion,
                symbolMotion,
                current.SendingControls?.Contains(control) == true,
                current.AwaitingControls?.Contains(control) == true,
                icon);
            card.SetAdjustment(
                canEdit ? detail?.NumericValue : null,
                canEdit ? current.CommandIntents?.GetValueOrDefault(control)?.NumericRange : null,
                current.CommandIntents?.GetValueOrDefault(control)?.Step ?? LimitStep.Five);
            card.SetShown(true, entranceIndex++);
        }
        ControlsGrid.Visibility = Visible(visibleCount > 0);
    }

    /// <summary>The single reason a tile cannot act, never a guessed state.</summary>
    private static string? BlockReason(
        NowQuickControl control,
        NowVehicleSnapshot current,
        NowQuickControlCatalogEntry entry)
    {
        if (entry.Availability == NowQuickControlAvailability.Available)
        {
            return null;
        }

        if (!current.IsSignedIn)
        {
            return Text("NowControlHelp.not-signed-in", "Sign in to use this control");
        }

        return entry.Availability switch
        {
            NowQuickControlAvailability.NotChosen =>
                Text("NowControlHelp.not-chosen", "Not in your chosen controls"),
            NowQuickControlAvailability.FeatureOff =>
                Text("NowControlHelp.switched-off", "Switched off in Settings"),
            NowQuickControlAvailability.UnsupportedCapability
                when !current.Placement.Vehicle.HasValue =>
                Text("NowControlHelp.not-reported", "Not reported by the car"),
            _ => Text("NowControlHelp.unsupported", "Not supported by this car")
        };
    }

    private static string StatusText(string reason) => reason switch
    {
        var value when value == Reason("loading", "loading status") =>
            Text("NowStatusLoading.Text", "Loading readings"),
        var value when value == Reason("reported", "reported status") =>
            Text("NowStatusReported.Text", "Reported"),
        var value when value == Reason("partial", "partial status") =>
            Text("NowStatusPartial.Text", "Some readings are missing"),
        var value when value == Reason("cached", "cached status") =>
            Text("NowStatusCached.Text", "Offline copy"),
        var value when value == Reason("offline", "offline status") =>
            Text("NowStatusOffline.Text", "Offline"),
        var value when value == Reason("stale", "stale status") =>
            Text("NowStatusStale.Text", "Stale reading"),
        var value when value == Reason("not-reported", "not reported status") =>
            Text("NowStatusNotReported.Text", "Not reported"),
        var value when value == Reason("switched-off", "switched off status") =>
            Text("NowStatusSwitchedOff.Text", "Switched off"),
        var value when value == Reason("not-signed-in", "not signed in status") =>
            Text("NowStatusNotSignedIn.Text", "Not signed in"),
        _ => string.Empty
    };

    private static string Reason(string key, string fallback) => key;

    /// <summary>Draws the VIN row only when the host supplied one; redaction blanks its content.</summary>
    private void RenderIdentity()
    {
        var identity = snapshot?.VehicleIdentityText?.Trim() ?? string.Empty;
        var plateShown = presentation?.RegistrationBadge is not null
            && presentation.RegistrationBadgePosition != "hidden";
        IdentityLine.Text = identity.Length == 0 || plateShown
            ? string.Empty
            : redactSensitive ? "••••••••" : identity;
        IdentityLine.Visibility = Visible(IdentityLine.Text.Length > 0);
        AutomationProperties.SetHelpText(IdentityLine,
            redactSensitive && identity.Length > 0
                ? Text("NowIdentityRedacted.Text", "Vehicle identifier hidden")
                : string.Empty);
    }

    /// <summary>The greeting the page may draw: the producer's line only when it supplied one
    /// and privacy redaction is off. No line means no greeting element, never a placeholder.</summary>
    internal static string? VisibleGreeting(string? greeting, bool privacyRedaction) =>
        privacyRedaction || string.IsNullOrWhiteSpace(greeting) ? null : greeting.Trim();

    private void RenderGreeting()
    {
        var greeting = VisibleGreeting(
            presentation?.Greeting, redactSensitive || snapshot?.PrivacyRedaction == true);
        GreetingLine.Text = greeting ?? string.Empty;
        GreetingLine.Visibility = Visible(greeting is not null);
    }

    /// <summary>
    /// Places the label and plate badges where Appearance asks, and orders the readings around
    /// the car. Every supplied value is drawn once; a missing badge leaves its slot collapsed.
    /// </summary>
    private void ApplyHeroPresentation(NowVehiclePresentation? value)
    {
        presentation = value;
        var modelPosition = value?.ModelBadgePosition ?? "inline-header";
        var platePosition = value?.RegistrationBadgePosition ?? "below-greeting";
        var model = value?.ModelBadge;
        var plate = value?.RegistrationBadge;

        InlineModelBadgeText.Text = model ?? string.Empty;
        InlineRegistrationBadgeText.Text = plate ?? string.Empty;
        SubheadlineModelBadgeText.Text = model ?? string.Empty;
        SubheadlineRegistrationBadgeText.Text = plate ?? string.Empty;

        InlineModelBadge.Visibility = Visible(model is not null && modelPosition == "inline-header");
        InlineRegistrationBadge.Visibility = Visible(plate is not null && platePosition == "inline-header");
        InlineBadges.Visibility = Visible(InlineModelBadge.Visibility == Visibility.Visible
            || InlineRegistrationBadge.Visibility == Visibility.Visible);
        SubheadlineModelBadge.Visibility = Visible(model is not null && modelPosition == "subheadline");
        SubheadlineRegistrationBadge.Visibility = Visible(plate is not null
            && platePosition is "below-greeting" or "plate-pill");

        var stageBadgeKey = string.Join("\u001f", model ?? string.Empty, plate ?? string.Empty,
            modelPosition, platePosition);
        if (stageBadgeKey != lastStageBadgeKey)
        {
            lastStageBadgeKey = stageBadgeKey;
            StageTopLeftBadges.Children.Clear();
            StageTopRightBadges.Children.Clear();
            AddStageBadge(StageTopLeftBadges, model, modelPosition, "top-left-overlay");
            AddStageBadge(StageTopLeftBadges, plate, platePosition, "top-left-overlay");
            AddStageBadge(StageTopRightBadges, model, modelPosition, "top-right-overlay");
            AddStageBadge(StageTopRightBadges, plate, platePosition, "top-right-overlay");
            StageTopLeftBadges.Visibility = Visible(StageTopLeftBadges.Children.Count > 0);
            StageTopRightBadges.Visibility = Visible(StageTopRightBadges.Children.Count > 0);
        }

        firstReading = value?.FirstReading == "range" ? "range" : "battery";
        ApplyEnergyLayout();
        ApplyFigureColumns();
    }

    private void AddStageBadge(StackPanel host, string? text, string position, string wanted)
    {
        if (text is null || position != wanted)
        {
            return;
        }

        host.Children.Add(new Border
        {
            Style = NowStyle("HisIdentityBadgeStyle"),
            Child = new TextBlock
            {
                Text = text,
                Style = NowStyle("HisLabelTextStyle")
            }
        });
    }

    /// <summary>
    /// The saved readings position. Side-by-side falls back to the default stack when the
    /// window is too narrow to keep both figures readable.
    /// </summary>
    private void ApplyEnergyLayout()
    {
        var position = presentation?.ReadingsPosition ?? "below";
        var width = HeroEnergyLayout.ActualWidth;
        if (position is "left" or "right" && width > 0 && width < 720)
        {
            position = "below";
        }

        var sideBySide = position is "left" or "right";
        HeroEnergyLayout.RowSpacing = sideBySide ? 0 : 24;
        HeroEnergyLayout.ColumnSpacing = sideBySide ? 32 : 0;

        Grid.SetRow(VehicleStage, position == "above" ? 1 : 0);
        Grid.SetColumn(VehicleStage, position == "right" ? 0 : position == "left" ? 1 : 0);
        Grid.SetColumnSpan(VehicleStage, sideBySide ? 1 : 2);
        Grid.SetRow(HeroFigures, position == "above" ? 0 : sideBySide ? 0 : 1);
        Grid.SetColumn(HeroFigures, position == "left" ? 0 : sideBySide ? 1 : 0);
        Grid.SetColumnSpan(HeroFigures, sideBySide ? 1 : 2);
        VehicleStage.VerticalAlignment = sideBySide ? VerticalAlignment.Center : VerticalAlignment.Stretch;
    }

    private void OnHeroEnergyLayoutSizeChanged(object sender, SizeChangedEventArgs e) => ApplyEnergyLayout();

    private void ApplyFigureColumns(bool? stackedOverride = null)
    {
        if (BatteryFigurePanel.Visibility != Visibility.Visible)
        {
            Grid.SetColumn(RangeFigurePanel, 0);
            Grid.SetColumnSpan(RangeFigurePanel, 2);
            return;
        }

        var textScale = Math.Max(1d, NowMotion.TextScaleFactor);
        var stacked = stackedOverride
            ?? (HeroFigureGrid.ActualWidth > 0 && HeroFigureGrid.ActualWidth < 480d * textScale);
        if (stacked)
        {
            Grid.SetRow(BatteryFigurePanel, 0);
            Grid.SetColumn(BatteryFigurePanel, 0);
            Grid.SetColumnSpan(BatteryFigurePanel, 2);
            Grid.SetRow(RangeFigurePanel, 1);
            Grid.SetColumn(RangeFigurePanel, 0);
            Grid.SetColumnSpan(RangeFigurePanel, 2);
            return;
        }

        var batteryFirst = firstReading != "range";
        Grid.SetRow(BatteryFigurePanel, 0);
        Grid.SetRow(RangeFigurePanel, 0);
        Grid.SetColumn(BatteryFigurePanel, batteryFirst ? 0 : 1);
        Grid.SetColumn(RangeFigurePanel, batteryFirst ? 1 : 0);
        Grid.SetColumnSpan(BatteryFigurePanel, 1);
        Grid.SetColumnSpan(RangeFigurePanel, 1);
    }

    /// <summary>"Reported" needs no words, and a cached or stale reading is already said by
    /// the freshness line above.</summary>
    internal static bool ShowsStatusLine(string reason) =>
        reason != NowStatusReason.Reported.Key()
        && reason != NowStatusReason.Cached.Key()
        && reason != NowStatusReason.Stale.Key();

    /// <summary>True when this page's own freshness line says the readings are last known, so
    /// the shell notice would say it a second time.</summary>
    internal static bool StatesStaleness(NowVehicleSnapshot current) =>
        current.Placement.Vehicle is { HasSelectedVehicle: true }
        && Placed(current, TabItemId.VehicleHero)
        && (current.IsCached || current.IsOffline || current.IsStale);

    private static string ComposeFreshness(NowVehicleSnapshot current)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(current.FreshnessText))
        {
            parts.Add(current.FreshnessText!.Trim());
        }

        if (current.IsCached || current.IsOffline || current.IsStale)
        {
            parts.Add(NowResources.Get("HomeChargerLastKnown", "Text", "Last known readings"));
        }

        return string.Join(" · ", parts);
    }

    private void RenderWeatherReadout(NowVehicleSnapshot current, bool hasWeather)
    {
        var lines = new List<string>();
        if (hasWeather && !string.IsNullOrWhiteSpace(current.WeatherConditionText))
        {
            lines.AddRange(current.WeatherConditionText!
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0));
        }

        if (!string.IsNullOrWhiteSpace(current.WeatherObservedText))
        {
            lines.Add(current.WeatherObservedText!.Trim());
        }

        if (current.IsCached || current.IsStale)
        {
            lines.Add(Text("NowWeatherLastKnown", "Last known readings"));
        }

        var advice = string.Join(" · ", new[]
        {
            current.RangeForecastText?.Trim(),
            current.DepartureAdviceText?.Trim()
        }.Where(part => !string.IsNullOrWhiteSpace(part)));

        // Identical flyout lines on every projection: keep the mounted rows (agent 77).
        var weatherSignature = string.Join("\u001f", lines) + "\u001e" + advice;
        if (weatherSignature == lastWeatherSignature)
        {
            WeatherAdvice.Text = advice;
            WeatherAdvice.Visibility = Visible(advice.Length > 0);
            WeatherRows.Visibility = Visible(WeatherRows.Children.Count > 0);
            WeatherSourceNote.Visibility = Visible(WeatherRows.Children.Count > 0);
            return;
        }

        lastWeatherSignature = weatherSignature;
        WeatherRows.Children.Clear();
        foreach (var line in lines)
        {
            WeatherRows.Children.Add(new TextBlock
            {
                Text = line,
                Style = NowStyle("HisBodyTextStyle"),
                TextWrapping = TextWrapping.Wrap
            });
        }

        WeatherAdvice.Text = advice;
        WeatherAdvice.Visibility = Visible(advice.Length > 0);
        WeatherRows.Visibility = Visible(WeatherRows.Children.Count > 0);
        WeatherSourceNote.Visibility = Visible(WeatherRows.Children.Count > 0);
    }

    private static string ComposeWeather(NowVehicleSnapshot current)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(current.WeatherConditionText))
        {
            parts.Add(current.WeatherConditionText!.Trim());
        }

        if (!string.IsNullOrWhiteSpace(current.WeatherObservedText))
        {
            parts.Add(current.WeatherObservedText!.Trim());
        }

        return string.Join(" · ", parts);
    }

    /// <summary>The state the car reported for a card, or null; the card then writes a muted dash.</summary>
    private static string? ControlStateText(NowQuickControl control, NowVehicleSnapshot current)
    {
        if (current.ControlStates is { } states
            && states.TryGetValue(control, out var supplied)
            && !string.IsNullOrWhiteSpace(supplied))
        {
            return supplied.Trim();
        }

        if (control == NowQuickControl.Charging && !string.IsNullOrWhiteSpace(current.ChargingStateText))
        {
            return current.ChargingStateText!.Trim();
        }

        return null;
    }

    private static string HelpFor(
        NowQuickControl control,
        NowVehicleSnapshot current,
        IReadOnlySet<NowFeatureFlag> features,
        IReadOnlySet<NowQuickControl> applicable)
    {
        var stateCard = control is NowQuickControl.Locks or NowQuickControl.Climate
            || (control == NowQuickControl.Charging
                && current.Placement.Vehicle is { HasElectricRange: true });
        if (!current.IsSignedIn && !stateCard)
        {
            return Text("NowControlHelp.not-signed-in", "Sign in to use this control");
        }

        if (!features.Contains(control.Feature()) && !stateCard)
        {
            return Text("NowControlHelp.switched-off", "Switched off in Settings");
        }

        return applicable.Contains(control)
            ? current.CommandIntents?.ContainsKey(control) == true
                ? Text("NowControlHelp.reported", "Available to use")
                : Text("NowControlHelp.reading-only", "Shows the reported state")
            : Text("NowControlHelp.not-reported", "Not reported by the car");
    }

    internal static string Title(NowQuickControl control) => control switch
    {
        NowQuickControl.Locks => Text("NowControlLocks.Text", "Locks"),
        NowQuickControl.Climate => Text("NowControlClimate.Text", "Climate"),
        NowQuickControl.Charging => Text("NowControlCharging.Text", "Charging"),
        NowQuickControl.ChargeLimit => Text("NowCardTitleChargeLimit.Text", "Charge Limit"),
        NowQuickControl.CurrentLimit => Text("NowCardTitleCurrentLimit.Text", "Current Limit"),
        NowQuickControl.AirCleaning => Text("NowCardTitleAirCleaning.Text", "Air Cleaning"),
        NowQuickControl.Windows => Text("NowControlWindows.Text", "Windows"),
        NowQuickControl.Locate => Text("NowControlHonkFlash.Text", "Honk & Flash"),
        NowQuickControl.Tailgate => Text("NowControlTailgate.Text", "Tailgate"),
        _ => string.Empty
    };

    /// <summary>
    /// Writes one large figure: the number in ink with its unit smaller and muted, or a muted dash
    /// named "label, not reported" when the car did not report it. Never a zero and never blank.
    /// </summary>
    private static void ApplyFigure(
        TextBlock block,
        TextBlock stateBlock,
        SurfaceReadout readout,
        string label,
        bool loading)
    {
        block.Inlines.Clear();
        if (!readout.HasValue)
        {
            var state = loading
                ? Text("NowStatusLoading.Text", "Loading readings")
                : Unavailable();
            stateBlock.Text = state;
            stateBlock.Visibility = Visibility.Visible;
            block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
            {
                Text = "—",
                Foreground = BrushFor("HisingenMutedBrush", Colors.Gray)
            });
            AutomationProperties.SetName(
                block,
                label + ", " + state);
            return;
        }

        stateBlock.Text = string.Empty;
        stateBlock.Visibility = Visibility.Collapsed;
        // The unit sits in the same ink and size as the number, as the mockup sets "78 %" and "312 km".
        var (number, unit) = SplitFigure(readout.Value);
        block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = number + unit });

        AutomationProperties.SetName(block, label + ", " + readout.Value);
    }

    /// <summary>Splits "396 km" into "396" and " km". A reading without a leading number stays whole.</summary>
    private static (string Number, string Unit) SplitFigure(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        var lastDigit = -1;
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (char.IsDigit(character))
            {
                lastDigit = index;
            }
            else if (character is not ('.' or ',' or '-' or '−' or ' ' or ' '))
            {
                break;
            }
        }

        if (lastDigit < 0)
        {
            return (value, string.Empty);
        }

        var unit = value[(lastDigit + 1)..].Trim();
        return (value[..(lastDigit + 1)], unit.Length == 0 ? string.Empty : " " + unit);
    }

    private static string FigureText(SurfaceReadout readout) =>
        readout.HasValue ? readout.Value! : Unavailable();

    private static string Unavailable() => Text("NowUnavailable.Text", "Unavailable");

    private static string Text(string key, string fallback) => NowResources.Get(key, fallback);

    private static Visibility Visible(bool condition) =>
        condition ? Visibility.Visible : Visibility.Collapsed;

    private static double Clamp(double? value) =>
        value is { } number && double.IsFinite(number) ? Math.Clamp(number, 0d, 100d) : 0d;

    private static Brush BrushFor(string key, Windows.UI.Color fallback) =>
        Application.Current is { } app
            && app.Resources.TryGetValue(key, out var value)
            && value is Brush brush
            ? brush
            : ThemeFallbackColors.Brush(key, fallback);

    /// <summary>One refresh presents several times (first paint plus each enrich); the cue must not restart inside that burst.</summary>
    internal static bool RefreshCueDue(long lastTick, long nowTick) =>
        lastTick == 0 || nowTick - lastTick >= 400;

    /// <summary>A short crossfade says something changed; reduced motion resolves in place.</summary>
    private void PlayRefreshCue()
    {
        if (reducedMotion || !NowMotion.AnimationsEnabled || !IsLoaded)
        {
            refreshCue?.Stop();
            ContentPanel.Opacity = 1d;
            return;
        }

        var nowTick = Environment.TickCount64;
        if (!RefreshCueDue(lastRefreshCueTick, nowTick))
        {
            return;
        }

        lastRefreshCueTick = nowTick;
        refreshCue?.Stop();

        if (refreshCue is null)
        {
            var animation = new DoubleAnimation
            {
                From = 0.88d,
                To = 1d,
                Duration = new Duration(TimeSpan.FromMilliseconds(120)),
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animation, ContentPanel);
            Storyboard.SetTargetProperty(animation, "Opacity");
            refreshCue = new Storyboard();
            refreshCue.Children.Add(animation);
        }

        refreshCue.Begin();
    }

    private void QuickControlClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: NowQuickControl control })
        {
            return;
        }

        if (snapshot is not { } current)
        {
            return;
        }

        // A blocked tile asks for an enablement change, never a command.
        var features = current.EnabledFeatures ?? AllFeatures;
        var capabilities = current.Capabilities ?? NoCapabilities;
        var applicable = NowQuickControls.Applicable(
            NowQuickControls.All.Where(c => (current.ChosenControls ?? NowQuickControls.All).Contains(c)),
            features,
            current.Placement.Vehicle is { HasElectricRange: true },
            capabilities,
            current.SupportsTrunkControl).ToHashSet();
        if (!applicable.Contains(control))
        {
            if (!current.IsSignedIn)
            {
                RaiseSettings("account");
            }
            else if (!(current.ChosenControls ?? NowQuickControls.All).Contains(control))
            {
                RaiseSettings(SettingsCatalog.NowControlsId);
            }
            else if (!features.Contains(control.Feature()))
            {
                RaiseSettings(control.Feature() is NowFeatureFlag.RemoteLocks
                    or NowFeatureFlag.RemoteClimate
                    or NowFeatureFlag.RemoteCharging
                    or NowFeatureFlag.RemotePreCleaning
                    or NowFeatureFlag.RemoteWindows
                    or NowFeatureFlag.RemoteHonkFlash
                    ? "remoteFeatures" : "vehicleData");
            }
            else
            {
                RaiseSettings(SettingsCatalog.VehicleCapabilitiesId);
            }

            return;
        }

        if (current.CommandIntents?.GetValueOrDefault(control) is { } intent)
        {
            CommandRequested?.Invoke(this, intent with { VehicleId = current.SelectedCarId });
        }
        else
        {
            RaiseSettings("remoteFeatures");
        }
    }

    private void LimitEditClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: NowQuickControl control })
        {
            LimitEditRequested?.Invoke(this, control);
        }
    }

    /// <summary>
    /// An assistive-technology range action uses the same command intent the pencil dialog builds:
    /// the value is checked against what the car advertised and the host's authority still gates it.
    /// </summary>
    private void AdjustControl(NowQuickControl control, double value)
    {
        if (snapshot is not { } current
            || control is not (NowQuickControl.ChargeLimit or NowQuickControl.CurrentLimit)
            || current.CommandIntents?.GetValueOrDefault(control) is not { NumericRange: { } range } intent
            || NowLimitAutomation.Requested(value, range) is not { } adjusted)
        {
            return;
        }

        var parameter = control == NowQuickControl.ChargeLimit ? "percent" : "amps";
        var parameters = new Dictionary<string, string>(intent.Parameters, StringComparer.Ordinal)
        {
            [parameter] = adjusted.ToString(CultureInfo.InvariantCulture)
        };
        CommandRequested?.Invoke(this, intent with
        {
            VehicleId = current.SelectedCarId,
            Parameters = parameters
        });
    }

    private void OpenAccountSettingsClick(object sender, RoutedEventArgs e) => RaiseSettings("account");

    private void OpenSettingsClick(object sender, RoutedEventArgs e) => RaiseSettings("tabLayout");

    private void OpenPlanClick(object sender, RoutedEventArgs e) => Request(ViewSurface.Plan);

    private void OpenLogClick(object sender, RoutedEventArgs e) => Request(ViewSurface.Log);

    private void OpenCarClick(object sender, RoutedEventArgs e) => Request(ViewSurface.Car);

    private void Request(ViewSurface surface)
    {
        Navigation = Navigation.SelectTab(surface);
        NavigateRequested?.Invoke(this, surface);
    }

    private void RaiseSettings(string stableId) =>
        SettingsRequested?.Invoke(this, SettingsCatalog.Find(stableId)?.StableId ?? stableId);
}
