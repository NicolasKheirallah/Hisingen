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
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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
    private DateTimeOffset? lastPriceNoticeAt;
    private DateTimeOffset? lastPriceNoticeSlot;
    private DateOnly? lastTomorrowPricesAttemptDay;
    private string? lastTomorrowPricesIdentity;
    private readonly ConcurrentDictionary<string, DateTimeOffset> openingsSinceByVin = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> openingsNotifiedByVin = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> slowChargingSinceByVin = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> slowChargingNotifiedByVin = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> serviceDueByVin = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> softwareStateByVin = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> weatherCodeByVin = new(StringComparer.Ordinal);
    // Plain-drop single-flight for the manual bypass below: while one bypass pass runs,
    // further manual requests spawn nothing (the scheduled path has its own single-flight).
    private readonly SingleFlightGate manualRefreshGate = new();

    // Present gate (agent 135): the fingerprint of the last snapshot PresentCurrent actually
    // presented, and that snapshot itself. Both are touched only on the UI thread
    // (PresentCurrent is enqueued there, and the window-activation invalidation below is
    // raised there), so no lock is needed. A null fingerprint forces the next present.
    private string? lastPresentFingerprint;
    private ShellSnapshot? lastPresentGateSnapshot;

    /// <summary>
    /// Forgets the last presented fingerprint so the next refresh projects and presents in
    /// full. Called when the window is shown/activated again: whatever was skipped while it
    /// was hidden must be on screen now, not at the next minute rollover.
    /// </summary>
    internal void InvalidatePresentGate()
    {
        lastPresentFingerprint = null;
        lastPresentGateSnapshot = null;
    }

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
                networkAvailable: NetworkInterface.GetIsNetworkAvailable(),
                report: exception => StartupLog.Write("scheduled-refresh", exception));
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
                    // Offline at launch leaves no car selected; discovery is retried with backoff.
                    if (AccountRestoreNeedsRetry())
                    {
                        startupAccountRestore = RestoreAccountsAsync();
                        await startupAccountRestore;
                        if (session?.SelectedScope() is null)
                        {
                            done.TrySetResult(RefreshOutcome.Failed());
                            return;
                        }
                    }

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
                var historyForPresent = previous is not null && ReferenceEquals(previous.Result, result)
                    ? previous.History : refreshedHistory;

                // Present gate (agent 135): when everything a projection consumes is unchanged
                // since the last Refresh present — reading values (reportedAt included, fetch
                // stamps excluded), history content, fleet generation, feature/format/preference
                // probes and every enrich output — projecting and presenting again would only
                // re-render the same snapshot, which is the residual idle UI cost. The loading
                // copy published at the start of this refresh is the one intervening present
                // allowed: it changes nothing but IsLoading, so the skip clears that flag
                // through the window surface alone. Any other intervening present (settings,
                // failure, image, history) fails the reference check and presents in full, and
                // a null fingerprint (over budget or a failed probe) always presents. The
                // fingerprint carries the current minute, so ages still advance at least once
                // a minute and time-based notices are evaluated then. Snapshot notifications
                // are skipped with the present: the reading values they compare are unchanged
                // by construction, and time-based conditions are re-evaluated at the next
                // present. The result-level refresh notice and the settings account list are
                // still published, as before.
                var fingerprint = BuildPresentFingerprint(result, historyForPresent);
                if (!ShouldPresent(lastPresentFingerprint, fingerprint)
                    && previous is not null
                    && lastPresentGateSnapshot is not null
                    && (ReferenceEquals(previous, lastPresentGateSnapshot) || previous.Now.IsLoading))
                {
                    if (previous.Now.IsLoading)
                    {
                        var cleared = previous with { Now = previous.Now with { IsLoading = false } };
                        Volatile.Write(ref publishedSnapshot, cleared);
                        lastPresentGateSnapshot = cleared;
                        window?.PresentSession(cleared);
                    }

                    try
                    {
                        StartupLog.Info("present-gate", "skipped unchanged present");
                    }
                    catch (Exception)
                    {
                        // Gate diagnostics must never change presentation behavior.
                    }

                    PublishRefreshNotice(result);
                    window?.UpdateSettingsAccounts(accounts?.Accounts ?? Array.Empty<ConnectedAccount>(),
                        providers?.Fleet.Vehicles ?? Array.Empty<FleetVehicle>());
                    return;
                }

                var snapshot = Project(result, historyForPresent);
                Present(snapshot);
                lastPresentFingerprint = fingerprint;
                lastPresentGateSnapshot = snapshot;
                PublishRefreshNotice(result);
                PublishSnapshotNotifications(snapshot);
                window?.UpdateSettingsAccounts(accounts?.Accounts ?? Array.Empty<ConnectedAccount>(),
                    providers?.Fleet.Vehicles ?? Array.Empty<FleetVehicle>());
            }

            // Enrich completions coalesce into one queued present (agent 130): the five
            // enrich tasks finish in a cluster, and presenting after each one re-projected
            // and re-rendered every surface five times within the same refresh cycle for
            // data the queued present reads anyway. The queued runner takes the gate before
            // presenting, so a completion that lands during that present queues the next
            // one and no enrich result is stranded; the first present of the cycle still
            // paints as soon as it is queued.
            var presentGate = new CoalescedGate();

            void RequestPresent()
            {
                if (!presentGate.Request())
                {
                    return;
                }

                Enqueue(() =>
                {
                    presentGate.TakePending();
                    PresentCurrent();
                });
            }

            // One bounded timing line per slow or faulted stage; the fault itself is logged
            // by the stage catch below (or the outer refresh catch for the tail).
            void LogEnrichTiming(string operation, long elapsedMs, bool faulted, string? errorType = null)
            {
                if (!StartupLog.ShouldLogEnrichDuration(elapsedMs, faulted))
                {
                    return;
                }

                var message = StartupLog.FormatEnrichStage(operation, elapsedMs, faulted);
                if (errorType is not null)
                {
                    message += " errorType=" + errorType;
                }

                try
                {
                    StartupLog.Info("refresh-enrich", message);
                }
                catch (Exception exception)
                {
                    // Timing must never add a failure to the refresh path.
                    Debug.WriteLine("StartupLog: refresh-enrich timing failed (" + exception.GetType().Name + ")");
                }
            }

            async Task Enrich(Task work, string operation)
            {
                // The producer task has already started when this runs (its synchronous
                // prefix ran during argument evaluation); the clock starts here, a
                // negligible offset against the 250 ms threshold.
                var stopwatch = Stopwatch.StartNew();
                var faulted = false;
                string? errorType = null;
                try
                {
                    await work.ConfigureAwait(false);
                    RequestPresent();
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    faulted = true;
                    errorType = exception.GetType().Name;
                    StartupLog.Write(operation, exception);
                }
                finally
                {
                    LogEnrichTiming(operation, stopwatch.ElapsedMilliseconds, faulted, errorType);
                }
            }

            SyncRemoteCommandConsent();
            ReconcileNowReceipts(result);
            RequestPresent();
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
                var tailStopwatch = Stopwatch.StartNew();
                try
                {
                    BindAutomation(active);
                    EvaluateStoredRules();
                    plannerController?.VehicleStateDidUpdate();
                }
                catch (Exception exception)
                {
                    // The outer catch logs this fault as a failed refresh; this line only
                    // ties it to the tail stage, with the exception type and no payload.
                    LogEnrichTiming(
                        "automation-tail", tailStopwatch.ElapsedMilliseconds, true, exception.GetType().Name);
                    throw;
                }

                LogEnrichTiming("automation-tail", tailStopwatch.ElapsedMilliseconds, false);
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
                return RefreshOutcome.Failed(requiresNewSession: result.Reading?.RequiresSignIn == true);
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

    /// <summary>Node budget for one present fingerprint. History lists are the large input;
    /// the budget stays far above a realistic history while still refusing a runaway graph.</summary>
    internal const int PresentFingerprintNodeBudget = 4_000_000;

    /// <summary>
    /// Fingerprints everything <see cref="Project"/> consumes beyond the result and history it
    /// is handed, plus the current minute: the fleet generation, the enabled feature set, the
    /// format policy, composition, rate policy and fixed price, privacy and sign-in probes,
    /// and each enrich output (weather record, planner price slots, parking address, the home
    /// charger view model exactly as Project builds it, the command-capability sets, pending
    /// receipts, provider car data and the car image URI). Fetch stamps
    /// (<c>FetchedAt</c>/<c>CheckedAt</c>) are excluded by <see cref="ContentFingerprint"/>, so
    /// re-fetching the same vehicle report fingerprints identically, while a new reportedAt
    /// value in the reading always changes the fingerprint. Returns null when a probe fails or
    /// the node budget is exceeded, which the gate treats as "always present".
    /// </summary>
    private string? BuildPresentFingerprint(SessionRefreshResult result, ShellHistoryData history)
    {
        try
        {
            var scope = result.Scope;
            var selected = providers?.Fleet.Selected;
            var modelName = selected is { } vehicle && vehicle.Scope == scope
                ? VehicleDisplayName(vehicle) : null;
            object? parking = scope is not null
                && nowParkingAddresses.TryGetValue(scope, out var savedParking) ? savedParking : null;
            var probes = new object?[]
            {
                providers?.Fleet.Generation ?? -1L,
                scope,
                EnabledFeaturesOf(),
                PrivacyRedactionEnabled,
                AppDisplayPreferences.CreateFormatPolicy(preferences),
                TryGetPreference(TabLayoutSection.CompositionKey, string.Empty),
                CurrentRatePolicy(),
                TryGetPreference(PreferenceKeys.ElectricityPricePerKwh, 0d),
                TryGetPreference(PreferenceKeys.ElectricityCurrencySymbol, "SEK"),
                IsSignedIn(),
                shell?.ReducedMotion ?? false,
                nowWeather,
                PlannerMarketSlots(),
                PriceSlotsAreAllIn,
                parking,
                HomeChargerViewModelOf(scope, modelName, DateTimeOffset.UtcNow),
                CapabilityProbe(scope),
                scope is null ? null : NowReceiptsOf(scope),
                CarDataOf(scope),
                CarImageOf(scope)?.AbsoluteUri,
            };
            return PresentFingerprint(result, history, DateTimeOffset.UtcNow, probes);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The present-gate fingerprint of one projection input set: the current minute, the
    /// refresh result and history by content, then each probe by content, hashed to a short
    /// stable string. Returns null over budget or on any failure, so callers fail open to
    /// presenting exactly as they did before the gate existed.
    /// </summary>
    internal static string? PresentFingerprint(
        SessionRefreshResult result, ShellHistoryData history, DateTimeOffset nowUtc,
        IReadOnlyList<object?> probes, int budget = PresentFingerprintNodeBudget)
    {
        try
        {
            var builder = new StringBuilder();
            builder.Append("minute:").Append(nowUtc.UtcTicks - nowUtc.UtcTicks % TimeSpan.TicksPerMinute);
            if (!ContentFingerprint.Append(builder, result, 0, ref budget)
                || !ContentFingerprint.Append(builder, history, 0, ref budget))
            {
                return null;
            }

            foreach (var probe in probes)
            {
                if (!ContentFingerprint.Append(builder, probe, 0, ref budget))
                {
                    return null;
                }
            }

            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a present must run: always when either fingerprint is missing (nothing was
    /// presented yet, or the new one could not be built), and whenever the fingerprint moved.
    /// </summary>
    internal static bool ShouldPresent(string? lastFingerprint, string? fingerprint) =>
        lastFingerprint is null || fingerprint is null
        || !string.Equals(lastFingerprint, fingerprint, StringComparison.Ordinal);

    /// <summary>
    /// The command-capability probe for the present fingerprint: the scope and the supported
    /// command set only. The snapshot stamp is deliberately excluded — a re-read of the same
    /// capabilities must not look like new content — while the executability expiry it governs
    /// is bounded by the fingerprint's minute bucket.
    /// </summary>
    private object? CapabilityProbe(TripHistoryScope? scope)
    {
        if (scope is null)
        {
            return null;
        }

        if (scope.Provider == ProviderRegistry.PolestarProviderName)
        {
            return polestarCommandCapabilities is { } cached && cached.Scope == scope
                ? (cached.Scope, cached.Profile) : null;
        }

        return volvoCommandCapabilities is { } volvo && volvo.Scope == scope
            ? (volvo.Scope, volvo.Commands) : null;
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

        // A successful, non-offline refresh ends any earlier offline episode for this car (BUG-33).
        if (!result.IsOffline)
        {
            notifications.MarkOnline(result.Scope.Vin);
            return;
        }

        var draft = VehicleNotificationRules.StaleTelemetry(result.Scope.Vin, Localized);
        TryRun("notification", () => notifications.Publish(draft));
    }

    /// <summary>
    /// Producers for the notices that need the projected snapshot rather than the raw reading:
    /// every vehicle transition, the cheapest window opening, a price above the reader's
    /// threshold, and the once-a-day tomorrow-prices notice. Each is deduped by window, hour or
    /// local day so a refresh loop cannot repeat it.
    /// </summary>
    private void PublishSnapshotNotifications(ShellSnapshot snapshot)
    {
        if (notifications is null || snapshot.Result.Scope is not { } scope)
        {
            return;
        }

        PublishReadingChanges(snapshot, notifications);
        var now = DateTimeOffset.Now;
        var figures = snapshot.Figures;
        // The planner controller owns the window-start and prices-published notices with their
        // persisted per-window/per-day latches, so a refresh cannot post a second copy here.

        var unit = figures?.PriceUnit ?? "SEK";
        var threshold = SettingsBindings.PriceThresholdFor(
            unit,
            TryGetPreference(SettingsPreferences.PriceThreshold, 0d),
            TryGetPreference(SettingsPreferences.PriceThresholdByCurrency, "{}"));
        if (figures?.PriceNow?.Value is { } price)
        {
            var draft = PlannerNotificationRules.PriceAboveThreshold(
                price,
                threshold,
                unit,
                TimeSpan.FromMinutes(TryGetPreference(SettingsPreferences.PriceQuietMinutes, 60)),
                lastPriceNoticeAt,
                lastPriceNoticeSlot,
                now,
                scope.Vin,
                Localized);
            if (draft is { } priceNotice && TryGetPreference(SettingsPreferences.NotifyPriceThreshold, false))
            {
                lastPriceNoticeAt = now;
                lastPriceNoticeSlot = new DateTimeOffset(
                    now.Ticks - now.Ticks % TimeSpan.TicksPerHour, now.Offset);
                TryRun("notification-price", () => notifications.Publish(priceNotice));
            }
        }

        // The controller's persisted day latch posts tomorrow's prices once; this refresh-time
        // producer stays here only for a build where the controller is unavailable.
        if (plannerController is null)
        {
            PublishTomorrowPricesNotice(snapshot);
        }
    }

    /// <summary>
    /// One banner after the local publication hour when tomorrow's prices are already in the
    /// planner series. The attempt day is kept in memory; the durable once-per-day claim still
    /// covers a restart. The master switch and the dedicated opt-in are checked before drafting.
    /// </summary>
    private void PublishTomorrowPricesNotice(ShellSnapshot snapshot)
    {
        if (notifications is null || preferences is null
            || snapshot.Result.Scope is not { } scope)
        {
            return;
        }

        var masterEnabled = TryGetPreference(SettingsPreferences.MasterNotifications, true);
        var enabled = TryGetPreference(
            NotificationPreferenceDescriptors.PlannerPricesPublished, false);
        var identity = TomorrowPricesIdentity();
        if (!string.Equals(identity, lastTomorrowPricesIdentity, StringComparison.Ordinal))
        {
            lastTomorrowPricesIdentity = identity;
            lastTomorrowPricesAttemptDay = null;
        }

        var home = AppHomeTimeZone().Zone;
        var now = DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, home).DateTime);
        var slots = PlannerMarketSlots();
        if (slots.Count == 0)
        {
            return;
        }

        var currency = CurrencyCode.Normalize(
            TryGetPreference(PreferenceKeys.ElectricityCurrencySymbol, "SEK"), "SEK");
        var draft = PlannerNotificationRules.TomorrowPricesPublished(
            new PlannerNotificationRules.TomorrowPricesInput(
                slots, today.AddDays(1), home, currency, now),
            masterEnabled,
            enabled,
            lastTomorrowPricesAttemptDay,
            scope.Vin,
            Localized,
            formatTime: AppDisplayPreferences.CreateFormatPolicy(preferences).FormatTime);
        if (draft is not { } notice)
        {
            return;
        }

        lastTomorrowPricesAttemptDay = today;
        TryRun("notification-tomorrow-prices", () =>
            notifications.PublishPlannerPrices(notice, enabled, masterEnabled));
    }

    private string TomorrowPricesIdentity()
    {
        var provider = TryGetPreference(SettingsPreferences.ElectricityProvider, "other");
        var market = string.Equals(provider, "tibber", StringComparison.OrdinalIgnoreCase)
            ? TryGetPreference(TibberHomeId, string.Empty)
            : TryGetPreference(SettingsPreferences.MarketCountry, "sweden") + ":"
                + TryGetPreference(SettingsPreferences.PriceZone, "SE3");
        return provider + "|" + market;
    }

    /// <summary>Compares this fresh reading with the previous one for the same car.</summary>
    private void PublishReadingChanges(ShellSnapshot snapshot, NativeNotificationPublisher publisher)
    {
        var result = snapshot.Result;
        if (result.Scope is not { } scope || result.Reading?.Snapshot is not { } reading
            || result.IsCached || result.IsOffline)
        {
            return;
        }

        var vin = scope.Vin;
        ReadingSnapshot? previous = lastReadingByVin.TryGetValue(vin, out var prior) ? prior : null;
        lastReadingByVin[vin] = reading;

        var now = DateTimeOffset.Now;
        var home = AppHomeTimeZone().Zone;
        var localHour = TimeZoneInfo.ConvertTime(now, home).Hour;
        int? previousLocalHour = previous is { } earlier
            ? TimeZoneInfo.ConvertTime(earlier.FetchedAt, home).Hour
            : null;

        var software = CarDataOf(scope)?.Software;
        var softwareState = string.IsNullOrWhiteSpace(software?.State) ? null : software.State;
        softwareStateByVin.TryGetValue(vin, out var previousSoftwareState);
        if (softwareState is null)
        {
            softwareStateByVin.TryRemove(vin, out _);
        }

        var weather = WeatherFor(scope, reading, now);
        int? previousWeatherCode = weatherCodeByVin.TryGetValue(vin, out var priorWeather)
            ? priorWeather : null;
        if (weather?.Code is { } code)
        {
            weatherCodeByVin[vin] = code;
        }
        else
        {
            weatherCodeByVin.TryRemove(vin, out _);
        }

        var power = Number(reading, VehicleNotificationRules.ChargingPowerKey);
        var openingsOpen = HasOpenOpening(reading);
        var openingsOpenFor = TimeSpan.Zero;
        if (openingsOpen)
        {
            var since = openingsSinceByVin.GetOrAdd(vin, now);
            openingsOpenFor = now - since;
        }
        else
        {
            openingsSinceByVin.TryRemove(vin, out _);
            openingsNotifiedByVin.TryRemove(vin, out _);
        }

        var slowCharging = power is > 0 and < 2_000;
        var slowChargingFor = TimeSpan.Zero;
        if (slowCharging)
        {
            var since = slowChargingSinceByVin.GetOrAdd(vin, now);
            slowChargingFor = now - since;
        }
        else
        {
            slowChargingSinceByVin.TryRemove(vin, out _);
            slowChargingNotifiedByVin.TryRemove(vin, out _);
        }

        var service = snapshot.CarDetails?.Service;
        serviceDueByVin.TryGetValue(vin, out var serviceWasDue);

        var context = new VehicleNotificationContext
        {
            LowBatteryThreshold = LowBatteryLimit(),
            PluginThreshold = TryGetPreference(SettingsPreferences.PluginThreshold, 40),
            OpeningsDelayMinutes = TryGetPreference(SettingsPreferences.OpeningsDelay, 15),
            EveningStartHour = TryGetPreference(SettingsPreferences.EveningStart, 21),
            PrivateDetails = preferences?.Get(PreferenceKeys.PrivateNotificationDetails) ?? true,
            HasElectricRange = result.Powertrain is VehiclePowertrain.BatteryElectric
                or VehiclePowertrain.PlugInHybrid,
            OpeningsOpenFor = openingsOpenFor,
            OpeningsNotified = openingsNotifiedByVin.ContainsKey(vin),
            SlowChargingFor = slowChargingFor,
            SlowChargingNotified = slowChargingNotifiedByVin.ContainsKey(vin),
            SoftwareState = softwareState,
            PreviousSoftwareState = previousSoftwareState,
            SoftwareVersion = software?.Version,
            Service = service,
            ServiceWasDue = serviceWasDue,
            DistanceUnit = preferences is { } distancePreferences
                ? AppDisplayPreferences.CreateFormatPolicy(distancePreferences).DistanceUnit
                : DistanceUnit.Kilometers,
            WeatherCode = weather?.Code,
            PreviousWeatherCode = previousWeatherCode,
            LocalHour = localHour,
            PreviousLocalHour = previousLocalHour,
            Localize = Localized
        };

        var drafts = VehicleNotificationRules.Evaluate(previous, reading, vin, context);
        var produced = drafts.Select(draft => draft.Kind).ToHashSet();
        if (openingsOpen && produced.Contains(NotificationKind.OpeningsLeftOpen))
        {
            openingsNotifiedByVin[vin] = true;
        }

        if (slowCharging && produced.Contains(NotificationKind.SlowCharging))
        {
            slowChargingNotifiedByVin[vin] = true;
        }

        serviceDueByVin[vin] = VehicleNotificationRules.IsServiceDueSoon(reading, service);
        if (softwareState is not null)
        {
            softwareStateByVin[vin] = softwareState;
        }

        foreach (var draft in drafts)
        {
            TryRun("notification", () => publisher.Publish(draft));
        }
    }

    private static bool HasOpenOpening(ReadingSnapshot reading) =>
        NowTelemetry.Openings.Any(opening => NowTelemetry.Opening(reading, opening)
            is DomainOpeningState.Open or DomainOpeningState.Ajar);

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
        else if (session is { } active && manualRefreshGate.TryAcquire())
        {
            // RunManualRefreshAsync has a catch-all that logs and releases the gate in its
            // finally, so discarding its task cannot lose a fault or strand the gate.
            _ = RunManualRefreshAsync(active);
        }

        RefreshRequested?.Invoke();
    }

    /// <summary>
    /// The bypass pass, holding the manual-refresh gate for its whole lifetime. The claim is
    /// taken before the spawn in <see cref="OnRefreshRequested"/> and released here, so a
    /// faulting pass cannot leave the gate held.
    /// </summary>
    private async Task RunManualRefreshAsync(VehicleSessionHost active)
    {
        try
        {
            await RefreshAndPresentAsync(active);
        }
        catch (Exception exception)
        {
            StartupLog.Write("refresh-manual-bypass", exception);
        }
        finally
        {
            manualRefreshGate.Release();
        }
    }
}
