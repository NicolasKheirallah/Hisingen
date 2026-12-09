using System.Globalization;
using System.Runtime.InteropServices;
using Hisingen.App.Platform;
using Hisingen.Domain;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace Hisingen.App.Views;

/// <summary>
/// Tray flyout. It owns a window and no live data: until a host supplies CompactReadouts every
/// figure reads Unavailable and the panel shows its no-car state. The panel never sends a
/// command itself; it raises requests (refresh, open the main window, a control card, a car
/// chip) and the host decides. It is borderless, topmost and kept out of the taskbar and
/// alt-tab. It takes focus when shown, so Escape closes it and losing activation (a click
/// anywhere else) dismisses it. Theme and native-window work is deferred until Show so
/// construction stays inert.
/// </summary>
public sealed partial class CompactPanelWindow : Window
{
    private const int GwlExStyle = -20;
    // A near-canvas fill keeps figures readable while the system material shows through.
    private const double AcrylicCanvasOpacity = 0.85;
    private static readonly nint WsExNoActivate = 0x08000000;
    private static readonly nint WsExToolWindow = 0x00000080;
    private static readonly IReadOnlySet<NowFeatureFlag> AllFeatures =
        new HashSet<NowFeatureFlag>(Enum.GetValues<NowFeatureFlag>());
    private static readonly IReadOnlySet<NowCapability> NoCapabilities =
        new HashSet<NowCapability>();

    private sealed record CompactControlCardParts(
        Button Button,
        TextBlock Title,
        TextBlock State,
        TextBlock Foot);

    private CompactReadouts readouts = CompactReadoutProjection.Project(null);
    private IReadOnlyDictionary<NowQuickControl, NowCommandRequest>? commandIntents;
    private NowVehicleSnapshot? controlSnapshot;
    private IReadOnlyList<NowQuickControl> selectedTrayControls = TrayQuickControls.Defaults;
    private readonly Dictionary<NowQuickControl, CompactControlCardParts> controlCards = [];
    private string controlCardSignature = string.Empty;
    private string chipSignature = string.Empty;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? ageTimer;
    private bool reducedMotion;
    private bool shown;
    private bool updateAvailable;
    private string contentDensity = "standard";
    private readonly List<TabRuntimeTab> compactTabs = [];
    private string tabSignature = string.Empty;
    private string activeTabKey = TabRef.Vehicle.StorageKey;
    private Func<IReadOnlyList<TrayAccessibilityActionDescriptor>>? trayActions;

    /// <summary>Raised when the reader dismisses the panel; the host closes the shell surface.</summary>
    public event Action? CloseRequested;

    /// <summary>Raised when the transient panel reports a loss of activation.</summary>
    public event Action? FocusLost;

    /// <summary>Raised by the refresh button and the Try Again row.</summary>
    public event Action? RefreshRequested;

    /// <summary>Raised by the header gear; the host opens the full Settings surface.</summary>
    public event Action? SettingsRequested;

    /// <summary>Raised by the foot row, the sign-in row and any card that cannot send on its own.</summary>
    public event Action? OpenExpandedRequested;

    /// <summary>Raised by a card whose control sends directly; the host runs the gated command path.</summary>
    public event Action<NowCommandRequest>? QuickControlRequested;

    /// <summary>Raised when a car chip other than the chosen one is pressed, with the host's car id.</summary>
    public event Action<string>? CarSelected;

    /// <summary>Raised by the footer update button; the host runs the packaged update check.</summary>
    public event Action? UpdateRequested;

    /// <summary>Raised by a compact tab that has no in-panel view, with its stored tab key.</summary>
    public event Action<string>? TabActivated;

    public CompactPanelWindow()
    {
        InitializeComponent();
        LocalizeChrome();
        ApplyContentDensity();
        Render();
        // Only subscribe here. ShowNear and an appearance flip set the requested theme on the
        // panel root; the shared Hisingen brushes then resolve for the new appearance.
        AppearanceService.GlobalAppearanceChanged += OnAppearanceChanged;
        Closed += OnClosed;
        Activated += OnActivated;
        PanelRoot.DoubleTapped += OnPanelDoubleTapped;
        PanelRoot.PointerPressed += OnPanelMiddlePressed;
        if (Content is UIElement root)
        {
            var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
            escape.Invoked += (_, args) =>
            {
                args.Handled = true;
                CloseRequested?.Invoke();
            };
            root.KeyboardAccelerators.Add(escape);
        }
    }

    /// <summary>Supplies the projected readouts; an absent reading stays unavailable.</summary>
    public void SetReadouts(
        CompactReadouts value,
        IReadOnlyDictionary<NowQuickControl, NowCommandRequest>? intents = null,
        NowVehicleSnapshot? controls = null,
        IReadOnlyList<NowQuickControl>? selectedControls = null)
    {
        readouts = value;
        commandIntents = intents ?? controls?.CommandIntents;
        controlSnapshot = controls;
        selectedTrayControls = TrayQuickControls.Normalize(selectedControls ?? TrayQuickControls.Defaults);
        Render();
    }

    internal void SetTrayActions(Func<IReadOnlyList<TrayAccessibilityActionDescriptor>> source)
    {
        trayActions = source;
        TrayActionsButton.Visibility = Visibility.Visible;
        AutomationProperties.SetAutomationId(TrayActionsButton, nameof(TrayActionsButton));
    }

    /// <summary>P2-02: the persistent update notice drives the footer button.</summary>
    public void SetUpdateAvailable(bool available)
    {
        if (updateAvailable == available)
        {
            return;
        }

        updateAvailable = available;
        Render();
    }

    /// <summary>P1-64: the stored panel content density, applied to the panel's own spacing.</summary>
    public void SetContentDensity(string? density)
    {
        var normalized = density is "compact" or "relaxed" ? density : "standard";
        if (string.Equals(normalized, contentDensity, StringComparison.Ordinal))
        {
            return;
        }

        contentDensity = normalized;
        ApplyContentDensity();
        Render();
    }

    /// <summary>
    /// P1-04: draws the reader's composed tab set. Now and Controls switch inside the panel;
    /// History, Info, Settings and custom tabs hand their stored key to the host.
    /// </summary>
    public void SetTabs(IReadOnlyList<TabRuntimeTab>? tabs)
    {
        var supplied = tabs ?? [];
        var signature = string.Join('|', supplied.Select(tab => tab.Ref.StorageKey + "\u001e" + tab.Title));
        if (string.Equals(signature, tabSignature, StringComparison.Ordinal))
        {
            return;
        }

        tabSignature = signature;
        compactTabs.Clear();
        compactTabs.AddRange(supplied);
        CompactTabs.Children.Clear();
        var style = StyleFor("HisUnderlinedChoiceStyle");
        foreach (var tab in compactTabs)
        {
            var button = new RadioButton
            {
                Content = tab.Title,
                Tag = tab.Ref.StorageKey,
                GroupName = "CompactTabs",
                IsChecked = string.Equals(tab.Ref.StorageKey, activeTabKey, StringComparison.Ordinal)
            };
            if (style is not null)
            {
                button.Style = style;
            }

            AutomationProperties.SetName(button, tab.Title);
            button.Click += CompactTabClick;
            CompactTabs.Children.Add(button);
        }

        if (!compactTabs.Any(tab => string.Equals(tab.Ref.StorageKey, activeTabKey, StringComparison.Ordinal)))
        {
            var fallback = compactTabs.FirstOrDefault(tab => tab.Ref.BuiltIn == BuiltInTab.Vehicle)
                ?? compactTabs.FirstOrDefault(tab => tab.Ref.BuiltIn == BuiltInTab.Controls)
                ?? compactTabs.FirstOrDefault();
            activeTabKey = fallback?.Ref.StorageKey ?? TabRef.Vehicle.StorageKey;
        }

        CompactTabs.Visibility = ToVisibility(compactTabs.Count > 1);
        Render();
    }

    private void CompactTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string key })
        {
            return;
        }

        var tab = compactTabs.FirstOrDefault(candidate =>
            string.Equals(candidate.Ref.StorageKey, key, StringComparison.Ordinal));
        if (tab is null)
        {
            return;
        }

        if (tab.Ref.BuiltIn is BuiltInTab.Vehicle or BuiltInTab.Controls)
        {
            activeTabKey = key;
            Render();
            return;
        }

        TabActivated?.Invoke(key);
    }

    private bool ControlsOnly => string.Equals(
        activeTabKey, TabRef.Controls.StorageKey, StringComparison.Ordinal);

    /// <summary>P1-64: compact/standard/relaxed change the spacing without touching the stored size.</summary>
    private void ApplyContentDensity()
    {
        var (padding, gap, cardHeight) = contentDensity switch
        {
            "compact" => (12d, 4d, 96d),
            "relaxed" => (20d, 12d, 124d),
            _ => (16d, 8d, 112d)
        };

        CarPanel.Margin = new Thickness(padding, gap, padding, 0);
        CarPanel.Spacing = gap;
        FreshnessLine.Margin = new Thickness(padding, gap, padding, 0);
        ControlsGrid.Margin = new Thickness(0, gap + 4, 0, 0);
        ControlsGrid.RowSpacing = gap;
        ControlsGrid.ColumnSpacing = gap;
        FooterGrid.Margin = new Thickness(padding, 0, padding, gap);
        CompactTabs.Margin = new Thickness(padding / 2, 0, padding / 2, gap / 2);
        foreach (var card in controlCards.Values)
        {
            card.Button.Height = cardHeight;
            card.Button.MinHeight = cardHeight;
            card.Button.Padding = new Thickness(contentDensity == "compact" ? 10 : 12);
        }
    }

    private void OnTrayActionsOpening(object sender, object args)
    {
        if (sender is not MenuFlyout menu)
        {
            return;
        }

        menu.Items.Clear();
        try
        {
            if (trayActions?.Invoke() is not { } actions)
            {
                return;
            }

            foreach (var action in actions)
            {
                var item = new MenuFlyoutItem { Text = action.Name, IsEnabled = action.Invoke is not null };
                AutomationProperties.SetAutomationId(item, nameof(TrayActionsButton) + "." + action.Id);
                AutomationProperties.SetHelpText(item, action.HelpText ?? string.Empty);
                if (action.Invoke is { } invoke)
                {
                    item.Click += (_, _) => DispatcherQueue.TryEnqueue(() => RunTrayAction(invoke));
                }
                menu.Items.Add(item);
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-actions", exception);
        }
    }

    private void RunTrayAction(Action invoke)
    {
        if (!shown)
        {
            return;
        }

        try
        {
            invoke();
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-action", exception);
        }
    }

    private static string Text(string uid, string fallback) => NowResources.Get(uid, "Text", fallback);

    private static string Show(SurfaceReadout reading) =>
        reading.HasValue ? reading.Value! : Text("CompactFlyoutUnavailable", "Unavailable");

    private static Visibility ToVisibility(bool condition) =>
        condition ? Visibility.Visible : Visibility.Collapsed;

    private static Brush BrushFor(string key, Windows.UI.Color fallback) =>
        Application.Current is { } app
            && app.Resources.TryGetValue(key, out var value)
            && value is Brush brush
            ? brush
            : new SolidColorBrush(fallback);

    private static Style? StyleFor(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Style : null;

    private static Brush Ink => BrushFor("HisingenInkBrush", Microsoft.UI.Colors.Black);

    private static Brush Muted => BrushFor("HisingenMutedBrush", Microsoft.UI.Colors.Gray);

    private static Brush Live => BrushFor("HisingenLiveBrush", Microsoft.UI.Colors.Goldenrod);

    /// <summary>Redraws every field from the current readouts. No figure survives a stale gate.</summary>
    private void Render()
    {
        try
        {
            var current = readouts;
            var hasCar = current.HasCar;
            var figureBrush = current.IsLastKnown ? Muted : Ink;

            NoCarPanel.Visibility = ToVisibility(!hasCar);
            CarPanel.Visibility = ToVisibility(hasCar);
            OpenRow.Visibility = ToVisibility(hasCar);
            SignInRow.Visibility = ToVisibility(!hasCar);
            RefreshButton.Visibility = ToVisibility(hasCar);

            RenderHeader(current);
            RenderFooter(current);
            var freshness = hasCar ? FreshnessText(current) : string.Empty;
            FreshnessLine.Text = freshness;
            FreshnessLine.Visibility = ToVisibility(freshness.Length > 0);
            if (!hasCar)
            {
                return;
            }

            var controlsOnly = ControlsOnly;
            FiguresGrid.Visibility = ToVisibility(!controlsOnly);
            ChargeLineGrid.Visibility = ToVisibility(!controlsOnly);
            SpecsBorder.Visibility = ToVisibility(!controlsOnly);

            BatteryFigure.Text = Show(current.Battery);
            RangeFigure.Text = Show(current.Range);
            BatteryFigure.Foreground = figureBrush;
            RangeFigure.Foreground = figureBrush;

            RenderChargeLine(current);
            RenderSpecs(current, figureBrush);

            ControlsGrid.Visibility = ToVisibility(!current.IsOffline);
            OfflinePanel.Visibility = ToVisibility(current.IsOffline);
            if (!current.IsOffline)
            {
                RenderCards(current);
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("compact-panel-render", exception);
        }
    }

    private void RenderHeader(CompactReadouts current)
    {
        var chips = current.HasCar && current.Cars.Count > 1;
        CarChips.Visibility = ToVisibility(chips);
        ModelText.Visibility = ToVisibility(!chips && current.HasCar && !string.IsNullOrEmpty(current.ModelName));
        ModelText.Text = current.ModelName ?? string.Empty;
        if (!chips)
        {
            chipSignature = string.Empty;
            CarChips.Children.Clear();
            return;
        }

        var signature = string.Join('\u001f', current.Cars.Select(car => car.Id + "\u001e" + car.Name))
            + "\u001f" + current.SelectedCarId;
        if (signature == chipSignature)
        {
            return;
        }

        chipSignature = signature;
        CarChips.Children.Clear();
        var style = StyleFor("HisUnderlinedChoiceStyle");
        foreach (var car in current.Cars)
        {
            var chip = new RadioButton
            {
                Content = car.Name,
                Tag = car.Id,
                GroupName = "CompactCars",
                IsChecked = string.Equals(car.Id, current.SelectedCarId, StringComparison.Ordinal)
            };
            if (style is not null)
            {
                chip.Style = style;
            }

            AutomationProperties.SetName(chip, car.Name);
            chip.Click += CarChipClick;
            CarChips.Children.Add(chip);
        }
    }

    /// <summary>"Live" appears only for a current charging reading; the update row is host state.</summary>
    private void RenderFooter(CompactReadouts current)
    {
        var live = current.HasCar && current.IsLiveCharging;
        LiveBadge.Visibility = ToVisibility(live);
        UpdateButton.Visibility = ToVisibility(current.HasCar && updateAvailable);
        FooterStatusRow.Visibility = ToVisibility(live || (current.HasCar && updateAvailable));
    }

    /// <summary>
    /// The 2px line shows the reported charge: ink at rest, the live colour while power flows,
    /// muted when the readings are last known. With no reported percentage only the track draws.
    /// A 1px tick marks the charge target while charging.
    /// </summary>
    private void RenderChargeLine(CompactReadouts current)
    {
        var fraction = current.BatteryPercent is { } percent ? Math.Clamp(percent, 0d, 100d) / 100d : 0d;
        ChargeDoneColumn.Width = new GridLength(fraction, GridUnitType.Star);
        ChargeRestColumn.Width = new GridLength(1d - fraction, GridUnitType.Star);
        ChargeLine.Fill = current.IsLastKnown ? Muted : current.IsLiveCharging ? Live : Ink;

        var tick = current.IsLiveCharging && current.TargetPercent is not null;
        TickGrid.Visibility = ToVisibility(tick);
        if (tick)
        {
            var goal = Math.Clamp(current.TargetPercent!.Value, 0d, 100d) / 100d;
            TickBeforeColumn.Width = new GridLength(goal, GridUnitType.Star);
            TickAfterColumn.Width = new GridLength(1d - goal, GridUnitType.Star);
        }
    }

    private void RenderSpecs(CompactReadouts current, Brush figureBrush)
    {
        var targetLabel = Text("PlanChargeTargetLabel", "Charge target");
        if (current.IsLiveCharging)
        {
            SetSpec(
                SpecOneValue, SpecOneLabel, Show(current.Power),
                Text("ChargingMiniPanelPowerLabel", "Power"), Muted);
            SetSpec(SpecTwoValue, SpecTwoLabel, Show(current.Target), targetLabel, figureBrush);
            var finish = current.Finish.HasValue;
            SpecThree.Visibility = ToVisibility(finish);
            ThirdSpecColumn.Width = finish ? new GridLength(1d, GridUnitType.Star) : new GridLength(0d);
            if (finish)
            {
                SetSpec(
                    SpecThreeValue, SpecThreeLabel, Show(current.Finish),
                    Text("CompactFlyoutFinishLabel", "Estimated finish"), Muted);
            }

            return;
        }

        SetSpec(
            SpecOneValue, SpecOneLabel, Show(current.Charge),
            Text("CompactPanelChargeStateLabel", "Charging state"), figureBrush);
        SetSpec(SpecTwoValue, SpecTwoLabel, Show(current.Target), targetLabel, figureBrush);
        var departure = current.Departure.HasValue;
        SpecThree.Visibility = ToVisibility(departure);
        ThirdSpecColumn.Width = departure ? new GridLength(1d, GridUnitType.Star) : new GridLength(0d);
        if (departure)
        {
            SetSpec(
                SpecThreeValue, SpecThreeLabel, Show(current.Departure),
                Text("CompactFlyoutDepartureLabel", "Departure"), figureBrush);
        }
    }

    private static void SetSpec(TextBlock value, TextBlock label, string text, string caption, Brush brush)
    {
        value.Text = text;
        value.Foreground = brush;
        label.Text = caption;
    }

    private void RenderCards(CompactReadouts current)
    {
        var controls = ApplicableControls();
        ControlsGrid.Visibility = ToVisibility(controls.Count > 0);
        EnsureControlCards(controls);
        foreach (var control in controls)
        {
            RenderControlCard(current, control, controlCards[control]);
        }
    }

    private IReadOnlyList<NowQuickControl> ApplicableControls()
    {
        if (controlSnapshot is not { } snapshot)
        {
            return NowQuickControls.Defaults;
        }

        return NowQuickControls.Applicable(
            selectedTrayControls,
            snapshot.EnabledFeatures ?? AllFeatures,
            snapshot.Placement.Vehicle is { HasElectricRange: true },
            snapshot.Capabilities ?? NoCapabilities,
            snapshot.SupportsTrunkControl);
    }

    private void EnsureControlCards(IReadOnlyList<NowQuickControl> controls)
    {
        var signature = string.Join(',', controls);
        if (signature == controlCardSignature)
        {
            return;
        }

        controlCardSignature = signature;
        controlCards.Clear();
        ControlsGrid.Children.Clear();
        ControlsGrid.RowDefinitions.Clear();
        ControlsGrid.ColumnDefinitions.Clear();

        for (var column = 0; column < Math.Min(3, Math.Max(1, controls.Count)); column++)
        {
            ControlsGrid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });
        }

        var rows = (controls.Count + 2) / 3;
        for (var row = 0; row < rows; row++)
        {
            ControlsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var index = 0; index < controls.Count; index++)
        {
            var control = controls[index];
            var parts = BuildControlCard(control);
            Grid.SetColumn(parts.Button, index % 3);
            Grid.SetRow(parts.Button, index / 3);
            ControlsGrid.Children.Add(parts.Button);
            controlCards[control] = parts;
        }
    }

    private CompactControlCardParts BuildControlCard(NowQuickControl control)
    {
        var title = new TextBlock
        {
            Style = StyleFor(AppStrings.Get(
                "CompactFlyoutCardTitleStyle", "HisCardTitleTextStyle")),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        var icon = new FontIcon
        {
            FontSize = 16,
            Glyph = IconGlyph(control)
        };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);

        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(icon, 1);
        head.Children.Add(title);
        head.Children.Add(icon);

        var state = new TextBlock
        {
            FontSize = 16,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var foot = new TextBlock
        {
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };

        var content = new Grid { RowSpacing = 6 };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(state, 1);
        Grid.SetRow(foot, 2);
        content.Children.Add(head);
        content.Children.Add(state);
        content.Children.Add(foot);

        var button = new Button
        {
            Tag = control,
            MinHeight = 112,
            Height = 112,
            Padding = new Thickness(12),
            Content = content,
            Style = StyleFor(AppStrings.Get(
                "CompactFlyoutControlStyle", "HisCompactControlCardStyle"))
        };
        button.Click += CardClick;
        return new CompactControlCardParts(button, title, state, foot);
    }

    /// <summary>
    /// A compact card uses the same projected state and command intent as Now. It never widens the
    /// authorization or capability boundary; a card without a request opens Now instead.
    /// </summary>
    private void RenderControlCard(
        CompactReadouts current,
        NowQuickControl control,
        CompactControlCardParts parts)
    {
        var title = NowPage.Title(control);
        var detail = ControlDetail(control);
        var (state, missing) = ControlState(current, control);
        var active = !current.IsLastKnown && ((detail?.IsActive ?? false)
            || (control == NowQuickControl.Charging && current.IsLiveCharging));
        var feedback = controlSnapshot?.ControlFeedback?.GetValueOrDefault(control);
        var foot = commandIntents?.GetValueOrDefault(control) is { } intent
            ? CompactCommandLabel(intent) + " →"
            : !string.IsNullOrWhiteSpace(feedback)
                ? feedback!.Trim()
                : active && !string.IsNullOrWhiteSpace(detail?.SubText)
                    ? detail!.SubText!.Trim()
                    : !active && controlSnapshot is not null
                        ? Text("CompactFlyoutOpenNow", "Open Now") + " →"
                        : CompactFallbackVerb(current, control);

        parts.Title.Text = title;
        parts.State.Text = state;
        parts.State.ClearValue(TextBlock.ForegroundProperty);
        if (missing)
        {
            parts.State.Foreground = Muted;
        }

        parts.Foot.Text = foot;
        parts.Foot.Visibility = ToVisibility(foot.Length > 0);

        var style = StyleFor(active
            ? AppStrings.Get(
                "CompactFlyoutActiveControlStyle", "HisActiveCompactControlCardStyle")
            : AppStrings.Get(
                "CompactFlyoutControlStyle", "HisCompactControlCardStyle"));
        if (style is not null && !ReferenceEquals(parts.Button.Style, style))
        {
            parts.Button.Style = style;
        }

        var name = $"{title}, {state}";
        AutomationProperties.SetName(
            parts.Button,
            foot.Length > 0 ? $"{name}, {foot.TrimEnd(' ', '→')}" : name);
        AutomationProperties.SetHelpText(
            parts.Button,
            commandIntents?.ContainsKey(control) == true
                ? Text("NowControlHelp.reported", "Available to use")
                : Text("CompactFlyoutOpenHisingen", "Open Hisingen"));
    }

    private NowControlDetail? ControlDetail(NowQuickControl control)
    {
        return controlSnapshot?.ControlDetails is { } details
            && details.TryGetValue(control, out var detail)
                ? detail
                : null;
    }

    private (string Text, bool Missing) ControlState(CompactReadouts current, NowQuickControl control)
    {
        if (controlSnapshot?.ControlStates is { } states
            && states.TryGetValue(control, out var supplied)
            && !string.IsNullOrWhiteSpace(supplied))
        {
            return (supplied.Trim(), false);
        }

        if (control == NowQuickControl.Charging && controlSnapshot?.ChargingStateText is { Length: > 0 } charging)
        {
            return (charging.Trim(), false);
        }

        return control switch
        {
            NowQuickControl.Locks when current.IsLocked is { } locked =>
                (locked
                    ? Text("CompactFlyoutLocked", "Locked")
                    : Text("CompactFlyoutUnlocked", "Unlocked"), false),
            NowQuickControl.Climate when current.ClimateActive is { } running =>
                (running
                    ? Text("CompactFlyoutClimateRunning", "Running")
                    : Text("CompactFlyoutClimateOff", "Off"), false),
            NowQuickControl.Charging => current.Charge.HasValue
                ? (Show(current.Charge), false)
                : (Text("CompactFlyoutUnavailable", "Unavailable"), true),
            NowQuickControl.ChargeLimit => current.Target.HasValue
                ? (Show(current.Target), false)
                : (Text("CompactFlyoutUnavailable", "Unavailable"), true),
            NowQuickControl.Locate when commandIntents?.ContainsKey(control) == true =>
                (Text("CompactFlyoutReady", "Ready"), false),
            _ => (Text("CompactFlyoutUnavailable", "Unavailable"), true)
        };
    }

    private string CompactFallbackVerb(CompactReadouts current, NowQuickControl control)
    {
        var verb = control switch
        {
            NowQuickControl.Locks => current.LockVerb,
            NowQuickControl.Climate => current.ClimateVerb,
            NowQuickControl.Charging => current.ChargingVerb,
            _ => CompactControlVerb.None
        };
        return verb == CompactControlVerb.None
            ? string.Empty
            : Text("CompactFlyoutOpenNow", "Open Now") + " →";
    }

    private static string IconGlyph(NowQuickControl control) => control switch
    {
        NowQuickControl.Locks => "\uE72E",
        NowQuickControl.Climate => "\uE706",
        NowQuickControl.Charging => "\uE83E",
        NowQuickControl.ChargeLimit => "\uE83F",
        NowQuickControl.CurrentLimit => "\uE9D2",
        NowQuickControl.AirCleaning => "\uE895",
        NowQuickControl.Windows => "\uE7C3",
        NowQuickControl.Locate => "\uE767",
        NowQuickControl.Tailgate => "\uE812",
        _ => "\uE712"
    };

    private static string CompactCommandLabel(NowCommandRequest request) =>
        AppStrings.Get($"RemoteCommand.{request.Command}", request.Command.ToString());

    /// <summary>"Checked 3 min ago" from the shared reading age, or the last known time when stale.</summary>
    private static string FreshnessText(CompactReadouts current)
    {
        var culture = CultureInfo.CurrentCulture;
        if (current.IsLastKnown)
        {
            return current.CheckedAtClock is { } at
                ? string.Format(
                    culture,
                    Text("CompactFlyoutLastKnownAt", "Last known readings · {0}"),
                    at)
                : Text("CompactFlyoutLastKnown", "Last known readings");
        }

        return current.CheckedAt is { } checkedAt
            ? string.Format(culture, Text("CompactFlyoutChecked", "Checked {0}"), HumanAge(DateTimeOffset.UtcNow - checkedAt))
            : string.Empty;
    }

    private static string HumanAge(TimeSpan age)
    {
        var culture = CultureInfo.CurrentCulture;
        var minutes = Math.Max(0, (int)age.TotalMinutes);
        var text = minutes < 1
            ? NowResources.Get("CarAgeNow", "Just now")
            : minutes < 60
                ? string.Format(culture, NowResources.Get("CarAgeMinutes", "{0} min ago"), minutes)
                : minutes < 1440
                    ? string.Format(culture, NowResources.Get("CarAgeHours", "{0} h ago"), minutes / 60)
                    : string.Format(culture, NowResources.Get("CarAgeDays", "{0} d ago"), minutes / 1440);
        return text.Length > 0 ? char.ToLower(text[0], culture) + text[1..] : text;
    }

    private void LocalizeChrome()
    {
        try
        {
            var refresh = Text("CompactFlyoutRefresh", "Refresh");
            AutomationProperties.SetName(RefreshButton, refresh);
            ToolTipService.SetToolTip(RefreshButton, refresh);
            AutomationProperties.SetName(PanelRoot, NowResources.Get("Tab.Now.Header", "Now"));

            NoCarTitle.Text = Text("CompactFlyoutNoCar", "No car yet");
            NoCarDetail.Text = Text(
                "CompactFlyoutNoCarDetail",
                "Sign in to your car account to see battery, range and controls here.");
            BatteryLabel.Text = Text("NowBatteryLabel", "Battery");
            RangeLabel.Text = Text("NowRangeLabel", "Estimated Range");
            OfflineNotice.Text = Text(
                "CompactFlyoutOfflineNotice",
                "Hisingen can't reach the car service. Controls return when it answers.");
            TryAgainText.Text = Text("CompactFlyoutTryAgain", "Try Again");
            OpenText.Text = Text("CompactFlyoutOpenHisingen", "Open Hisingen");
            TrayActionsButton.Content = AppStrings.Get("TrayMenuQuickControls", "Quick Controls");
            SignInText.Text = Text("CompactFlyoutSignIn", "Sign in");
            SignInDetail.Text = Text("CompactFlyoutSignInDetail", "Opens Hisingen");
            LiveText.Text = Text("CompactFlyoutLive", "Live");
            UpdateText.Text = Text("CompactFlyoutUpdate", "Update available");
            AutomationProperties.SetName(LiveBadge, LiveText.Text);
            AutomationProperties.SetName(UpdateButton, UpdateText.Text);
            AutomationProperties.SetHelpText(UpdateButton,
                Text("CompactFlyoutUpdateHelp", "Check for and install a Hisingen update"));
            AutomationProperties.SetName(OpenRow, OpenText.Text);
            AutomationProperties.SetName(SignInRow, SignInText.Text + ", " + SignInDetail.Text);
            AutomationProperties.SetName(TryAgainRow, TryAgainText.Text);
        }
        catch (Exception exception)
        {
            StartupLog.Write("compact-panel-resources", exception);
        }
    }

    public void SetReducedMotion(bool reduced) => reducedMotion = reduced;

    /// <summary>Shows at physical-pixel bounds the shell has already clamped to a work area.</summary>
    public void ShowNear(RectInt32 bounds)
    {
        try
        {
            ApplyTheme();
            Render();
            var presenter = OverlappedPresenter.Create();
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
            AppWindow.SetPresenter(presenter);
            AppWindow.IsShownInSwitchers = false;
            ApplyToolWindowStyle();
            AppWindow.MoveAndResize(bounds);
            AppWindow.Show();
            shown = true;
            StartAgeTimer();
            Reveal();
            TakeFocus();
        }
        catch (Exception exception)
        {
            StartupLog.Write("compact-panel-show", exception);
        }
    }

    public void HidePanel()
    {
        if (!shown)
        {
            return;
        }

        // Cleared first: hiding deactivates the window, and that must not read as a click-away.
        shown = false;
        ageTimer?.Stop();
        try
        {
            AppWindow.Hide();
        }
        catch (Exception exception)
        {
            StartupLog.Write("compact-panel-hide", exception);
        }
    }

    /// <summary>
    /// Brings the panel to the foreground and puts keyboard focus inside it, so Escape reaches the
    /// panel and a click anywhere else deactivates it.
    /// </summary>
    private void TakeFocus()
    {
        try
        {
            Activate();
            SetForegroundWindow(WindowNative.GetWindowHandle(this));
            (readouts.HasCar ? RefreshButton : (Control)SignInRow).Focus(FocusState.Programmatic);
        }
        catch (Exception exception)
        {
            StartupLog.Write("compact-panel-focus", exception);
        }
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (shown && args.WindowActivationState == WindowActivationState.Deactivated)
        {
            FocusLost?.Invoke();
        }
    }

    private void RefreshClick(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();

    private void SettingsClick(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();

    private void UpdateClick(object sender, RoutedEventArgs e) => UpdateRequested?.Invoke();

    private void OpenClick(object sender, RoutedEventArgs e) => OpenExpandedRequested?.Invoke();

    /// <summary>The documented double-click gesture expands; a double-click on a control keeps its action.</summary>
    private void OnPanelDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (IsInteractive(e.OriginalSource as DependencyObject))
        {
            return;
        }

        e.Handled = true;
        OpenExpandedRequested?.Invoke();
    }

    /// <summary>Middle-click is the panel's explicit close gesture, independent of focus-loss behavior.</summary>
    private void OnPanelMiddlePressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(PanelRoot).Properties.PointerUpdateKind
            != PointerUpdateKind.MiddleButtonPressed)
        {
            return;
        }

        e.Handled = true;
        CloseRequested?.Invoke();
    }

    private static bool IsInteractive(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is Button or RadioButton)
            {
                return true;
            }

            node = VisualTreeHelper.GetParent(node);
        }

        return false;
    }

    /// <summary>
    /// Only a projected command can run from a card. Otherwise the card opens the main window.
    /// </summary>
    private void CardClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: NowQuickControl control } && commandIntents?.GetValueOrDefault(control) is { } intent
            && readouts.SelectedCarId is { Length: > 0 } vehicleId)
        {
            QuickControlRequested?.Invoke(intent with { VehicleId = vehicleId });
            return;
        }

        OpenExpandedRequested?.Invoke();
    }

    private void CarChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string id }
            && !string.Equals(id, readouts.SelectedCarId, StringComparison.Ordinal))
        {
            CarSelected?.Invoke(id);
        }
    }

    /// <summary>Keeps "Checked 3 min ago" honest while the panel stays open.</summary>
    private void StartAgeTimer()
    {
        try
        {
            ageTimer ??= Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()?.CreateTimer();
            if (ageTimer is null)
            {
                return;
            }

            ageTimer.Interval = TimeSpan.FromSeconds(30);
            ageTimer.Tick -= OnAgeTick;
            ageTimer.Tick += OnAgeTick;
            ageTimer.Start();
        }
        catch (Exception exception)
        {
            StartupLog.Write("compact-panel-age", exception);
        }
    }

    private void OnAgeTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (shown)
        {
            Render();
        }
    }

    private void ApplyTheme(AppearanceSnapshot? snapshot = null)
    {
        try
        {
            // One published snapshot keeps high contrast and the in-app preference coherent with
            // the app. The brushes themselves are the shared ones the main window keeps current;
            // the requested theme switches the theme dictionaries under this root.
            var appearance = snapshot ?? AppearanceService.Published;
            PanelRoot.RequestedTheme = appearance.HighContrast
                ? ElementTheme.Default
                : appearance.Dark ? ElementTheme.Dark : ElementTheme.Light;

            // Contrast themes resolve through system resources, and Windows drops acrylic in
            // battery saver. Both cases take the solid fill; the material itself carries no accent.
            var solid = BackdropPolicy.UseSolid(appearance.HighContrast, appearance.BatterySaver);
            PanelCanvasFill.Opacity = 1;
            SystemBackdrop = solid ? null : new DesktopAcrylicBackdrop();
            if (!solid)
            {
                PanelCanvasFill.Opacity = AcrylicCanvasOpacity;
            }

            Render();
        }
        catch (Exception exception)
        {
            StartupLog.Write("compact-panel-theme", exception);
        }
    }

    private void OnAppearanceChanged(object? sender, AppearanceSnapshot snapshot)
    {
        var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        if (queue is not null && !queue.HasThreadAccess)
        {
            queue.TryEnqueue(() => ApplyTheme(snapshot));
            return;
        }

        ApplyTheme(snapshot);
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        ageTimer?.Stop();
        AppearanceService.GlobalAppearanceChanged -= OnAppearanceChanged;
    }

    /// <summary>The only motion in this surface is a short reveal; reduced motion resolves it.</summary>
    private void Reveal()
    {
        if (reducedMotion)
        {
            PanelRoot.Opacity = 1;
            return;
        }

        try
        {
            var fade = new DoubleAnimation
            {
                From = 0d,
                To = 1d,
                Duration = TimeSpan.FromMilliseconds(140)
            };
            Storyboard.SetTarget(fade, PanelRoot);
            Storyboard.SetTargetProperty(fade, "Opacity");
            var storyboard = new Storyboard();
            storyboard.Children.Add(fade);
            storyboard.Begin();
        }
        catch (Exception exception)
        {
            StartupLog.Write("compact-panel-motion", exception);
            PanelRoot.Opacity = 1;
        }
    }

    /// <summary>Keeps the panel out of alt-tab; it must stay activatable so click-away can dismiss it.</summary>
    private void ApplyToolWindowStyle()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var style = GetWindowLongPtr(hwnd, GwlExStyle);
        var desired = (style & ~WsExNoActivate) | WsExToolWindow;
        if (style != desired)
        {
            SetWindowLongPtr(hwnd, GwlExStyle, desired);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);
}
