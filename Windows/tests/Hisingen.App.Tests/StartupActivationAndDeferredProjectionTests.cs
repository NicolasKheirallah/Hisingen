using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Startup-show and panel-freeze regressions: a second launch that arrives before the first
/// instance has built its window must wait for startup instead of dropping the show request,
/// and overlapping projections must coalesce into one deferred Car/Plan/Log drain instead of
/// stacking synchronous full-page rebuilds on the UI thread.
/// </summary>
[TestClass]
public sealed class StartupActivationAndDeferredProjectionTests
{
    [TestMethod]
    public async Task StartupReadyCompletedTrueReturnsTrue()
    {
        var ready = await App.AwaitStartupReadyAsync(
            Task.FromResult(true), TimeSpan.FromSeconds(5));

        Assert.IsTrue(ready);
    }

    [TestMethod]
    public async Task StartupReadyCompletedFalseReturnsFalse()
    {
        var ready = await App.AwaitStartupReadyAsync(
            Task.FromResult(false), TimeSpan.FromSeconds(5));

        Assert.IsFalse(ready, "A failed startup reports false instead of throwing.");
    }

    [TestMethod]
    public async Task StartupReadyTimeoutReturnsFalsePromptly()
    {
        var never = new TaskCompletionSource<bool>();
        var stopwatch = Stopwatch.StartNew();

        var ready = await App.AwaitStartupReadyAsync(never.Task, TimeSpan.FromMilliseconds(50));

        Assert.IsFalse(ready, "A startup that never signals readiness times out as not ready.");
        Assert.IsTrue(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
            "The wait must honour its timeout instead of hanging the activation.");
    }

    [TestMethod]
    public void PlainLaunchActivationWaitsForStartupBeforeShowing()
    {
        var handler = typeof(App).GetMethod(
            "HandleLaunchActivationAsync", BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.IsNotNull(handler,
            "App must route a plain launch activation through the startup-waiting handler.");
        Assert.AreEqual(typeof(Task), handler!.ReturnType);
    }

    [TestMethod]
    public void LatestPendingKeepsOnlyTheLatestOffer()
    {
        var pending = new LatestPending<string>();

        Assert.IsTrue(pending.Offer("first"), "The first offer queues the drain.");
        Assert.IsFalse(pending.Offer("second"),
            "A second offer while queued only replaces the pending item.");
        Assert.AreEqual("second", pending.Take(), "The drain applies the latest snapshot.");
        Assert.IsNull(pending.Take(), "The slot is empty after the drain.");
        Assert.IsTrue(pending.Offer("third"), "After the drain, the next offer queues again.");
        Assert.AreEqual("third", pending.Take());
    }

    [TestMethod]
    public void LatestPendingClearRetainsThePendingItem()
    {
        var pending = new LatestPending<string>();

        Assert.IsTrue(pending.Offer("only"));
        pending.Clear();

        Assert.AreEqual("only", pending.Take(),
            "Clear re-arms the queue for the inline fallback without dropping the item.");
    }

    [TestMethod]
    public void MainWindowCoalescesDeferredProjection()
    {
        var field = typeof(MainWindow).GetField(
            "deferredProjection", BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.IsNotNull(field, "MainWindow must hold the coalesced deferred projection slot.");
        Assert.AreEqual(typeof(LatestPending<DeferredProjectionSnapshot>), field!.FieldType,
            "The pending payload must carry the offer-time scope/preference capture, not a bare snapshot.");
    }

    /// <summary>
    /// Regression (R4 A4): the deferred drain must not read the live selected scope or
    /// preferences. A vehicle switch or a slot refresh between offer and drain leaves the
    /// captured scope, climate temperature and price in the payload untouched.
    /// </summary>
    [TestMethod]
    public void DeferredCaptureKeepsOfferTimeScopeAndValues()
    {
        var offeredScope = new TripHistoryScope("example", "account-1", "vin-a-example");
        var laterScope = new TripHistoryScope("example", "account-1", "vin-b-example");
        var start = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
        var slots = new List<PlannerPriceSlot> { new(start, start.AddHours(1), 1.0) };
        var offeredFormatPolicy = new FormatPolicy(LocaleCatalog.Resolve("en-US"));
        var offeredRatePolicy = new ElectricityRatePolicy(ElectricityRateMode.Fixed, 5, 2, false);

        // The values below are the ones CaptureDeferredProjection dereferences from the live
        // session/preferences synchronously at offer time (scope A, preferences X).
        var captured = DeferredProjectionSnapshot.Capture(
            null!,
            offeredScope,
            privacyRedaction: true,
            locationConsent: true,
            formatPolicy: offeredFormatPolicy,
            ratePolicy: offeredRatePolicy,
            electricityPricePerKwh: 1.25,
            electricityCurrencySymbol: "SEK",
            plannerMarketSlots: slots,
            priceSlotsAreAllIn: true,
            historyRetentionDays: 90,
            remoteClimateTemperature: 21.5,
            climatePreferences: null,
            commandHostWired: true);

        // Anything that changes after the offer (a vehicle switch to scope B, a preference
        // change, a slot refresh mutating the cached series in place) must not leak into what
        // the drain will apply for the offered snapshot.
        slots.Add(new PlannerPriceSlot(start.AddHours(1), start.AddHours(2), 99.0));
        slots[0] = new PlannerPriceSlot(start.AddHours(5), start.AddHours(6), 99.0);
        var liveScope = laterScope;

        Assert.AreEqual(offeredScope, captured.Scope);
        Assert.AreNotEqual(liveScope, captured.Scope);
        Assert.AreEqual("VIN-A-EXAMPLE", captured.Scope!.Vin,
            "Log history context must carry the offered car's VIN, not the live selection's.");
        Assert.IsTrue(captured.PrivacyRedaction);
        Assert.IsTrue(captured.LocationConsent);
        Assert.AreSame(offeredFormatPolicy, captured.FormatPolicy);
        Assert.AreEqual(offeredRatePolicy, captured.RatePolicy);
        Assert.AreEqual(1.25, captured.ElectricityPricePerKwh);
        Assert.AreEqual("SEK", captured.ElectricityCurrencySymbol);
        Assert.AreEqual(1, captured.PlannerMarketSlots.Count,
            "Market slots are copied at capture time, not held by reference.");
        Assert.AreEqual(1.0, captured.PlannerMarketSlots[0].SekPerKwh,
            "Replacing an element in the source series must not reach the captured copy.");
        Assert.IsTrue(captured.PriceSlotsAreAllIn);
        Assert.AreEqual(90, captured.HistoryRetentionDays);
        Assert.AreEqual(21.5, captured.RemoteClimateTemperature,
            "The climate target shown is the offer-time value, captured for the offered scope.");
        Assert.IsTrue(captured.CommandHostWired);
    }

    /// <summary>
    /// Regression (R4 A4): between the low-priority offer and the drain, the selected car or a
    /// preference may change. The drain body must therefore read every scope/preference value
    /// from the captured payload. The only live scope read allowed in the drain is the climate
    /// save callback's write guard, and the <c>Application.Current</c> action delegates stay
    /// live by design (their vehicle identity comes from the snapshot/captured scope).
    /// </summary>
    [TestMethod]
    public void DeferredDrainReadsCapturedValuesNotLiveSessionOrPreferences()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "MainWindow.Presentation.cs");
        var drain = Slice(source,
            "private void DrainDeferredProjection()",
            "Shows or hides the shell notice");

        // Every value the drain applies comes from the offer-time capture.
        StringAssert.Contains(drain, "captured.Snapshot");
        StringAssert.Contains(drain, "captured.Scope");
        StringAssert.Contains(drain, "captured.PrivacyRedaction");
        StringAssert.Contains(drain, "captured.LocationConsent");
        StringAssert.Contains(drain, "captured.FormatPolicy");
        StringAssert.Contains(drain, "captured.RatePolicy");
        StringAssert.Contains(drain, "captured.ElectricityPricePerKwh");
        StringAssert.Contains(drain, "captured.ElectricityCurrencySymbol");
        StringAssert.Contains(drain, "captured.PlannerMarketSlots");
        StringAssert.Contains(drain, "captured.PriceSlotsAreAllIn");
        StringAssert.Contains(drain, "captured.HistoryRetentionDays");
        StringAssert.Contains(drain, "captured.RemoteClimateTemperature");
        StringAssert.Contains(drain, "captured.ClimatePreferences");
        StringAssert.Contains(drain, "captured.CommandHostWired");

        // No live session/preference/app reads remain in the drain for captured values.
        Assert.IsFalse(drain.Contains("session?.SelectedScope()?.Vin", StringComparison.Ordinal),
            "Log context VIN must come from the captured scope, not the live selection.");
        Assert.IsFalse(drain.Contains("preferences?.Get(", StringComparison.Ordinal),
            "The drain must not re-read preferences after the offer.");
        Assert.IsFalse(drain.Contains("CreateFormatPolicy(preferences)", StringComparison.Ordinal));
        Assert.IsFalse(drain.Contains("RatePolicy()", StringComparison.Ordinal),
            "The rate policy is captured at offer time, not rebuilt at drain time.");
        Assert.IsFalse(drain.Contains("PlannerMarketSlots()", StringComparison.Ordinal),
            "Market slots are copied into the payload at offer time.");
        Assert.IsFalse(drain.Contains("PrivacyRedactionEnabled", StringComparison.Ordinal));
        Assert.IsFalse(drain.Contains("Get(PreferenceKeys.RemoteClimateTemperature)", StringComparison.Ordinal),
            "The climate target value is captured; only its save stays guarded live.");
        Assert.IsFalse(drain.Contains("commandRouter is not null", StringComparison.Ordinal),
            "Command-host wiring is the captured null-check result, not a drain-time recheck.");

        // Deliberately live: the climate save re-checks the selection before writing, exactly
        // once in the drain, while the temperature it writes is the captured value above.
        StringAssert.Contains(drain, "session?.SelectedScope() != climateScope");
        Assert.AreEqual(1, drain.Split("session?.SelectedScope()").Length - 1,
            "The climate write guard is the only live scope read left in the drain.");

        // Deliberately live: action delegates resolve the Application.Current singleton when
        // invoked; the vehicle they act on comes from the snapshot/captured scope.
        StringAssert.Contains(drain, "AssessDepartureAt");
        StringAssert.Contains(drain, "MayChangePlanSchedule");
        StringAssert.Contains(drain, "EditDepartureScheduleAsync");
        StringAssert.Contains(drain, "ConfigurePlanClimateHeat(plan, climateScope)");

        // Agent 45 diagnostics survive on the same drain: coalesced count + timing log.
        StringAssert.Contains(drain, "TakeWithCoalescedCount()");
        StringAssert.Contains(drain, "\"projection-drain\"");
        StringAssert.Contains(drain, "coalesced=");
    }

    /// <summary>
    /// The no-dispatcher fallback is unchanged by the typed payload: PresentSession still
    /// re-arms the slot with Clear() (which retains the pending item) and drains inline, and
    /// the retained item is the captured payload itself.
    /// </summary>
    [TestMethod]
    public void DeferredInlineFallbackRetainsCapturedPayload()
    {
        var pending = new LatestPending<DeferredProjectionSnapshot>();
        var scope = new TripHistoryScope("example", "account-1", "vin-a-example");
        var captured = DeferredProjectionSnapshot.Capture(
            null!,
            scope,
            privacyRedaction: false,
            locationConsent: false,
            formatPolicy: new FormatPolicy(LocaleCatalog.Resolve("en-US")),
            ratePolicy: new ElectricityRatePolicy(ElectricityRateMode.Fixed, 0, 0, false),
            electricityPricePerKwh: 0,
            electricityCurrencySymbol: "SEK",
            plannerMarketSlots: [],
            priceSlotsAreAllIn: false,
            historyRetentionDays: null,
            remoteClimateTemperature: null,
            climatePreferences: null,
            commandHostWired: false);

        Assert.IsTrue(pending.Offer(captured));
        pending.Clear();

        Assert.AreSame(captured, pending.Take(),
            "Clear re-arms for the inline fallback without dropping the captured payload.");

        var source = ReadSource("Windows", "src", "Hisingen.App", "MainWindow.Presentation.cs");
        var present = Slice(source,
            "internal void PresentSession(ShellSnapshot snapshot)",
            "Captures, synchronously at offer time");
        StringAssert.Contains(present, "DispatcherQueuePriority.Low");
        StringAssert.Contains(present, "deferredProjection.Clear()");
        StringAssert.Contains(present, "DrainDeferredProjection();");
    }

    // Agent 65: a plain second launch (and every other destination-less activation) must land
    // on the signed-in shell once an account is connected, not on the Welcome onboarding the
    // window froze at creation when a skipped welcome left OnboardingComplete unset.

    [TestMethod]
    public void ConnectedAccountPlainLaunchRoutesToSignedInShell()
    {
        Assert.IsTrue(App.AnyAccountPresentForRouting(isSignedIn: true, rememberedAccountCount: 0));
        Assert.IsTrue(App.AnyAccountPresentForRouting(isSignedIn: false, rememberedAccountCount: 1),
            "A remembered labelled account counts even before its restore projection.");
        Assert.AreEqual(
            App.ActivationDestination.SignedInShellNow,
            App.PlainActivationDestination(anyAccountPresent: true));
    }

    [TestMethod]
    public void NoAccountPlainLaunchStaysOnOnboarding()
    {
        Assert.IsFalse(App.AnyAccountPresentForRouting(isSignedIn: false, rememberedAccountCount: 0));
        Assert.AreEqual(
            App.ActivationDestination.ExpandedAsIs,
            App.PlainActivationDestination(anyAccountPresent: false),
            "With zero accounts a plain launch shows whatever startup produced: onboarding.");
    }

    [TestMethod]
    public void OnboardingAtLaunchOnlyWhenIncompleteAndNoAccount()
    {
        Assert.IsTrue(App.ShouldShowOnboardingAtLaunch(
            onboardingComplete: false, anyAccountPresent: false),
            "Zero accounts and no completion is the onboarding case.");
        Assert.IsFalse(App.ShouldShowOnboardingAtLaunch(
            onboardingComplete: false, anyAccountPresent: true),
            "A skipped welcome left completion unset, but a connected account suppresses onboarding.");
        Assert.IsFalse(App.ShouldShowOnboardingAtLaunch(
            onboardingComplete: true, anyAccountPresent: false),
            "A signed-out reader who completed onboarding keeps the shell empty state.");
    }

    [TestMethod]
    public void CompactOpenWithConnectedCarExpectsSignedInShell()
    {
        Assert.IsTrue(CompactPanelWindow.CompactOpenExpectsSignedInShell(hasCar: true),
            "The panel Open row showing a connected Polestar routes to the shell, not sign-in.");
        Assert.IsFalse(CompactPanelWindow.CompactOpenExpectsSignedInShell(hasCar: false),
            "The no-car sign-in row keeps the generic open; the host decides by account state.");
    }

    [TestMethod]
    public void WelcomeOnboardingExitsToShellOnlyWhenSignedIn()
    {
        Assert.IsTrue(MainWindow.ShouldExitWelcomeOnboarding(
            onboardingActive: true, welcomePageShowing: true, setupPassShowing: false,
            signedIn: true, signInInProgress: false));
        Assert.IsFalse(MainWindow.ShouldExitWelcomeOnboarding(
            onboardingActive: true, welcomePageShowing: true, setupPassShowing: false,
            signedIn: false, signInInProgress: false),
            "With zero accounts the welcome page stays.");
    }

    [TestMethod]
    public void ExplicitSignInInProgressIsNotExitedToShell()
    {
        Assert.IsFalse(MainWindow.ShouldExitWelcomeOnboarding(
            onboardingActive: true, welcomePageShowing: true, setupPassShowing: false,
            signedIn: true, signInInProgress: true),
            "A pending explicit sign-in callback keeps its page; completing it lands on the shell.");
    }

    [TestMethod]
    public void SetupPassIsNotExitedByActivationRouting()
    {
        Assert.IsFalse(MainWindow.ShouldExitWelcomeOnboarding(
            onboardingActive: true, welcomePageShowing: false, setupPassShowing: true,
            signedIn: true, signInInProgress: false),
            "The post-sign-in setup pass is not welcome onboarding and must finish explicitly.");
    }

    [TestMethod]
    public void PlainLaunchHandlerRoutesThroughSignedInShell()
    {
        var activation = ReadSource("Windows", "src", "Hisingen.App", "App.Activation.cs");
        var handler = Slice(activation,
            "private async Task HandleLaunchActivationAsync()",
            "internal static async Task<bool> AwaitStartupReadyAsync");

        StringAssert.Contains(handler, "ShowExpandedForPlainActivation()");
        StringAssert.Contains(activation, "window?.ShowSignedInShellForActivation()");

        var composition = ReadSource("Windows", "src", "Hisingen.App", "App.Composition.cs");
        StringAssert.Contains(composition, "ShowExpandedSurfaceForActivation,");
        StringAssert.Contains(composition, "panelWindow.OpenSignedInShellRequested +=");
        StringAssert.Contains(composition, "HasAnyAccountForActivationRouting()");
        StringAssert.Contains(composition, "PreferenceKeys.OnboardingComplete, true");

        var panel = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "CompactPanelWindow.xaml.cs");
        var open = Slice(panel, "private void RequestOpenExpanded()", "OnPanelDoubleTapped");
        StringAssert.Contains(open, "CompactOpenExpectsSignedInShell(readouts.HasCar)");
        StringAssert.Contains(open, "OpenSignedInShellRequested?.Invoke()");
    }

    private static string Slice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Missing source marker: {startMarker}");
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"Missing source marker: {endMarker}");
        return source[start..end];
    }

    private static string ReadSource(params string[] parts)
    {
        var path = Path.Combine([RepositoryRoot(), .. parts]);
        Assert.IsTrue(File.Exists(path), $"Expected source file at {path}.");
        return File.ReadAllText(path);
    }

    private static string RepositoryRoot()
    {
        var roots = new List<string?>
        {
            Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"),
            AppContext.BaseDirectory
        };
        foreach (var start in roots)
        {
            var directory = start is null ? null : new DirectoryInfo(start);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(
                        directory.FullName, "Windows", "src", "Hisingen.App")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root not found from the test assembly.");
    }
}
