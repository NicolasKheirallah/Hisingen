using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Lifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class MainWindow
{
    private const uint WmSysCommand = 0x0112;
    private const uint MfString = 0x00000000;
    private const uint MfSeparator = 0x00000800;
    private const uint SystemMenuRefresh = 0x9001;
    private const uint SystemMenuSettings = 0x9002;
    private const uint SystemMenuUpdates = 0x9003;
    private const uint SystemMenuAbout = 0x9004;
    private const uint SystemMenuQuit = 0x9005;

    private bool systemMenuInstalled;
    private string? trayCriticalLabel;

    /// <summary>
    /// Rebuilt on every menu open so a row's direction, reason and target follow the live
    /// session. The host composes the rows because it owns the schedules, software state and
    /// per-car readings the submenus need.
    /// </summary>
    private Hisingen.App.Platform.TrayMenuModel BuildTrayCommandModel() =>
        (Application.Current as App)?.BuildTrayCommandModel(lastNowSnapshot)
        ?? Hisingen.App.Platform.TrayMenuModel.Empty;

    /// <summary>The tray only requests work; the same authority and sink handle it as a Now tap.</summary>
    private async void OnTrayCommandRequested(TrayCommandRequest request)
    {
        try
        {
            await OnTrayCommandRequestedCoreAsync(request);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-tray-command-requested", exception,
                () => ShowFailureNotice("on-tray-command-requested", Localized("AsyncActionFailed", "That did not finish. Check the car's status before trying again. Details are in the log.")));
        }
    }

    private async Task OnTrayCommandRequestedCoreAsync(TrayCommandRequest request)
    {
        if (!request.IsEnabled)
        {
            if (request.DisabledReason is { Length: > 0 } reason)
            {
                ShowTrayOutcome(new CommandMessage(reason));
            }

            return;
        }

        if (request.Invoke is { } custom)
        {
            try
            {
                custom();
            }
            catch (Exception exception)
            {
                StartupLog.Write("tray-custom-action", exception);
                ShowTrayOutcome(new CommandMessage(Localized("QuickControlFailed", "The command failed.")));
            }

            return;
        }

        if (commandRouter is null || ownerVerifier is null || commandSink is null
            || session?.SelectedScope() is not { } scope || VehicleId(scope) != request.VehicleId)
        {
            ShowTrayOutcome(new CommandMessage(Localized("QuickControlNoCar",
                "Select a car first. Nothing was sent.")));
            return;
        }

        if (CommandFeature.For(request.Command) is not { } feature)
        {
            return;
        }

        var commandRequest = new CommandRequest(
            request.Command, scope,
            new Dictionary<string, string>(request.Parameters, StringComparer.Ordinal),
            AppFeatures.Id(feature), request.Command.ToString(),
            RequiresConfirmation: false);
        if (!commandDispatchGate.Wait(0))
        {
            ShowTrayOutcome(new CommandMessage(Localized(
                "QuickControlAlreadyPending",
                "Another vehicle command is still pending. Check its status before trying again.")));
            return;
        }

        try
        {
            var sink = new DeliveryRecordingSink(commandSink);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var result = await commandRouter.DispatchAsync(
                commandRequest, ownerVerifier, sink, cancellationToken: timeout.Token);
            CommandCompleted?.Invoke(scope, result, commandRequest);
            if (result.Status is not (CommandStatus.Delivered or CommandStatus.Observed))
            {
                StartupLog.Write("tray-command", new InvalidOperationException(
                    $"command {request.Command} -> {result.Status}"));
            }
            else
            {
                StartupLog.Info("tray-command", $"command {request.Command} -> {result.Status}");
            }
            if (session.SelectedScope() == scope)
            {
                ShowTrayOutcome(MessageFor(request.Command, result, sink.LastError, sink.LastStage));
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-command", exception);
            if (session?.SelectedScope() == scope)
            {
                ShowTrayOutcome(new CommandMessage(Localized("QuickControlFailed", "The command failed.")));
            }
        }
        finally
        {
            commandDispatchGate.Release();
        }
    }

    /// <summary>
    /// An outcome is always kept in the shell notice so opening the window later can still show
    /// it. While the window is hidden the same sentence also goes to a native banner, because a
    /// notice inside a hidden window is invisible.
    /// </summary>
    private void ShowTrayOutcome(CommandMessage message)
    {
        ShowCommandNotice(message);
        if (AppWindow.IsVisible)
        {
            // P3-38: the outcome row sits at the top of the expanded shell.
            ScrollCurrentPageToTop();
        }

        if (AppWindow.IsVisible
            && expandedPresenter.State != OverlappedPresenterState.Minimized)
        {
            return;
        }

        (Application.Current as App)?.NotifyTrayCommandOutcome(
            message.Text, session?.SelectedScope()?.Vin);
    }

    /// <summary>Shows the expanded window and asks for the name the car will store.</summary>
    internal void BeginTrayLocationEditor(TripHistoryScope scope)
    {
        if (Application.Current is App app)
        {
            EnsureWindowOnScreen();
            OpenTrayLocationEditor(app, scope,
                Localized("TraySaveCurrentLocation", "Save Current Location…"));
        }
    }

    private string TooltipFor(string key)
    {
        var localized = Localized(key, string.Empty);
        return string.IsNullOrEmpty(localized) ? staticTrayTooltip : localized;
    }

    /// <summary>A tray copy or maps outcome uses the shell's normal notice area.</summary>
    internal void ShowTrayActionNotice(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            ShowCommandNotice(new CommandMessage(message));
        }
    }

    /// <summary>The persistent Update available row opens the same destination the header menu uses.</summary>
    internal void OpenUpdateSettings()
    {
        SelectSettings();
        settingsPage?.SelectDestination("updates");
    }

    private TrayMenuInputs trayMenuInputs = TrayMenuInputs.Empty;

    /// <summary>
    /// Takes the host's latest car, reading and gate data for the tray menu and tooltip. Safe from
    /// any thread; the shell is touched on the window's thread only.
    /// </summary>
    private TrayMenuText TrayText() => new(
        Localized("TrayMenuLocked", "Locked"),
        Localized("TrayMenuUnlocked", "Unlocked"),
        Localized("TrayMenuCheckedFormat", "Checked {0}"),
        Localized("TrayMenuLastKnownReadings", "Last known readings"),
        Localized("TrayMenuJustNow", "just now"),
        Localized("TrayMenuMinutesAgoFormat", "{0} min ago"),
        Localized("TrayMenuHoursAgoFormat", "{0} hr ago"),
        Localized("TrayMenuDaysAgoFormat", "{0} d ago"),
        Localized("TrayMenuChargingFinishFormat", "Charging, finish {0}"));

    /// <summary>Composed when the menu opens so the reading age is current. Quick controls pass the same gates as Now.</summary>
    private global::Hisingen.Domain.TrayMenuModel ComposeTrayMenu() =>
        TrayMenuComposer.Compose(trayMenuInputs, TrayText(), static _ => false, DateTimeOffset.UtcNow);

    /// <summary>
    /// Applies one host-supplied status. A charging-to-idle change starts the completion dwell.
    /// The tooltip is the tray icon's accessible name, so the title carries the critical
    /// condition even when the offline glyph outranks it.
    /// </summary>
    private void UpdateTrayStatus(TrayStatusInputs? inputs = null, TripHistoryScope? scope = null)
    {
        if (trayIcon is null)
        {
            return;
        }

        try
        {
            // No inputs means re-evaluate (activation, show, hide), never "the car is at rest".
            if (inputs is { } signals)
            {
                trayCriticalLabel = signals.AlarmTriggered
                    ? Localized("TrayCriticalAlarm", "Alarm triggered")
                    : signals.ChargingFault
                        ? Localized("TrayCriticalChargingFault", "Charging fault")
                        : null;
            }

            var now = DateTimeOffset.UtcNow;
            var status = inputs is { } supplied
                ? trayStatus.Update(supplied, now, scope is null ? null : VehicleId(scope))
                : trayStatus.Current(now);
            var menu = trayMenuInputs.ChargeFinishAt <= now
                ? trayMenuInputs with { ChargeFinishAt = null }
                : trayMenuInputs;
            var showDetails = preferences?.Get(PreferenceKeys.TrayVehicleTooltip) != false;
            var title = TrayTooltipTitle(status);
            if (!showDetails)
            {
                menu = menu with { HasCar = false, ChargeFinishAt = null };
            }

            var glyph = preferences?.Get(PreferenceKeys.TrayStatusIcon) != false
                ? status.GlyphKey : TrayGlyphKey.Normal;
            trayIcon.SetTint(preferences?.Get(SettingsPreferences.TintMenuBarIcon) != false);
            if (showDetails
                && (Application.Current as App)?.TrayFleetTooltipFor(title) is { } fleet)
            {
                trayIcon.SetFleetStatus(glyph, fleet);
            }
            else
            {
                trayIcon.SetStatus(glyph, TrayMenuComposer.ComposeTooltip(
                    menu, TrayText(), status.State, title, staticTrayTooltip));
            }

            trayStatusTimer?.Stop();
            var deadline = trayStatus.NextChange(now);
            if (showDetails && status.State == TrayState.Charging && menu.ChargeFinishAt is { } finish
                && finish > now && (deadline is null || finish < deadline))
            {
                deadline = finish;
            }

            if (deadline is { } next)
            {
                if (trayStatusTimer is null)
                {
                    trayStatusTimer = DispatcherQueue.CreateTimer();
                    trayStatusTimer.IsRepeating = false;
                    trayStatusTimer.Tick += (_, _) => UpdateTrayStatus();
                }

                trayStatusTimer.Interval = next - now;
                trayStatusTimer.Start();
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-status", exception);
        }
    }

    private string TrayTooltipTitle(TrayStatus status)
    {
        var stateText = TooltipFor(status.TooltipKey);
        if (trayCriticalLabel is not { Length: > 0 } critical)
        {
            return stateText;
        }

        return status.State == TrayState.Warning ? critical : critical + " · " + stateText;
    }

    private void InstallTrayRestartHook()
    {
        try
        {
            trayRestartMessage = RegisterWindowMessage("TaskbarCreated");
            var hwnd = WindowNative.GetWindowHandle(this);
            if (trayRestartMessage != 0)
            {
                trayRestartHooked = SetWindowSubclass(hwnd, trayRestartProcedure, 2, 0);
            }

            // P3-04/P1-14: the window system menu is the native Windows equivalent of the header
            // menu. It is reachable from Alt+Space and the title-bar icon, so the same groups stay
            // available when the in-app header is not.
            InstallSystemMenu(hwnd);
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-restart-hook", exception);
        }
    }

    private void InstallSystemMenu(nint hwnd)
    {
        if (systemMenuInstalled)
        {
            return;
        }

        try
        {
            var menu = GetSystemMenu(hwnd, false);
            if (menu == 0)
            {
                return;
            }

            if (!AppendMenu(menu, MfSeparator, 0, null)
                || !AppendMenu(menu, MfString, SystemMenuRefresh, "&" + Localized("TrayMenuRefresh", "Refresh"))
                || !AppendMenu(menu, MfString, SystemMenuSettings, "&" + Localized("TrayMenuSettings", "Settings")))
            {
                return;
            }

            if (!AppendMenu(menu, MfString, SystemMenuUpdates, "&" + Localized("TrayMenuCheckForUpdates", "Check for Updates")))
            {
                return;
            }

            if (!AppendMenu(menu, MfString, SystemMenuAbout, "&" + Localized("MenuAbout", "About Hisingen")))
            {
                return;
            }

            if (AppendMenu(menu, MfSeparator, 0, null)
                && AppendMenu(menu, MfString, SystemMenuQuit, Localized("QuitHisingen", "Quit Hisingen")))
            {
                systemMenuInstalled = true;
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("system-menu", exception);
        }
    }

    private bool HandleSystemMenuCommand(uint command)
    {
        switch (command)
        {
            case SystemMenuRefresh:
                RequestRefresh();
                return true;
            case SystemMenuSettings:
                SelectSettings();
                return true;
            case SystemMenuUpdates:
                OpenUpdateSettings();
                return true;
            case SystemMenuAbout:
                _ = ShowAboutDialogAsync();
                return true;
            case SystemMenuQuit:
                (Application.Current as App)?.RequestQuit();
                return true;
            default:
                return false;
        }
    }

    private void RemoveTrayRestartHook()
    {
        if (!trayRestartHooked)
        {
            return;
        }

        try
        {
            RemoveWindowSubclass(WindowNative.GetWindowHandle(this), trayRestartProcedure, 2);
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-restart-hook", exception);
        }
        finally
        {
            trayRestartHooked = false;
        }
    }

    private nint OnTrayRestartMessage(
        nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference)
    {
        TaskbarProgress?.HandleMessage(message);
        if (message == WmSysCommand
            && HandleSystemMenuCommand((uint)wParam & 0xFFF0))
        {
            return 0;
        }

        if (IsDisplayChangeMessage(message, wParam))
        {
            ScheduleDisplayChanged();
        }

        if (trayRestartMessage != 0 && message == trayRestartMessage)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    ExplorerRestarted?.Invoke();
                }
                catch (Exception exception)
                {
                    StartupLog.Write("tray-restart", exception);
                }
            });
        }

        var result = DefSubclassProc(window, message, wParam, lParam);
        if (message == WmGetMinMaxInfo && lParam != 0)
        {
            ApplyMinimumTrackSize(window, lParam);
        }

        return result;
    }

    private const uint WmDisplayChange = 0x007E;
    private const uint WmWorkAreaSettingChange = 0x001A;
    private const nuint SpiSetWorkArea = 0x002F;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? displayChangeTimer;

    /// <summary>Monitors, resolution, scale or the taskbar's reserved area changed.</summary>
    internal event Action? DisplayChanged;

    internal static bool IsDisplayChangeMessage(uint message, nuint wParam) =>
        message == WmDisplayChange || (message == WmWorkAreaSettingChange && wParam == SpiSetWorkArea);

    // Windows sends a burst while it rearranges monitors and moves windows itself; act once after.
    private void ScheduleDisplayChanged()
    {
        try
        {
            if (displayChangeTimer is null)
            {
                displayChangeTimer = DispatcherQueue.CreateTimer();
                displayChangeTimer.IsRepeating = false;
                displayChangeTimer.Interval = TimeSpan.FromMilliseconds(600);
                displayChangeTimer.Tick += (_, _) => DisplayChanged?.Invoke();
            }

            displayChangeTimer.Stop();
            displayChangeTimer.Start();
        }
        catch (Exception exception)
        {
            StartupLog.Write("display-changed", exception);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetSystemMenu(nint window, bool revert);

    [DllImport("user32.dll", EntryPoint = "AppendMenuW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(nint menu, uint flags, nuint id, string? text);
}
