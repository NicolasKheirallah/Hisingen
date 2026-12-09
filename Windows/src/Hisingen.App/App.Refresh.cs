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
    private DateTimeOffset? lastPlannerNoticeWindow;
    private DateTimeOffset? lastPriceNoticeAt;
    private DateTimeOffset? lastPriceNoticeSlot;

    private void StartRefreshSchedule()
    {
        TryRun("refresh-schedule", () =>
        {
            if (session is null)
            {
                return;
            }

            schedule = new RefreshScheduler(
                () => DateTimeOffset.UtcNow, RunScheduledRefreshAsync,
                networkAvailable: NetworkInterface.GetIsNetworkAvailable());
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
            schedule.RequestRefresh();
        });
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs args) =>
        schedule?.SetNetworkAvailable(args.IsAvailable);

    /// <summary>One scheduled attempt, run on the UI thread like a manual refresh.</summary>
    private Task<RefreshOutcome> RunScheduledRefreshAsync(CancellationToken cancellationToken)
    {
        var done = new TaskCompletionSource<RefreshOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(async () =>
        {
            try
            {
                if (session is not { } active || active.SelectedScope() is null)
                {
                    // No car yet: look again at the idle cadence without reading anything.
                    done.TrySetResult(RefreshOutcome.Succeeded(
                        RefreshCadence.Interval(false, false, null, null)));
                    return;
                }

                done.TrySetResult(await RefreshAndPresentAsync(active, cancellationToken));
            }
            catch (Exception exception)
            {
                StartupLog.Write("scheduled-refresh", exception);
                done.TrySetResult(RefreshOutcome.Failed());
            }
        });
        return done.Task;
    }

    private void StopRefreshSchedule()
    {
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        schedule?.Dispose();
        schedule = null;
        panelHotkey?.Dispose();
        panelHotkey = null;
        hotkeyManager?.Dispose();
        hotkeyManager = null;
    }

    private async Task<RefreshOutcome> RefreshAndPresentAsync(
        VehicleSessionHost active, CancellationToken cancellationToken = default)
    {
        var revision = Interlocked.Increment(ref refreshPresentationRevision);
        var selection = providers?.Fleet.Generation;
        bool IsCurrent(TripHistoryScope? scope) => !cancellationToken.IsCancellationRequested
            && ReferenceEquals(session, active) && active.SelectedScope() == scope
            && providers?.Fleet.Generation == selection && Volatile.Read(ref refreshPresentationRevision) == revision;
        RefreshOutcome Cancelled()
        {
            Enqueue(() =>
            {
                if (Volatile.Read(ref refreshPresentationRevision) == revision)
                {
                    ShowRefreshCancelled();
                }
            });

            return RefreshOutcome.Cancelled;
        }

        ShowRefreshLoading();
        try
        {
            BindAutomation(active);
            var result = await active.RefreshSelectedAsync(cancellationToken).ConfigureAwait(false);
            if (!IsCurrent(result.Scope) || (result.Selected && result.Status == RefreshStatus.Cancelled))
            {
                return Cancelled();
            }

            var refreshedHistory = await Task.Run(() => ReadHistory(result), cancellationToken)
                .ConfigureAwait(false);
            if (!IsCurrent(result.Scope))
            {
                return Cancelled();
            }

            void PresentCurrent()
            {
                if (!IsCurrent(result.Scope))
                {
                    return;
                }

                var previous = lastSnapshot;
                var snapshot = Project(result, previous is not null && ReferenceEquals(previous.Result, result)
                    ? previous.History : refreshedHistory);
                Present(snapshot);
                PublishRefreshNotice(result);
                PublishSnapshotNotifications(snapshot);
                window?.UpdateSettingsAccounts(accounts?.Accounts ?? Array.Empty<ConnectedAccount>(),
                    providers?.Fleet.Vehicles ?? Array.Empty<FleetVehicle>());
            }

            async Task Enrich(Task work, string operation)
            {
                try
                {
                    await work.ConfigureAwait(false);
                    Enqueue(PresentCurrent);
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    StartupLog.Write(operation, exception);
                }
            }

            SyncRemoteCommandConsent();
            ReconcileNowReceipts(result);
            Enqueue(PresentCurrent);
            RequestCarImage(result);
            // A prune only has scopes once discovery/selection has run, so apply it after a
            // refresh as well as at startup (where it is necessarily a no-op on a fresh install).
            TryRun("retention", () => active.ApplyRetention());
            if (result.Scope is { } scope)
            {
                async Task RefreshCapabilities()
                {
                    if (scope.Provider == ProviderRegistry.VolvoProviderName)
                    {
                        if (volvoProvider is { } volvo && TryGetPreference(PreferenceKeys.RemoteControlsConsent, false))
                        {
                            var available = await volvo.DiscoverAuthorizedCommandsAsync(
                                new VolvoRequestScope(scope.AccountId, scope.Vin), cancellationToken).ConfigureAwait(false);
                            if (IsCurrent(scope))
                            {
                                volvoCommandCapabilities = new(scope, DateTimeOffset.UtcNow, available);
                                SyncRemoteCommandConsent();
                            }
                        }
                        return;
                    }

                    if (await RefreshPolestarCommandCapabilitiesAsync(scope, cancellationToken).ConfigureAwait(false)
                        && IsCurrent(scope))
                    {
                        SyncRemoteCommandConsent();
                    }
                }

                await Task.WhenAll(
                    Enrich(RefreshHomeChargerAsync(scope, cancellationToken), "charger-read"),
                    Enrich(RefreshPlannerPricesAsync(result, cancellationToken), "planner-prices"),
                    Enrich(RefreshNowWeatherAsync(result, cancellationToken), "vehicle-weather"),
                    Enrich(RefreshParkingAddressAsync(result, cancellationToken), "parking-address"),
                    Enrich(RefreshCapabilities(), "command-capabilities")).ConfigureAwait(false);
            }

            if (IsCurrent(result.Scope))
            {
                BindAutomation(active);
                EvaluateStoredRules();
                _ = EvaluatePlannerAutoStartAsync();
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return Cancelled();
            }

            var retryDelay = result.Reading?.RetryAt - DateTimeOffset.UtcNow;
            if (retryDelay is { Ticks: > 0 } delay)
            {
                return RefreshOutcome.RateLimited(delay);
            }

            if (result.IsOffline)
            {
                return RefreshOutcome.Failed();
            }

            if (CommandConfirmationPollDelay(result.Scope) is { } confirmationDelay)
            {
                return RefreshOutcome.Succeeded(confirmationDelay, addsJitter: false);
            }

            var liveRequested = (TryGetPreference(
                    PreferenceKeys.EnabledDataFeatures, Array.Empty<string>())
                ?? Array.Empty<string>()).Contains(AppFeatures.Id(AppFeature.RealTimeUpdates));
            return RefreshOutcome.Succeeded(liveRequested
                ? RefreshCadence.LiveInterval
                : RefreshCadence.ForReading(result.Reading?.Snapshot, DateTimeOffset.UtcNow));
        }
        catch (OperationCanceledException)
        {
            return Cancelled();
        }
        catch (Exception exception)
        {
            // The outcome must be visible for every failed refresh, including unexpected types;
            // otherwise ShowRefreshLoading leaves the surface stuck in its loading state.
            StartupLog.Write("refresh", exception);
            ShowRefreshFailure();
            return RefreshOutcome.Failed();
        }
    }

    /// <summary>
    /// Posts a banner only for a real state change the reader needs to know about. A successful
    /// refresh with no warning posts nothing; every draft uses the scoped VIN and no reading value.
    /// The notification policy decides whether the OS is actually asked.
    /// </summary>
    private void PublishRefreshNotice(SessionRefreshResult result)
    {
        if (notifications is null || result.Scope is null)
        {
            return;
        }

        PublishReadingChanges(result, notifications);
        // A successful, non-offline refresh ends any earlier offline episode for this car (BUG-33).
        if (!result.IsOffline)
        {
            notifications.MarkOnline(result.Scope.Vin);
        }

        var (kind, title, body, urgent) = result.IsOffline
            ? (NotificationKind.StaleTelemetry, "Vehicle unavailable",
               "The vehicle's readings are temporarily unavailable.", false)
            : result.Tray.AlarmTriggered
                ? (NotificationKind.VehicleWarning, "Vehicle warning",
                   "The vehicle reported a warning.", true)
                : ((NotificationKind?)null, string.Empty, string.Empty, false);
        if (kind is null)
        {
            return;
        }

        TryRun("notification", () => notifications.Publish(
            new NotificationDraft(kind.Value, title, body, urgent, result.Scope.Vin)));
    }

    /// <summary>
    /// Producers for the notices that need the projected planner rather than the raw reading:
    /// the cheapest window opening and a price above the reader's threshold. Both are deduped by
    /// window/hour so a refresh loop cannot repeat them.
    /// </summary>
    private void PublishSnapshotNotifications(ShellSnapshot snapshot)
    {
        if (notifications is null || snapshot.Result.Scope is not { } scope)
        {
            return;
        }

        var now = DateTimeOffset.Now;
        var figures = snapshot.Figures;
        if (figures?.CheapestWindowStart?.Value is { } windowStart
            && TryGetPreference(SettingsPreferences.NotifyPlannerWindow, true)
            && now >= windowStart.AddMinutes(-TryGetPreference(SettingsPreferences.PlannerLeadMinutes, 15))
            && now < windowStart
            && lastPlannerNoticeWindow != windowStart)
        {
            lastPlannerNoticeWindow = windowStart;
            var local = TimeZoneInfo.ConvertTime(windowStart, AppHomeTimeZone().Zone);
            TryRun("notification-planner", () => notifications.Publish(new NotificationDraft(
                NotificationKind.PlannerWindowStart,
                "Charging window starts soon",
                "The cheapest charging window starts at " + local.ToString("HH:mm", CultureInfo.CurrentCulture) + ".",
                false,
                scope.Vin)));
        }

        var threshold = TryGetPreference(SettingsPreferences.PriceThreshold, 0d);
        var slot = new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerHour, now.Offset);
        if (figures?.PriceNow?.Value is { } price && double.IsFinite(price)
            && TryGetPreference(SettingsPreferences.NotifyPriceThreshold, false)
            && threshold > 0 && price > threshold
            && lastPriceNoticeSlot != slot
            && (lastPriceNoticeAt is not { } last
                || now - last >= TimeSpan.FromMinutes(TryGetPreference(SettingsPreferences.PriceQuietMinutes, 60))))
        {
            lastPriceNoticeAt = now;
            lastPriceNoticeSlot = slot;
            var unit = figures.PriceUnit ?? "SEK";
            TryRun("notification-price", () => notifications.Publish(new NotificationDraft(
                NotificationKind.PriceAlert,
                "Electricity price above your threshold",
                "The current price is " + price.ToString("0.00", CultureInfo.CurrentCulture) + " " + unit + " per kWh.",
                NotificationPolicy.IsUrgent(NotificationKind.PriceAlert),
                scope.Vin)));
        }
    }

    /// <summary>Compares this fresh reading with the previous one for the same car.</summary>
    private void PublishReadingChanges(SessionRefreshResult result, NativeNotificationPublisher publisher)
    {
        // The reader's saved threshold, not an assumption baked into the notice rules.
        var lowBatteryThreshold = LowBatteryLimit();
        if (result.Scope is not { } scope || result.Reading?.Snapshot is not { } reading
            || result.IsCached || result.IsOffline)
        {
            return;
        }

        ReadingSnapshot? previous = lastReadingByVin.TryGetValue(scope.Vin, out var prior) ? prior : null;
        lastReadingByVin[scope.Vin] = reading;
        var privateDetails = preferences?.Get(PreferenceKeys.PrivateNotificationDetails) ?? true;
        foreach (var draft in VehicleNotificationRules.Evaluate(
            previous, reading, scope.Vin, lowBatteryThreshold, privateDetails))
        {
            TryRun("notification", () => publisher.Publish(draft));
        }
    }

    private void OnRefreshRequested()
    {
        // A real refresh goes through the session host: selection -> provider read -> guarded
        // recorder -> tray projection. With no selected car the host fails closed and no data is
        // invented. The host event lets other observers react without owning the pipeline.
        // The schedule keeps one attempt in flight. Without it, or while it holds back because the
        // network is reported down, a manual request still tries once so the failure is shown.
        if (schedule is { IsSleeping: false, IsNetworkAvailable: true } scheduled)
        {
            scheduled.RequestRefresh();
        }
        else if (session is { } active)
        {
            _ = RefreshAndPresentAsync(active);
        }

        RefreshRequested?.Invoke();
    }
}
