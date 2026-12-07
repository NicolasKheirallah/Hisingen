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
    /// <summary>
    /// Applies the host's one projection to every read surface. No page derives a value from the
    /// reading here: a missing field stays null and draws as Unavailable.
    /// </summary>
    internal void PresentSession(ShellSnapshot snapshot)
    {
        try
        {
            if (themedVehicle != session?.SelectedScope())
            {
                ApplyTheme();
            }

            trayMenuInputs = snapshot.TrayMenu;
            UpdateTrayStatus(snapshot.Tray, snapshot.Result.Scope);
            if (lastNowSnapshot?.SelectedCarId != snapshot.Now.SelectedCarId)
            {
                controlReceipts.Clear();
                sendingControls.Clear();
            }

            lastNowSnapshot = snapshot.Now;
            if (settingsPage is { } settings)
            {
                settings.SignedIn = snapshot.SignedIn;
                settings.EnabledFeatures = snapshot.EnabledFeatures;
            }

            if (surfaceTabs.Count == 0)
            {
                return;
            }

            if (FindPage<NowPage>() is { } now)
            {
                ApplyNow(now, snapshot.Now);
            }

            var redact = (Application.Current as App)?.PrivacyRedactionEnabled ?? false;
            var locationConsent = preferences?.Get(PreferenceKeys.PersistLocationHistory) ?? false;

            if (FindPage<CarPage>() is { } car)
            {
                car.ApplyContext(
                    snapshot.SignedIn,
                    snapshot.EnabledFeatures.Contains(AppFeatures.Id(AppFeature.VehicleIdentity)),
                    snapshot.Supported.Count > 0,
                    snapshot.Supported);
                car.ApplySpecifications(snapshot.Specifications, snapshot.Build);
                car.ApplyPrivacy(redact);
                car.ApplyDetails(snapshot.CarDetails);
                car.ApplyLocationConsent(snapshot.EnabledFeatures.Contains(AppFeatures.Id(AppFeature.VehicleLocation)));
            }

            if (FindPage<PlanPage>() is { } plan)
            {
                plan.ApplyAvailability(
                    snapshot.SignedIn,
                    snapshot.EnabledFeatures.Contains(AppFeatures.Id(AppFeature.ChargingSchedule))
                        || snapshot.Figures is not null,
                    snapshot.Figures is not null,
                    snapshot.Figures is not null);
                plan.ApplyFormatPolicy(AppDisplayPreferences.CreateFormatPolicy(preferences));
                if (Application.Current is App scheduleApp)
                {
                    plan.ConfigureScheduleActions(schedule => scheduleApp.MayChangePlanSchedule(schedule, false),
                        schedule => scheduleApp.MayChangePlanSchedule(schedule, true));
                }
                plan.SetCommandDispatcher(snapshot.Now.SelectedCarId is { } planVehicle && Application.Current is App app
                    ? (command, schedule) => app.EditDepartureScheduleAsync(plan, planVehicle, command, schedule) : null);
                plan.ApplySchedules(snapshot.Schedules, DateTimeOffset.UtcNow);
                var climateScope = session?.SelectedScope();
                if (climateScope?.Provider == ProviderRegistry.PolestarProviderName && preferences is { } climatePreferences)
                {
                    plan.ConfigureClimateTemperature(climatePreferences.Get(PreferenceKeys.RemoteClimateTemperature), degrees =>
                    {
                        if (session?.SelectedScope() != climateScope) return;
                        climatePreferences.Set(PreferenceKeys.RemoteClimateTemperature, degrees);
                        SettingsChanged?.Invoke();
                    });
                }
                else
                {
                    plan.ConfigureClimateTemperature(null, null);
                }
                (Application.Current as App)?.ConfigurePlanClimateHeat(plan, climateScope);
                plan.ApplyFigures(snapshot.Figures);
                plan.ApplyError(snapshot.Notice);
                plan.ApplyPlanner(snapshot.Planner);
                plan.ApplyHomeCharger(snapshot.HomeCharger, snapshot.Now.SelectedCarId);
                plan.ApplyReceipt(snapshot.Receipt);
                plan.ApplyReadiness(snapshot.Readiness);
                plan.ApplyPrivacyRedaction(redact);
            }

            if (FindPage<LogPage>() is { } log)
            {
                log.ApplySamples(snapshot.History.Samples);
                log.ApplyTrips(snapshot.History.Trips);
                log.ApplyChargingSessions(snapshot.History.Sessions);
                if (snapshot.History.ReadError is { } error)
                {
                    log.ApplyHistoryReadError(error);
                }

                log.ApplyFormatPolicy(AppDisplayPreferences.CreateFormatPolicy(preferences));
                log.HistoryRetentionDays = preferences?.Get(PreferenceKeys.HistorySampleRetentionDays);
                log.ApplyHistoryContext(new LogHistoryContext
                {
                    Vin = session?.SelectedScope()?.Vin,
                    VehicleName = snapshot.Build?.ModelName,
                    LocationConsent = locationConsent,
                    SessionDetails = snapshot.History.SessionDetails ?? [],
                    OdometerSamples = snapshot.History.OdometerSamples ?? [],
                    BatteryHealthReadings = snapshot.History.BatteryHealthReadings ?? [],
                    Offline = snapshot.Now.IsOffline,
                    LastRefreshAt = snapshot.Result.Reading is { Snapshot: { } observed }
                        ? observed.FetchedAt
                        : null,
                    StaleReason = snapshot.Now.FreshnessText
                });
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("session-projection", exception);
        }
    }

    /// <summary>
    /// Shows a Now snapshot with the command receipts this window holds. Every snapshot passes
    /// through here so a receipt survives the next refresh until it is replaced.
    /// </summary>
    private void ApplyNow(NowPage now, NowVehicleSnapshot snapshot)
    {
        if (lastNowSnapshot?.SelectedCarId != snapshot.SelectedCarId)
        {
            controlReceipts.Clear();
            sendingControls.Clear();
        }

        SettleCommandMessages();
        lastNowSnapshot = snapshot with
        {
            ControlFeedback = controlReceipts.Count == 0
                ? null
                : controlReceipts.ToDictionary(pair => pair.Key, pair => pair.Value.Text),
            SendingControls = sendingControls.Count == 0 ? null : sendingControls.ToHashSet(),
            AwaitingControls = controlReceipts.Any(pair => pair.Value.AwaitsProof)
                ? controlReceipts.Where(pair => pair.Value.AwaitsProof)
                    .Select(pair => pair.Key).ToHashSet()
                : null
        };
        now.ApplySnapshot(lastNowSnapshot);
    }

    private void SetControlSending(NowQuickControl control, bool sending)
    {
        var changed = sending ? sendingControls.Add(control) : sendingControls.Remove(control);
        if (!changed)
        {
            return;
        }

        if (lastNowSnapshot is { } current)
        {
            lastNowSnapshot = current with
            {
                SendingControls = sendingControls.Count == 0 ? null : sendingControls.ToHashSet()
            };
        }

        FindPage<NowPage>()?.SetControlSending(control, sending);
    }
}
