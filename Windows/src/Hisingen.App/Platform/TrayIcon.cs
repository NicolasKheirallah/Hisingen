using System.Runtime.InteropServices;
using Hisingen.Domain;
using Microsoft.Win32;
using Windows.Graphics;

namespace Hisingen.App.Platform;

internal readonly record struct TrayAnchor(
    PointInt32 Point, RectInt32 Bounds, DateTimeOffset? ClickedAt = null);

/// <summary>What a tray Select notification should do: defer the toggle for one
/// double-click interval, or open the main window because this Select completed it.</summary>
internal enum TraySelectAction
{
    DeferToggle,
    OpenMainWindow
}

/// <summary>
/// Cache key for one tinted tray glyph: the stable glyph key, the accent colour it was
/// painted with, and the taskbar-theme variant (light or dark asset set) it came from.
/// </summary>
internal readonly record struct TintCacheKey(string Glyph, uint ColorRef, bool LightTaskbar);

/// <summary>
/// Creates each tinted icon once per <see cref="TintCacheKey"/> and reuses it across
/// <c>SetTint</c> calls. Entries are never evicted on a tint change: toggling tint or
/// changing the accent hits the cache (or adds one small icon), and every cached handle
/// is destroyed only by the owner at Dispose, after the shell registration is deleted.
/// Per-change create/destroy churn was removed during the 0xC0000374 heap-corruption
/// investigations (agents 69/74) for the cost of one cached icon per combination actually
/// displayed. A failed creation (zero handle) is not cached, so the next request retries.
/// </summary>
internal sealed class TintIconCache
{
    private readonly object gate = new();
    private readonly Dictionary<TintCacheKey, nint> icons = new();

    public int Count
    {
        get
        {
            lock (gate)
            {
                return icons.Count;
            }
        }
    }

    public nint GetOrCreate(TintCacheKey key, Func<nint> create)
    {
        lock (gate)
        {
            if (icons.TryGetValue(key, out var cached))
            {
                return cached;
            }

            var created = create();
            if (created != 0)
            {
                icons[key] = created;
            }

            return created;
        }
    }

    /// <summary>
    /// Returns every distinct cached handle and empties the cache, so the caller can
    /// destroy them at Dispose. A second call returns nothing.
    /// </summary>
    public nint[] HandlesAndClear()
    {
        lock (gate)
        {
            var handles = icons.Values
                .Where(handle => handle != 0)
                .Distinct()
                .ToArray();
            icons.Clear();
            return handles;
        }
    }
}

internal sealed class TrayIcon : IDisposable
{
    private const uint TrayMessage = 0x8001;
    private const uint ContextMenuMessage = 0x007B;
    private const uint Select = 0x0400;
    private const uint KeySelect = 0x0401;
    private const uint AddIcon = 0;
    private const uint ModifyIcon = 1;
    private const uint DeleteIcon = 2;
    private const uint SetFocus = 3;
    private const uint SetVersion = 4;
    private const uint NifIcon = 0x0002;
    private const uint NifTip = 0x0004;

    // Under NOTIFYICON_VERSION_4 the shell suppresses the standard tooltip unless every add and
    // modify carries NIF_SHOWTIP.
    private const uint NifShowTip = 0x0080;
    private const uint OpenMenuItem = 1;
    private const uint QuitMenuItem = 2;
    private const uint CompactMenuItem = 3;
    private const uint RefreshMenuItem = 4;
    private const uint SettingsMenuItem = 5;
    private const uint UpdateCheckMenuItem = 6;
    private const uint QuickControlMenuBase = 100;
    private const uint CarMenuBase = 1000;
    private const uint CommandMenuBase = 2000;
    private const int MaxAnimationFrames = 6;
    private static readonly TimeSpan AnimationStep = TimeSpan.FromMilliseconds(260);
    private const uint MenuGrayed = 0x0001;
    private const uint MenuChecked = 0x0008;
    private const uint MenuPopup = 0x0010;
    private const uint MenuSeparator = 0x0800;
    private const uint WmSettingChange = 0x001A;
    private const uint WmDisplayChange = 0x007E;
    private const uint WmDpiChanged = 0x02E0;
    private const nuint SpiSetWorkArea = 0x002F;
    private const string ThemePersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string TaskbarThemeValue = "SystemUsesLightTheme";
    private const string ThemeChangeArea = "ImmersiveColorSet";
    private const uint ImageIcon = 1;
    private const uint LoadFromFile = 0x0010;
    private const int SmallIconMetric = 49;
    private const int TipLength = 127;
    private const uint TrackRightButton = 0x0002;
    private const uint TrackRightAlign = 0x0008;
    private const uint TrackBottomAlign = 0x0020;
    private const uint TrackReturnCommand = 0x0100;
    private const uint WmNull = 0;
    private const int PreferredAppModeDefault = 0;
    private const int PreferredAppModeForceDark = 2;
    private const int PreferredAppModeForceLight = 3;
    private readonly Native.SubclassProcedure subclass;
    private readonly uint taskbarCreated;
    private readonly nint hwnd;
    private readonly string openLabel;
    private readonly string quitLabel;
    private readonly string compactLabel;
    private readonly string refreshLabel;
    private readonly string settingsLabel;
    private readonly string checkUpdatesLabel;
    private readonly string quickControlsLabel;
    private readonly string switchCarLabel;
    private readonly string iconPath;
    private int smallIconSize;
    private nint icon;
    private readonly object gate = new();
    private readonly Dictionary<string, nint> glyphIcons = new(StringComparer.Ordinal);
    private readonly TintIconCache tintedCache = new();
    private bool tintTrayIcon;
    private uint tintColor = 0x00FFFFFF;
    private Native.NotifyIconData data;
    private string glyph = string.Empty;
    private bool lightTaskbar;
    private Func<global::Hisingen.Domain.TrayMenuModel>? menuSource;
    private Func<TrayMenuModel>? commandSource;
    private IReadOnlyList<TrayCommandRequest> commandRows = [];
    private IReadOnlyList<(string Id, string Label, bool Selected, bool SignIn)> switchTargets = [];
    private nint[] animationFrames = [];
    private int animationIndex;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? animationTimer;
    private bool chargingAnimation;
    private bool displaySleeping;
    private bool reduceMotion;
    private bool registered;
    private bool attached;
    private bool disposed;
    private bool menuOpen;
    private long lastSelectTick;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? selectTimer;
    private TrayAnchor pendingSelectAnchor;
    private bool hasPendingSelect;

    public TrayIcon(
        nint hwnd,
        string iconPath,
        string openLabel,
        string quitLabel,
        string tooltip,
        string compactLabel,
        string refreshLabel,
        string settingsLabel = "Settings",
        string checkUpdatesLabel = "Check for updates",
        string quickControlsLabel = "Quick controls",
        string switchCarLabel = "Switch car")
    {
        this.hwnd = hwnd;
        this.openLabel = openLabel;
        this.quitLabel = quitLabel;
        this.compactLabel = compactLabel;
        this.refreshLabel = refreshLabel;
        this.settingsLabel = settingsLabel;
        this.checkUpdatesLabel = checkUpdatesLabel;
        this.quickControlsLabel = quickControlsLabel;
        this.switchCarLabel = switchCarLabel;
        lightTaskbar = ReadLightTaskbar();
        taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
        this.iconPath = iconPath;
        smallIconSize = TaskbarIconSize();
        icon = LoadIcon(iconPath);
        subclass = HandleMessage;
        data = new Native.NotifyIconData
        {
            Size = (uint)Marshal.SizeOf<Native.NotifyIconData>(),
            Window = hwnd,
            Id = 1,
            Flags = 0x0087,
            CallbackMessage = TrayMessage,
            Icon = icon,
            Tip = tooltip is { Length: > TipLength } ? tooltip[..TipLength] : tooltip ?? string.Empty,
            Info = "",
            Title = "",
            Version = 4
        };

        attached = icon != 0 && Native.SetWindowSubclass(hwnd, subclass, 1, 0);
        if (attached)
        {
            Register();
        }
    }

    public event Action<TrayAnchor>? TogglePanel;
    public event Action? OpenMainWindow;

    /// <summary>Raised by the "Open compact panel" menu item with the tray rect for anchoring.</summary>
    public event Action<TrayAnchor>? OpenCompactPanel;

    /// <summary>
    /// Raised by the "Refresh" menu item. No data is read or fabricated here; a host decides
    /// what, if anything, a refresh means.
    /// </summary>
    public event Action? RefreshRequested;

    /// <summary>Raised by the "Settings" menu item. The item is shown only while a handler is subscribed.</summary>
    public event Action? SettingsRequested;

    /// <summary>Raised by the "Check for updates" menu item. The item is shown only while a handler is subscribed.</summary>
    public event Action? UpdateCheckRequested;

    /// <summary>Raised by a Quick controls item. The host sends it through the same gates as a Now tile.</summary>
    public event Action<NowQuickControl, string>? QuickControlRequested;

    /// <summary>Raised by a Switch car item with the opaque id the model carried.</summary>
    public event Action<string>? SwitchCarRequested;

    /// <summary>
    /// Raised by any command row in the new menu model. The request carries the command case,
    /// copied parameters and the selected car's opaque id; the tray never dispatches it. The host
    /// must still run its normal capability, scope, consent and cooldown gates.
    /// </summary>
    public event Action<TrayCommandRequest>? CommandRequested;

    /// <summary>Raised by a dormant-brand row that needs sign-in before it can own a car.</summary>
    public event Action<string>? SignInRequested;

    public event Action? Quit;

    public bool IsRegistered
    {
        get
        {
            lock (gate)
            {
                return registered;
            }
        }
    }

    public static int GetWindowDpi(nint window)
    {
        var dpi = Native.GetDpiForWindow(window);
        return dpi == 0 ? 96 : (int)dpi;
    }

    internal static int GetAnchorDpi(PointInt32 point, nint fallbackWindow)
    {
        var monitor = Native.MonitorFromPoint(point, 2);
        return monitor != 0 && Native.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0
            ? (int)dpi
            : GetWindowDpi(fallbackWindow);
    }

    internal TrayAnchor GetAnchor() => GetAnchor(null);

    /// <summary>
    /// Updates the ambient icon and tooltip in one shell call. <paramref name="glyph"/> is a
    /// stable domain key (see <c>TrayGlyphKey</c>); an asset at <c>Assets/Tray/{glyph}.ico</c> is
    /// picked up when it exists, otherwise the bundled icon stays. <paramref name="tooltip"/> is
    /// an already-localized string. Safe from any thread; nothing escapes to the caller.
    /// </summary>
    public void SetStatus(string glyph, string tooltip)
    {
        try
        {
            var key = glyph ?? string.Empty;
            var tip = tooltip ?? string.Empty;
            if (tip.Length > TipLength)
            {
                tip = tip[..TipLength];
            }

            var glyphChanged = !string.Equals(this.glyph, key, StringComparison.Ordinal);
            lock (gate)
            {
                if (disposed
                    || (registered
                        && string.Equals(this.glyph, key, StringComparison.Ordinal)
                        && string.Equals(data.Tip, tip, StringComparison.Ordinal)))
                {
                    return;
                }

                // Keep the registration record current so a TaskbarCreated re-add restores
                // the same status, then issue NIM_MODIFY with only ICON and TIP touched.
                this.glyph = key;
                data.Icon = IconFor(key);
                data.Tip = tip;

                // A first ADD lost to a busy Explorer left no icon and no later TaskbarCreated
                // to retry against, stranding tray residency until restart. Status updates are
                // host-throttled (activation, refresh, timers), so retrying here is bounded.
                if (!registered && attached)
                {
                    Register();
                }

                if (registered)
                {
                    var modified = data;
                    modified.Flags = NifIcon | NifTip | NifShowTip;
                    Native.NotifyIcon(ModifyIcon, ref modified);
                }
            }

            if (glyphChanged)
            {
                ApplyAnimation();
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-status", exception);
        }
    }

    /// <summary>Shows a fixed menu model. Safe from any thread.</summary>
    public void SetMenuModel(global::Hisingen.Domain.TrayMenuModel model)
    {
        var fixedModel = model ?? global::Hisingen.Domain.TrayMenuModel.Empty;
        SetMenuSource(() => fixedModel);
    }

    /// <summary>
    /// Supplies the menu model each time the menu opens, so a row that depends on the clock (the
    /// reading age) is current when it is read. Safe from any thread.
    /// </summary>
    public void SetMenuSource(Func<global::Hisingen.Domain.TrayMenuModel> source)
    {
        lock (gate)
        {
            menuSource = source;
        }
    }

    private global::Hisingen.Domain.TrayMenuModel CurrentMenuModel()
    {
        Func<global::Hisingen.Domain.TrayMenuModel>? source;
        lock (gate)
        {
            source = menuSource;
        }

        try
        {
            return source?.Invoke() ?? global::Hisingen.Domain.TrayMenuModel.Empty;
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-menu-model", exception);
            return global::Hisingen.Domain.TrayMenuModel.Empty;
        }
    }

    private TrayMenuModel CurrentCommandModel()
    {
        Func<TrayMenuModel>? source;
        lock (gate)
        {
            source = commandSource;
        }

        try
        {
            return source?.Invoke() ?? TrayMenuModel.Empty;
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-command-model", exception);
            return TrayMenuModel.Empty;
        }
    }

    /// <summary>Shows a fixed command/fleet model alongside the legacy summary menu.</summary>
    public void SetCommandModel(TrayMenuModel model)
    {
        var fixedModel = model ?? TrayMenuModel.Empty;
        SetCommandSource(() => fixedModel);
    }

    /// <summary>Composes the command rows each time the menu opens, so gate reasons stay current.</summary>
    public void SetCommandSource(Func<TrayMenuModel> source)
    {
        lock (gate)
        {
            commandSource = source;
        }
    }

    /// <summary>
    /// Replaces the tooltip with a host-composed fleet view. Every figure comes from the model;
    /// an unreported reading is omitted. The glyph and the priority ladder are unchanged.
    /// <para>
    /// SetStatus still owns the tooltip too, so the host must pick one source: a later
    /// SetStatus call overwrites this fleet tooltip. The host's normal tray-status path should
    /// either keep passing the fleet-composed text as its tooltip, or call SetFleetStatus last.
    /// </para>
    /// </summary>
    public void SetFleetStatus(string glyph, TrayFleetTooltip fleet)
    {
        var tip = fleet is null ? string.Empty : TrayFleetTooltipComposer.Compose(fleet);
        SetStatus(glyph, tip);
    }

    /// <summary>
    /// Turns the size-step breathing on or off for the activity glyphs: charging, an in-flight
    /// remote operation and the brief charge-complete acknowledgement. With animation off, or when
    /// the glyph is a resting state, the static ICO selected by the priority ladder is used.
    /// </summary>
    public void SetChargingAnimation(bool enabled)
    {
        chargingAnimation = enabled;
        ApplyAnimation();
    }

    /// <summary>Pauses continuous icon motion while the display is asleep.</summary>
    public void SetDisplaySleeping(bool sleeping)
    {
        displaySleeping = sleeping;
        ApplyAnimation();
    }

    /// <summary>React immediately when the reader changes Reduce Motion while the app runs.</summary>
    public void SetReducedMotion(bool reduced)
    {
        reduceMotion = reduced;
        ApplyAnimation();
    }

    /// <summary>
    /// Recolours the status glyph with the reader's accent when tinting is on. Windows notification
    /// icons are bitmaps with no template-image tint, so this paints the shipped white glyph. A
    /// failure keeps the untinted asset and is recorded rather than breaking the status update.
    /// Tinted icons are cached per (glyph, colour, theme) in <see cref="TintIconCache"/> and
    /// reused across calls; they are destroyed only at Dispose, after NIM_DELETE.
    /// </summary>
    public void SetTint(bool enabled, uint? colorRef = null)
    {
        var nextColor = colorRef ?? AccentColorRef();
        if (tintTrayIcon == enabled && tintColor == nextColor)
        {
            return;
        }

        tintTrayIcon = enabled;
        tintColor = nextColor;

        // Cached tinted icons stay alive: IconFor below reuses or creates the tinted
        // glyph for the new state instead of destroying the old one. Only the animation
        // frames are rebuilt here: collect them, re-issue the shell icon, and only then
        // destroy them. Destroying a handle the shell registration still points at
        // leaves the shell holding a destroyed icon until the modify lands.
        nint[] staleFrames;
        lock (gate)
        {
            staleFrames = animationFrames
                .Where(handle => handle != 0)
                .ToArray();
            animationFrames = [];
            StopAnimation();
            if (registered)
            {
                data.Icon = IconFor(glyph);
                var modified = data;
                modified.Flags = NifIcon | NifShowTip;
                Native.NotifyIcon(ModifyIcon, ref modified);
            }
        }

        foreach (var handle in staleFrames)
        {
            DestroyIconLogged(handle, "tray-animation-dispose");
        }

        ApplyAnimation();
    }

    private static uint AccentColorRef()
    {
        try
        {
            var accent = new Windows.UI.ViewManagement.UISettings().GetColorValue(
                Windows.UI.ViewManagement.UIColorType.Accent);
            return (uint)(accent.B | accent.G << 8 | accent.R << 16);
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-accent", exception);
            return 0x00FFFFFF;
        }
    }

    private static void DestroyIconLogged(nint handle, string stage)
    {
        if (handle == 0)
        {
            return;
        }

        try
        {
            Native.DestroyIcon(handle);
        }
        catch (Exception exception)
        {
            StartupLog.Write(stage, exception);
        }
    }

    private bool AnimationAllowed() =>
        chargingAnimation && !displaySleeping && !reduceMotion
        && (string.Equals(glyph, global::Hisingen.Domain.TrayGlyphKey.Charging, StringComparison.Ordinal)
            || string.Equals(glyph, global::Hisingen.Domain.TrayGlyphKey.RemoteOperation,
                StringComparison.Ordinal)
            || string.Equals(glyph, global::Hisingen.Domain.TrayGlyphKey.ChargingComplete,
                StringComparison.Ordinal));

    /// <summary>
    /// Builds at most <see cref="MaxAnimationFrames"/> HICON frames from the already-shipped
    /// charging ICO. Only the requested icon size changes, so no new asset and no fabricated
    /// artwork is needed. A missing ICO leaves the static fallback in place.
    /// </summary>
    private void EnsureAnimationFrames()
    {
        if (animationFrames.Length > 0 || !AnimationAllowed())
        {
            return;
        }

        try
        {
            var root = Path.Combine(AppContext.BaseDirectory, "Assets", "Tray");
            var path = lightTaskbar ? Path.Combine(root, "Light", glyph + ".ico") : Path.Combine(root, glyph + ".ico");
            if (!File.Exists(path))
            {
                path = Path.Combine(root, glyph + ".ico");
            }

            if (!File.Exists(path))
            {
                return;
            }

            int[] steps = [0, 1, 2, 1];
            var frames = new List<nint>(MaxAnimationFrames);
            foreach (var step in steps)
            {
                var source = LoadIconAt(path, Math.Max(16, smallIconSize + step));
                var handle = source;
                if (tintTrayIcon && source != 0)
                {
                    var tinted = TintIcon(source, tintColor);
                    if (tinted != 0)
                    {
                        handle = tinted;
                        Native.DestroyIcon(source);
                    }
                }

                if (handle != 0)
                {
                    frames.Add(handle);
                }

                if (frames.Count == MaxAnimationFrames)
                {
                    break;
                }
            }

            animationFrames = frames.ToArray();
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-animation-frames", exception);
        }
    }

    private void ApplyAnimation()
    {
        try
        {
            if (!AnimationAllowed())
            {
                StopAnimation();
                RestoreStaticIcon();
                return;
            }

            EnsureAnimationFrames();
            if (animationFrames.Length <= 1)
            {
                StopAnimation();
                RestoreStaticIcon();
                return;
            }

            animationTimer ??= Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()?.CreateTimer();
            if (animationTimer is null)
            {
                // No dispatcher on this thread: the static ICO stays, nothing is dispatched.
                return;
            }

            animationTimer.Interval = AnimationStep;
            animationTimer.Tick -= OnAnimationTick;
            animationTimer.Tick += OnAnimationTick;
            animationTimer.Start();
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-animation", exception);
        }
    }

    private void OnAnimationTick(
        Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!AnimationAllowed() || animationFrames.Length <= 1)
        {
            StopAnimation();
            RestoreStaticIcon();
            return;
        }

        animationIndex = (animationIndex + 1) % animationFrames.Length;
        lock (gate)
        {
            if (disposed || !registered)
            {
                return;
            }

            data.Icon = animationFrames[animationIndex];
            var modified = data;
            modified.Flags = NifIcon | NifShowTip;
            Native.NotifyIcon(ModifyIcon, ref modified);
        }
    }

    private void StopAnimation()
    {
        animationTimer?.Stop();
        animationIndex = 0;
    }

    private void RestoreStaticIcon()
    {
        lock (gate)
        {
            if (disposed || !registered)
            {
                return;
            }

            data.Icon = IconFor(glyph);
            var modified = data;
            modified.Flags = NifIcon | NifShowTip;
            Native.NotifyIcon(ModifyIcon, ref modified);
        }
    }

    private void ClearAnimationFrames()
    {
        StopAnimation();
        foreach (var handle in animationFrames)
        {
            if (handle == 0)
            {
                continue;
            }

            try
            {
                Native.DestroyIcon(handle);
            }
            catch (Exception exception)
            {
                StartupLog.Write("tray-animation-dispose", exception);
            }
        }

        animationFrames = [];
    }

    private static bool ReadLightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ThemePersonalizeKey);
            return key?.GetValue(TaskbarThemeValue) is int value && value == 1;
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-taskbar-theme", exception);
            return false;
        }
    }

    /// <summary>
    /// Re-reads the taskbar theme. On a change the plain glyph cache is dropped, the icon is
    /// reselected and re-issued with NIM_MODIFY, and only then are the old plain handles
    /// destroyed. Cached tinted icons are keyed by the theme variant, so they stay alive for
    /// a flip back; they are destroyed only at Dispose.
    /// </summary>
    private void ApplyTaskbarTheme()
    {
        var light = ReadLightTaskbar();
        nint[] stale;
        lock (gate)
        {
            if (disposed || light == lightTaskbar)
            {
                return;
            }

            lightTaskbar = light;
            StopAnimation();
            stale = glyphIcons.Values.Concat(animationFrames)
                .Where(handle => handle != 0 && handle != icon)
                .Distinct()
                .ToArray();
            glyphIcons.Clear();
            animationFrames = [];
            data.Icon = IconFor(glyph);
            if (registered)
            {
                var modified = data;
                modified.Flags = NifIcon | NifTip | NifShowTip;
                Native.NotifyIcon(ModifyIcon, ref modified);
            }
        }

        foreach (var handle in stale)
        {
            try
            {
                Native.DestroyIcon(handle);
            }
            catch (Exception exception)
            {
                StartupLog.Write("tray-theme", exception);
            }
        }

        ApplyAnimation();
    }

    /// <summary>The messages after which the taskbar's scale may differ: this window's DPI
    /// changed, the display mode changed, or the taskbar resized its reserved area.</summary>
    internal static bool MayChangeDpi(uint message, nuint wParam) =>
        message is WmDpiChanged or WmDisplayChange
        || (message == WmSettingChange && wParam == SpiSetWorkArea);

    /// <summary>The tray sits on the primary taskbar, so its icons follow that monitor's scale
    /// and not the scale of whichever monitor the main window is on.</summary>
    private int TaskbarIconSize() => SmallIconSizeFor(GetAnchorDpi(new PointInt32(0, 0), hwnd));

    /// <summary>
    /// Reloads every icon at the new size. As with a theme change, the shell gets the new icon
    /// with NIM_MODIFY before any old handle is destroyed.
    /// </summary>
    private void ApplyTaskbarDpi()
    {
        var size = TaskbarIconSize();
        nint[] stale;
        lock (gate)
        {
            if (disposed || size == smallIconSize)
            {
                return;
            }

            var previousSize = smallIconSize;
            smallIconSize = size;
            var reloaded = LoadIcon(iconPath);
            if (reloaded == 0)
            {
                smallIconSize = previousSize;
                return;
            }

            StopAnimation();
            stale = glyphIcons.Values.Concat(animationFrames)
                .Concat(tintedCache.HandlesAndClear())
                .Append(icon)
                .Where(handle => handle != 0 && handle != reloaded)
                .Distinct()
                .ToArray();
            glyphIcons.Clear();
            animationFrames = [];
            icon = reloaded;
            data.Icon = IconFor(glyph);
            if (registered)
            {
                var modified = data;
                modified.Flags = NifIcon | NifTip | NifShowTip;
                Native.NotifyIcon(ModifyIcon, ref modified);
            }
        }

        foreach (var handle in stale)
        {
            DestroyIconLogged(handle, "tray-dpi");
        }

        ApplyAnimation();
    }

    private static bool IsThemeChange(nint lParam)
    {
        if (lParam == 0)
        {
            return false;
        }

        try
        {
            return string.Equals(Marshal.PtrToStringUni(lParam), ThemeChangeArea, StringComparison.Ordinal);
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-setting-change", exception);
            return false;
        }
    }

    private nint IconFor(string key)
    {
        var source = GlyphFor(key);
        if (!tintTrayIcon || source == 0 || source == icon)
        {
            return source;
        }

        var cacheKey = new TintCacheKey(key, tintColor, lightTaskbar);
        var recolored = tintedCache.GetOrCreate(cacheKey, () => TintIcon(source, tintColor));
        return recolored != 0 ? recolored : source;
    }

    private nint GlyphFor(string key)
    {
        if (!IsAllowedGlyphKey(key))
        {
            return icon;
        }

        if (glyphIcons.TryGetValue(key, out var cached))
        {
            return cached;
        }

        // A light taskbar takes the Light set; a missing file falls back to the dark set, then to
        // the bundled icon.
        var root = Path.Combine(AppContext.BaseDirectory, "Assets", "Tray");
        nint loaded = 0;
        if (lightTaskbar)
        {
            var lightPath = Path.Combine(root, "Light", key + ".ico");
            loaded = File.Exists(lightPath) ? LoadIcon(lightPath) : 0;
        }

        if (loaded == 0)
        {
            var path = Path.Combine(root, key + ".ico");
            loaded = File.Exists(path) ? LoadIcon(path) : 0;
        }

        if (loaded == 0)
        {
            return icon;
        }

        glyphIcons[key] = loaded;
        return loaded;
    }

    /// <summary>
    /// Paints every opaque pixel of the white glyph with the accent, keeping its alpha. The
    /// notification area has no template-image tint, so this is the Windows equivalent of the
    /// macOS menu-bar tint. Any GDI failure returns zero and the caller keeps the plain asset.
    /// </summary>
    private static nint TintIcon(nint source, uint colorRef)
    {
        if (source == 0 || !Native.GetIconInfo(source, out var info))
        {
            return 0;
        }

        nint memory = 0;
        nint mask = 0;
        nint color = 0;
        try
        {
            if (info.Color == 0)
            {
                return 0;
            }

            var bitmap = new Native.Bitmap();
            if (Native.GetObject(info.Color, Marshal.SizeOf<Native.Bitmap>(), ref bitmap) == 0)
            {
                return 0;
            }

            var width = Math.Abs(bitmap.Width);
            var height = Math.Abs(bitmap.Height);
            if (width <= 0 || height <= 0)
            {
                return 0;
            }

            var header = new Native.BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<Native.BitmapInfoHeader>(),
                Width = width,
                Height = -height,
                Planes = 1,
                BitCount = 32,
                Compression = 0,
                SizeImage = (uint)(width * height * 4)
            };
            var format = new Native.BitmapInfo { Header = header };
            var pixels = new byte[width * height * 4];
            var screen = Native.CreateCompatibleDC(0);
            if (screen == 0)
            {
                return 0;
            }

            try
            {
                if (Native.GetDIBits(screen, info.Color, 0, (uint)height, pixels, ref format, 0) == 0)
                {
                    return 0;
                }
            }
            finally
            {
                Native.DeleteDC(screen);
            }

            var blue = (byte)(colorRef & 0xFF);
            var green = (byte)((colorRef >> 8) & 0xFF);
            var red = (byte)((colorRef >> 16) & 0xFF);
            for (var index = 0; index < pixels.Length; index += 4)
            {
                if (pixels[index + 3] == 0)
                {
                    continue;
                }

                pixels[index] = blue;
                pixels[index + 1] = green;
                pixels[index + 2] = red;
            }

            memory = Native.CreateCompatibleDC(0);
            if (memory == 0)
            {
                return 0;
            }

            var bits = nint.Zero;
            color = Native.CreateDIBSection(memory, ref format, 0, out bits, 0, 0);
            if (color == 0 || bits == nint.Zero)
            {
                return 0;
            }

            Marshal.Copy(pixels, 0, bits, pixels.Length);
            var maskBytes = new byte[((width + 31) / 32) * 4 * height];
            mask = Native.CreateBitmap(width, height, 1, 1, maskBytes);
            if (mask == 0)
            {
                return 0;
            }

            var icon = new Native.IconInfo { IsIcon = 1, Color = color, Mask = mask };
            return Native.CreateIconIndirect(ref icon);
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-tint", exception);
            return 0;
        }
        finally
        {
            if (color != 0)
            {
                Native.DeleteObject(color);
            }

            if (mask != 0)
            {
                Native.DeleteObject(mask);
            }

            if (memory != 0)
            {
                Native.DeleteDC(memory);
            }

            if (info.Color != 0)
            {
                Native.DeleteObject(info.Color);
            }

            if (info.Mask != 0)
            {
                Native.DeleteObject(info.Mask);
            }
        }
    }

    /// <summary>
    /// Loads an icon file at the shell's small-icon size for this DPI. A multi-size ICO then
    /// supplies the frame that matches, rather than a stretched default.
    /// </summary>
    private nint LoadIcon(string path) => LoadIconAt(path, smallIconSize);

    /// <summary>Loads one animation frame at an explicit icon size from the same ICO file.</summary>
    private nint LoadIconAt(string path, int size) =>
        Native.LoadImage(0, path, ImageIcon, size, size, LoadFromFile);

    private static int SmallIconSizeFor(int dpi)
    {
        var metric = Native.GetSystemMetricsForDpi(SmallIconMetric, (uint)dpi);
        return metric > 0 ? metric : 16 * dpi / 96;
    }

    /// <summary>
    /// Only the stable keys the resolver can produce may name an asset. The domain list holds
    /// lowercase letters and hyphens only, so an accepted key can never become a path.
    /// </summary>
    private static bool IsAllowedGlyphKey(string key) =>
        global::Hisingen.Domain.TrayGlyphKey.All.Contains(key, StringComparer.Ordinal);

    private void Register()
    {
        lock (gate)
        {
            registered = Native.NotifyIcon(AddIcon, ref data);
            if (registered && !Native.NotifyIcon(SetVersion, ref data))
            {
                Native.NotifyIcon(DeleteIcon, ref data);
                registered = false;
            }
        }
    }

    private void Unregister()
    {
        lock (gate)
        {
            if (registered)
            {
                Native.NotifyIcon(DeleteIcon, ref data);
                registered = false;
            }
        }
    }

    private nint HandleMessage(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference)
    {
        // This runs inside the shell's subclass chain: no exception may cross back into it.
        var handled = false;
        try
        {
            if (taskbarCreated != 0 && message == taskbarCreated)
            {
                // Explorer restarts after some scale changes, so the size is read again first.
                ApplyTaskbarDpi();
                Unregister();
                Register();
            }
            else if (message == WmSettingChange && IsThemeChange(lParam))
            {
                ApplyTaskbarTheme();
            }
            else if (MayChangeDpi(message, wParam))
            {
                ApplyTaskbarDpi();
            }
            else if (message == TrayMessage && ((nuint)lParam >> 16 & 0xffff) == data.Id)
            {
                var notification = (uint)lParam & 0xffff;
                switch (notification)
                {
                    case Select:
                        handled = true;
                        var nowTick = Environment.TickCount64;
                        var doubleClickMs = Native.GetDoubleClickTime();
                        if (DecideSelectAction(hasPendingSelect, lastSelectTick, nowTick, doubleClickMs)
                            == TraySelectAction.OpenMainWindow)
                        {
                            // Two rapid clicks under version 4 arrive as two Selects. The
                            // first is deferred (below), so it never flashes the compact
                            // panel open; a double-click means "open the app" on Windows,
                            // so cancel the defer and route it to the main window. The
                            // tick resets, so a third rapid click starts a fresh defer.
                            CancelPendingSelect();
                            OpenMainWindow?.Invoke();
                        }
                        else
                        {
                            // Single click so far: defer the toggle by one double-click
                            // interval. If no second Select completes it in that window,
                            // the timer fires the toggle exactly as before.
                            lastSelectTick = nowTick;
                            SchedulePendingSelect(GetAnchor(wParam), doubleClickMs);
                        }

                        break;
                    case KeySelect:
                        handled = true;
                        // A keyboard select toggles now, and must not leave a deferred
                        // mouse toggle queued behind it to toggle a second time.
                        CancelPendingSelect();
                        TogglePanel?.Invoke(GetAnchor(wParam));
                        break;
                    case ContextMenuMessage:
                        handled = true;
                        CancelPendingSelect();
                        ShowMenu(GetAnchor().Point);
                        break;
                }
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-message", exception);
        }

        if (handled)
        {
            return 0;
        }

        try
        {
            return Native.DefSubclassProc(window, message, wParam, lParam);
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-subclass", exception);
            return 0;
        }
    }

    /// <summary>
    /// True when <paramref name="nowTick"/> completes a double-click after
    /// <paramref name="lastTick"/> within the system double-click interval. A zero interval
    /// (the API failed) falls back to the 500 ms Windows default.
    /// </summary>
    internal static bool CompletesDoubleClick(long lastTick, long nowTick, int doubleClickMs)
    {
        if (lastTick == 0 || nowTick < lastTick)
        {
            return false;
        }

        return nowTick - lastTick <= DoubleClickIntervalMs(doubleClickMs);
    }

    /// <summary>The effective double-click interval: the system value, or the 500 ms
    /// Windows default when GetDoubleClickTime fails and returns zero.</summary>
    internal static int DoubleClickIntervalMs(int doubleClickMs) =>
        doubleClickMs > 0 ? doubleClickMs : 500;

    /// <summary>
    /// The defer decision for a Select: only a pending (deferred) first click that this
    /// Select completes within the double-click interval opens the main window; every
    /// other Select starts a new defer.
    /// </summary>
    internal static TraySelectAction DecideSelectAction(
        bool hasPendingSelect, long lastTick, long nowTick, int doubleClickMs) =>
        hasPendingSelect && CompletesDoubleClick(lastTick, nowTick, doubleClickMs)
            ? TraySelectAction.OpenMainWindow
            : TraySelectAction.DeferToggle;

    /// <summary>
    /// Defers one Select's toggle by the double-click interval on a dispatcher timer (the
    /// same GetForCurrentThread idiom as the animation timer; this subclass runs on the
    /// window's UI thread). No dispatcher means the toggle fires now rather than dropping
    /// the click. A second Select in the window cancels the defer before it can fire.
    /// </summary>
    private void SchedulePendingSelect(TrayAnchor anchor, int doubleClickMs)
    {
        // The toggle runs one double-click interval later; it is judged by when the click happened.
        pendingSelectAnchor = anchor with { ClickedAt = DateTimeOffset.UtcNow };
        hasPendingSelect = true;
        try
        {
            selectTimer ??= Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()?.CreateTimer();
            if (selectTimer is null)
            {
                FlushPendingSelect();
                return;
            }

            selectTimer.Tick -= OnSelectTimerTick;
            selectTimer.Tick += OnSelectTimerTick;
            selectTimer.Interval = TimeSpan.FromMilliseconds(DoubleClickIntervalMs(doubleClickMs));
            selectTimer.Stop();
            selectTimer.Start();
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-select-defer", exception);
            try
            {
                FlushPendingSelect();
            }
            catch (Exception flushException)
            {
                StartupLog.Write("tray-select-defer", flushException);
            }
        }
    }

    private void OnSelectTimerTick(
        Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        try
        {
            FlushPendingSelect();
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-select-defer", exception);
        }
    }

    /// <summary>Fires the deferred toggle once and clears the pending state.</summary>
    private void FlushPendingSelect()
    {
        if (!hasPendingSelect)
        {
            return;
        }

        var anchor = pendingSelectAnchor;
        hasPendingSelect = false;
        lastSelectTick = 0;
        selectTimer?.Stop();
        TogglePanel?.Invoke(anchor);
    }

    /// <summary>Drops a deferred toggle without firing it and resets the tick, so the
    /// next Select is judged as a fresh single click.</summary>
    private void CancelPendingSelect()
    {
        hasPendingSelect = false;
        lastSelectTick = 0;
        selectTimer?.Stop();
    }

    private TrayAnchor GetAnchor(nuint? messagePosition)
    {
        var identifier = new Native.NotifyIconIdentifier
        {
            Size = (uint)Marshal.SizeOf<Native.NotifyIconIdentifier>(),
            Window = hwnd,
            Id = data.Id
        };
        if (Native.NotifyIconGetRect(ref identifier, out var rect) >= 0 &&
            rect.Right > rect.Left && rect.Bottom > rect.Top)
        {
            var bounds = new RectInt32(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
            return new TrayAnchor(new PointInt32(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), bounds);
        }

        var point = default(PointInt32);
        if (messagePosition is { } position)
        {
            point = new PointInt32((short)(position & 0xffff), (short)(position >> 16 & 0xffff));
            if (point.X != -1 || point.Y != -1)
            {
                return new TrayAnchor(point, new RectInt32(point.X, point.Y, 0, 0));
            }
        }

        Native.GetCursorPos(out point);
        return new TrayAnchor(point, new RectInt32(point.X, point.Y, 0, 0));
    }

    /// <summary>
    /// Opts this process's popup menus into the app's light or dark appearance through the
    /// undocumented uxtheme ordinals every dark-mode Win32 app uses. Any failure leaves the
    /// system default menu; a missing export never stops the menu from showing.
    /// </summary>
    private static void ApplyMenuTheme()
    {
        try
        {
            var appearance = AppearanceService.Published;
            var mode = appearance.HighContrast ? PreferredAppModeDefault
                : appearance.Dark ? PreferredAppModeForceDark
                : PreferredAppModeForceLight;
            Native.SetPreferredAppMode(mode);
            Native.FlushMenuThemes();
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-menu-theme", exception);
        }
    }

    private static bool HasSubscribers(Delegate? handler) =>
        handler is not null && handler.GetInvocationList().Length > 0;

    /// <summary>
    /// Builds the menu from both models. Menu item ids are stable: 1-6 are the fixed commands, 100
    /// plus the control value is a legacy quick control, 1000 plus the position is a car, and 2000
    /// plus the position is a command row. An action with no subscriber is left out rather than
    /// shown dead; a gated command row is shown grayed with its reason instead of removed.
    /// </summary>
    private bool Build(nint menu, global::Hisingen.Domain.TrayMenuModel model)
    {
        var command = CurrentCommandModel();
        commandRows = command.AllCommands.ToArray();
        if (model.SummaryRow is { Length: > 0 } summary && !Native.AppendMenu(menu, MenuGrayed, 0, LiteralMenuText(summary)))
        {
            return false;
        }

        if (model.StatusRow is { Length: > 0 } status && !Native.AppendMenu(menu, MenuGrayed, 0, LiteralMenuText(status)))
        {
            return false;
        }

        if ((model.SummaryRow is not null || model.StatusRow is not null) && !Separator(menu))
        {
            return false;
        }

        if (!Native.AppendMenu(menu, 0, OpenMenuItem, openLabel) ||
            !Native.AppendMenu(menu, 0, CompactMenuItem, compactLabel) ||
            !Native.AppendMenu(menu, 0, RefreshMenuItem, refreshLabel))
        {
            return false;
        }

        var quick = HasSubscribers(QuickControlRequested) ? model.QuickControls : [];

        // Fleet data wins when the host supplies it; the legacy car list stays the fallback.
        // Sign-in-required cars sort first, then the active car, then the rest. Dormant brands
        // are appended as rows that request sign-in instead of pretending to switch a car.
        var targets = new List<(string Id, string Label, bool Selected, bool SignIn)>();
        if (command.Fleet.Count > 0)
        {
            foreach (var car in command.Fleet
                .OrderBy(car => car.SignInRequired ? 0 : 1)
                .ThenBy(car => car.Selected ? 0 : 1))
            {
                targets.Add((car.Id, car.SwitchLabel, car.Selected, car.SignInRequired));
            }
        }
        else if (HasSubscribers(SwitchCarRequested) && model.ShowsSwitchCar)
        {
            foreach (var car in model.Cars)
            {
                targets.Add((car.Id, car.Name, car.Selected, false));
            }
        }

        foreach (var brand in command.DormantBrands)
        {
            targets.Add((brand.Id, brand.Name, false, true));
        }

        switchTargets = targets;
        var showSwitch = targets.Count > 1 || targets.Any(target => target.SignIn);
        if ((quick.Count > 0 || showSwitch) && !Separator(menu))
        {
            return false;
        }

        if (quick.Count > 0 && !AppendSubmenu(menu, quickControlsLabel, sub =>
            {
                foreach (var item in quick)
                {
                    if (!Native.AppendMenu(sub, 0, QuickControlMenuBase + (uint)item.Control, LiteralMenuText(item.Label)))
                    {
                        return false;
                    }
                }

                return true;
            }))
        {
            return false;
        }

        if (showSwitch && !AppendSubmenu(menu, switchCarLabel, sub =>
            {
                for (var index = 0; index < targets.Count; index++)
                {
                    var target = targets[index];
                    var flags = target.Selected ? MenuChecked : 0;
                    var label = target.SignIn && !string.IsNullOrWhiteSpace(command.SignInHint)
                        ? target.Label + " · " + command.SignInHint
                        : target.Label;
                    if (!Native.AppendMenu(sub, flags, CarMenuBase + (uint)index, LiteralMenuText(label)))
                    {
                        return false;
                    }
                }

                return true;
            }))
        {
            return false;
        }

        var commandRowsShown = HasSubscribers(CommandRequested)
            && command.CommandGroups.Any(group => group.Rows.Count > 0);
        if (commandRowsShown && !Separator(menu))
        {
            return false;
        }

        if (commandRowsShown)
        {
            var offset = 0;
            foreach (var group in command.CommandGroups)
            {
                if (group.Rows.Count == 0)
                {
                    continue;
                }

                if (!AppendSubmenu(menu, group.Label, sub =>
                    {
                        for (var index = 0; index < group.Rows.Count; index++)
                        {
                            var row = group.Rows[index];
                            var flags = row.IsEnabled ? 0u : MenuGrayed;
                            if (!Native.AppendMenu(
                                    sub, flags, CommandMenuBase + (uint)(offset + index), LiteralMenuText(row.MenuText)))
                            {
                                return false;
                            }
                        }

                        return true;
                    }))
                {
                    return false;
                }

                offset += group.Rows.Count;
            }
        }

        var settings = HasSubscribers(SettingsRequested);
        var updates = HasSubscribers(UpdateCheckRequested);
        if ((settings || updates) && !Separator(menu))
        {
            return false;
        }

        if ((settings && !Native.AppendMenu(menu, 0, SettingsMenuItem, settingsLabel)) ||
            (updates && !Native.AppendMenu(menu, 0, UpdateCheckMenuItem, checkUpdatesLabel)))
        {
            return false;
        }

        return Separator(menu) && Native.AppendMenu(menu, 0, QuitMenuItem, quitLabel);
    }

    private static bool Separator(nint menu) => Native.AppendMenu(menu, MenuSeparator, 0, null);

    private static string LiteralMenuText(string text) =>
        text.Replace("&", "&&", StringComparison.Ordinal).Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    private static bool AppendSubmenu(nint menu, string label, Func<nint, bool> fill)
    {
        var sub = Native.CreatePopupMenu();
        if (sub == 0)
        {
            return false;
        }

        // Once attached, the parent owns the submenu and destroys it with itself.
        if (fill(sub) && Native.AppendMenu(menu, MenuPopup, (nuint)sub, label))
        {
            return true;
        }

        Native.DestroyMenu(sub);
        return false;
    }

    private void ShowMenu(PointInt32 point)
    {
        if (menuOpen)
        {
            return;
        }

        menuOpen = true;
        try
        {
            TrackMenu(point);
        }
        finally
        {
            menuOpen = false;
        }
    }

    private void TrackMenu(PointInt32 point)
    {
        ApplyMenuTheme();
        var model = CurrentMenuModel();
        var menu = Native.CreatePopupMenu();
        if (menu == 0)
        {
            return;
        }

        uint selected = 0;
        try
        {
            if (Build(menu, model))
            {
                // Foreground first and WM_NULL after: the standard pair that lets a click anywhere
                // else dismiss a tray menu instead of leaving it stuck open.
                Native.SetForegroundWindow(hwnd);
                selected = Native.TrackPopupMenu(
                    menu, TrackReturnCommand | TrackRightButton | TrackBottomAlign | TrackRightAlign,
                    point.X, point.Y, 0, hwnd, 0);
                Native.PostMessage(hwnd, WmNull, 0, 0);
            }
        }
        finally
        {
            Native.DestroyMenu(menu);
        }

        if (selected >= CommandMenuBase)
        {
            var index = (int)(selected - CommandMenuBase);
            if (index >= 0 && index < commandRows.Count && commandRows[index].IsEnabled)
            {
                CommandRequested?.Invoke(commandRows[index]);
            }

            return;
        }

        if (selected >= CarMenuBase)
        {
            var index = (int)(selected - CarMenuBase);
            if (index >= 0 && index < switchTargets.Count)
            {
                var target = switchTargets[index];
                if (target.SignIn)
                {
                    SignInRequested?.Invoke(target.Id);
                }
                else
                {
                    SwitchCarRequested?.Invoke(target.Id);
                }
            }
            return;
        }

        if (selected >= QuickControlMenuBase)
        {
            var control = (NowQuickControl)(selected - QuickControlMenuBase);
            if (model.SelectedCarId is { Length: > 0 } vehicleId
                && model.QuickControls.Any(item => item.Control == control))
            {
                QuickControlRequested?.Invoke(control, vehicleId);
            }

            return;
        }

        switch (selected)
        {
            case OpenMenuItem:
                OpenMainWindow?.Invoke();
                break;
            case CompactMenuItem:
                OpenCompactPanel?.Invoke(GetAnchor(null));
                break;
            case RefreshMenuItem:
                RefreshRequested?.Invoke();
                break;
            case SettingsMenuItem:
                SettingsRequested?.Invoke();
                break;
            case UpdateCheckMenuItem:
                UpdateCheckRequested?.Invoke();
                break;
            case QuitMenuItem:
                Quit?.Invoke();
                break;
            default:
                lock (gate)
                {
                    if (!disposed && registered)
                    {
                        Native.NotifyIcon(SetFocus, ref data);
                    }
                }

                break;
        }
    }

    public void Dispose()
    {
        CancelPendingSelect();
        bool removeSubclass;
        nint[] glyphHandles;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            if (registered)
            {
                Native.NotifyIcon(DeleteIcon, ref data);
                registered = false;
            }

            removeSubclass = attached;
            attached = false;
            // NIM_DELETE above means the shell no longer references any of these handles,
            // so the cached tinted icons can finally be destroyed with the plain glyphs.
            glyphHandles = glyphIcons.Values
                .Concat(tintedCache.HandlesAndClear())
                .Where(handle => handle != 0 && handle != icon)
                .Distinct()
                .ToArray();
            glyphIcons.Clear();
        }

        // The shell registration is deleted above, so no icon handle is referenced by the
        // shell any more: animation frames can go now, not before the delete.
        ClearAnimationFrames();

        // Never hold the gate while removing the subclass: a callback already inside
        // HandleMessage may be waiting on it, and removal waits for callbacks to finish.
        if (removeSubclass)
        {
            try
            {
                Native.RemoveWindowSubclass(hwnd, subclass, 1);
            }
            catch (Exception exception)
            {
                StartupLog.Write("tray-dispose", exception);
            }
        }

        foreach (var handle in glyphHandles)
        {
            try
            {
                Native.DestroyIcon(handle);
            }
            catch (Exception exception)
            {
                StartupLog.Write("tray-dispose", exception);
            }
        }

        if (icon != 0)
        {
            try
            {
                Native.DestroyIcon(icon);
            }
            catch (Exception exception)
            {
                StartupLog.Write("tray-dispose", exception);
            }
        }
    }

    private static class Native
    {
        internal delegate nint SubclassProcedure(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct NotifyIconData
        {
            internal uint Size;
            internal nint Window;
            internal uint Id;
            internal uint Flags;
            internal uint CallbackMessage;
            internal nint Icon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            internal string Tip;
            internal uint State;
            internal uint StateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            internal string Info;
            internal uint Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            internal string Title;
            internal uint InfoFlags;
            internal Guid Guid;
            internal nint BalloonIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct NotifyIconIdentifier
        {
            internal uint Size;
            internal nint Window;
            internal uint Id;
            internal Guid Guid;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Rect
        {
            internal int Left;
            internal int Top;
            internal int Right;
            internal int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct IconInfo
        {
            internal int IsIcon;
            internal uint XHotspot;
            internal uint YHotspot;
            internal nint Mask;
            internal nint Color;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Bitmap
        {
            internal int Type;
            internal int Width;
            internal int Height;
            internal int WidthBytes;
            internal ushort Planes;
            internal ushort BitsPixel;
            internal nint Bits;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct BitmapInfoHeader
        {
            internal uint Size;
            internal int Width;
            internal int Height;
            internal ushort Planes;
            internal ushort BitCount;
            internal uint Compression;
            internal uint SizeImage;
            internal int XPelsPerMeter;
            internal int YPelsPerMeter;
            internal uint ColorsUsed;
            internal uint ColorsImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct BitmapInfo
        {
            internal BitmapInfoHeader Header;
            internal uint Colors;
        }

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern bool GetIconInfo(nint icon, out IconInfo info);

        [DllImport("gdi32.dll", EntryPoint = "GetObjectW", ExactSpelling = true)]
        internal static extern int GetObject(nint handle, int size, ref Bitmap bitmap);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        internal static extern nint CreateCompatibleDC(nint reference);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        internal static extern bool DeleteDC(nint dc);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        internal static extern int GetDIBits(
            nint dc, nint bitmap, uint start, uint lines, byte[] pixels,
            ref BitmapInfo info, uint usage);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        internal static extern nint CreateDIBSection(
            nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        internal static extern nint CreateBitmap(
            int width, int height, uint planes, uint bitsPerPixel, byte[]? bits);

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern nint CreateIconIndirect(ref IconInfo info);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        internal static extern bool DeleteObject(nint handle);

        [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", ExactSpelling = true)]
        internal static extern bool NotifyIcon(uint message, ref NotifyIconData data);

        [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconGetRect", ExactSpelling = true)]
        internal static extern int NotifyIconGetRect(ref NotifyIconIdentifier identifier, out Rect rect);

        [DllImport("comctl32.dll", ExactSpelling = true)]
        internal static extern bool SetWindowSubclass(nint window, SubclassProcedure callback, nuint id, nuint reference);

        [DllImport("comctl32.dll", ExactSpelling = true)]
        internal static extern bool RemoveWindowSubclass(nint window, SubclassProcedure callback, nuint id);

        [DllImport("comctl32.dll", ExactSpelling = true)]
        internal static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);

        [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", ExactSpelling = true, CharSet = CharSet.Unicode)]
        internal static extern uint RegisterWindowMessage(string message);

        [DllImport("user32.dll", EntryPoint = "LoadImageW", ExactSpelling = true, CharSet = CharSet.Unicode)]
        internal static extern nint LoadImage(nint instance, string name, uint type, int width, int height, uint flags);

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern bool DestroyIcon(nint icon);

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern bool GetCursorPos(out PointInt32 point);

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern int GetDoubleClickTime();

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern uint GetDpiForWindow(nint window);

        [DllImport("user32.dll")]
        internal static extern nint MonitorFromPoint(PointInt32 point, uint flags);

        [DllImport("shcore.dll")]
        internal static extern int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern int GetSystemMetricsForDpi(int index, uint dpi);

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern nint CreatePopupMenu();

        [DllImport("user32.dll", EntryPoint = "AppendMenuW", ExactSpelling = true, CharSet = CharSet.Unicode)]
        internal static extern bool AppendMenu(nint menu, uint flags, nuint id, string? name);

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern bool SetForegroundWindow(nint window);

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern uint TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern bool DestroyMenu(nint menu);

        // uxtheme ordinals: 135 is SetPreferredAppMode, 136 is FlushMenuThemes.
        [DllImport("uxtheme.dll", EntryPoint = "#135")]
        internal static extern int SetPreferredAppMode(int mode);

        [DllImport("uxtheme.dll", EntryPoint = "#136")]
        internal static extern void FlushMenuThemes();

        [DllImport("user32.dll", EntryPoint = "PostMessageW", ExactSpelling = true)]
        internal static extern bool PostMessage(nint window, uint message, nuint wParam, nint lParam);
    }
}
