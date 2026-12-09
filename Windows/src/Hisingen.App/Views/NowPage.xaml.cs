using System.Globalization;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;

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
    double? NumericValue = null);

public sealed record NowChargingMetric(ChargingStat Stat, string Label, string Value);

public sealed record NowChargingDetail(
    string? Status,
    double? BatteryPercentage,
    string? BatteryText,
    int? TargetPercentage,
    string? TargetText,
    IReadOnlyList<NowChargingMetric> Metrics,
    string? LastSessionText);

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
    Uri? Link = null, bool HasReading = true, NowChargingDetail? Charging = null);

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
    string FirstReading = "battery");

/// <summary>A tile's intent for the shell to dispatch. The view never sends a command itself.</summary>
public sealed record NowCommandRequest(
    NowQuickControl Control,
    CommandCase Command,
    IReadOnlyDictionary<string, string> Parameters,
    bool RequiresValue,
    string? VehicleId = null,
    IntegerRange? NumericRange = null);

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
        redactSensitive = value?.PrivacyRedaction ?? false;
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
        ExtraReceiptCards.Children.Clear();
        foreach (var receipt in receipts.Skip(1))
        {
            var card = new CommandReceiptCard
            {
                ViewModel = receipt,
                ReducedMotion = reducedMotion
            };
            WireReceiptCard(card);
            ExtraReceiptCards.Children.Add(card);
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
        RenderIdentity();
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

        FreshnessLine.Text = ComposeFreshness(current);
        FreshnessLine.Visibility = Visible(FreshnessLine.Text.Length > 0);

        // "Reported" is the normal state and draws nothing; only a reason the reader must see is written.
        var reason = NowStatusPresentation.ComputeReason(current, placement, features);
        StatusLine.Text = reason == "reported" ? string.Empty : StatusText(reason);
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
        WeatherDetail.Text = weather.HasValue ? ComposeWeather(current) : Text("NowReadingUnavailable", "Reading unavailable");
        WeatherDetail.Visibility = Visible(WeatherDetail.Text.Length > 0);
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
        AttentionRows.Children.Clear();
        var show = attention.HasValue && Placed(current, TabItemId.VehicleAttention);
        AttentionNotice.Visibility = Visible(show);
        if (!show)
        {
            return;
        }

        var openLabel = Text("NowAttentionOpenCarLabel.Text", "Open in Car");
        foreach (var row in NowAttentionPresentation.Decode(current.AttentionText))
        {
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
            if (!Placed(current, item) || availability is not (NowCardAvailability.Drawable or NowCardAvailability.NotReported)
                || (kind == NowCardKind.Location && redactSensitive))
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
                && SameCharging(previous.Card.Charging, card.Charging))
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
            }
            else
            {
                var heading = new TextBlock { Text = card.Heading, TextWrapping = TextWrapping.Wrap };
                AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
                if (Application.Current.Resources.TryGetValue("HisSectionHeadingTextStyle", out var style))
                {
                    heading.Style = style as Style;
                }

                panel.Children.Add(heading);
                if (card.Lines.Count > 0)
                {
                    panel.Children.Add(new ItemsControl
                    {
                        ItemsSource = summary ? card.Lines.Take(1).ToArray() : card.Lines.ToArray(),
                        ItemsPanel = DetailLinesPanel("DetailLinesPanel", "detail lines panel"),
                        ItemTemplate = DetailLineTemplate("DetailLineTemplate", "detail line template")
                    });
                }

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

                if (!summary && card.Link is { } link)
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

        foreach (var item in current.Layout ?? TabCatalog.DefaultItems(BuiltInTab.Vehicle))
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
        view.Apply(
            card.Heading,
            charging,
            summary,
            current.ChargingState.IsActivelyCharging() && !current.IsCached && !current.IsOffline && !current.IsStale,
            current.IsCached || current.IsOffline || current.IsStale,
            reducedMotion,
            destination is not null ? DestinationLabel(destination.Value) : null,
            Text("NowBatteryLabel.Text", "Battery"),
            Text("ChargingMiniPanelChargeLine.AutomationProperties.Name", "Charging progress"));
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
            && left.Metrics.SequenceEqual(right.Metrics);
    }

    private ItemsPanelTemplate DetailLinesPanel(string key, string fallback) =>
        (ItemsPanelTemplate)Resources[key];

    private DataTemplate DetailLineTemplate(string key, string fallback) =>
        (DataTemplate)Resources[key];

    private readonly Dictionary<TabItemId, (NowDetailCard Card, bool Summary, StackPanel Panel)> renderedDetails = [];

    private static bool Placed(NowVehicleSnapshot current, TabItemId item) => current.Layout?.Contains(item) ?? true;

    private static TabItemId CardItem(NowCardKind kind) => kind.VehicleItem();

    private void RenderGarage(NowVehicleSnapshot current)
    {
        GarageCars.Children.Clear();
        if (!Placed(current, TabItemId.VehicleSwitcher) || current.Cars is not { Count: > 1 } cars)
        {
            GarageScroll.Visibility = Visibility.Collapsed;
            return;
        }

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
            stale ? Colors.Gray : current.ChargingState.IsActivelyCharging()
                ? Windows.UI.Color.FromArgb(0xFF, 0xB5, 0x77, 0x0F)
                : Colors.Black);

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
    /// Only capability-compatible cards draw. State-only cards may remain as a disabled reading;
    /// every other blocked card is hidden. No command is sent from a blocked tile.
    /// </summary>
    private void RenderControls(NowVehicleSnapshot current, IReadOnlySet<NowFeatureFlag> features)
    {
        var capabilities = current.Capabilities ?? NoCapabilities;
        var chosen = current.ChosenControls ?? NowQuickControls.All;
        var canonical = chosen.Distinct().ToArray();
        // The grid arranges its child collection in order; move the chosen cards to match the
        // reader's saved order instead of leaving the XAML declaration order.
        var target = 0;
        foreach (var control in canonical)
        {
            if (!controlCards.TryGetValue(control, out var card)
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
        var applicable = FunctionalUxPresentation.VisibleNowControls(
            canonical,
            features,
            current.Placement.Vehicle is { HasElectricRange: true },
            capabilities,
            current.SupportsTrunkControl).ToHashSet();
        var visibleCount = 0;
        var entranceIndex = 0;

        var notReported = Text("NowStatusNotReported.Text", "Not reported");
        foreach (var control in canonical)
        {
            var card = controlCards[control];
            var draws = applicable.Contains(control);
            if (!draws)
            {
                card.SetShown(false);
            }

            if (draws)
            {
                visibleCount++;
            }

            NowControlDetail? detail = null;
            current.ControlDetails?.TryGetValue(control, out detail);

            var title = Title(control);
            var reason = BlockReason(control, current, features, applicable);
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
                canEdit ? current.CommandIntents?.GetValueOrDefault(control)?.NumericRange : null);
            if (draws)
            {
                card.SetShown(true, entranceIndex++);
            }
        }
        ControlsGrid.Visibility = Visible(visibleCount > 0);
    }

    /// <summary>The single reason a tile cannot act, never a guessed state.</summary>
    private static string? BlockReason(
        NowQuickControl control,
        NowVehicleSnapshot current,
        IReadOnlySet<NowFeatureFlag> features,
        IReadOnlySet<NowQuickControl> applicable)
    {
        if (applicable.Contains(control))
        {
            return null;
        }

        if (!current.IsSignedIn)
        {
            return Text("NowControlHelp.not-signed-in", "Sign in to use this control");
        }

        if (!(current.ChosenControls ?? NowQuickControls.All).Contains(control))
        {
            return Text("NowControlHelp.not-chosen", "Not in your chosen controls");
        }

        if (!features.Contains(control.Feature())
            && control is not (NowQuickControl.Locks or NowQuickControl.Climate))
        {
            return Text("NowControlHelp.switched-off", "Switched off in Settings");
        }

        if (!current.Placement.Vehicle.HasValue)
        {
            return Text("NowControlHelp.not-reported", "Not reported by the car");
        }

        return Text("NowControlHelp.unsupported", "Not supported by this car");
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

        StageTopLeftBadges.Children.Clear();
        StageTopRightBadges.Children.Clear();
        AddStageBadge(StageTopLeftBadges, model, modelPosition, "top-left-overlay");
        AddStageBadge(StageTopLeftBadges, plate, platePosition, "top-left-overlay");
        AddStageBadge(StageTopRightBadges, model, modelPosition, "top-right-overlay");
        AddStageBadge(StageTopRightBadges, plate, platePosition, "top-right-overlay");
        StageTopLeftBadges.Visibility = Visible(StageTopLeftBadges.Children.Count > 0);
        StageTopRightBadges.Visibility = Visible(StageTopRightBadges.Children.Count > 0);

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
            : new SolidColorBrush(fallback);

    /// <summary>A short crossfade says something changed; reduced motion resolves in place.</summary>
    private void PlayRefreshCue()
    {
        refreshCue?.Stop();
        if (reducedMotion || !NowMotion.AnimationsEnabled || !IsLoaded)
        {
            ContentPanel.Opacity = 1d;
            return;
        }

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
