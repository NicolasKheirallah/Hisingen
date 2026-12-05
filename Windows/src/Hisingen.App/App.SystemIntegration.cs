using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Lifecycle;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Storage;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Trips;
using System.Globalization;
using System.Net.Http;
using System.Net.NetworkInformation;
using Windows.Graphics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Windows.ApplicationModel.Resources;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class App
{
    private static bool ReadReducedMotion()
    {
        try
        {
            return !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        }
        catch (Exception exception)
        {
            StartupLog.Write("reduced-motion", exception);
            return false;
        }
    }

    /// <summary>Pushes the current Reduce Motion state to the shell, the panel and the window.</summary>
    private void UpdateReducedMotion()
    {
        var reduced = ReadReducedMotion();
        if (shell is { } state)
        {
            state.ReducedMotion = reduced;
        }

        panelController?.SetReducedMotion(reduced);
        if (window is { } main)
        {
            main.ReducedMotion = reduced;
            main.Tray?.SetReducedMotion(reduced);
        }
    }

    /// <summary>
    /// Follows the system animation setting while the app runs. The change event is not present on
    /// every supported build, so activation re-reads the setting as well.
    /// </summary>
    private void TrackAnimationSetting()
    {
        try
        {
            var settings = new Windows.UI.ViewManagement.UISettings();
            settings.AnimationsEnabledChanged += OnAnimationsEnabledChanged;
            animationSettings = settings;
        }
        catch (Exception exception)
        {
            StartupLog.Write("reduced-motion-events", exception);
        }

        if (window is { } main)
        {
            main.WindowActivated += () => UpdateReducedMotion();
        }
    }

    private void OnAnimationsEnabledChanged(object sender, object args) => Enqueue(UpdateReducedMotion);

    /// <summary>Registers the reader's editable shortcuts through one manager that reports conflicts.</summary>
    private void RegisterPanelHotkey(MainWindow main)
    {
        try
        {
            hotkeyManager = new HotkeyManager(
                WindowNative.GetWindowHandle(main),
                action => Enqueue(() => OnHotkey(action)));
            ApplyConfiguredHotkeys();
        }
        catch (Exception exception)
        {
            StartupLog.Write("hotkey", exception);
            ReportFailure("hotkey", "Shortcuts could not be registered. Keyboard controls are unavailable.");
        }
    }

    /// <summary>Applies the stored bindings, falling back to the shipped defaults when malformed.</summary>
    private IReadOnlyList<HotkeyApplyResult> ApplyConfiguredHotkeys()
    {
        if (hotkeyManager is null)
        {
            return [];
        }

        var bindings = new Dictionary<HotkeyAction, HotkeyBinding>();
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            var raw = TryGetPreference(SettingsPreferences.Hotkey(action), HotkeyBindings.DefaultText(action));
            bindings[action] = HotkeyBindings.Parse(raw, action) ?? HotkeyBindings.Default(action);
        }

        return hotkeyManager.Apply(bindings);
    }

    /// <summary>Navigation and panel actions only; a shortcut never sends a vehicle command.</summary>
    private void OnHotkey(HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.Panel:
                if (window?.Tray is { IsRegistered: true } tray)
                {
                    var anchor = tray.GetAnchor();
                    panelController?.Toggle(new ShellPoint(anchor.Point.X, anchor.Point.Y),
                        new ShellRect(anchor.Bounds.X, anchor.Bounds.Y, anchor.Bounds.Width, anchor.Bounds.Height));
                }
                else
                {
                    panelController?.ToggleFromShortcut();
                }
                break;
            case HotkeyAction.Refresh:
                OnRefreshRequested();
                break;
            case HotkeyAction.Now:
            case HotkeyAction.Plan:
            case HotkeyAction.Log:
            case HotkeyAction.Car:
                ShowExpanded();
                window?.OpenSurface(action switch
                {
                    HotkeyAction.Plan => ViewSurface.Plan,
                    HotkeyAction.Log => ViewSurface.Log,
                    HotkeyAction.Car => ViewSurface.Car,
                    _ => ViewSurface.Now
                });
                break;
            case HotkeyAction.Settings:
                ShowExpanded();
                window?.OpenSettings();
                break;
        }
    }
}
