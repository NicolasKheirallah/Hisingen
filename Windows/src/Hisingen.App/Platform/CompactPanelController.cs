using Hisingen.App.Views;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace Hisingen.App.Platform;

/// <summary>
/// App-side adapter for the shell state machine. The expanded window and the tray panel are
/// separate Window instances owned by the App; this controller owns neither. It translates tray
/// and panel events into state changes, asks the shell for clamped geometry, and mirrors the
/// result onto the panel window and the two window delegates supplied by the App.
/// </summary>
internal sealed class CompactPanelController
{
    private readonly ShellViewModel shell;
    private readonly Func<int> dpi;
    private readonly Func<ShellRect> workArea;
    private readonly CompactPanelWindow panel;
    private readonly Action showExpanded;
    private readonly Action hideExpanded;
    private readonly PreferencesStore? preferences;
    private ShellPoint lastAnchor;
    private ShellRect lastIconBounds;
    private bool hasAnchor;
    private bool expandedBeforeCompact;
    private ShellSurface lastSurface = ShellSurface.Hidden;
    private FloatingChargingPanel? floating;

    public CompactPanelController(
        ShellViewModel shell,
        Func<int> dpi,
        Func<ShellRect> workArea,
        CompactPanelWindow panel,
        Action showExpanded,
        Action hideExpanded,
        PreferencesStore? preferences = null)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(dpi);
        ArgumentNullException.ThrowIfNull(workArea);
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentNullException.ThrowIfNull(showExpanded);
        ArgumentNullException.ThrowIfNull(hideExpanded);

        this.shell = shell;
        this.dpi = dpi;
        this.workArea = workArea;
        this.panel = panel;
        this.showExpanded = showExpanded;
        this.hideExpanded = hideExpanded;
        this.preferences = preferences;

        panel.CloseRequested += OnPanelCloseRequested;
        panel.FocusLost += OnPanelFocusLost;
        panel.OpenExpandedRequested += () => OpenExpanded();
        panel.RefreshRequested += () => RefreshRequested?.Invoke();
        panel.SettingsRequested += () => SettingsRequested?.Invoke();
        panel.QuickControlRequested += request => QuickControlRequested?.Invoke(request);
        panel.CarSelected += id => CarSelected?.Invoke(id);
        panel.TabActivated += key =>
        {
            if (DelegatedTabKey(key) is { } destination)
            {
                TabActivated?.Invoke(destination);
            }
        };
    }

    /// <summary>The panel's refresh button or Try Again row; the App runs its normal refresh.</summary>
    public event Action? RefreshRequested;

    /// <summary>The header gear; the App opens the full Settings surface.</summary>
    public event Action? SettingsRequested;

    /// <summary>A card whose control sends directly was pressed; the App uses the gated command path.</summary>
    public event Action<NowCommandRequest>? QuickControlRequested;

    /// <summary>A car chip was chosen, with the host's car id.</summary>
    public event Action<string>? CarSelected;

    /// <summary>
    /// A compact tab press that expands to the main window (Settings, a custom tab, or an
    /// explicit "Open in app" affordance inside a tab) with its stored tab key as the
    /// destination. The host expands the main window at that tab; the key is never dropped
    /// on the way through this seam. Vehicle/Plan/Log/Car presses never raise this: they
    /// switch content inside the panel.
    /// </summary>
    public event Action<string>? TabActivated;

    /// <summary>
    /// The built-in tabs the compact panel renders itself: Now (figures and the full control
    /// catalog), Plan, Log and Car (read-only compact subsets). Settings and custom tabs have
    /// no in-panel view and keep delegating to the main window at that tab.
    /// </summary>
    internal static bool SwitchesInPlaceTab(BuiltInTab? builtIn) =>
        builtIn is BuiltInTab.Vehicle or BuiltInTab.Controls or BuiltInTab.History or BuiltInTab.Info;

    /// <summary>The destination key a delegated tab press expands at, or null for a blank key.</summary>
    internal static string? DelegatedTabKey(string? storageKey) =>
        string.IsNullOrWhiteSpace(storageKey) ? null : storageKey.Trim();

    /// <summary>
    /// The floating panel was closed. The host disables its auto-show preference and stops
    /// reporting charging to this controller; the controller only hides the window.
    /// </summary>
    public event Action? FloatingPanelCloseRequested;

    /// <summary>A user move of the floating panel; the host may persist it in its own store.</summary>
    public event Action<RectInt32>? FloatingPanelFrameChanged;

    public ShellViewModel Shell => shell;

    /// <summary>The attached floating panel, if the host supplied one.</summary>
    public FloatingChargingPanel? FloatingPanel => floating;

    public bool Toggle(ShellPoint anchor, ShellRect iconBounds)
    {
        Remember(anchor, iconBounds);
        return Apply(shell.Toggle());
    }

    /// <summary>Keyboard shortcut path: reuse the last tray anchor when there is no click point.</summary>
    public bool ToggleFromShortcut() => Apply(shell.Toggle());

    public bool OpenCompact(ShellPoint anchor, ShellRect iconBounds)
    {
        Remember(anchor, iconBounds);
        return Apply(shell.OpenCompact());
    }

    /// <summary>Whether the compact panel is the visible surface right now.</summary>
    public bool CompactVisible => shell.CompactVisible;

    /// <summary>Whether the expanded window is the visible surface right now.</summary>
    public bool ExpandedVisible => shell.ExpandedVisible;

    /// <summary>
    /// The tray menu's compact row, as a toggle: while compact is visible it closes compact
    /// through the normal close path; otherwise it opens compact at the tray anchor. This is
    /// deliberately not <see cref="ShellViewModel.Toggle"/>: an explicit menu choice must not
    /// be swallowed by the transient-close click guard that Toggle applies to tray clicks.
    /// </summary>
    public bool ToggleCompact(ShellPoint anchor, ShellRect iconBounds)
    {
        Remember(anchor, iconBounds);
        return shell.CompactVisible ? Apply(shell.Close()) : Apply(shell.OpenCompact());
    }

    /// <summary>
    /// Shell state captured when a deferred tray toggle fires in the tray icon. The App
    /// captures it at fire time and replays it on dispatch; if another path opened the main
    /// window (or closed/reopened a surface) while the toggle sat in the dispatch queue,
    /// the token no longer matches and the stale toggle is dropped instead of displacing
    /// the surface the reader just chose.
    /// </summary>
    public readonly record struct DeferredToggleToken(ShellSurface Surface, DateTimeOffset? LastActivation);

    /// <summary>Captures the guard token for one deferred tray toggle.</summary>
    public DeferredToggleToken CaptureDeferredToggleToken() => new(shell.Surface, shell.LastActivation);

    /// <summary>
    /// Runs the deferred tray toggle only when the shell is unchanged since
    /// <paramref name="token"/> was captured. Returns false and changes nothing when another
    /// surface or activation intervened.
    /// </summary>
    public bool ToggleDeferredIfUnchanged(
        ShellPoint anchor, ShellRect iconBounds, DeferredToggleToken token)
    {
        if (!TokenMatches(token, shell.Surface, shell.LastActivation))
        {
            return false;
        }

        Remember(anchor, iconBounds);
        return Apply(shell.Toggle());
    }

    internal static bool TokenMatches(
        DeferredToggleToken token, ShellSurface surface, DateTimeOffset? lastActivation) =>
        token.Surface == surface && token.LastActivation == lastActivation;

    public bool OpenExpanded() => Apply(shell.OpenExpanded());

    public bool Close() => Apply(shell.Close());

    public bool OnFocusLost() => Apply(shell.OnFocusLost());

    public bool OnEscape() => Apply(shell.OnEscape());

    public bool OnExplorerRestart()
    {
        hasAnchor = false;
        return Apply(shell.RecreateTrayAfterExplorerRestart());
    }

    public void SetReducedMotion(bool reduced)
    {
        shell.ReducedMotion = reduced;
        panel.SetReducedMotion(reduced);
        floating?.SetReducedMotion(reduced);
    }

    /// <summary>
    /// Attaches the optional floating charging window. Passing null detaches it without closing
    /// it; the host owns the Window instance and its lifetime.
    /// </summary>
    public void AttachFloatingPanel(FloatingChargingPanel? floatingPanel, PreferencesStore? preferences = null)
    {
        if (floating is not null)
        {
            floating.CloseRequested -= OnFloatingCloseRequested;
            floating.FrameChanged -= OnFloatingFrameChanged;
        }

        floating = floatingPanel;
        if (floating is null)
        {
            return;
        }

        floating.CloseRequested += OnFloatingCloseRequested;
        floating.FrameChanged += OnFloatingFrameChanged;
        floating.SetReducedMotion(shell.ReducedMotion);
        if (preferences is not null)
        {
            floating.AttachPreferences(preferences);
        }
    }

    /// <summary>Enables or disables auto-show and supplies where to place the window on first show.</summary>
    public void SetFloatingAutoShow(bool enabled, RectInt32? defaultFrame = null)
    {
        if (floating is null)
        {
            return;
        }

        if (defaultFrame is { } frame)
        {
            floating.SetDefaultFrame(frame);
        }

        floating.SetAutoShowEnabled(enabled);
    }

    /// <summary>
    /// Host-reported charging state. When auto-show is on, a true value shows the floating panel
    /// and a false value hides it; no reading is inferred here.
    /// </summary>
    public void SetCharging(bool charging, string? detail = null, string? footnote = null) =>
        floating?.SetCharging(charging, detail, footnote);

    /// <summary>Supplies the floating panel's text; absent fields are left out of its display.</summary>
    public void SetFloatingContent(
        string title,
        string? detail = null,
        string? footnote = null,
        string? closeActionName = null) =>
        floating?.SetContent(title, detail, footnote, closeActionName);

    /// <summary>Pauses continuous motion in both surfaces while the display sleeps.</summary>
    public void SetDisplaySleeping(bool sleeping) => floating?.SetDisplaySleeping(sleeping);

    private void OnFloatingCloseRequested()
    {
        floating?.HidePanel();
        FloatingPanelCloseRequested?.Invoke();
    }

    private void OnFloatingFrameChanged(RectInt32 frame) => FloatingPanelFrameChanged?.Invoke(frame);

    /// <summary>Readouts come from the host; the panel defaults to Unavailable until then.</summary>
    public void SetReadouts(
        CompactReadouts readouts,
        IReadOnlyDictionary<NowQuickControl, NowCommandRequest>? intents = null,
        NowVehicleSnapshot? controls = null,
        IReadOnlyList<NowQuickControl>? selectedControls = null) =>
        panel.SetReadouts(readouts, intents, controls, selectedControls);

    /// <summary>Supplies the read-only Plan/Log/Car tab models the panel draws in place.</summary>
    public void SetTabData(CompactTabData? data) => panel.SetTabData(data);

    /// <summary>
    /// Projects a vehicle reading into panel readouts. A null reading is the no-car state. Must
    /// be called on the UI thread that owns the panel.
    /// </summary>
    public void SetReading(CompactVehicleReading? reading) =>
        SetReadouts(CompactReadoutProjection.Project(reading));

    private void OnPanelCloseRequested() => OnEscape();

    private void OnPanelFocusLost()
    {
        if (preferences?.Get(SettingsPreferences.PanelCloseBehavior) == "keep-open")
        {
            return;
        }

        OnFocusLost();
    }

    private bool Apply(bool changed)
    {
        if (!changed)
        {
            return false;
        }

        var previous = lastSurface;
        if (shell.CompactVisible)
        {
            expandedBeforeCompact = expandedBeforeCompact || previous == ShellSurface.Expanded;
            hideExpanded();
            var (widthDip, heightDip) = CompactSize();
            ShellRect bounds;
            if (hasAnchor)
            {
                var point = new PointInt32(lastAnchor.X, lastAnchor.Y);
                var display = DisplayArea.GetFromPoint(point, DisplayAreaFallback.Nearest);
                var work = display.WorkArea;
                var outer = display.OuterBounds;
                var area = new ShellRect(outer.X + work.X, outer.Y + work.Y, work.Width, work.Height);
                var anchorDpi = TrayIcon.GetAnchorDpi(point, WinRT.Interop.WindowNative.GetWindowHandle(panel));
                bounds = ShellViewModel.CompactBounds(lastAnchor, lastIconBounds, area, anchorDpi, widthDip, heightDip);
            }
            else
            {
                bounds = ShellViewModel.DefaultCompactBounds(workArea(), dpi(), widthDip, heightDip);
            }
            panel.ShowNear(new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        }
        else if (shell.ExpandedVisible)
        {
            expandedBeforeCompact = false;
            panel.HidePanel();
            showExpanded();
        }
        else
        {
            panel.HidePanel();
            if (expandedBeforeCompact)
            {
                // The compact panel was opened over the main window. Closing it returns the
                // reader to where they were instead of leaving both surfaces hidden.
                expandedBeforeCompact = false;
                shell.OpenExpanded();
                showExpanded();
            }
            else
            {
                hideExpanded();
            }
        }

        lastSurface = shell.Surface;
        return true;
    }

    private (int Width, int Height) CompactSize()
    {
        if (preferences is null)
        {
            return (ShellViewModel.CompactWidthDip, ShellViewModel.CompactHeightDip);
        }

        try
        {
            var presentation = SettingsPreferences.Presentation(preferences);
            if (presentation.CustomPanelSize)
            {
                return ((int)Math.Round(presentation.CustomPanelWidth),
                    (int)Math.Round(presentation.CustomPanelHeight));
            }

            return presentation.PanelSize switch
            {
                "compact" => (460, 540),
                "large" => (620, 760),
                "wide" => (700, 660),
                "grand" => (760, 760),
                _ => (620, 660)
            };
        }
        catch (Exception)
        {
            return (ShellViewModel.CompactWidthDip, ShellViewModel.CompactHeightDip);
        }
    }

    private void Remember(ShellPoint anchor, ShellRect iconBounds)
    {
        lastAnchor = anchor;
        lastIconBounds = iconBounds;
        hasAnchor = true;
    }
}
