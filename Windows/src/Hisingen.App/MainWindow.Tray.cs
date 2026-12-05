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
    private static readonly string[] TrayCommandKeys =
    [
        TrayCommandCatalog.Lock, TrayCommandCatalog.Unlock, TrayCommandCatalog.StartClimate,
        TrayCommandCatalog.StopClimate, TrayCommandCatalog.StartAirCleaning, TrayCommandCatalog.Flash, TrayCommandCatalog.Honk,
        TrayCommandCatalog.HonkFlash, TrayCommandCatalog.UnlockTrunk,
        TrayCommandCatalog.OpenTailgate, TrayCommandCatalog.CloseTailgate,
        TrayCommandCatalog.CloseWindows, TrayCommandCatalog.VentWindows,
        TrayCommandCatalog.ChargeNow, TrayCommandCatalog.StopCharging,
        TrayCommandCatalog.ChargeTimer, TrayCommandCatalog.ClimateTimer,
        TrayCommandCatalog.DeleteClimateTimer, TrayCommandCatalog.ScheduleOtaTwoHours,
        TrayCommandCatalog.ScheduleOtaEightHours, TrayCommandCatalog.ScheduleOtaTwelveHours,
        TrayCommandCatalog.InstallOta, TrayCommandCatalog.CancelOta,
        TrayCommandCatalog.SaveCurrentLocation
    ];

    private string TrayCommandLabel(string key) => key switch
    {
        TrayCommandCatalog.Lock => Localized("RemoteCommand.Lock", "Lock"),
        TrayCommandCatalog.Unlock => Localized("RemoteCommand.Unlock", "Unlock"),
        TrayCommandCatalog.StartClimate => Localized(
            "RemoteCommand.StartClimate", "Start climate"),
        TrayCommandCatalog.StopClimate => Localized(
            "RemoteCommand.StopClimate", "Stop climate"),
        TrayCommandCatalog.StartAirCleaning => Localized("RemoteCommand.StartPreCleaning", "Start air cleaning"),
        TrayCommandCatalog.Flash => Localized("RemoteCommand.FlashLights", "Flash lights"),
        TrayCommandCatalog.Honk => Localized("RemoteCommand.HonkHorn", "Honk"),
        TrayCommandCatalog.HonkFlash => Localized("RemoteCommand.HonkAndFlash", "Honk and flash"),
        TrayCommandCatalog.UnlockTrunk => Localized("RemoteCommand.UnlockTrunk", "Unlock trunk"),
        TrayCommandCatalog.OpenTailgate => Localized("RemoteCommand.OpenTailgate", "Open tailgate"),
        TrayCommandCatalog.CloseTailgate => Localized("RemoteCommand.CloseTailgate", "Close tailgate"),
        TrayCommandCatalog.CloseWindows => Localized("RemoteCommand.CloseWindows", "Close windows"),
        TrayCommandCatalog.VentWindows => Localized("RemoteCommand.OpenWindows", "Open windows"),
        TrayCommandCatalog.ChargeNow => Localized(
            "RemoteCommand.StartChargingOverride", "Charge now"),
        TrayCommandCatalog.StopCharging => Localized(
            "RemoteCommand.StopChargingOverride", "Stop charging"),
        TrayCommandCatalog.ChargeTimer => Localized(
            "RemoteCommand.SetGlobalChargeTimer", "Set charge timer"),
        TrayCommandCatalog.ClimateTimer => Localized(
            "RemoteCommand.SetClimateTimer", "Set climate timer"),
        TrayCommandCatalog.DeleteClimateTimer => Localized(
            "RemoteCommand.DeleteClimateTimer", "Delete climate timer"),
        TrayCommandCatalog.ScheduleOtaTwoHours =>
            Localized("RemoteCommand.ScheduleOta", "Schedule software update") + " · 2 h",
        TrayCommandCatalog.ScheduleOtaEightHours =>
            Localized("RemoteCommand.ScheduleOta", "Schedule software update") + " · 8 h",
        TrayCommandCatalog.ScheduleOtaTwelveHours =>
            Localized("RemoteCommand.ScheduleOta", "Schedule software update") + " · 12 h",
        TrayCommandCatalog.InstallOta => Localized(
            "RemoteCommand.InstallOtaNow", "Install software now"),
        TrayCommandCatalog.CancelOta => Localized(
            "RemoteCommand.CancelOta", "Cancel software installation"),
        _ => Localized(
            "RemoteCommand.CreateChargeLocationAtCar", "Save current location")
    };

    /// <summary>Rebuilt on every menu open so a row's reason and target follow the live session.</summary>
    private Hisingen.App.Platform.TrayMenuModel BuildTrayCommandModel()
    {
        var scope = session?.SelectedScope();
        if (scope is null || lastNowSnapshot?.IsSignedIn != true || lastNowSnapshot.SelectedCarId != VehicleId(scope))
        {
            return Hisingen.App.Platform.TrayMenuModel.Empty;
        }

        var vehicleId = VehicleId(scope);
        var rows = TrayCommandKeys.Select(key =>
        {
            var fallback = TrayCommandLabel(key);
            var definition = TrayCommandCatalog.Find(key)!;
            var label = definition.Command == CommandCase.ScheduleOta
                ? fallback
                : Localized($"RemoteCommand.{definition.Command}", fallback);
            var row = TrayCommandCatalog.Create(key, vehicleId, label);
            string? reason = row.DisabledReason;
            if (reason is null && (commandRouter is null || ownerVerifier is null || commandSink is null
                || CommandFeature.For(row.Command) is null))
            {
                reason = Localized("QuickControlUnavailable", "Remote commands aren't connected in this session. Nothing was sent.");
            }
            else if (reason is null && commandRouter is { } router && CommandFeature.For(row.Command) is { } mapped)
            {
                try
                {
                    var request = new CommandRequest(row.Command, scope, row.Parameters,
                        AppFeatures.Id(mapped), row.Command.ToString(), false);
                    var availability = router.Describe(request);
                    if (commandSink?.Supports(row.Command, scope) != true)
                    {
                        reason = Localized("QuickControlProviderUnavailable",
                            "The selected car service cannot send this command in this build. Nothing will be sent.");
                    }
                    else
                    {
                        reason = availability.BlockingStatus == CommandStatus.DeniedCapability && availability.GrantAvailable
                            ? (Application.Current as App)?.CommandDiscoveryBlocker() ?? availability.Reason
                            : availability.Blocked ? availability.Reason : null;
                    }
                }
                catch (Exception exception)
                {
                    StartupLog.Write("tray-command-availability", exception);
                    reason = Localized("QuickControlUnavailable", "Remote commands aren't connected in this session. Nothing was sent.");
                }
            }

            return new TrayCommandRequest(row.Command, row.VehicleId, row.Label, row.Parameters,
                reason, row.KeyHint, row.HelpText, row.AccessibilityName);
        }).ToArray();
        return new Hisingen.App.Platform.TrayMenuModel(
            (TrayCommandGroup[])[new TrayCommandGroup(Localized("TrayMenuQuickControls", "Quick Controls"), rows)], [], []);
    }

    /// <summary>The tray only requests work; the same authority and sink handle it as a Now tap.</summary>
    private async void OnTrayCommandRequested(TrayCommandRequest request)
    {
        if (!request.IsEnabled || commandRouter is null || ownerVerifier is null || commandSink is null
            || session?.SelectedScope() is not { } scope || VehicleId(scope) != request.VehicleId)
        {
            ShowCommandNotice(new CommandMessage(Localized("QuickControlNoCar",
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
            ShowCommandNotice(new CommandMessage(Localized(
                "QuickControlAlreadyPending",
                "Another vehicle command is still pending. Check its status before trying again.")));
            return;
        }

        var sink = new DeliveryRecordingSink(commandSink);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var result = await commandRouter.DispatchAsync(
                commandRequest, ownerVerifier, sink, cancellationToken: timeout.Token);
            CommandCompleted?.Invoke(scope, result, commandRequest);
            StartupLog.Write("tray-command", new InvalidOperationException(
                $"command {request.Command} -> {result.Status}"));
            if (session.SelectedScope() == scope)
            {
                ShowCommandNotice(MessageFor(request.Command, result, sink.LastError));
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-command", exception);
            if (session?.SelectedScope() == scope)
            {
                ShowCommandNotice(new CommandMessage(Localized("QuickControlFailed", "The command failed.")));
            }
        }
        finally
        {
            commandDispatchGate.Release();
        }
    }

    private string TooltipFor(string key)
    {
        var localized = Localized(key, string.Empty);
        return string.IsNullOrEmpty(localized) ? staticTrayTooltip : localized;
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

    /// <summary>Applies one host-supplied status. A charging-to-idle change starts the completion dwell.</summary>
    private void UpdateTrayStatus(TrayStatusInputs? inputs = null, TripHistoryScope? scope = null)
    {
        if (trayIcon is null)
        {
            return;
        }

        try
        {
            // No inputs means re-evaluate (activation, show, hide), never "the car is at rest".
            var now = DateTimeOffset.UtcNow;
            var status = inputs is { } signals
                ? trayStatus.Update(signals, now, scope is null ? null : VehicleId(scope))
                : trayStatus.Current(now);
            var menu = trayMenuInputs.ChargeFinishAt <= now
                ? trayMenuInputs with { ChargeFinishAt = null }
                : trayMenuInputs;
            var showDetails = preferences?.Get(PreferenceKeys.TrayVehicleTooltip) != false;
            if (!showDetails)
            {
                menu = menu with { HasCar = false, ChargeFinishAt = null };
            }
            trayIcon.SetStatus(
                preferences?.Get(PreferenceKeys.TrayStatusIcon) != false ? status.GlyphKey : TrayGlyphKey.Normal,
                TrayMenuComposer.ComposeTooltip(
                    menu, TrayText(), status.State, TooltipFor(status.TooltipKey), staticTrayTooltip));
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

    private void InstallTrayRestartHook()
    {
        try
        {
            trayRestartMessage = RegisterWindowMessage("TaskbarCreated");
            if (trayRestartMessage != 0)
            {
                trayRestartHooked = SetWindowSubclass(
                    WindowNative.GetWindowHandle(this), trayRestartProcedure, 2, 0);
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-restart-hook", exception);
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
}
