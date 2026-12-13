using System.Globalization;
using System.Runtime.InteropServices;
using Hisingen.App.Platform;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace Hisingen.App.Views;

/// <summary>
/// Always-on-top, non-activating charging readout. The host decides when charging is happening;
/// this window only draws the strings it is given and raises requests. It is user-movable and
/// persists its frame through the existing PreferencesStore when one is attached; the frame
/// event is always raised so a host that owns storage can persist it instead.
/// </summary>
public sealed partial class FloatingChargingPanel : Window
{
    private const int GwlExStyle = -20;
    private const nint WsExNoActivate = 0x08000000;
    private const nint WsExToolWindow = 0x00000080;
    private const uint WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private const uint EscapeVirtualKey = 0x1B;
    private const uint EscapeHotkeyId = 0x4843;
    private const nuint HotkeySubclassId = 3;

    // Coercion runs on read and write, so a hand-edited frame cannot park the window off-screen.
    private static readonly PreferenceDescriptor<string> FramePreference =
        new("floating_charging_panel_frame", string.Empty,
            raw => ValidFrame(ParseFrame(raw)) ? raw : string.Empty);

    private PreferencesStore? preferences;
    private RectInt32 restoredFrame;
    private RectInt32 currentFrame;
    private bool hasRestoredFrame;
    private bool shown;
    private bool charging;
    private bool autoShowEnabled;
    private bool reducedMotion;
    private bool displaySleeping;
    private bool dragging;
    private bool dragFrameMoved;
    private bool pointerCaptured;
    private bool pointerInside;
    private bool escapeHotkeyRegistered;
    private bool hotkeySubclassAttached;
    private uint dragPointer;
    private double dragStartX;
    private double dragStartY;
    private readonly SubclassProcedure hotkeyProcedure;
    private Storyboard? fade;
    private Storyboard? pulse;

    private delegate nint SubclassProcedure(
        nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference);

    /// <summary>Raised when the reader closes the panel; the host disables the auto-show preference.</summary>
    public event Action? CloseRequested;

    /// <summary>Raised after each user move, whether or not a preference store is attached.</summary>
    public event Action<RectInt32>? FrameChanged;

    public FloatingChargingPanel()
    {
        InitializeComponent();
        LocalizeChrome();
        hotkeyProcedure = OnFloatingMessage;
        PanelRoot.PointerEntered += (_, _) =>
        {
            pointerInside = true;
            RegisterEscapeHotkey();
        };
        PanelRoot.PointerExited += (_, _) =>
        {
            pointerInside = false;
            UnregisterEscapeHotkey();
        };
        AppearanceService.GlobalAppearanceChanged += OnAppearanceChanged;
        Closed += OnClosed;
        if (Content is UIElement root)
        {
            var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
            escape.Invoked += (_, args) =>
            {
                args.Handled = true;
                RequestClose();
            };
            root.KeyboardAccelerators.Add(escape);
        }
    }

    /// <summary>The frame currently applied to AppWindow, in physical pixels.</summary>
    public RectInt32 Frame => currentFrame;

    public bool IsShown => shown;

    /// <summary>After a monitor or work-area change, puts a shown panel back on screen at the
    /// right size for its monitor.</summary>
    public void Reclamp()
    {
        if (shown)
        {
            ApplyFrame(currentFrame);
        }
    }

    // Read at show time, so a changed monitor layout or taskbar is respected.
    private RectInt32 ShowFrame()
    {
        if (hasRestoredFrame)
        {
            return restoredFrame;
        }

        if (!MonitorProbe.TryPrimary(out var work, out var dpi))
        {
            return new RectInt32(0, 0, WindowGeometry.FloatingWidthDip, WindowGeometry.FloatingHeightDip);
        }

        var frame = WindowGeometry.DefaultFloatingFrame(work, dpi);
        return new RectInt32(frame.X, frame.Y, frame.Width, frame.Height);
    }

    /// <summary>
    /// Attaches the app's preference store. A saved frame is read once and used on the next show.
    /// A missing or malformed value is ignored rather than applied.
    /// </summary>
    public void AttachPreferences(PreferencesStore? store)
    {
        preferences = store;
        hasRestoredFrame = false;
        if (store is null || !ValidFrame(ParseFrame(store.Get(FramePreference))))
        {
            return;
        }

        restoredFrame = ParseFrame(store.Get(FramePreference));
        hasRestoredFrame = true;
    }

    /// <summary>Restores a host-supplied frame without touching the preference store.</summary>
    public void SetFrame(RectInt32 frame)
    {
        restoredFrame = frame;
        hasRestoredFrame = ValidFrame(frame);
        if (shown && hasRestoredFrame)
        {
            ApplyFrame(frame);
        }
    }

    /// <summary>Supplies all visible text. An absent line is collapsed, never filled in.</summary>
    public void SetContent(
        string title,
        string? detail = null,
        string? footnote = null,
        string? closeActionName = null)
    {
        TitleText.Text = title ?? string.Empty;
        DetailText.Text = detail ?? string.Empty;
        FootnoteText.Text = footnote ?? string.Empty;
        DetailText.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        FootnoteText.Visibility = string.IsNullOrEmpty(footnote) ? Visibility.Collapsed : Visibility.Visible;
        var close = string.IsNullOrWhiteSpace(closeActionName)
            ? CloseActionName()
            : closeActionName!;
        AutomationProperties.SetName(CloseButton, close);
        NowResources.SyncToolTip(CloseButton);
        UpdateAccessibilityName();
    }

    /// <summary>P2-08: cost and bottleneck are optional; an absent value collapses its row.</summary>
    public void SetExtras(string? cost = null, string? bottleneck = null)
    {
        CostText.Text = cost ?? string.Empty;
        BottleneckText.Text = bottleneck ?? string.Empty;
        CostText.Visibility = string.IsNullOrEmpty(CostText.Text)
            ? Visibility.Collapsed : Visibility.Visible;
        BottleneckText.Visibility = string.IsNullOrEmpty(BottleneckText.Text)
            ? Visibility.Collapsed : Visibility.Visible;
        UpdateAccessibilityName();
    }

    /// <summary>
    /// Reports the host's charging state. The panel appears only when this is true and the host
    /// has enabled auto-show; a false report hides it. Text updates do not imply a reading.
    /// </summary>
    public void SetCharging(bool charging, string? detail = null, string? footnote = null)
    {
        this.charging = charging;
        if (detail is not null || footnote is not null)
        {
            DetailText.Text = detail ?? string.Empty;
            FootnoteText.Text = footnote ?? string.Empty;
            DetailText.Visibility = string.IsNullOrEmpty(DetailText.Text)
                ? Visibility.Collapsed : Visibility.Visible;
            FootnoteText.Visibility = string.IsNullOrEmpty(FootnoteText.Text)
                ? Visibility.Collapsed : Visibility.Visible;
            UpdateAccessibilityName();
        }

        if (!autoShowEnabled)
        {
            return;
        }

        if (charging && !shown)
        {
            ShowPanel(ShowFrame());
        }
        else if (!charging && shown)
        {
            HidePanel();
        }
        else if (charging)
        {
            StartPulse();
        }
    }

    /// <summary>The preference is owned by the host; this only enables or disables auto-show.</summary>
    public void SetAutoShowEnabled(bool enabled)
    {
        autoShowEnabled = enabled;
        if (!enabled)
        {
            HidePanel();
        }
        else if (charging && !shown)
        {
            ShowPanel(ShowFrame());
        }
    }

    public void SetReducedMotion(bool reduced)
    {
        reducedMotion = reduced;
        if (reduced)
        {
            StopPulse();
            if (shown)
            {
                PanelRoot.Opacity = 1;
            }
        }
        else if (shown && charging)
        {
            StartPulse();
        }
    }

    /// <summary>Pauses the continuous icon motion while the display sleeps.</summary>
    public void SetDisplaySleeping(bool sleeping)
    {
        displaySleeping = sleeping;
        if (sleeping)
        {
            StopPulse();
        }
        else if (shown && charging && !reducedMotion)
        {
            StartPulse();
        }
    }

    /// <summary>Shows at host-supplied physical-pixel bounds. No geometry is invented here.</summary>
    public void ShowPanel(RectInt32 frame)
    {
        try
        {
            ApplyTheme();
            if (shown)
            {
                ApplyFrame(frame);
                return;
            }

            var presenter = OverlappedPresenter.Create();
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
            AppWindow.SetPresenter(presenter);
            AppWindow.IsShownInSwitchers = false;
            ApplyNoActivateStyle();
            InstallHotkeyHandler();
            ApplyFrame(frame);
            // Never take focus from whatever the reader is doing when charging starts.
            AppWindow.Show(false);
            shown = true;
            if (pointerInside)
            {
                RegisterEscapeHotkey();
            }

            Reveal();
            StartPulse();
        }
        catch (Exception exception)
        {
            StartupLog.Write("charging-panel-show", exception);
        }
    }

    /// <summary>Fades out and hides. Reverse of <see cref="ShowPanel(RectInt32)"/>.</summary>
    public void HidePanel()
    {
        if (!shown)
        {
            return;
        }

        shown = false;
        UnregisterEscapeHotkey();
        // A hide mid-drag leaves no PointerReleased, which is the only other place the
        // frame is persisted: write a moved frame now, before the drag state is cleared.
        if (dragging && dragFrameMoved)
        {
            try
            {
                PersistFrame();
            }
            catch (Exception exception)
            {
                StartupLog.Write("charging-panel-frame", exception);
            }
        }

        // A hide mid-drag leaves no PointerReleased to release the capture, so do it here
        // before the flag is cleared; otherwise the next drag starts with a stale capture.
        ReleaseDragCapture();
        dragging = false;
        dragFrameMoved = false;
        StopPulse();
        if (reducedMotion)
        {
            PanelRoot.Opacity = 0;
            TryHide();
            return;
        }

        try
        {
            var fadeOut = new DoubleAnimation
            {
                From = PanelRoot.Opacity,
                To = 0d,
                Duration = TimeSpan.FromMilliseconds(140)
            };
            Storyboard.SetTarget(fadeOut, PanelRoot);
            Storyboard.SetTargetProperty(fadeOut, "Opacity");
            var storyboard = new Storyboard();
            storyboard.Children.Add(fadeOut);
            storyboard.Completed += OnHideCompleted;
            fade?.Stop();
            fade = storyboard;
            storyboard.Begin();
        }
        catch (Exception exception)
        {
            StartupLog.Write("charging-panel-hide", exception);
            TryHide();
        }
    }

    private void Reveal()
    {
        if (reducedMotion)
        {
            PanelRoot.Opacity = 1;
            return;
        }

        try
        {
            var fadeIn = new DoubleAnimation
            {
                From = 0d,
                To = 1d,
                Duration = TimeSpan.FromMilliseconds(140)
            };
            Storyboard.SetTarget(fadeIn, PanelRoot);
            Storyboard.SetTargetProperty(fadeIn, "Opacity");
            var storyboard = new Storyboard();
            storyboard.Children.Add(fadeIn);
            fade?.Stop();
            fade = storyboard;
            storyboard.Begin();
        }
        catch (Exception exception)
        {
            StartupLog.Write("charging-panel-fade", exception);
            PanelRoot.Opacity = 1;
        }
    }

    /// <summary>
    /// Breathing/shimmer is a short symmetric opacity and scale pulse. It runs only while the
    /// panel is shown, charging and awake, and under Reduce Motion it never starts.
    /// </summary>
    private void StartPulse()
    {
        StopPulse();
        if (!shown || !charging || reducedMotion || displaySleeping)
        {
            return;
        }

        try
        {
            var duration = TimeSpan.FromMilliseconds(1100);
            var growX = new DoubleAnimation
            {
                From = 0.92d,
                To = 1.06d,
                Duration = duration,
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            };
            Storyboard.SetTarget(growX, ChargeScale);
            Storyboard.SetTargetProperty(growX, "ScaleX");
            var growY = new DoubleAnimation
            {
                From = 0.92d,
                To = 1.06d,
                Duration = duration,
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            };
            Storyboard.SetTarget(growY, ChargeScale);
            Storyboard.SetTargetProperty(growY, "ScaleY");
            var glow = new DoubleAnimation
            {
                From = 0.62d,
                To = 1d,
                Duration = duration,
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            };
            Storyboard.SetTarget(glow, ChargeIcon);
            Storyboard.SetTargetProperty(glow, "Opacity");
            var storyboard = new Storyboard();
            storyboard.Children.Add(growX);
            storyboard.Children.Add(growY);
            storyboard.Children.Add(glow);
            storyboard.Begin();
            pulse = storyboard;
        }
        catch (Exception exception)
        {
            StartupLog.Write("charging-panel-pulse", exception);
        }
    }

    private void StopPulse()
    {
        pulse?.Stop();
        pulse = null;
        ChargeScale.ScaleX = 1;
        ChargeScale.ScaleY = 1;
        ChargeIcon.Opacity = 1;
    }

    private static string CloseActionName() =>
        AppStrings.Get("ChargingMiniPanelCloseButton.AutomationProperties.Name", "Close charging panel");

    private void LocalizeChrome()
    {
        try
        {
            AutomationProperties.SetName(CloseButton, CloseActionName());
            AutomationProperties.SetHelpText(CloseButton,
                AppStrings.Get("ChargingMiniPanelCloseButton.AutomationProperties.HelpText", "Dismiss the charging panel"));
            // A non-activating window never takes the keyboard focus the usual way, so the
            // close button is kept in the tab order and named for assistive technology to
            // reach and invoke; the pointer-scoped Escape hotkey below covers the keyboard
            // path while the pointer is over the panel.
            CloseButton.IsTabStop = true;
            NowResources.SyncToolTip(CloseButton);
            UpdateAccessibilityName();
        }
        catch (Exception exception)
        {
            StartupLog.Write("charging-panel-resources", exception);
        }
    }

    private void UpdateAccessibilityName()
    {
        var pieces = new List<string>(4);
        if (!string.IsNullOrWhiteSpace(TitleText.Text))
        {
            pieces.Add(TitleText.Text.Trim());
        }

        if (!string.IsNullOrWhiteSpace(DetailText.Text))
        {
            pieces.Add(DetailText.Text.Trim());
        }

        if (!string.IsNullOrWhiteSpace(FootnoteText.Text))
        {
            pieces.Add(FootnoteText.Text.Trim());
        }

        if (!string.IsNullOrWhiteSpace(CostText.Text))
        {
            pieces.Add(CostText.Text.Trim());
        }

        if (!string.IsNullOrWhiteSpace(BottleneckText.Text))
        {
            pieces.Add(BottleneckText.Text.Trim());
        }

        var name = string.Join(", ", pieces);
        if (name.Length == 0)
        {
            // Before the host supplies any text the panel still needs a name; never set an
            // empty one that assistive technology would read as an unnamed window.
            name = AppStrings.Get("ChargingMiniPanelTitle.Text", "Charging");
        }

        AutomationProperties.SetName(PanelRoot, name);
        AutomationProperties.SetName(TextStack, name);
    }

    private void ApplyTheme(AppearanceSnapshot? snapshot = null)
    {
        try
        {
            var appearance = snapshot ?? AppearanceService.Published;
            PanelRoot.RequestedTheme = appearance.HighContrast
                ? ElementTheme.Default
                : appearance.Dark ? ElementTheme.Dark : ElementTheme.Light;
            UpdateAccessibilityName();
        }
        catch (Exception exception)
        {
            StartupLog.Write("charging-panel-theme", exception);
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

    private void OnHideCompleted(object? sender, object e)
    {
        if (!shown)
        {
            TryHide();
        }
    }

    private void TryHide()
    {
        try
        {
            AppWindow.Hide();
            PanelRoot.Opacity = 0;
        }
        catch (Exception exception)
        {
            StartupLog.Write("charging-panel-hide-window", exception);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => RequestClose();

    private void RequestClose()
    {
        CloseRequested?.Invoke();
        HidePanel();
    }

    private void ApplyFrame(RectInt32 frame)
    {
        if (!ValidFrame(frame))
        {
            return;
        }

        // The panel is sized in DIPs: take the scale of the monitor under its top-left area,
        // which does not move when the size changes, so a drag across monitors cannot oscillate.
        if (MonitorProbe.TryAt(frame.X + 80, frame.Y + 45, out _, out var dpi))
        {
            var sized = WindowGeometry.FloatingFrame(frame.X, frame.Y, dpi);
            frame = new RectInt32(sized.X, sized.Y, sized.Width, sized.Height);
        }

        frame = ClampToNearestWorkArea(frame);
        currentFrame = frame;
        MonitorProbe.MoveAndResize(AppWindow, frame);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!shown || dragging)
        {
            return;
        }

        // A touch/pen press that starts inside the text ScrollViewer belongs to that
        // viewer's touch manipulation: starting a window drag here (and marking the
        // press handled) would steal the scroll gesture from overflowing text. Mouse
        // presses keep dragging from anywhere, as before.
        if (ShouldSkipDragForTextScroll(e.OriginalSource as DependencyObject, e.Pointer.PointerDeviceType))
        {
            return;
        }

        dragging = true;
        dragFrameMoved = false;
        pointerCaptured = false;
        dragPointer = e.Pointer.PointerId;
        var point = e.GetCurrentPoint(PanelRoot).Position;
        dragStartX = point.X;
        dragStartY = point.Y;
        // Capture is deferred to the first real move: capturing on press can redirect the
        // release away from CloseButton and swallow its click.
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!dragging || e.Pointer.PointerId != dragPointer)
        {
            return;
        }

        var point = e.GetCurrentPoint(PanelRoot).Position;
        var dpi = Math.Max(96, TrayIcon.GetWindowDpi(WindowNative.GetWindowHandle(this)));
        var dx = (int)Math.Round((point.X - dragStartX) * dpi / 96d);
        var dy = (int)Math.Round((point.Y - dragStartY) * dpi / 96d);
        if (dx == 0 && dy == 0)
        {
            return;
        }

        if (!pointerCaptured)
        {
            try
            {
                PanelRoot.CapturePointer(e.Pointer);
                pointerCaptured = true;
            }
            catch (Exception exception)
            {
                StartupLog.Write("charging-panel-capture", exception);
            }
        }

        var moved = new RectInt32(currentFrame.X + dx, currentFrame.Y + dy, currentFrame.Width, currentFrame.Height);
        var before = currentFrame;
        ApplyFrame(moved);
        if (currentFrame.X != before.X || currentFrame.Y != before.Y
            || currentFrame.Width != before.Width || currentFrame.Height != before.Height)
        {
            dragFrameMoved = true;
        }

        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!dragging || e.Pointer.PointerId != dragPointer)
        {
            return;
        }

        dragging = false;
        dragFrameMoved = false;
        ReleaseDragCapture();
        PersistFrame();
        e.Handled = true;
    }

    /// <summary>
    /// True when a press must not start a window drag: it began inside a ScrollViewer
    /// (the panel's only one wraps the text) with a touch or pen pointer, whose
    /// manipulation the viewer owns. Mouse drags are never skipped.
    /// </summary>
    internal static bool ShouldSkipDragForTextScroll(DependencyObject? source, PointerDeviceType pointerType) =>
        pointerType != PointerDeviceType.Mouse
        && IsInsideScrollViewer(source);

    /// <summary>The pure decision behind <see cref="ShouldSkipDragForTextScroll(DependencyObject, PointerDeviceType)"/>.</summary>
    internal static bool ShouldSkipDragForScrollViewer(bool insideScrollViewer, PointerDeviceType pointerType) =>
        insideScrollViewer && pointerType != PointerDeviceType.Mouse;

    private static bool IsInsideScrollViewer(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is ScrollViewer)
            {
                return true;
            }

            node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node);
        }

        return false;
    }

    private void PersistFrame()
    {
        // The next show in this session uses the moved frame too, not the one loaded at start.
        restoredFrame = currentFrame;
        hasRestoredFrame = true;
        FrameChanged?.Invoke(currentFrame);
        try
        {
            preferences?.Set(FramePreference, Serialize(currentFrame));
        }
        catch (Exception exception)
        {
            StartupLog.Write("charging-panel-frame", exception);
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        UnregisterEscapeHotkey();
        if (hotkeySubclassAttached)
        {
            try
            {
                RemoveWindowSubclass(WindowNative.GetWindowHandle(this), hotkeyProcedure, HotkeySubclassId);
            }
            catch (Exception exception)
            {
                StartupLog.Write("charging-panel-hotkey", exception);
            }

            hotkeySubclassAttached = false;
        }

        ReleaseDragCapture();
        dragging = false;
        dragFrameMoved = false;
        StopPulse();
        fade?.Stop();
        AppearanceService.GlobalAppearanceChanged -= OnAppearanceChanged;
    }

    /// <summary>
    /// P3-02/P3-48: WS_EX_NOACTIVATE means Escape can never arrive as a key event. A registered
    /// hotkey on this window is scoped to the panel: it is live only while the pointer is over the
    /// panel and the panel is shown, and WM_HOTKEY still reaches a non-activating window.
    /// </summary>
    private void InstallHotkeyHandler()
    {
        if (hotkeySubclassAttached)
        {
            return;
        }

        try
        {
            hotkeySubclassAttached = SetWindowSubclass(
                WindowNative.GetWindowHandle(this), hotkeyProcedure, HotkeySubclassId, 0);
        }
        catch (Exception exception)
        {
            StartupLog.Write("charging-panel-hotkey", exception);
        }
    }

    private void RegisterEscapeHotkey()
    {
        if (!shown || !pointerInside || escapeHotkeyRegistered)
        {
            return;
        }

        try
        {
            escapeHotkeyRegistered = RegisterHotKey(
                WindowNative.GetWindowHandle(this), EscapeHotkeyId, ModNoRepeat, EscapeVirtualKey);
        }
        catch (Exception exception)
        {
            StartupLog.Write("charging-panel-hotkey", exception);
        }
    }

    private void UnregisterEscapeHotkey()
    {
        if (!escapeHotkeyRegistered)
        {
            return;
        }

        try
        {
            UnregisterHotKey(WindowNative.GetWindowHandle(this), EscapeHotkeyId);
        }
        catch (Exception exception)
        {
            StartupLog.Write("charging-panel-hotkey", exception);
        }
        finally
        {
            escapeHotkeyRegistered = false;
        }
    }

    private nint OnFloatingMessage(
        nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference)
    {
        if (message == WmHotkey && (uint)wParam == EscapeHotkeyId)
        {
            RequestClose();
            return 0;
        }

        try
        {
            return DefSubclassProc(window, message, wParam, lParam);
        }
        catch (Exception exception)
        {
            StartupLog.Write("charging-panel-hotkey", exception);
            return 0;
        }
    }

    /// <summary>Releases whatever capture the drag took. Safe to call with no capture held.</summary>
    private void ReleaseDragCapture()
    {
        if (!pointerCaptured)
        {
            return;
        }

        try
        {
            PanelRoot.ReleasePointerCaptures();
        }
        catch (Exception exception)
        {
            StartupLog.Write("charging-panel-capture", exception);
        }

        pointerCaptured = false;
    }

    /// <summary>
    /// Rejects out-of-range geometry on read and write. X/Y are bounded as well as size, so a
    /// hand-edited "999999,999999,320,180" degrades to the default instead of parking the window
    /// on a monitor nobody has.
    /// </summary>
    private static bool ValidFrame(RectInt32 frame) =>
        frame.X is >= -32000 and <= 32000
        && frame.Y is >= -32000 and <= 32000
        && frame.Width is >= 160 and <= 2000
        && frame.Height is >= 100 and <= 1200;

    /// <summary>
    /// Keeps the frame reachable on a real monitor. The virtual-screen bounding box has
    /// dead zones between staggered monitors, so a restored frame can sit inside that
    /// box yet on no display at all. Mirroring EnsureWindowOnScreen, the monitor nearest
    /// the frame centre (MONITOR_DEFAULTTONEAREST) supplies the work area, and the frame
    /// is clamped into it only when it no longer meaningfully intersects that area, so a
    /// deliberate partial overlap survives. A failed probe leaves the frame alone.
    /// </summary>
    private static RectInt32 ClampToNearestWorkArea(RectInt32 frame)
    {
        try
        {
            var centre = new PointInt32(
                frame.X + frame.Width / 2, frame.Y + frame.Height / 2);
            var monitor = MonitorFromPoint(centre, 2);
            if (monitor == 0)
            {
                return frame;
            }

            var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info))
            {
                return frame;
            }

            var work = new RectInt32(
                info.Work.Left, info.Work.Top,
                info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top);
            return ClampFrameToWorkArea(frame, work);
        }
        catch (Exception exception)
        {
            StartupLog.Write("charging-panel-screen", exception);
            return frame;
        }
    }

    /// <summary>
    /// Pure work-area clamp: unchanged while at least a grabbable sliver (64x48 physical
    /// pixels, matching the title-strip grab size in WindowGeometry) overlaps the
    /// work area, otherwise clamped fully inside it via ShellViewModel.ClampToWorkArea.
    /// </summary>
    internal static RectInt32 ClampFrameToWorkArea(RectInt32 frame, RectInt32 workArea)
    {
        if (workArea.Width <= 0 || workArea.Height <= 0
            || frame.Width <= 0 || frame.Height <= 0)
        {
            return frame;
        }

        var overlapWidth = Math.Min(frame.X + frame.Width, workArea.X + workArea.Width)
            - Math.Max(frame.X, workArea.X);
        var overlapHeight = Math.Min(frame.Y + frame.Height, workArea.Y + workArea.Height)
            - Math.Max(frame.Y, workArea.Y);
        if (overlapWidth >= 64 && overlapHeight >= 48)
        {
            return frame;
        }

        var clamped = ShellViewModel.ClampToWorkArea(
            new ShellRect(frame.X, frame.Y, frame.Width, frame.Height),
            new ShellRect(workArea.X, workArea.Y, workArea.Width, workArea.Height));
        return clamped.Width > 0 && clamped.Height > 0
            ? new RectInt32(clamped.X, clamped.Y, clamped.Width, clamped.Height)
            : frame;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal uint Size;
        internal NativeRect Monitor;
        internal NativeRect Work;
        internal uint Flags;
    }

    private static RectInt32 ParseFrame(string? raw)
    {
        var parts = (raw ?? string.Empty).Split(',');
        if (parts.Length != 4
            || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y)
            || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var width)
            || !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var height))
        {
            return default;
        }

        return new RectInt32(x, y, width, height);
    }

    private static string Serialize(RectInt32 frame) =>
        FormattableString.Invariant($"{frame.X},{frame.Y},{frame.Width},{frame.Height}");

    /// <summary>Keeps the panel out of the taskbar and prevents it stealing focus from the app.</summary>
    private void ApplyNoActivateStyle()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var style = GetWindowLongPtr(hwnd, GwlExStyle);
        var desired = (style & ~WsExToolWindow) | WsExNoActivate | WsExToolWindow;
        if (style != desired)
        {
            SetWindowLongPtr(hwnd, GwlExStyle, desired);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool RegisterHotKey(nint window, uint id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool UnregisterHotKey(nint window, uint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool SetWindowSubclass(
        nint window, SubclassProcedure callback, nuint id, nuint reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool RemoveWindowSubclass(
        nint window, SubclassProcedure callback, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromPoint(PointInt32 point, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", ExactSpelling = true)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
