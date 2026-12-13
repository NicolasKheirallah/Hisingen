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

/// <summary>One label/figure row in a compact Plan or Car tab. Absent figures simply do not draw.</summary>
public sealed record CompactTabLine(string Label, string Value);

/// <summary>Read-only Plan subset drawn in the compact panel; editing stays in the app.</summary>
public sealed record CompactPlanData(
    IReadOnlyList<CompactTabLine> Lines,
    string? PlannerStatusText = null,
    bool IsLastKnown = false);

/// <summary>One recent charging session in the compact Log tab.</summary>
public sealed record CompactLogSessionRow(string DateText, string EnergyText, string? CostText = null);

/// <summary>Read-only Log subset: period totals, recent sessions and a battery line.</summary>
public sealed record CompactLogData(
    string? PeriodLabel,
    string? EnergyText,
    string? CostText,
    IReadOnlyList<CompactLogSessionRow> Sessions,
    string? BatteryLine = null,
    bool IsLastKnown = false);

/// <summary>Read-only Car subset: hero figures and one-line summaries.</summary>
public sealed record CompactCarData(IReadOnlyList<CompactTabLine> Lines, bool IsLastKnown = false);

/// <summary>The per-tab models the host supplies for the in-panel Plan/Log/Car tabs.</summary>
public sealed record CompactTabData(
    CompactPlanData? Plan = null,
    CompactLogData? Log = null,
    CompactCarData? Car = null);

/// <summary>Which content the compact panel renders for the checked tab.</summary>
internal enum CompactTabContent
{
    Now,
    Plan,
    Log,
    Car
}

/// <summary>
/// Tray flyout. It owns a window and no live data: until a host supplies CompactReadouts every
/// figure reads Unavailable and the panel shows its no-car state. The panel never sends a
/// command itself; it raises requests (refresh, open the main window, a control card, a car
/// chip) and the host decides. It is borderless, topmost and kept out of the taskbar and
/// alt-tab. It takes focus when shown, so Escape closes it and losing activation (a click
/// anywhere else) dismisses it. Theme and native-window work is deferred until Show so
/// construction stays inert.
/// </summary>
public sealed partial class CompactPanelWindow : Window, ICompactPanel
{
    private const int GwlExStyle = -20;
    private const uint WmKeyDown = 0x0100;
    private const nuint EscapeSubclassId = 4;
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
        TextBlock Foot)
    {
        // Last applied values (agent 77 pattern from NowControlCard): a projection that
        // hands this card identical inputs must not rewrite text, foreground or the
        // automation name/help, each of which invalidates layout or UIA on the panel.
        public string? AppliedTitle { get; set; }
        public string? AppliedState { get; set; }
        public bool? AppliedStateMissing { get; set; }
        public string? AppliedFoot { get; set; }
        public string? AppliedName { get; set; }
        public string? AppliedHelp { get; set; }
    }

    private CompactReadouts readouts = CompactReadoutProjection.Project(null);
    private CompactTabData? tabData;
    private string planSignature = string.Empty;
    private string logSignature = string.Empty;
    private string carSignature = string.Empty;
    private IReadOnlyDictionary<NowQuickControl, NowCommandRequest>? commandIntents;
    private NowVehicleSnapshot? controlSnapshot;
    private IReadOnlyDictionary<NowQuickControl, NowQuickControlCatalogEntry> catalogByControl =
        new Dictionary<NowQuickControl, NowQuickControlCatalogEntry>();
    private readonly Dictionary<NowQuickControl, CompactControlCardParts> controlCards = [];
    private string controlCardSignature = string.Empty;
    private string chipSignature = string.Empty;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? ageTimer;
    private bool renderQueued;
    private bool renderStale = true;
    private bool presenterApplied;
    private AppearanceSnapshot? appliedAppearance;
    private string? renderedSignature;
    private bool reducedMotion;
    private bool shown;
    private SubclassProcedure? escapeProcedure;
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

    /// <summary>Raised by an open affordance while the panel is showing a car. The host routes
    /// this to the signed-in shell (Now), never to onboarding or a sign-in page.</summary>
    public event Action? OpenSignedInShellRequested;

    /// <summary>Raised by a card whose control sends directly; the host runs the gated command path.</summary>
    public event Action<NowCommandRequest>? QuickControlRequested;

    /// <summary>Raised when a car chip other than the chosen one is pressed, with the host's car id.</summary>
    public event Action<string>? CarSelected;

    /// <summary>Raised by the footer update button; the host runs the packaged update check.</summary>
    public event Action? UpdateRequested;

    /// <summary>Raised by an explicit expand (Settings/custom tab, Open in app, a Log row),
    /// with its stored tab key. In-panel Plan/Log/Car presses never raise this.</summary>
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
        PanelRoot.GotFocus += OnPanelGotFocus;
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

        // Escape must close on the first press wherever focus sits in the panel: before the
        // accelerator pass here, and on the top-level window in OnPanelMessage when keyboard
        // focus has not reached the XAML content yet.
        PanelRoot.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Escape)
            {
                args.Handled = true;
                CloseRequested?.Invoke();
            }
        };
        PanelRoot.Loaded += (_, _) => FocusDefaultControl();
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
        // selectedControls is retained for host compatibility; drawing always uses the
        // snapshot's full Now catalog (see CompactCatalogFor), never the tray subset.
        _ = selectedControls;
        // While hidden the values are only stashed: ShowNear renders the latest stash,
        // so a hidden panel pays no layout/render pass per projection.
        if (shown)
        {
            RequestRender();
        }
    }

    /// <summary>Supplies the read-only Plan/Log/Car models; a missing model draws Unavailable.</summary>
    public void SetTabData(CompactTabData? data)
    {
        tabData = data;
        // The Plan/Log/Car signatures are deliberately NOT reset here: each renderer
        // already rebuilds only when its signature changes, so resetting on every
        // projection forced full line-stack rebuilds (and a full Render) per Present
        // even when the tab data was identical. Hidden panels only stash, as above.
        if (shown)
        {
            RequestRender();
        }
    }

    /// <summary>The in-panel content for a built-in tab; Settings/custom fall back to Now.</summary>
    internal static CompactTabContent ContentFor(BuiltInTab? builtIn) => builtIn switch
    {
        BuiltInTab.Controls => CompactTabContent.Plan,
        BuiltInTab.History => CompactTabContent.Log,
        BuiltInTab.Info => CompactTabContent.Car,
        _ => CompactTabContent.Now
    };

    private CompactTabContent ActiveContent => ContentFor(
        compactTabs.FirstOrDefault(tab =>
            string.Equals(tab.Ref.StorageKey, activeTabKey, StringComparison.Ordinal))?.Ref.BuiltIn);

    /// <summary>
    /// The UIA name PanelRoot announces: the active tab's own title, so the panel root does
    /// not keep announcing "Now" while Plan, Log or Car content is showing. With no active
    /// tab title, the rendered content's heading names it. The automation id stays the
    /// stable <c>PanelRoot</c> element name.
    /// </summary>
    internal static string PanelRootNameFor(CompactTabContent content, string? activeTabTitle) =>
        !string.IsNullOrWhiteSpace(activeTabTitle)
            ? activeTabTitle
            : content switch
            {
                CompactTabContent.Plan => Text("CompactPlanHeading", "Plan"),
                CompactTabContent.Log => Text("CompactLogHeading", "Log"),
                CompactTabContent.Car => Text("CompactCarHeading", "Car"),
                _ => NowResources.Get("Tab.Now.Header", "Now")
            };

    private void UpdatePanelRootName()
    {
        var activeTitle = compactTabs.FirstOrDefault(tab =>
            string.Equals(tab.Ref.StorageKey, activeTabKey, StringComparison.Ordinal))?.Title;
        AutomationProperties.SetName(PanelRoot, PanelRootNameFor(ActiveContent, activeTitle));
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
        if (shown)
        {
            RequestRender();
        }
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
        if (shown)
        {
            RequestRender();
        }
    }

    /// <summary>
    /// P1-04: draws the reader's composed tab set. Now, Plan, Log and Car switch content
    /// inside the panel; Settings and custom tabs hand their stored key to the host, which
    /// expands the main window at that tab (see
    /// <see cref="CompactPanelController.SwitchesInPlaceTab"/>).
    /// </summary>
    public void SetTabs(IReadOnlyList<TabRuntimeTab>? tabs)
    {
        var supplied = tabs ?? [];
        var signature = string.Join('|', supplied.Select(tab => tab.Ref.StorageKey + "\u001e" + tab.Title));
        if (string.Equals(signature, tabSignature, StringComparison.Ordinal))
        {
            // The tab set is unchanged, but a delegated click may have moved the checked
            // state off activeTabKey. activeTabKey is the single source of truth.
            SyncCompactTabCheckedState();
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

        // Buttons were created against the pre-fallback activeTabKey; resync so the checked
        // tab always matches the tab whose content is rendered.
        SyncCompactTabCheckedState();
        CompactTabs.Visibility = ToVisibility(compactTabs.Count > 1);
        if (shown)
        {
            RequestRender();
        }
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
            SyncCompactTabCheckedState();
            return;
        }

        if (CompactPanelController.SwitchesInPlaceTab(tab.Ref.BuiltIn))
        {
            // In place: the checked tab and the rendered content move together inside
            // the panel; the main window does not open.
            activeTabKey = key;
            Render();
            return;
        }

        TabActivated?.Invoke(key);
        // Delegated tabs render in the main window; the panel content did not change, so
        // restore the checked state to activeTabKey (the click checked the delegated tab).
        SyncCompactTabCheckedState();
    }

    /// <summary>activeTabKey owns the truth: exactly its RadioButton, if present, is checked.</summary>
    private void SyncCompactTabCheckedState()
    {
        foreach (var button in CompactTabs.Children.OfType<RadioButton>())
        {
            var desired = string.Equals(
                button.Tag as string, activeTabKey, StringComparison.Ordinal);
            if (button.IsChecked != desired)
            {
                button.IsChecked = desired;
            }
        }
    }

    /// <summary>An explicit expand affordance inside a tab (Open in app, a Log session row).</summary>
    private void ExpandAtTab(string? storageKey)
    {
        var destination = CompactPanelController.DelegatedTabKey(storageKey);
        if (destination is not null)
        {
            TabActivated?.Invoke(destination);
        }
    }

    private void OpenTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string key })
        {
            ExpandAtTab(key);
        }
    }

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
        // Bottom inset inside the scroll extent, so the last row scrolls fully clear
        // of the foot's Open bar instead of ending flush under its hairline.
        PanelScrollContent.Margin = new Thickness(0, 0, 0, padding);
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

    private static Brush BrushFor(string key) =>
        Application.Current is { } app
            && app.Resources.TryGetValue(key, out var value)
            && value is Brush brush
            ? brush
            : ThemeFallbackColors.Brush(key);

    private static Style? StyleFor(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Style : null;

    private static Brush Ink => BrushFor("HisingenInkBrush");

    private static Brush Muted => BrushFor("HisingenMutedBrush");

    private static Brush Live => BrushFor("HisingenLiveBrush");

    /// <summary>
    /// Redraws every field from the current readouts, then records the data signature just
    /// drawn so a later projection carrying identical panel data can skip the redraw. User
    /// gestures (show, tab switch, theme) call this directly; host projections go through
    /// <see cref="RequestRender"/> instead.
    /// </summary>
    private void Render()
    {
        RenderNow();
        renderedSignature = CurrentRenderSignature();
        renderStale = false;
    }

    /// <summary>
    /// Whether a show must redraw: always until the first render under the current theme,
    /// otherwise only when the stashed data signature differs from the drawn one.
    /// </summary>
    internal static bool ShowNeedsRender(bool renderStale, string currentSignature, string? renderedSignature) =>
        renderStale || !string.Equals(currentSignature, renderedSignature, StringComparison.Ordinal);

    /// <summary>
    /// Whether an appearance snapshot needs the theme/backdrop work: only when it differs from
    /// the one already applied. Recreating the acrylic backdrop on every show was a large
    /// share of the panel-open time.
    /// </summary>
    internal static bool AppearanceNeedsApply(AppearanceSnapshot? applied, AppearanceSnapshot next) =>
        applied is not { } current || current != next;

    /// <summary>
    /// Coalesces host projections into one low-priority render. A single Present used to run
    /// two full renders back to back (SetReadouts, then SetTabData), and enrich presents that
    /// leave every panel figure unchanged re-rendered the whole panel anyway; while the panel
    /// sits open and idle that perpetual work is the panel's entire CPU cost. Data the panel
    /// actually draws is part of <see cref="RenderSignature"/>, so charging-live updates still
    /// land on the next render, at the existing present cadence.
    /// </summary>
    private void RequestRender()
    {
        if (!shown || renderQueued)
        {
            return;
        }

        renderQueued = true;
        if (DispatcherQueue is { } queue && queue.TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, RenderIfChanged))
        {
            return;
        }

        renderQueued = false;
        RenderIfChanged();
    }

    private void RenderIfChanged()
    {
        renderQueued = false;
        if (!shown)
        {
            return;
        }

        if (string.Equals(CurrentRenderSignature(), renderedSignature, StringComparison.Ordinal))
        {
            return;
        }

        Render();
    }

    private string CurrentRenderSignature() => RenderSignature(
        readouts, tabData, commandIntents, controlSnapshot, updateAvailable, contentDensity, activeTabKey, tabSignature);

    /// <summary>
    /// Every value <see cref="Render"/> draws from, in one string: the readout figures and
    /// flags, the cars and tabs, the Plan/Log/Car lines, and the control-card inputs (catalog
    /// gates, per-control state/feedback/detail/intent). Two projections with the same
    /// signature draw the same panel, so the second can be skipped whole. Chrome localization
    /// is construction-time and theme flips render directly, so neither belongs here.
    /// </summary>
    internal static string RenderSignature(
        CompactReadouts readouts,
        CompactTabData? tabData,
        IReadOnlyDictionary<NowQuickControl, NowCommandRequest>? intents,
        NowVehicleSnapshot? controls,
        bool updateAvailable,
        string contentDensity,
        string activeTabKey,
        string tabSignature)
    {
        var parts = new List<string>
        {
            activeTabKey,
            tabSignature,
            updateAvailable ? "update" : string.Empty,
            contentDensity,
            Readout(readouts.Battery),
            Readout(readouts.Charge),
            Readout(readouts.Target),
            Readout(readouts.Power),
            Readout(readouts.Range),
            Readout(readouts.Departure),
            Readout(readouts.Finish),
            readouts.BatteryPercent?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            readouts.TargetPercent?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            readouts.ModelName ?? string.Empty,
            readouts.SelectedCarId ?? string.Empty,
            string.Join(",", readouts.Cars.Select(car => car.Id + "=" + car.Name)),
            readouts.IsLastKnown ? "last" : string.Empty,
            readouts.IsStale ? "stale" : string.Empty,
            readouts.IsOffline ? "offline" : string.Empty,
            readouts.CheckedAt?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            readouts.CheckedAtClock ?? string.Empty,
            readouts.IsLocked?.ToString() ?? string.Empty,
            readouts.ClimateActive?.ToString() ?? string.Empty,
            readouts.LockVerb.ToString(),
            readouts.ClimateVerb.ToString(),
            readouts.ChargingVerb.ToString(),
            TabDataSignature(tabData),
            ControlsSignature(controls, intents)
        };
        return string.Join("\u001f", parts);
    }

    private static string Readout(SurfaceReadout readout) =>
        readout.State + ":" + (readout.Value ?? string.Empty);

    private static string TabDataSignature(CompactTabData? data)
    {
        if (data is null)
        {
            return "null";
        }

        var plan = data.Plan is { } planData
            ? LinesSignature(planData.Lines) + "|" + (planData.PlannerStatusText ?? string.Empty)
                + "|" + planData.IsLastKnown
            : "null";
        var log = data.Log is { } logData
            ? (logData.PeriodLabel ?? string.Empty) + "|" + (logData.EnergyText ?? string.Empty)
                + "|" + (logData.CostText ?? string.Empty) + "|" + (logData.BatteryLine ?? string.Empty)
                + "|" + logData.IsLastKnown + "|"
                + string.Join(";", logData.Sessions.Select(row =>
                    row.DateText + "=" + row.EnergyText + "=" + (row.CostText ?? string.Empty)))
            : "null";
        var car = data.Car is { } carData
            ? LinesSignature(carData.Lines) + "|" + carData.IsLastKnown
            : "null";
        return plan + "\u001e" + log + "\u001e" + car;
    }

    /// <summary>
    /// The control-card inputs <see cref="RenderCards"/> and <see cref="RenderControlCard"/>
    /// read: catalog gates, command availability, and the per-control state, feedback, detail
    /// and intent text. Keep this in step with those readers; a field they start reading must
    /// join the signature or its change would be skipped.
    /// </summary>
    private static string ControlsSignature(
        NowVehicleSnapshot? controls,
        IReadOnlyDictionary<NowQuickControl, NowCommandRequest>? intents)
    {
        var intentText = intents is null
            ? "null"
            : string.Join(";", intents
                .OrderBy(pair => (int)pair.Key)
                .Select(pair => pair.Key + "=" + pair.Value.Command));
        if (controls is null)
        {
            return "null|" + intentText;
        }

        var chosen = controls.ChosenControls is null
            ? "null"
            : string.Join(",", controls.ChosenControls);
        var features = controls.EnabledFeatures is null
            ? "null"
            : string.Join(",", controls.EnabledFeatures.OrderBy(value => (int)value));
        var capabilities = controls.Capabilities is null
            ? "null"
            : string.Join(",", controls.Capabilities.OrderBy(value => (int)value));
        var states = controls.ControlStates is null
            ? "null"
            : string.Join(";", controls.ControlStates
                .OrderBy(pair => (int)pair.Key)
                .Select(pair => pair.Key + "=" + pair.Value));
        var feedback = controls.ControlFeedback is null
            ? "null"
            : string.Join(";", controls.ControlFeedback
                .OrderBy(pair => (int)pair.Key)
                .Select(pair => pair.Key + "=" + pair.Value));
        var details = controls.ControlDetails is null
            ? "null"
            : string.Join(";", controls.ControlDetails
                .OrderBy(pair => (int)pair.Key)
                .Select(pair => pair.Key + "=" + pair.Value.IsActive + "/"
                    + pair.Value.SubText + "/" + pair.Value.BlockReason));
        return string.Join("|",
            chosen,
            features,
            capabilities,
            controls.SupportsTrunkControl.ToString(),
            controls.Placement.Vehicle.HasValue.ToString(),
            (controls.Placement.Vehicle is { HasElectricRange: true }).ToString(),
            controls.IsSignedIn.ToString(),
            controls.IsCached.ToString(),
            controls.IsOffline.ToString(),
            controls.IsStale.ToString(),
            controls.CommandsBusy.ToString(),
            controls.CommandDiscoveryError ?? string.Empty,
            controls.ChargingState.ToString(),
            controls.ChargingStateText ?? string.Empty,
            states,
            feedback,
            details,
            intentText);
    }

    private void RenderNow()
    {
        try
        {
            var current = readouts;
            var hasCar = current.HasCar;
            var figureBrush = current.IsLastKnown ? Muted : Ink;

            var content = ActiveContent;
            UpdatePanelRootName();
            NoCarPanel.Visibility = ToVisibility(!hasCar);
            CarPanel.Visibility = ToVisibility(hasCar && content == CompactTabContent.Now);
            PlanTabPanel.Visibility = ToVisibility(hasCar && content == CompactTabContent.Plan);
            LogTabPanel.Visibility = ToVisibility(hasCar && content == CompactTabContent.Log);
            CarTabPanel.Visibility = ToVisibility(hasCar && content == CompactTabContent.Car);
            OpenRow.Visibility = ToVisibility(hasCar);
            SignInRow.Visibility = ToVisibility(!hasCar);
            RefreshButton.Visibility = ToVisibility(hasCar);

            RenderHeader(current);
            RenderFooter(current);
            var freshness = hasCar ? FreshnessText(current) : string.Empty;
            if (!string.Equals(FreshnessLine.Text, freshness, StringComparison.Ordinal))
            {
                FreshnessLine.Text = freshness;
            }

            FreshnessLine.Visibility = ToVisibility(freshness.Length > 0);
            if (!hasCar)
            {
                return;
            }

            FiguresGrid.Visibility = Visibility.Visible;
            ChargeLineGrid.Visibility = Visibility.Visible;
            SpecsBorder.Visibility = Visibility.Visible;
            RenderPlanTab();
            RenderLogTab();
            RenderCarTab();

            // Data-change only: rewriting identical text/brushes on every projection
            // invalidated the figures even when nothing about the car had changed.
            var batteryText = Show(current.Battery);
            if (!string.Equals(BatteryFigure.Text, batteryText, StringComparison.Ordinal))
            {
                BatteryFigure.Text = batteryText;
            }

            var rangeText = Show(current.Range);
            if (!string.Equals(RangeFigure.Text, rangeText, StringComparison.Ordinal))
            {
                RangeFigure.Text = rangeText;
            }

            if (!ReferenceEquals(BatteryFigure.Foreground, figureBrush))
            {
                BatteryFigure.Foreground = figureBrush;
            }

            if (!ReferenceEquals(RangeFigure.Foreground, figureBrush))
            {
                RangeFigure.Foreground = figureBrush;
            }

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
        var modelName = current.ModelName ?? string.Empty;
        if (!string.Equals(ModelText.Text, modelName, StringComparison.Ordinal))
        {
            ModelText.Text = modelName;
        }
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
    private double? appliedChargeFraction;
    private double? appliedTickGoal;

    private void RenderChargeLine(CompactReadouts current)
    {
        var fraction = current.BatteryPercent is { } percent ? Math.Clamp(percent, 0d, 100d) / 100d : 0d;
        // Star widths drive an arrange of the line grid; only rewrite them when the
        // fraction actually moved (an unchanged projection used to re-arrange it).
        if (appliedChargeFraction != fraction)
        {
            appliedChargeFraction = fraction;
            ChargeDoneColumn.Width = new GridLength(fraction, GridUnitType.Star);
            ChargeRestColumn.Width = new GridLength(1d - fraction, GridUnitType.Star);
        }

        var fill = current.IsLastKnown ? Muted : current.IsLiveCharging ? Live : Ink;
        if (!ReferenceEquals(ChargeLine.Fill, fill))
        {
            ChargeLine.Fill = fill;
        }

        var tick = current.IsLiveCharging && current.TargetPercent is not null;
        TickGrid.Visibility = ToVisibility(tick);
        if (tick)
        {
            var goal = Math.Clamp(current.TargetPercent!.Value, 0d, 100d) / 100d;
            if (appliedTickGoal != goal)
            {
                appliedTickGoal = goal;
                TickBeforeColumn.Width = new GridLength(goal, GridUnitType.Star);
                TickAfterColumn.Width = new GridLength(1d - goal, GridUnitType.Star);
            }
        }
        else
        {
            appliedTickGoal = null;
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
        if (!string.Equals(value.Text, text, StringComparison.Ordinal))
        {
            value.Text = text;
        }

        if (!ReferenceEquals(value.Foreground, brush))
        {
            value.Foreground = brush;
        }

        if (!string.Equals(label.Text, caption, StringComparison.Ordinal))
        {
            label.Text = caption;
        }
    }

    private UIElement TabLineElement(CompactTabLine line)
    {
        var value = new TextBlock
        {
            Text = line.Value,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        if (StyleFor("HisValueTextStyle") is { } valueStyle)
        {
            value.Style = valueStyle;
        }

        var label = new TextBlock { Text = line.Label };
        if (StyleFor("HisLabelTextStyle") is { } labelStyle)
        {
            label.Style = labelStyle;
        }

        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(value);
        stack.Children.Add(label);
        return stack;
    }

    private void FillLines(StackPanel host, IReadOnlyList<CompactTabLine> lines)
    {
        host.Children.Clear();
        if (lines.Count == 0)
        {
            host.Children.Add(TabLineElement(new CompactTabLine(
                string.Empty, Text("CompactFlyoutUnavailable", "Unavailable"))));
            return;
        }

        foreach (var line in lines)
        {
            host.Children.Add(TabLineElement(line));
        }
    }

    private static string LinesSignature(IReadOnlyList<CompactTabLine> lines) =>
        string.Join('\u001f', lines.Select(line => line.Label + "\u001e" + line.Value));

    private string TabStatusText(string? extra, bool isLastKnown)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(extra))
        {
            parts.Add(extra.Trim());
        }

        if (isLastKnown)
        {
            parts.Add(Text("CompactFlyoutLastKnown", "Last known readings"));
        }

        return string.Join(" \u00B7 ", parts);
    }

    private void RenderPlanTab()
    {
        PlanOpenButton.Tag = TabRef.Controls.StorageKey;
        var data = tabData?.Plan;
        var status = TabStatusText(data?.PlannerStatusText, data?.IsLastKnown ?? readouts.IsLastKnown);
        PlanStatusLine.Text = status;
        PlanStatusLine.Visibility = ToVisibility(status.Length > 0);

        var lines = data?.Lines ?? [];
        var signature = LinesSignature(lines) + "\u001f" + status;
        if (string.Equals(signature, planSignature, StringComparison.Ordinal))
        {
            return;
        }

        planSignature = signature;
        FillLines(PlanLines, lines);
    }

    private void RenderLogTab()
    {
        LogOpenButton.Tag = TabRef.History.StorageKey;
        var data = tabData?.Log;
        var era = data?.IsLastKnown ?? readouts.IsLastKnown;
        var status = TabStatusText(data?.PeriodLabel, era);
        LogStatusLine.Text = status;
        LogStatusLine.Visibility = ToVisibility(status.Length > 0);

        var totals = new List<CompactTabLine>();
        if (!string.IsNullOrWhiteSpace(data?.EnergyText))
        {
            totals.Add(new CompactTabLine(
                Text("LogEnergyLabel.Text", "Energy charged"), data!.EnergyText!.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(data?.CostText))
        {
            totals.Add(new CompactTabLine(
                Text("LogCostLabel.Text", "Charging cost"), data!.CostText!.Trim()));
        }

        var sessions = data?.Sessions ?? [];
        var signature = LinesSignature(totals) + "\u001f" + status + "\u001f"
            + string.Join('\u001f', sessions.Select(row => row.DateText + "\u001e" + row.EnergyText + "\u001e" + row.CostText))
            + "\u001f" + (data?.BatteryLine ?? string.Empty);
        if (!string.Equals(signature, logSignature, StringComparison.Ordinal))
        {
            logSignature = signature;
            FillLines(LogTotals, totals);
            LogSessions.Children.Clear();
            foreach (var row in sessions)
            {
                LogSessions.Children.Add(LogSessionButton(row));
            }
        }

        LogBatteryLine.Text = data?.BatteryLine?.Trim() ?? string.Empty;
        LogBatteryLine.Visibility = ToVisibility(LogBatteryLine.Text.Length > 0);
    }

    private Button LogSessionButton(CompactLogSessionRow row)
    {
        var stack = new StackPanel { Spacing = 2 };
        var date = new TextBlock { Text = row.DateText, TextWrapping = TextWrapping.NoWrap };
        if (StyleFor("HisLabelTextStyle") is { } labelStyle)
        {
            date.Style = labelStyle;
        }

        var energy = new TextBlock
        {
            Text = row.EnergyText,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        if (StyleFor("HisValueTextStyle") is { } valueStyle)
        {
            energy.Style = valueStyle;
        }

        stack.Children.Add(date);
        stack.Children.Add(energy);
        if (!string.IsNullOrWhiteSpace(row.CostText))
        {
            var cost = new TextBlock { Text = row.CostText.Trim(), TextWrapping = TextWrapping.NoWrap };
            if (StyleFor("HisLabelTextStyle") is { } costStyle)
            {
                cost.Style = costStyle;
            }

            stack.Children.Add(cost);
        }

        var button = new Button
        {
            Content = stack,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        if (StyleFor("HisNavigationRowStyle") is { } rowStyle)
        {
            button.Style = rowStyle;
        }

        AutomationProperties.SetName(
            button,
            string.Join(", ", new[] { row.DateText, row.EnergyText, row.CostText }
                .Where(part => !string.IsNullOrWhiteSpace(part))));
        button.Click += (_, _) => ExpandAtTab(TabRef.History.StorageKey);
        return button;
    }

    private void RenderCarTab()
    {
        CarOpenButton.Tag = TabRef.Info.StorageKey;
        var data = tabData?.Car;
        var status = TabStatusText(null, data?.IsLastKnown ?? readouts.IsLastKnown);
        CarStatusLine.Text = status;
        CarStatusLine.Visibility = ToVisibility(status.Length > 0);

        var lines = data?.Lines ?? [];
        var signature = LinesSignature(lines) + "\u001f" + status;
        if (string.Equals(signature, carSignature, StringComparison.Ordinal))
        {
            return;
        }

        carSignature = signature;
        FillLines(CarLines, lines);
    }

    private void RenderCards(CompactReadouts current)
    {
        var catalog = CompactCatalogFor(controlSnapshot);
        var byControl = new Dictionary<NowQuickControl, NowQuickControlCatalogEntry>(catalog.Count);
        foreach (var entry in catalog)
        {
            byControl[entry.Control] = entry;
        }

        catalogByControl = byControl;
        var controls = catalog.Select(entry => entry.Control).ToArray();
        ControlsGrid.Visibility = ToVisibility(controls.Length > 0);
        EnsureControlCards(controls);
        foreach (var entry in catalog)
        {
            RenderControlCard(current, entry, controlCards[entry.Control]);
        }
    }

    /// <summary>
    /// The full control catalog the compact panel draws: the same
    /// <see cref="NowQuickControls.Catalog"/>Now draws from the snapshot's chosen controls,
    /// so every control renders (chosen first) and blocked ones draw disabled with their
    /// reason instead of silently vanishing. Drawing never makes a control executable;
    /// only an Available entry with a command intent can send (see CardClick).
    /// </summary>
    internal static IReadOnlyList<NowQuickControlCatalogEntry> CompactCatalogFor(
        NowVehicleSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return NowQuickControls.Catalog(
                NowQuickControls.All, AllFeatures, hasElectricRange: false,
                NoCapabilities, supportsTrunkControl: false);
        }

        return NowQuickControls.Catalog(
            snapshot.ChosenControls ?? NowQuickControls.All,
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

        // State and the foot's reason/verb wrap to two lines at compact card widths
        // instead of ellipsizing on one line; trimming only past the second line. The
        // card keeps its fixed height and the content grid's star row absorbs the
        // wrapped lines, so the grid rows and scroll extent are unchanged.
        var state = new TextBlock
        {
            FontSize = 16,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var foot = new TextBlock
        {
            FontSize = 12,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap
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
        NowQuickControlCatalogEntry entry,
        CompactControlCardParts parts)
    {
        var control = entry.Control;
        var title = NowPage.Title(control);
        var detail = ControlDetail(control);
        var (state, missing) = ControlState(current, control);
        var active = entry.Availability == NowQuickControlAvailability.Available
            && !current.IsLastKnown && ((detail?.IsActive ?? false)
            || (control == NowQuickControl.Charging && current.IsLiveCharging));
        var feedback = controlSnapshot?.ControlFeedback?.GetValueOrDefault(control);
        var intent = commandIntents?.GetValueOrDefault(control);
        // Only an Available catalog entry with a command intent can act, exactly as on
        // Now; a busy command set shows the pending reason instead of the verb.
        var executable = entry.Availability == NowQuickControlAvailability.Available
            && intent is not null
            && !(controlSnapshot?.CommandsBusy ?? false);
        // P2-9: a blocked control shows its specific reason in place of the verb,
        // mirroring NowControlCard, for every availability class (see CompactBlockReasonFor).
        // The arrow and the click still open Now.
        var blockedReason = executable
            ? null
            : CompactBlockReasonFor(
                entry,
                CompactBlockedReasonText(detail),
                hasSnapshot: controlSnapshot is not null,
                isSignedIn: controlSnapshot?.IsSignedIn ?? false,
                commandsBusy: controlSnapshot?.CommandsBusy ?? false,
                discoveryError: controlSnapshot?.CommandDiscoveryError,
                chargingActivelyCharging:
                    controlSnapshot?.ChargingState.IsActivelyCharging() ?? false,
                needsFreshReading: controlSnapshot is { } snapshot
                    && (snapshot.IsCached || snapshot.IsOffline || snapshot.IsStale),
                featureEnabled: controlSnapshot is null
                    || (controlSnapshot.EnabledFeatures ?? AllFeatures).Contains(control.Feature()),
                hasReportedVehicle: controlSnapshot?.Placement.Vehicle.HasValue ?? false);
        var foot = executable
            ? CompactCommandLabel(intent!) + " →"
            : blockedReason is not null
                ? blockedReason + " →"
                : !string.IsNullOrWhiteSpace(feedback)
                    ? feedback!.Trim()
                    : active && !string.IsNullOrWhiteSpace(detail?.SubText)
                        ? detail!.SubText!.Trim()
                        : !active && controlSnapshot is not null
                            ? Text("CompactFlyoutOpenNow", "Open Now") + " →"
                            : CompactFallbackVerb(current, control);

        // Data-change only, per card: identical projections must not churn text,
        // foreground or automation on every Present (see CompactControlCardParts).
        if (!string.Equals(parts.AppliedTitle, title, StringComparison.Ordinal))
        {
            parts.AppliedTitle = title;
            parts.Title.Text = title;
        }

        if (!string.Equals(parts.AppliedState, state, StringComparison.Ordinal))
        {
            parts.AppliedState = state;
            parts.State.Text = state;
        }

        if (parts.AppliedStateMissing != missing)
        {
            parts.AppliedStateMissing = missing;
            parts.State.ClearValue(TextBlock.ForegroundProperty);
            if (missing)
            {
                parts.State.Foreground = Muted;
            }
        }

        if (!string.Equals(parts.AppliedFoot, foot, StringComparison.Ordinal))
        {
            parts.AppliedFoot = foot;
            parts.Foot.Text = foot;
            parts.Foot.Visibility = ToVisibility(foot.Length > 0);
        }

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
        var appliedName = foot.Length > 0 ? $"{name}, {foot.TrimEnd(' ', '→')}" : name;
        if (!string.Equals(parts.AppliedName, appliedName, StringComparison.Ordinal))
        {
            parts.AppliedName = appliedName;
            AutomationProperties.SetName(parts.Button, appliedName);
        }

        var appliedHelp = executable
            ? Text("NowControlHelp.reported", "Available to use")
            : blockedReason ?? Text("CompactFlyoutOpenHisingen", "Open Hisingen");
        if (!string.Equals(parts.AppliedHelp, appliedHelp, StringComparison.Ordinal))
        {
            parts.AppliedHelp = appliedHelp;
            AutomationProperties.SetHelpText(parts.Button, appliedHelp);
        }
    }

    /// <summary>
    /// The single reason a compact card cannot act, mirroring NowPage's BlockReason and its
    /// available-but-no-intent synthesis for every availability class: not-chosen,
    /// feature-off, unsupported capability, not-supported and signed-out name their catalog
    /// gate; an available control without an intent names the pending/discovery/schedule/
    /// stale/producer gate that withheld it, then the generic authorization line. A card
    /// with no snapshot at all keeps only the producer's reason (the pre-catalog behaviour).
    /// </summary>
    internal static string? CompactBlockReasonFor(
        NowQuickControlCatalogEntry entry,
        string? detailReason,
        bool hasSnapshot,
        bool isSignedIn,
        bool commandsBusy,
        string? discoveryError,
        bool chargingActivelyCharging,
        bool needsFreshReading,
        bool featureEnabled,
        bool hasReportedVehicle)
    {
        if (!hasSnapshot)
        {
            return detailReason;
        }

        if (!isSignedIn)
        {
            return Text("NowControlHelp.not-signed-in", "Sign in to use this control");
        }

        if (entry.Availability != NowQuickControlAvailability.Available)
        {
            return entry.Availability switch
            {
                NowQuickControlAvailability.NotChosen =>
                    Text("NowControlHelp.not-chosen", "Not in your chosen controls"),
                NowQuickControlAvailability.FeatureOff =>
                    Text("NowControlHelp.switched-off", "Switched off in Settings"),
                NowQuickControlAvailability.UnsupportedCapability when !hasReportedVehicle =>
                    Text("NowControlHelp.not-reported", "Not reported by the car"),
                _ => Text("NowControlHelp.unsupported", "Not supported by this car")
            };
        }

        if (commandsBusy)
        {
            return Text("NowControlCommandPending",
                "Another vehicle command is still pending. Check its status before trying again.");
        }

        if (!string.IsNullOrWhiteSpace(discoveryError))
        {
            return discoveryError;
        }

        if (entry.Control == NowQuickControl.Charging && chargingActivelyCharging)
        {
            return Text("NowControlChargingNeedsOverride",
                "Charging follows the car's schedule. Resume is available after a remote charge override.");
        }

        if (needsFreshReading)
        {
            return Text("NowControlNeedsFreshReading", "Refresh the car to use this control");
        }

        if (detailReason is not null)
        {
            return detailReason;
        }

        if (!featureEnabled)
        {
            return Text("NowControlHelp.switched-off", "Switched off in Settings");
        }

        return Text("NowControlNeedsAuthorizationOrReading",
            "Check remote command authorization and the car's latest reading");
    }

    /// <summary>
    /// The projection's specific reason this control got no intent, trimmed verbatim as
    /// the Now card shows it; null when the detail carries no usable reason.
    /// </summary>
    internal static string? CompactBlockedReasonText(NowControlDetail? detail) =>
        detail?.BlockReason?.Trim() is { Length: > 0 } reason ? reason : null;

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
            UpdatePanelRootName();

            NoCarTitle.Text = Text("CompactFlyoutNoCar", "No car yet");
            NoCarDetail.Text = Text(
                "CompactFlyoutNoCarDetail",
                "Sign in to your car account to see battery, range and controls here.");
            BatteryLabel.Text = Text("NowBatteryLabel", "Battery");
            RangeLabel.Text = Text("NowRangeLabel", "Estimated Range");
            PlanHeading.Text = Text("CompactPlanHeading", "Plan");
            LogHeading.Text = Text("CompactLogHeading", "Log");
            CarHeading.Text = Text("CompactCarHeading", "Car");
            var openInApp = Text("CompactOpenInApp", "Open in app");
            PlanOpenText.Text = openInApp;
            LogOpenText.Text = openInApp;
            CarOpenText.Text = openInApp;
            AutomationProperties.SetName(PlanOpenButton, openInApp);
            AutomationProperties.SetName(LogOpenButton, openInApp);
            AutomationProperties.SetName(CarOpenButton, openInApp);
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
            // The window is pre-created hidden and reused, so a show only does what changed
            // since the last one: the theme/backdrop when the appearance moved, the render when
            // the stashed data or theme differ from what is already drawn, and the presenter
            // exactly once. Everything else stays as the previous show left it.
            ApplyTheme();
            if (ShowNeedsRender(renderStale, CurrentRenderSignature(), renderedSignature))
            {
                Render();
            }
            else
            {
                UpdateFreshnessLine();
            }

            if (!presenterApplied)
            {
                var presenter = OverlappedPresenter.Create();
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = false;
                presenter.IsAlwaysOnTop = true;
                AppWindow.SetPresenter(presenter);
                AppWindow.IsShownInSwitchers = false;
                presenterApplied = true;
            }

            ApplyToolWindowStyle();
            InstallEscapeHandler();
            MonitorProbe.MoveAndResize(AppWindow, bounds);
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
            if (!FocusDefaultControl())
            {
                // The first show can run before the content accepts focus.
                DispatcherQueue.TryEnqueue(
                    Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => FocusDefaultControl());
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("compact-panel-focus", exception);
        }
    }

    private bool FocusDefaultControl() =>
        shown && (readouts.HasCar ? RefreshButton : (Control)SignInRow).Focus(FocusState.Programmatic);

    private void InstallEscapeHandler()
    {
        if (escapeProcedure is not null)
        {
            return;
        }

        escapeProcedure = OnPanelMessage;
        if (!SetWindowSubclass(WindowNative.GetWindowHandle(this), escapeProcedure, EscapeSubclassId, 0))
        {
            escapeProcedure = null;
        }
    }

    private nint OnPanelMessage(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference)
    {
        if (message == WmKeyDown && wParam == (nuint)VirtualKey.Escape && shown)
        {
            CloseRequested?.Invoke();
            return 0;
        }

        return DefSubclassProc(window, message, wParam, lParam);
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

    /// <summary>The Open row expects the signed-in shell only while the panel is showing a
    /// car; the no-car sign-in row keeps the generic open, where the host decides by the
    /// account state (shell when connected, onboarding when there is no account).</summary>
    internal static bool CompactOpenExpectsSignedInShell(bool hasCar) => hasCar;

    private void RequestOpenExpanded()
    {
        if (CompactOpenExpectsSignedInShell(readouts.HasCar))
        {
            OpenSignedInShellRequested?.Invoke();
            return;
        }

        OpenExpandedRequested?.Invoke();
    }

    private void OpenClick(object sender, RoutedEventArgs e) => RequestOpenExpanded();

    /// <summary>The documented double-click gesture expands; a double-click on a control keeps its action.</summary>
    private void OnPanelDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (IsInteractive(e.OriginalSource as DependencyObject))
        {
            return;
        }

        e.Handled = true;
        RequestOpenExpanded();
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

    /// <summary>
    /// A tabbable row below the fold (the offline Try Again row, a control card, a chip)
    /// must scroll into view when keyboard focus lands on it; the panel's ScrollViewers
    /// do not guarantee that on their own. An already-visible element is unaffected
    /// (BringIntoView no-ops), matching the StartBringIntoView pattern used elsewhere.
    /// </summary>
    private void OnPanelGotFocus(object sender, RoutedEventArgs e)
    {
        try
        {
            if (e.OriginalSource is UIElement focused)
            {
                focused.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("compact-panel-focus-scroll", exception);
        }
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
    /// Only an Available catalog entry with a projected command can run from a card,
    /// exactly as on Now; every other card opens the main window instead of sending.
    /// </summary>
    private void CardClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: NowQuickControl control }
            && catalogByControl.TryGetValue(control, out var entry)
            && entry.Availability == NowQuickControlAvailability.Available
            && commandIntents?.GetValueOrDefault(control) is { } intent
            && readouts.SelectedCarId is { Length: > 0 } vehicleId)
        {
            QuickControlRequested?.Invoke(intent with { VehicleId = vehicleId });
            return;
        }

        RequestOpenExpanded();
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
        if (!shown)
        {
            return;
        }

        // The freshness line is the only time-dependent text in the panel, so the
        // 30 s age tick updates just it instead of re-rendering every figure, spec
        // and card. Data changes still arrive promptly through Present/SetReadouts.
        UpdateFreshnessLine();
    }

    private void UpdateFreshnessLine()
    {
        var freshness = readouts.HasCar ? FreshnessText(readouts) : string.Empty;
        if (!string.Equals(FreshnessLine.Text, freshness, StringComparison.Ordinal))
        {
            FreshnessLine.Text = freshness;
        }

        var visibility = ToVisibility(freshness.Length > 0);
        if (FreshnessLine.Visibility != visibility)
        {
            FreshnessLine.Visibility = visibility;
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
            if (!AppearanceNeedsApply(appliedAppearance, appearance))
            {
                return;
            }

            appliedAppearance = appearance;
            renderStale = true;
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

            // ShowNear applies the theme and renders explicitly; an appearance flip
            // while hidden only restyles the stash for the next show.
            if (shown)
            {
                Render();
            }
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
        if (escapeProcedure is not null)
        {
            RemoveWindowSubclass(WindowNative.GetWindowHandle(this), escapeProcedure, EscapeSubclassId);
            escapeProcedure = null;
        }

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

    private delegate nint SubclassProcedure(
        nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool SetWindowSubclass(nint window, SubclassProcedure callback, nuint id, nuint reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProcedure callback, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);
}
