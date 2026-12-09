using System.Globalization;
using System.Runtime.InteropServices;
using Hisingen.App.Platform;
using Hisingen.Persistence.Preferences;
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
    private RectInt32 defaultFrame = new(0, 0, 320, 180);
    private RectInt32 restoredFrame;
    private RectInt32 currentFrame;
    private bool hasRestoredFrame;
    private bool shown;
    private bool charging;
    private bool autoShowEnabled;
    private bool reducedMotion;
    private bool displaySleeping;
    private bool dragging;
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

    /// <summary>Where to place the panel on first auto-show when no saved frame exists.</summary>
    public void SetDefaultFrame(RectInt32 frame) => defaultFrame = frame;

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
            ShowPanel(hasRestoredFrame ? restoredFrame : defaultFrame);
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
            ShowPanel(hasRestoredFrame ? restoredFrame : defaultFrame);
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
            AppWindow.Show();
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
        // A hide mid-drag leaves no PointerReleased to release the capture, so do it here
        // before the flag is cleared; otherwise the next drag starts with a stale capture.
        ReleaseDragCapture();
        dragging = false;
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
            AutomationProperties.SetName(PanelRoot, TitleText.Text);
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

        frame = ClampToVirtualScreen(frame);
        currentFrame = frame;
        AppWindow.MoveAndResize(frame);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!shown || dragging)
        {
            return;
        }

        dragging = true;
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
        ApplyFrame(moved);
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!dragging || e.Pointer.PointerId != dragPointer)
        {
            return;
        }

        dragging = false;
        ReleaseDragCapture();
        PersistFrame();
        e.Handled = true;
    }

    private void PersistFrame()
    {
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
        frame.X is >= -10000 and <= 10000
        && frame.Y is >= -10000 and <= 10000
        && frame.Width is >= 160 and <= 2000
        && frame.Height is >= 100 and <= 1200;

    /// <summary>
    /// Keeps the frame on the virtual desktop across monitors. GetSystemMetrics returns physical
    /// pixels, the same unit AppWindow.MoveAndResize uses. A failed probe leaves the frame alone.
    /// </summary>
    private static RectInt32 ClampToVirtualScreen(RectInt32 frame)
    {
        try
        {
            // SM_XVIRTUALSCREEN, SM_YVIRTUALSCREEN, SM_CXVIRTUALSCREEN, SM_CYVIRTUALSCREEN.
            var left = GetSystemMetrics(76);
            var top = GetSystemMetrics(77);
            var width = GetSystemMetrics(78);
            var height = GetSystemMetrics(79);
            if (width <= 0 || height <= 0)
            {
                return frame;
            }

            var maxX = Math.Max(left, left + width - frame.Width);
            var maxY = Math.Max(top, top + height - frame.Height);
            var x = Math.Clamp(frame.X, left, maxX);
            var y = Math.Clamp(frame.Y, top, maxY);
            return x == frame.X && y == frame.Y
                ? frame
                : new RectInt32(x, y, frame.Width, frame.Height);
        }
        catch (Exception exception)
        {
            StartupLog.Write("charging-panel-screen", exception);
            return frame;
        }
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
    private static extern int GetSystemMetrics(int index);
}
