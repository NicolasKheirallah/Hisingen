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
            ApplyShellNotice(snapshot);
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
                plan.ApplyChargingFeature(
                    snapshot.EnabledFeatures.Contains(AppFeatures.Id(AppFeature.RemoteCharging)));
                plan.SetDepartureEvaluator(when => (Application.Current as App)?.AssessDepartureAt(when));
                plan.ApplyFormatPolicy(AppDisplayPreferences.CreateFormatPolicy(preferences));
                if (Application.Current is App scheduleApp)
                {
                    plan.ConfigureScheduleActions(schedule => scheduleApp.MayChangePlanSchedule(schedule, false),
                        schedule => scheduleApp.MayChangePlanSchedule(schedule, true));
                }
                plan.SetCommandDispatcher(snapshot.Now.SelectedCarId is { } planVehicle && Application.Current is App app
                    ? (command, schedule) => app.EditDepartureScheduleAsync(plan, planVehicle, command, schedule) : null);
                plan.ApplySchedules(snapshot.Schedules, DateTimeOffset.UtcNow);
                var chargingIntent = snapshot.Now.CommandIntents?
                    .GetValueOrDefault(NowQuickControl.Charging);
                plan.ApplyChargingActions(
                    chargingIntent?.Command == CommandCase.StartChargingOverride,
                    chargingIntent?.Command == CommandCase.StopChargingOverride);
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
                log.ApplyCostPolicy(RatePolicy(), preferences?.Get(PreferenceKeys.ElectricityPricePerKwh) ?? 0);
                log.HistoryRetentionDays = preferences?.Get(PreferenceKeys.HistorySampleRetentionDays);
                log.ApplyHistoryContext(new LogHistoryContext
                {
                    Vin = session?.SelectedScope()?.Vin,
                    VehicleName = snapshot.Build?.ModelName,
                    LocationConsent = locationConsent,
                    SessionDetails = snapshot.History.SessionDetails ?? [],
                    OdometerSamples = snapshot.History.OdometerSamples ?? [],
                    BatteryHealthReadings = snapshot.History.BatteryHealthReadings ?? [],
                    CommandAudit = snapshot.History.CommandAudit ?? [],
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
    /// Shows or hides the shell notice for the current reading. A dismissed condition stays
    /// dismissed until it clears and a different condition replaces it.
    /// </summary>
    private void ApplyShellNotice(ShellSnapshot snapshot)
    {
        var key = string.Empty;
        NoticeContent? content = null;
        var kind = onboardingActive
            ? ShellNoticeKind.None
            : ShellNoticePolicy.Choose(
                snapshot.Selected, snapshot.SignedIn,
                snapshot.Now.IsCached, snapshot.Now.IsStale, snapshot.Now.IsOffline);
        switch (kind)
        {
            case ShellNoticeKind.SignInExpired:
                key = "signin";
                content = NoticePresets.SignInExpired();
                break;
            case ShellNoticeKind.RetainedData:
                key = "retained";
                content = NoticePresets.RetainedData(snapshot.Now.FreshnessText);
                break;
            case ShellNoticeKind.StaleReading:
                key = "stale";
                content = NoticePresets.StaleReading(snapshot.Now.FreshnessText);
                break;
        }

        if (content is null)
        {
            shellNoticeKey = null;
            shellNoticeContent = null;
            dismissedShellNoticeKey = null;
            ShellNoticeBanner.Hide();
            ShellNoticeBanner.Visibility = Visibility.Collapsed;
            return;
        }

        if (dismissedShellNoticeKey == key)
        {
            ShellNoticeBanner.Hide();
            ShellNoticeBanner.Visibility = Visibility.Collapsed;
            return;
        }

        if (shellNoticeKey == key && ShellNoticeBanner.IsVisible)
        {
            return;
        }

        shellNoticeKey = key;
        shellNoticeContent = content;
        ShellNoticeBanner.SetReducedMotion(ReducedMotion);
        ShellNoticeBanner.Visibility = Visibility.Visible;
        ShellNoticeBanner.SetContent(content);
    }

    private void OnShellNoticeDismissed()
    {
        dismissedShellNoticeKey = shellNoticeKey;
        ShellNoticeBanner.Hide();
        ShellNoticeBanner.Visibility = Visibility.Collapsed;
    }

    private async void OnShellNoticeHelpRequested()
    {
        if (shellNoticeContent?.HelpText is not { Length: > 0 } help)
        {
            return;
        }

        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = RootPanel.XamlRoot,
                Title = shellNoticeContent.Title,
                Content = help,
                CloseButtonText = Localized("NoticeClose", "Close"),
                DefaultButton = ContentDialogButton.Close
            };
            await dialog.ShowAsync();
        }
        catch (Exception exception)
        {
            StartupLog.Write("shell-notice-help", exception);
        }
    }

    /// <summary>
    /// The one electricity-rate policy the planner, History and report figures share. A missing
    /// preference falls back to the fixed-rate defaults instead of inventing a markup.
    /// </summary>
    private ElectricityRatePolicy RatePolicy()
    {
        var automatic = string.Equals(
            preferences?.Get(SettingsPreferences.RateMode), "automatic", StringComparison.OrdinalIgnoreCase);
        return new ElectricityRatePolicy(
            automatic ? ElectricityRateMode.Automatic : ElectricityRateMode.Fixed,
            preferences?.Get(SettingsPreferences.Markup) ?? 0,
            preferences?.Get(SettingsPreferences.OtherCharges) ?? 0,
            preferences?.Get(PreferenceKeys.ElectricityIncludesVat) ?? false);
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
            CommandsBusy = commandDispatchGate.CurrentCount == 0,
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
