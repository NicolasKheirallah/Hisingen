using Hisingen.Domain;
using Microsoft.UI.Dispatching;
using Microsoft.UI.System;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.Win32;
using Microsoft.Windows.System.Power;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Hisingen.App.Platform;

/// <summary>The appearance a theme render needs. Pure data, safe to pass across layers.</summary>
public readonly record struct AppearanceSnapshot(
    bool Dark, bool HighContrast, bool BatterySaver = false);

/// <summary>
/// Tracks the effective light/dark appearance and high-contrast state for the lifetime of the app.
/// No resources are touched here; the host turns <see cref="AppearanceChanged"/> into a theme render.
/// </summary>
public sealed class AppearanceService : IDisposable
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightTheme = "AppsUseLightTheme";

    private readonly DispatcherQueue? dispatcher = TryGetDispatcher();
    private ThemeSettings? themeSettings;
    private AppearancePreference? explicitPreference;
    private bool disposed;

    public AppearanceService()
    {
        try
        {
            // ColorValuesChanged is an extra cue only: ThemeSettings.Changed, wired per window
            // below, is the primary notification while that window is alive.
            var ui = new UISettings();
            ui.ColorValuesChanged += OnSystemChanged;
            uiSettings = ui;
        }
        catch (Exception exception)
        {
            StartupLog.Write("appearance-colour-events", exception);
        }

        try
        {
            PowerManager.EnergySaverStatusChanged += OnSystemChanged;
        }
        catch (Exception exception)
        {
            StartupLog.Write("appearance-energy-events", exception);
        }

        // The UWP AccessibilitySettings event is not delivered reliably on WinUI desktop and
        // fails with 0x80070490 on some builds. High contrast is read per window through
        // ThemeSettings and probed on every refresh. A change before any window is bound is
        // therefore observed on the next probe, not pushed; no event subscription is needed here.

        Current = Probe();
        Publish(Current);
    }

    private readonly UISettings? uiSettings;

    public AppearanceSnapshot Current { get; private set; }

    /// <summary>
    /// The latest snapshot published by a live service. Surfaces that do not own a service read
    /// this and subscribe to <see cref="GlobalAppearanceChanged"/> instead.
    /// </summary>
    public static AppearanceSnapshot Published { get; private set; } =
        new(SystemIsDark(), IsSystemHighContrast(), ReadBatterySaver());

    public bool IsDark => Current.Dark;

    public bool IsHighContrast => Current.HighContrast;

    public event EventHandler<AppearanceSnapshot>? AppearanceChanged;

    /// <summary>
    /// Process-wide appearance notifications for surfaces without their own service, such as the
    /// transient panels. Raised from Refresh alongside <see cref="AppearanceChanged"/>.
    /// </summary>
    public static event EventHandler<AppearanceSnapshot>? GlobalAppearanceChanged;

    /// <summary>
    /// Explicit in-app light/dark choice from the settings UI. Null or Unset follows the system
    /// colour mode; WinUI's startup RequestedTheme is never treated as an override.
    /// </summary>
    public AppearancePreference? RequestedAppearance
    {
        get => explicitPreference;
        set
        {
            explicitPreference = value is AppearancePreference.Unset ? null : value;
            Refresh();
        }
    }

    /// <summary>Sets the explicit preference; null follows the system colour mode.</summary>
    public void SetRequestedAppearance(AppearancePreference? preference) => RequestedAppearance = preference;

    /// <summary>
    /// Wires the reliable per-window contrast notification. Call once a top-level window exists;
    /// ThemeSettings.Changed only fires while that window is alive.
    /// </summary>
    public void AttachWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        AttachWindow(new Microsoft.UI.WindowId(window.AppWindow.Id.Value));
    }

    public void AttachWindow(Microsoft.UI.WindowId windowId)
    {
        if (disposed)
        {
            return;
        }

        try
        {
            if (themeSettings is { } previous)
            {
                previous.Changed -= OnSystemChanged;
            }

            themeSettings = ThemeSettings.CreateForWindowId(new Microsoft.UI.WindowId(windowId.Value));
            themeSettings.Changed += OnSystemChanged;
            Refresh();
        }
        catch (Exception exception)
        {
            StartupLog.Write("appearance-window", exception);
        }
    }

    /// <summary>Recomputes the snapshot and raises <see cref="AppearanceChanged"/> only on a change.</summary>
    public void Refresh()
    {
        if (disposed)
        {
            return;
        }

        var next = Probe();
        if (next == Current)
        {
            return;
        }

        Current = next;
        Publish(next);
        try
        {
            AppearanceChanged?.Invoke(this, next);
        }
        catch (Exception exception)
        {
            StartupLog.Write("appearance-event", exception);
        }
    }

    /// <summary>The same resolution the service uses, for hosts that do not keep an instance.</summary>
    public AppearanceSnapshot Probe()
    {
        var highContrast = ReadHighContrast();
        var systemDark = ReadSystemDark(highContrast);
        var requested = ReadRequested();
        return new AppearanceSnapshot(
            AppearanceResolver.ResolveAppearance(requested, systemDark, highContrast),
            highContrast,
            ReadBatterySaver());
    }

    /// <summary>Legacy probe for callers of ThemeService.IsSystemDark().</summary>
    public static bool SystemIsDark() => ReadSystemDark(ReadHighContrastStatic());

    public static bool IsSystemHighContrast() => ReadHighContrastStatic();

    /// <summary>Renders a dictionary with the current snapshot and the shipped palette.</summary>
    public void ApplyTo(ResourceDictionary resources, ThemeId theme = ThemeId.Hisingen) =>
        ThemeService.Apply(theme, Current, resources);

    private bool ReadHighContrast()
    {
        if (themeSettings is { } settings)
        {
            try
            {
                return settings.HighContrast;
            }
            catch (Exception exception)
            {
                StartupLog.Write("appearance-contrast-window", exception);
            }
        }

        return ReadHighContrastStatic();
    }

    private static bool ReadSystemDark(bool highContrast)
    {
        try
        {
            var settings = new UISettings();
            if (highContrast)
            {
                // Contrast themes are identified by which end of the scheme is dark.
                return BackgroundIsDarkerThanForeground(settings);
            }

            // Windows stores the app colour-mode picker here. UISettings colours can lag or stay
            // light for unpackaged apps, so the registry choice is the primary system signal.
            return TryReadAppsUseLightTheme(out var appsLight)
                ? !appsLight
                : BackgroundIsDarkerThanForeground(settings);
        }
        catch (Exception exception)
        {
            StartupLog.Write("appearance-system", exception);
            return false;
        }
    }

    private static bool BackgroundIsDarkerThanForeground(UISettings settings)
    {
        var background = settings.GetColorValue(UIColorType.Background);
        var foreground = settings.GetColorValue(UIColorType.Foreground);
        return Luminance(background) < Luminance(foreground);
    }

    private static double Luminance(Color colour) =>
        (0.2126 * colour.R + 0.7152 * colour.G + 0.0722 * colour.B) / 255d;

    private static bool TryReadAppsUseLightTheme(out bool light)
    {
        light = true;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            if (key?.GetValue(AppsUseLightTheme) is int value)
            {
                light = value != 0;
                return true;
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("appearance-registry", exception);
        }

        return false;
    }

    /// <summary>
    /// Only an explicit in-app choice counts. Application.Current.RequestedTheme mirrors the
    /// system at startup, so reading it back as an override would hide live system flips.
    /// </summary>
    private AppearancePreference ReadRequested() =>
        explicitPreference ?? AppearancePreference.Unset;

    private static void Publish(AppearanceSnapshot snapshot)
    {
        Published = snapshot;
        try
        {
            GlobalAppearanceChanged?.Invoke(null, snapshot);
        }
        catch (Exception exception)
        {
            StartupLog.Write("appearance-global-event", exception);
        }
    }

    private static bool ReadBatterySaver()
    {
        try
        {
            return PowerManager.EnergySaverStatus == EnergySaverStatus.On;
        }
        catch (Exception exception)
        {
            StartupLog.Write("appearance-battery-saver", exception);
            return false;
        }
    }

    private static bool ReadHighContrastStatic()
    {
        try
        {
            return new AccessibilitySettings().HighContrast;
        }
        catch (Exception exception)
        {
            StartupLog.Write("appearance-contrast", exception);
            return false;
        }
    }

    private static DispatcherQueue? TryGetDispatcher()
    {
        try
        {
            return DispatcherQueue.GetForCurrentThread();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void OnSystemChanged(object? sender, object args)
    {
        if (disposed)
        {
            return;
        }

        if (dispatcher is null)
        {
            Refresh();
        }
        else if (dispatcher.HasThreadAccess)
        {
            Refresh();
        }
        else
        {
            dispatcher.TryEnqueue(Refresh);
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        try
        {
            if (uiSettings is { } ui)
            {
                ui.ColorValuesChanged -= OnSystemChanged;
            }

            PowerManager.EnergySaverStatusChanged -= OnSystemChanged;

            if (themeSettings is { } settings)
            {
                settings.Changed -= OnSystemChanged;
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("appearance-dispose", exception);
        }

        themeSettings = null;
    }
}
