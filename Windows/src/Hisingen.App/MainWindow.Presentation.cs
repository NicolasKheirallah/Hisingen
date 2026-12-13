using System.Diagnostics;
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

    // The Car/Plan/Log projection is coalesced here and drained at low dispatcher priority.
    // Applying every page synchronously on the UI thread made a refresh (and the first layout
    // after opening the panel) freeze the window: Log alone recomputes its whole history three
    // times per snapshot. The visible shell and Now page still apply immediately below.
    private readonly LatestPending<DeferredProjectionSnapshot> deferredProjection = new();

    // Ordering guard (agent 77): the last presented scope/fetch stamp. A presentation for
    // the same scope carrying a strictly older vehicle fetch than the one already shown
    // is dropped, so a slow enrich of an older refresh can never overwrite a newer one.
    private TripHistoryScope? lastPresentScope;
    private DateTimeOffset? lastPresentFetchedAt;

    internal static bool IsOlderPresentation(
        TripHistoryScope? lastScope, DateTimeOffset? lastFetchedAt,
        TripHistoryScope? candidateScope, DateTimeOffset? candidateFetchedAt) =>
        candidateScope is not null && lastScope == candidateScope
            && candidateFetchedAt is { } candidate && lastFetchedAt is { } last && candidate < last;

    private bool presentGateWindowHooked;

    /// <summary>
    /// Subscribes once to window activation so the host's present gate (agent 135) forgets its
    /// last fingerprint when the window is shown or restored: a present skipped while the
    /// window was hidden must not leave that content stale on screen now that it is visible.
    /// Lazily hooked from the first present because this partial class owns no constructor.
    /// </summary>
    private void EnsurePresentGateWindowHook()
    {
        if (presentGateWindowHooked)
        {
            return;
        }

        presentGateWindowHooked = true;
        WindowActivated += OnWindowActivatedInvalidatesPresentGate;
    }

    private void OnWindowActivatedInvalidatesPresentGate()
    {
        if (Application.Current is App app)
        {
            app.InvalidatePresentGate();
        }
    }

    /// <summary>
    /// Applies the host's one projection to every read surface. No page derives a value from the
    /// reading here: a missing field stays null and draws as Unavailable.
    /// </summary>
    internal void PresentSession(ShellSnapshot snapshot)
    {
        EnsurePresentGateWindowHook();
        try
        {
            var candidateScope = snapshot.Result.Scope;
            var candidateFetchedAt = snapshot.Result.Reading?.FetchedAt;
            if (IsOlderPresentation(lastPresentScope, lastPresentFetchedAt, candidateScope, candidateFetchedAt))
            {
                try
                {
                    StartupLog.Info("projection-order", "skipped older present");
                }
                catch (Exception)
                {
                    // Ordering diagnostics must never change presentation behavior.
                }

                return;
            }

            if (candidateScope is not null)
            {
                if (candidateScope != lastPresentScope)
                {
                    lastPresentFetchedAt = candidateFetchedAt;
                }
                else if (candidateFetchedAt is not null)
                {
                    lastPresentFetchedAt = candidateFetchedAt;
                }

                lastPresentScope = candidateScope;
            }

            if (themedVehicle != session?.SelectedScope())
            {
                ApplyTheme();
            }

            trayMenuInputs = snapshot.TrayMenu;
            UpdateTrayStatus(snapshot.Tray, snapshot.Result.Scope);
            ApplyShellNotice(snapshot);
            var carChanged = lastNowSnapshot?.SelectedCarId != snapshot.Now.SelectedCarId;
            if (carChanged)
            {
                controlReceipts.Clear();
                sendingControls.Clear();
            }

            lastNowSnapshot = snapshot.Now;
            if (settingsPage is { } settings)
            {
                ApplySettingsContext(settings, snapshot.SignedIn, snapshot.EnabledFeatures, carChanged);
            }

            if (surfaceTabs.Count == 0)
            {
                return;
            }

            // A window nobody can see (hidden to the tray, behind the compact panel, minimized)
            // keeps only the latest snapshot. The pages are applied from it the moment the
            // window is shown or restored, so no page work runs per refresh while hidden and
            // nothing is lost: the stash is replaced by every newer present and consumed once.
            // Until the window has been shown once the pages are applied as before, so the
            // first paint never waits on a visibility event.
            var visibleNow = IsExpandedWindowVisible();
            windowEverShown |= visibleNow;
            if (windowEverShown && ShouldDeferPagePresent(visibleNow, IsExpandedWindowMinimized()))
            {
                hiddenPendingSnapshot = snapshot;
                return;
            }

            hiddenPendingSnapshot = null;
            ApplyPages(snapshot);
        }
        catch (Exception exception)
        {
            StartupLog.Write("session-projection", exception);
        }
    }

    private ShellSnapshot? hiddenPendingSnapshot;
    private bool windowEverShown;
    private bool windowShownForMotion = true;
    private bool windowActiveForMotion = true;

    /// <summary>
    /// Whether the page projection must wait: the expanded window is hidden or minimized, so
    /// applying the pages would only spend UI-thread time on pixels nobody sees.
    /// </summary>
    internal static bool ShouldDeferPagePresent(bool windowVisible, bool minimized) =>
        !windowVisible || minimized;

    private bool IsExpandedWindowVisible()
    {
        try
        {
            return AppWindow.IsVisible;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private bool IsExpandedWindowMinimized()
    {
        try
        {
            return expandedPresenter.State == OverlappedPresenterState.Minimized;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Applies a snapshot stashed while the window was hidden. Runs when the window becomes
    /// visible, is restored or is activated; a no-op when nothing is pending or the window
    /// is still hidden.
    /// </summary>
    private void FlushHiddenPresent()
    {
        if (hiddenPendingSnapshot is not { } pending
            || ShouldDeferPagePresent(IsExpandedWindowVisible(), IsExpandedWindowMinimized()))
        {
            return;
        }

        hiddenPendingSnapshot = null;
        try
        {
            ApplyPages(pending);
        }
        catch (Exception exception)
        {
            StartupLog.Write("session-projection", exception);
        }
    }

    /// <summary>
    /// Publishes whether continuous cue motion may run: only while the window is both visible
    /// (not hidden or minimized) and active. Looping pulses on a hidden window keep waking the
    /// UI thread for nothing.
    /// </summary>
    private void UpdateWindowMotion(bool? shown = null, bool? active = null)
    {
        windowShownForMotion = shown ?? windowShownForMotion;
        windowEverShown |= shown == true;
        windowActiveForMotion = active ?? windowActiveForMotion;
        NowMotion.SetWindowMotionAllowed(
            windowShownForMotion && windowActiveForMotion && !IsExpandedWindowMinimized());
    }

    /// <summary>The Now page applies immediately; Car, Plan and Log drain at low priority.</summary>
    private void ApplyPages(ShellSnapshot snapshot)
    {
        if (FindPage<NowPage>() is { } now)
        {
            ApplyNow(now, snapshot.Now);
        }

        if (!deferredProjection.Offer(CaptureDeferredProjection(snapshot)))
        {
            // A drain is already queued and will apply this latest snapshot when it runs.
            return;
        }

        var queued = DispatcherQueue is { } queue
            && queue.TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                DrainDeferredProjection);
        if (!queued)
        {
            // No dispatcher to defer to (design time/tests): apply inline, as before.
            deferredProjection.Clear();
            DrainDeferredProjection();
        }
    }

    /// <summary>
    /// Captures, synchronously at offer time, every live value the deferred drain would
    /// otherwise read later: the selected scope, the preference-derived policies and prices,
    /// the market slots and whether the command host was wired. A vehicle switch or a
    /// settings change between the offer and the low-priority drain must not re-label this
    /// snapshot's history, climate target or figures with the new car's context. The single
    /// deliberate exception is the climate save callback's scope guard, which re-checks the
    /// live selection at write time (a write must never land on the wrong car).
    /// </summary>
    private DeferredProjectionSnapshot CaptureDeferredProjection(ShellSnapshot snapshot)
    {
        var app = Application.Current as App;
        var scope = session?.SelectedScope();
        PreferencesStore? climatePreferences =
            scope?.Provider == ProviderRegistry.PolestarProviderName ? preferences : null;
        return DeferredProjectionSnapshot.Capture(
            snapshot,
            scope,
            app?.PrivacyRedactionEnabled ?? false,
            preferences?.Get(PreferenceKeys.PersistLocationHistory) ?? false,
            AppDisplayPreferences.CreateFormatPolicy(preferences),
            RatePolicy(),
            preferences?.Get(PreferenceKeys.ElectricityPricePerKwh) ?? 0,
            preferences?.Get(PreferenceKeys.ElectricityCurrencySymbol) ?? "SEK",
            app?.PlannerMarketSlots() ?? [],
            app?.PriceSlotsAreAllIn ?? false,
            preferences?.Get(PreferenceKeys.HistorySampleRetentionDays),
            climatePreferences?.Get(PreferenceKeys.RemoteClimateTemperature),
            climatePreferences,
            commandRouter is not null && ownerVerifier is not null && commandSink is not null);
    }

    /// <summary>
    /// Applies the coalesced Car, Plan and Log projection at low priority, after the visible
    /// shell has painted. Only the latest queued snapshot is applied, so overlapping refreshes
    /// cannot stack up repeated full rebuilds behind a panel opening.
    /// </summary>
    private void DrainDeferredProjection()
    {
        // Timing is logged for every drain that applies a snapshot: a panel-open freeze left no
        // log signature, so the next one must be diagnosable from duration + coalesced count.
        // Logged from finally so a drain that throws is timed too; Info never throws (and the
        // catch below guards it anyway), so timing cannot change drain behavior.
        var stopwatch = Stopwatch.StartNew();
        var coalescedOffers = 0;
        var hasSnapshot = false;
        long carMs = 0;
        long planMs = 0;
        long logMs = 0;
        var sectionWatch = Stopwatch.StartNew();
        try
        {
            var taken = deferredProjection.TakeWithCoalescedCount();
            if (taken.Item is not { } captured)
            {
                return;
            }

            hasSnapshot = true;
            coalescedOffers = taken.CoalescedOffers;

            // Everything below reads the offer-time capture, never the live session or
            // preferences: the drain may run after the selected car or a setting changed.
            var snapshot = captured.Snapshot;
            var redact = captured.PrivacyRedaction;
            var locationConsent = captured.LocationConsent;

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
                car.ApplyCommandHost(captured.CommandHostWired);
                car.ApplyContext(
                    snapshot.SignedIn,
                    carFeatures.Count > 0,
                    snapshot.Supported.Count > 0,
                    snapshot.Supported,
                    sleeping);
                car.ApplySpecifications(snapshot.Specifications, snapshot.Build, snapshot.Now.ModelName);
                car.ApplyFetchState(snapshot.Now.IsLoading, snapshot.Now.ErrorText);
                car.ApplyPrivacy(redact);
                car.ApplyDetails(snapshot.CarDetails);
                car.ApplyLocationConsent(locationConsent);
            }

            carMs = sectionWatch.ElapsedMilliseconds;
            sectionWatch.Restart();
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
                plan.ApplyFormatPolicy(captured.FormatPolicy);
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
                var climateScope = captured.Scope;
                if (climateScope?.Provider == ProviderRegistry.PolestarProviderName
                    && captured.ClimatePreferences is { } climatePreferences)
                {
                    plan.ConfigureClimateTemperature(captured.RemoteClimateTemperature, degrees =>
                    {
                        // Write guard stays live on purpose: the temperature VALUE above is the
                        // offer-time capture, but a save must never land after a vehicle switch.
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

            planMs = sectionWatch.ElapsedMilliseconds;
            sectionWatch.Restart();
            if (FindPage<LogPage>() is { } log)
            {
                log.ApplySamples(snapshot.History.Samples);
                log.ApplyTrips(snapshot.History.Trips);
                log.ApplyChargingSessions(snapshot.History.Sessions);
                if (snapshot.History.ReadError is { } error)
                {
                    log.ApplyHistoryReadError(error);
                }

                log.ApplyFormatPolicy(captured.FormatPolicy);
                log.ApplyCostPolicy(
                    captured.RatePolicy,
                    captured.ElectricityPricePerKwh,
                    captured.ElectricityCurrencySymbol);
                log.ApplyPriceSlots(
                    captured.PlannerMarketSlots,
                    captured.PriceSlotsAreAllIn);
                log.HistoryRetentionDays = captured.HistoryRetentionDays;
                log.ApplyHistoryContext(new LogHistoryContext
                {
                    Vin = captured.Scope?.Vin,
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

            logMs = sectionWatch.ElapsedMilliseconds;
        }
        catch (Exception exception)
        {
            StartupLog.Write("session-projection", exception);
        }
        finally
        {
            if (hasSnapshot)
            {
                try
                {
                    StartupLog.Info(
                        "projection-drain",
                        FormattableString.Invariant(
                            $"durationMs={stopwatch.ElapsedMilliseconds} coalesced={coalescedOffers} carMs={carMs} planMs={planMs} logMs={logMs}"));
                }
                catch (Exception)
                {
                    // Timing must never add a failure to the drain path.
                }
            }
        }
    }

    /// <summary>
    /// <summary>
    /// True while the sign-in/onboarding surface is the hosted content: onboarding is
    /// active and the onboarding host is showing a page (Welcome, SignInPage or the
    /// setup pass). The shell notice gate keys to this actual hosted surface, not the
    /// flag alone, so a stale banner can never sit over the sign-in page.
    /// </summary>
    private bool SignInSurfaceShowing =>
        onboardingActive
        && OnboardingHost.Visibility == Visibility.Visible
        && OnboardingHost.Content is not null;

    /// <summary>
    /// Hides a showing stale-reading banner at the moment the sign-in/onboarding surface
    /// becomes visible, so a projection cadence gap cannot leave it frozen over that
    /// surface. Other notices and the dismissal record are untouched; the next projection
    /// re-evaluates through <see cref="ApplyShellNotice"/>.
    /// </summary>
    private void HideStaleShellNoticeForSignInSurface()
    {
        if (shellNoticeKey == "stale")
        {
            ShellNoticeBanner.Hide();
            ShellNoticeBanner.Visibility = Visibility.Collapsed;
        }
    }

    private ShellSnapshot? noticeSnapshot;

    /// <summary>
    /// Shows or hides the shell notice for the current reading. A dismissed condition stays
    /// dismissed until it clears and a different condition replaces it.
    /// </summary>
    private void ApplyShellNotice(ShellSnapshot snapshot)
    {
        noticeSnapshot = snapshot;
        var key = string.Empty;
        NoticeContent? content = null;
        // Only the stale-reading notice is suppressed while the sign-in/onboarding
        // surface is showing; expired-sign-in and retained-data notices are unaffected.
        var kind = ShellNoticePolicy.Choose(
            snapshot.Selected, snapshot.SignedIn,
            snapshot.Now.IsCached, snapshot.Now.IsStale, snapshot.Now.IsOffline,
            suppressStaleReading: SignInSurfaceShowing);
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

        // Hidden, not cleared: the notice returns on another page, and a dismissal holds.
        if (dismissedShellNoticeKey == key
            || (PageHost.Content is NowPage && key != "signin" && NowPage.StatesStaleness(snapshot.Now)))
        {
            ShellNoticeBanner.Hide();
            ShellNoticeBanner.Visibility = Visibility.Collapsed;
            return;
        }

        if (shellNoticeKey == key && ShellNoticeBanner.IsVisible)
        {
            // The same notice is still showing, but its detail carries the reading's age
            // (FreshnessText): refresh it in place so the banner ages on this projection
            // cadence, exactly like Now's FreshnessLine, instead of freezing at the age
            // the notice first appeared with. Record equality keeps an unchanged notice
            // (the static sign-in text) a no-op.
            if (shellNoticeContent != content)
            {
                shellNoticeContent = content;
                ShellNoticeBanner.UpdateContent(content);
            }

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
        try
        {
            await OnShellNoticeHelpRequestedCoreAsync();
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-shell-notice-help-requested", exception,
                () => ShowFailureNotice("on-shell-notice-help-requested", Localized("AsyncActionFailed", "That did not finish. Check the car's status before trying again. Details are in the log.")));
        }
    }

    private async Task OnShellNoticeHelpRequestedCoreAsync()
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
                : controlReceipts.ToDictionary(pair => pair.Key, pair => pair.Value.CardText ?? pair.Value.Text),
            SendingControls = sendingControls.Count == 0 ? null : sendingControls.ToHashSet(),
            AwaitingControls = controlReceipts.Any(pair => pair.Value.AwaitsProof)
                ? controlReceipts.Where(pair => pair.Value.AwaitsProof)
                    .Select(pair => pair.Key).ToHashSet()
                : null
        };
        now.ApplySnapshot(lastNowSnapshot);
    }

    /// <summary>True when a Now snapshot carries at least one hero figure value.</summary>
    internal static bool HasNowFigures(NowVehicleSnapshot? snapshot) =>
        snapshot is not null
        && (!string.IsNullOrWhiteSpace(snapshot.BatteryText)
            || !string.IsNullOrWhiteSpace(snapshot.RangeText));

    /// <summary>
    /// Whether returning to the Now page must re-present the latest snapshot. A page swap alone
    /// never re-realizes Now: a present stored while the shell had no tabs yet
    /// (<see cref="PresentSession"/>'s early return), a page wired with the blank snapshot, or a
    /// render that ran while the page was swapped out can leave the page showing an older or
    /// figure-less snapshot with no later projection queued to heal it. Re-presenting the stored
    /// snapshot is a pure re-render: no refresh is requested and no value is re-derived.
    /// </summary>
    internal static bool ShouldRePresentNowOnShow(NowVehicleSnapshot? shown, NowVehicleSnapshot? latest)
    {
        if (latest is null || ReferenceEquals(shown, latest))
        {
            return false;
        }

        return shown is null
            || (HasNowFigures(latest) && !HasNowFigures(shown))
            || !string.Equals(shown.SelectedCarId, latest.SelectedCarId, StringComparison.Ordinal);
    }

    /// <summary>
    /// Re-presents the stored Now snapshot to the page being shown again, when the page does not
    /// already carry it. Called from the page-swap path so every return to Now realizes the
    /// latest figures and controls instead of trusting the last detached render.
    /// </summary>
    private void RePresentNowOnShow(NowPage now)
    {
        if (lastNowSnapshot is { } latest && ShouldRePresentNowOnShow(now.Snapshot, latest))
        {
            now.ApplySnapshot(latest);
        }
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
        try
        {
            await OnCarCommandRequestedCoreAsync(sender, action);
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("on-car-command-requested", exception,
                () => ShowFailureNotice("on-car-command-requested", Localized("AsyncActionFailed", "That did not finish. Check the car's status before trying again. Details are in the log.")));
        }
    }

    private async Task OnCarCommandRequestedCoreAsync(object? sender, CarCommandAction action)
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

        try
        {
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
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var result = await commandRouter.DispatchAsync(
                request, ownerVerifier, sink, cancellationToken: timeout.Token);
            CommandCompleted?.Invoke(scope, result, request);
            if (result.Status is not (CommandStatus.Delivered or CommandStatus.Observed))
            {
                StartupLog.Write("car-command", new InvalidOperationException(
                    $"command {request.Case} -> {result.Status}"));
            }
            else
            {
                StartupLog.Info("car-command", $"command {request.Case} -> {result.Status}");
            }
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

/// <summary>
/// The deferred Car/Plan/Log payload: one <see cref="ShellSnapshot"/> plus every live-derived
/// value its drain reads, captured synchronously in <c>PresentSession</c> at offer time.
/// Carrying the scope and the preference-derived values (format policy, rate policy, fixed
/// price and currency, market slots, retention, climate temperature, location consent,
/// redaction and command-host wiring) with the snapshot keeps a vehicle switch or a settings
/// change between offer and drain from mixing the new context into the old car's data. The
/// climate store reference is the save callback's write target only; its guard re-checks the
/// live selection before writing.
/// </summary>
internal sealed record DeferredProjectionSnapshot(
    ShellSnapshot Snapshot,
    TripHistoryScope? Scope,
    bool PrivacyRedaction,
    bool LocationConsent,
    FormatPolicy FormatPolicy,
    ElectricityRatePolicy RatePolicy,
    double ElectricityPricePerKwh,
    string ElectricityCurrencySymbol,
    IReadOnlyList<PlannerPriceSlot> PlannerMarketSlots,
    bool PriceSlotsAreAllIn,
    int? HistoryRetentionDays,
    double? RemoteClimateTemperature,
    PreferencesStore? ClimatePreferences,
    bool CommandHostWired)
{
    /// <summary>
    /// Builds the capture at offer time. The market slots are copied so a later refresh of the
    /// cached series cannot mutate what this drain will price with.
    /// </summary>
    public static DeferredProjectionSnapshot Capture(
        ShellSnapshot snapshot,
        TripHistoryScope? scope,
        bool privacyRedaction,
        bool locationConsent,
        FormatPolicy formatPolicy,
        ElectricityRatePolicy ratePolicy,
        double electricityPricePerKwh,
        string electricityCurrencySymbol,
        IReadOnlyList<PlannerPriceSlot> plannerMarketSlots,
        bool priceSlotsAreAllIn,
        int? historyRetentionDays,
        double? remoteClimateTemperature,
        PreferencesStore? climatePreferences,
        bool commandHostWired) =>
        new(
            snapshot,
            scope,
            privacyRedaction,
            locationConsent,
            formatPolicy,
            ratePolicy,
            electricityPricePerKwh,
            electricityCurrencySymbol,
            plannerMarketSlots?.ToArray() ?? [],
            priceSlotsAreAllIn,
            historyRetentionDays,
            remoteClimateTemperature,
            climatePreferences,
            commandHostWired);
}

/// <summary>
/// One pending item, latest wins. <see cref="Offer"/> returns true only for the call that must
/// queue the drain; later offers merely replace the pending item. Used on the UI thread, but
/// guarded so a stray off-thread offer cannot tear the slot.
/// </summary>
internal sealed class LatestPending<T> where T : class
{
    private readonly object gate = new();
    private T? pending;
    private bool queued;

    // Offers that replaced the pending item while a drain was already queued. Diagnostic
    // only: counting them never changes which item is pending or when Offer queues a drain.
    private int coalescedOffers;

    public bool Offer(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (gate)
        {
            pending = item;
            if (queued)
            {
                coalescedOffers++;
                return false;
            }

            queued = true;
            return true;
        }
    }

    public T? Take()
    {
        lock (gate)
        {
            var taken = pending;
            pending = null;
            queued = false;
            coalescedOffers = 0;
            return taken;
        }
    }

    /// <summary>
    /// Takes the pending item with the number of offers it coalesced (replaced it while queued)
    /// since the last take. The count resets with the take; <see cref="Clear"/> keeps it, so the
    /// inline fallback reports the offers coalesced into the item it then drains.
    /// </summary>
    public (T? Item, int CoalescedOffers) TakeWithCoalescedCount()
    {
        lock (gate)
        {
            var taken = pending;
            var coalesced = coalescedOffers;
            pending = null;
            queued = false;
            coalescedOffers = 0;
            return (taken, coalesced);
        }
    }

    /// <summary>Re-arms <see cref="Offer"/> without dropping the pending item (inline fallback).</summary>
    public void Clear()
    {
        lock (gate)
        {
            queued = false;
        }
    }
}

/// <summary>
/// A one-bit coalescing gate for work that recomputes from shared state when it runs, so
/// several requests made before the runner starts collapse into the single run that already
/// queued. <see cref="Request"/> returns true only for the caller that must enqueue the
/// runner; <see cref="TakePending"/> clears the bit at the start of that run, so a request
/// made while the run executes queues a fresh one. Guarded for off-thread requests (refresh
/// enrich completions arrive on the thread pool). The runner reads the latest shared state,
/// so a request coalesced into a queued run is never lost: it is part of what that run draws.
/// </summary>
internal sealed class CoalescedGate
{
    private readonly object gate = new();
    private bool pending;

    public bool IsPending
    {
        get { lock (gate) return pending; }
    }

    /// <summary>Marks work pending. True only for the first request since the last take.</summary>
    public bool Request()
    {
        lock (gate)
        {
            if (pending)
            {
                return false;
            }

            pending = true;
            return true;
        }
    }

    /// <summary>Clears the pending bit. True when work was pending, so the runner should run.</summary>
    public bool TakePending()
    {
        lock (gate)
        {
            var wasPending = pending;
            pending = false;
            return wasPending;
        }
    }
}
