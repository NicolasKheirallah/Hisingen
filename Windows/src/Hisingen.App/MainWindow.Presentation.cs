using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Lifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.Car;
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
    private bool carCommandPathWired;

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
                if (!carCommandPathWired)
                {
                    car.CommandRequested += OnCarCommandRequested;
                    carCommandPathWired = true;
                }

                var carFeatures = CarFeatures(snapshot.EnabledFeatures);
                var reading = snapshot.Result.Reading?.Snapshot;
                var charging = VehicleReadouts.ChargingStateOf(reading).IsActivelyCharging();
                var sleeping = CarFreshness.IsSleeping(
                    snapshot.Specifications?.VehicleReportedAt ?? reading?.FetchedAt,
                    reading?.FetchedAt,
                    DateTimeOffset.UtcNow,
                    charging,
                    VehicleAvailabilityOf(reading));
                car.ApplyFeatures(carFeatures);
                car.ApplyCommandHost(
                    commandRouter is not null && ownerVerifier is not null && commandSink is not null);
                car.ApplyContext(
                    snapshot.SignedIn,
                    carFeatures.Count > 0,
                    snapshot.Supported.Count > 0,
                    snapshot.Supported,
                    sleeping);
                car.ApplySpecifications(snapshot.Specifications, snapshot.Build, snapshot.Now.ModelName);
                car.ApplyPrivacy(redact);
                car.ApplyDetails(snapshot.CarDetails);
                car.ApplyLocationConsent(preferences?.Get(PreferenceKeys.PersistLocationHistory) ?? false);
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
                plan.ApplyLoading(snapshot.Now.IsLoading);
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
                plan.ApplyReceipts(snapshot.Now.Receipts
                    ?? (snapshot.Receipt is { } one ? new[] { one } : null));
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
                log.ApplyCostPolicy(
                    RatePolicy(),
                    preferences?.Get(PreferenceKeys.ElectricityPricePerKwh) ?? 0,
                    preferences?.Get(PreferenceKeys.ElectricityCurrencySymbol) ?? "SEK");
                var application = Application.Current as App;
                log.ApplyPriceSlots(
                    application?.PlannerMarketSlots() ?? [],
                    application?.PriceSlotsAreAllIn ?? false);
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
                    Powertrain = snapshot.Result.Powertrain,
                    Warranty = snapshot.CarDetails?.Warranty,
                    Service = snapshot.CarDetails?.Service,
                    OdometerKm = snapshot.History.OdometerSamples?
                        .Where(sample => sample.OdometerKm is > 0)
                        .OrderBy(sample => sample.Timestamp)
                        .LastOrDefault() is { } latestOdometer
                            ? latestOdometer.OdometerKm
                            : null,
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
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = shellNoticeContent.Title,
                Content = help,
                CloseButtonText = Localized("NoticeClose", "Close"),
                DefaultButton = ContentDialogButton.Close
            };
            DialogTheme.Apply(dialog);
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

    /// <summary>The provider's three-state availability answer, when it reported one.</summary>
    private static bool? VehicleAvailabilityOf(ReadingSnapshot? reading) =>
        reading is { } snapshot
        && snapshot.Values.TryGetValue(NowTelemetry.VehicleAvailable, out var value)
            ? value switch { 0d => false, 1d => true, _ => null }
            : null;

    /// <summary>The stored feature identifiers as the domain enum the Car controls read.</summary>
    private static IReadOnlySet<AppFeature> CarFeatures(IReadOnlySet<string> enabled)
    {
        var features = new HashSet<AppFeature>();
        foreach (var id in enabled)
        {
            if (AppFeatures.Resolve(id) is { } feature)
            {
                features.Add(feature);
            }
        }

        return features;
    }

    /// <summary>
    /// Routes a Car control through the same router, owner verifier, provider sink and one-at-a-time
    /// gate as Now and Plan. The page drew the action only after the authority admitted it; this
    /// method re-checks the host and command before dispatch, so a stale card cannot bypass either.
    /// </summary>
    private async void OnCarCommandRequested(object? sender, CarCommandAction action)
    {
        var car = sender as CarPage ?? FindPage<CarPage>();
        if (car is null)
        {
            return;
        }

        if (commandRouter is null || ownerVerifier is null || commandSink is null || session is null)
        {
            RefuseCarCommand(car, action, "QuickControlUnavailable",
                AppStrings.Get("Parity.RemoteCommandsArenTConnectedInThisSessionNothing", "Remote commands aren't connected in this session. Nothing was sent."));
            return;
        }

        if (!car.IsCommandAllowed(action))
        {
            RefuseCarCommand(car, action, "QuickControlCapability",
                AppStrings.Get("Parity.ThisCarOrAccountDoesNotAllowThisCommandNothingWa", "This car or account does not allow this command. Nothing was sent."));
            return;
        }

        if (CommandFeature.For(action.Command) is not { } feature
            || car.EnabledFeatures is not { } enabled
            || !enabled.Contains(feature))
        {
            RefuseCarCommand(car, action, "Car.Command.FeatureOff",
                AppStrings.Get("Parity.ThisCommandIsSwitchedOffInSettings", "This command is switched off in Settings."));
            return;
        }

        var scope = session.SelectedScope();
        if (scope is null)
        {
            RefuseCarCommand(car, action, "QuickControlNoCar",
                AppStrings.Get("Parity.SelectACarFirstNothingWasSent", "Select a car first. Nothing was sent."));
            return;
        }

        if (!commandDispatchGate.Wait(0))
        {
            RefuseCarCommand(car, action, "QuickControlAlreadyPending",
                AppStrings.Get("Parity.AnotherVehicleCommandIsStillPendingCheckItsStatu", "Another vehicle command is still pending. Check its status before trying again."));
            return;
        }

        var request = new CommandRequest(
            action.Command,
            scope,
            new Dictionary<string, string>(action.Parameters, StringComparer.Ordinal),
            AppFeatures.Id(feature),
            action.Command.ToString(),
            RequiresConfirmation: false,
            PreviousChargeTarget: PreviousChargeTargetFor(action.Command));
        var sink = new DeliveryRecordingSink(commandSink);
        car.ApplyCommandFeedback(action, Localized("Car.Command.Sending", "Sending..."));
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var result = await commandRouter.DispatchAsync(
                request, ownerVerifier, sink, cancellationToken: timeout.Token);
            CommandCompleted?.Invoke(scope, result, request);
            StartupLog.Write("car-command", new InvalidOperationException(
                $"command {request.Case} -> {result.Status}"));
            if (session?.SelectedScope() == scope)
            {
                var message = MessageFor(action.Command, result, sink.LastError, sink.LastStage);
                car.ApplyCommandFeedback(action, message.Text);
                ShowCommandNotice(message);
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("car-command", exception);
            if (session?.SelectedScope() == scope)
            {
                car.ApplyCommandFeedback(action, Localized("QuickControlFailed",
                    "Hisingen could not send this. Nothing is confirmed."));
            }
        }
        finally
        {
            commandDispatchGate.Release();
        }
    }

    private void RefuseCarCommand(
        CarPage car, CarCommandAction action, string key, string fallback)
    {
        var message = Localized(key, fallback);
        car.ApplyCommandFeedback(action, message);
        ShowCommandNotice(new CommandMessage(message));
    }
}
