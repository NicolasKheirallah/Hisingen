using System.Reflection;
using Hisingen.App.Views;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Producer-level planner decisions in App.NowPlanner: which notice the figures carry for
/// each price/window situation, the committed-window figures, and the shared price gate.
/// Live regressions pinned here: a future slot was stored as PriceNow and read as the
/// current price; an at-target battery and a switched-off Charging details feature both
/// fell through to an inferred "prices unavailable"; and the refresh enrich pass fetched
/// prices outside settingsPriceGate, racing the settings path over the cached series.
/// </summary>
[TestClass]
public sealed class NowPlannerProducerTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);

    private static PlannerPriceSlot Hour(int hour, double price) =>
        new(Day.AddHours(hour), Day.AddHours(hour + 1), price);

    [TestMethod]
    public void FutureOnlyPricesAreNotLabelledAsTheCurrentPrice()
    {
        var now = Day.AddHours(10);
        var slots = new[] { Hour(11, 5.0), Hour(12, 1.0) };

        // The producer now stores only the slot covering now, so this series has no PriceNow…
        Assert.IsNull(ChargingPlanner.CurrentPrice(slots, now));
        Assert.AreEqual(5.0, ChargingPlanner.FirstFuturePrice(slots, now)!.Value);
        var notice = App.PlannerNoticeOf(
            hasPrice: false, spotNotConfigured: false, alreadyAtTarget: false,
            demandCapConfigured: false, neededKwh: 10, windowFound: true,
            automaticSeries: true, tomorrowPublished: true);

        // …and flows to the unavailable branch, split by whether bars are shown below.
        Assert.AreEqual(PlanPlannerNotice.PricesUnavailable, notice);
        Assert.AreEqual(
            ChargingPlannerStatus.CurrentPriceUnavailable,
            App.PlannerStatusOf(notice, hasPriceNow: false, hasPriceBars: true));
        Assert.AreEqual(
            ChargingPlannerStatus.NoPrices,
            App.PlannerStatusOf(notice, hasPriceNow: false, hasPriceBars: false));
    }

    [TestMethod]
    public void AtOrAboveTargetIsNamedInsteadOfFallingThroughToPrices()
    {
        Assert.IsTrue(App.IsAlreadyAtTarget(80, 80));
        Assert.IsTrue(App.IsAlreadyAtTarget(90, 80));
        Assert.IsFalse(App.IsAlreadyAtTarget(79.9, 80));
        Assert.IsFalse(App.IsAlreadyAtTarget(79, 80));
        Assert.IsFalse(App.IsAlreadyAtTarget(null, 80));
        Assert.IsFalse(App.IsAlreadyAtTarget(80, null));

        // At-target explains a missing window before the demand cap or the outlook get a say.
        var notice = App.PlannerNoticeOf(
            hasPrice: true, spotNotConfigured: false, alreadyAtTarget: true,
            demandCapConfigured: true, neededKwh: 0, windowFound: false,
            automaticSeries: true, tomorrowPublished: false);
        Assert.AreEqual(PlanPlannerNotice.AlreadyAtTarget, notice);
        Assert.AreEqual(
            ChargingPlannerStatus.AlreadyAtTarget,
            App.PlannerStatusOf(notice, hasPriceNow: true, hasPriceBars: true));
    }

    [TestMethod]
    public void MissingTomorrowExplainsTheMissingWindowOnlyWhenTomorrowIsUnpublished()
    {
        PlanPlannerNotice Notice(bool tomorrowPublished) => App.PlannerNoticeOf(
            hasPrice: true, spotNotConfigured: false, alreadyAtTarget: false,
            demandCapConfigured: false, neededKwh: 20, windowFound: false,
            automaticSeries: true, tomorrowPublished: tomorrowPublished);

        Assert.AreEqual(PlanPlannerNotice.PricesArriveLater, Notice(tomorrowPublished: false));
        Assert.AreEqual(
            ChargingPlannerStatus.TomorrowNotPublished,
            App.PlannerStatusOf(Notice(tomorrowPublished: false), hasPriceNow: true, hasPriceBars: true));
        Assert.AreEqual(PlanPlannerNotice.ChargeLongerThanOutlook, Notice(tomorrowPublished: true));

        // A fixed tariff synthesises tomorrow itself, so the outlook is blamed, never publication.
        Assert.AreEqual(
            PlanPlannerNotice.ChargeLongerThanOutlook,
            App.PlannerNoticeOf(
                hasPrice: true, spotNotConfigured: false, alreadyAtTarget: false,
                demandCapConfigured: false, neededKwh: 20, windowFound: false,
                automaticSeries: false, tomorrowPublished: false));
    }

    [TestMethod]
    public void TheDemandCapAndSpotConfigurationKeepTheirPrecedence()
    {
        Assert.AreEqual(
            PlanPlannerNotice.DemandCapNoData,
            App.PlannerNoticeOf(
                hasPrice: true, spotNotConfigured: false, alreadyAtTarget: false,
                demandCapConfigured: true, neededKwh: 20, windowFound: false,
                automaticSeries: true, tomorrowPublished: false));
        Assert.AreEqual(
            PlanPlannerNotice.SpotNotConfigured,
            App.PlannerNoticeOf(
                hasPrice: false, spotNotConfigured: true, alreadyAtTarget: false,
                demandCapConfigured: false, neededKwh: 20, windowFound: false,
                automaticSeries: true, tomorrowPublished: false));
        // A found window needs no explanation at all.
        Assert.AreEqual(
            PlanPlannerNotice.None,
            App.PlannerNoticeOf(
                hasPrice: true, spotNotConfigured: false, alreadyAtTarget: false,
                demandCapConfigured: false, neededKwh: 20, windowFound: true,
                automaticSeries: true, tomorrowPublished: false));
    }

    [TestMethod]
    public void HomeAssistantOwnershipSuppressesTheWindowSource()
    {
        Assert.AreEqual(
            App.PlannerWindowSource.SuppressedHomeAssistant,
            App.WindowSourceFor(homeAssistantOwns: true, hasUnexpiredCommitted: true));
        Assert.AreEqual(
            App.PlannerWindowSource.SuppressedHomeAssistant,
            App.WindowSourceFor(homeAssistantOwns: true, hasUnexpiredCommitted: false));
        Assert.AreEqual(
            App.PlannerWindowSource.Committed,
            App.WindowSourceFor(homeAssistantOwns: false, hasUnexpiredCommitted: true));
        Assert.AreEqual(
            App.PlannerWindowSource.Fresh,
            App.WindowSourceFor(homeAssistantOwns: false, hasUnexpiredCommitted: false));

        // HA ownership suppresses the figures and carries its own notice rather than
        // blaming the outlook, the cap, or a missing price series.
        Assert.AreEqual(
            PlanPlannerNotice.HomeAssistantOwnsCharging,
            App.PlannerNoticeOf(
                hasPrice: true, spotNotConfigured: false, alreadyAtTarget: false,
                demandCapConfigured: false, neededKwh: 20, windowFound: false,
                automaticSeries: true, tomorrowPublished: false, homeAssistantOwns: true));
    }

    [TestMethod]
    public void HomeAssistantOwnershipOutranksMissingPricesButNotAtTarget()
    {
        // R2-B P3-2a: HA-owned with a future-only series (no current price) must not
        // read as "prices unavailable" — the local planner is paused, not priceless.
        Assert.AreEqual(
            PlanPlannerNotice.HomeAssistantOwnsCharging,
            App.PlannerNoticeOf(
                hasPrice: false, spotNotConfigured: false, alreadyAtTarget: false,
                demandCapConfigured: false, neededKwh: 20, windowFound: false,
                automaticSeries: true, tomorrowPublished: true, homeAssistantOwns: true));
        Assert.AreEqual(
            PlanPlannerNotice.HomeAssistantOwnsCharging,
            App.PlannerNoticeOf(
                hasPrice: false, spotNotConfigured: true, alreadyAtTarget: false,
                demandCapConfigured: true, neededKwh: 20, windowFound: false,
                automaticSeries: true, tomorrowPublished: false, homeAssistantOwns: true));
        // At-target stays first: nothing to charge explains the missing window even
        // when HA also owns the plan and no price is available.
        Assert.AreEqual(
            PlanPlannerNotice.AlreadyAtTarget,
            App.PlannerNoticeOf(
                hasPrice: false, spotNotConfigured: true, alreadyAtTarget: true,
                demandCapConfigured: true, neededKwh: 0, windowFound: false,
                automaticSeries: true, tomorrowPublished: false, homeAssistantOwns: true));
        // Without HA, the missing-price branches keep their order ahead of the cap.
        Assert.AreEqual(
            PlanPlannerNotice.SpotNotConfigured,
            App.PlannerNoticeOf(
                hasPrice: false, spotNotConfigured: true, alreadyAtTarget: false,
                demandCapConfigured: true, neededKwh: 20, windowFound: false,
                automaticSeries: true, tomorrowPublished: false));
        Assert.AreEqual(
            PlanPlannerNotice.PricesUnavailable,
            App.PlannerNoticeOf(
                hasPrice: false, spotNotConfigured: false, alreadyAtTarget: false,
                demandCapConfigured: true, neededKwh: 20, windowFound: false,
                automaticSeries: true, tomorrowPublished: false));
    }

    [TestMethod]
    public void CommittedWindowFiguresComeFromTheCommittedWindowNotAFreshSearch()
    {
        var committed = new PlannerWindow(Day.AddHours(2), Day.AddHours(4));
        var slots = new[] { Hour(2, 1.0), Hour(3, 3.0), Hour(10, 0.1) };

        var (average, energy, savings) = App.CommittedWindowFigures(
            slots, committed, neededKwh: 22, powerKw: 11, currentPrice: 4.0);
        Assert.AreEqual(2.0, average!.Value, 1e-9);
        Assert.AreEqual(22.0, energy, 1e-9);
        Assert.AreEqual(44.0, savings!.Value, 1e-9);
    }

    [TestMethod]
    public void CommittedWindowFiguresClipSlotsAndStayAbsentOnPartialCoverage()
    {
        var committed = new PlannerWindow(Day.AddHours(2), Day.AddHours(4));
        var overlapping = new[]
        {
            new PlannerPriceSlot(Day.AddHours(1), Day.AddHours(3), 2.0),
            new PlannerPriceSlot(Day.AddHours(3), Day.AddHours(5), 4.0)
        };

        var (average, _, _) = App.CommittedWindowFigures(
            overlapping, committed, neededKwh: 10, powerKw: 10, currentPrice: null);
        Assert.AreEqual(3.0, average!.Value, 1e-9);

        // Only one of the two committed hours is priced: no invented average or saving.
        var (missingAverage, missingEnergy, missingSavings) = App.CommittedWindowFigures(
            new[] { Hour(2, 1.0) }, committed, neededKwh: 0, powerKw: 7, currentPrice: 4.0);
        Assert.IsNull(missingAverage);
        Assert.IsNull(missingSavings);
        Assert.AreEqual(14.0, missingEnergy, 1e-9, "Two committed hours at 7 kW.");
    }

    [TestMethod]
    public void TheRequiredChargeDurationIsNeededEnergyOverChargingPower()
    {
        Assert.AreEqual(TimeSpan.FromHours(2), App.PlannerChargeDuration(22, 11));
        Assert.AreEqual(TimeSpan.FromMinutes(30), App.PlannerChargeDuration(5.5, 11));
        Assert.AreEqual(TimeSpan.Zero, App.PlannerChargeDuration(0, 11));
        Assert.AreEqual(TimeSpan.Zero, App.PlannerChargeDuration(10, 0));
        Assert.AreEqual(TimeSpan.Zero, App.PlannerChargeDuration(double.NaN, 11));
    }

    [TestMethod]
    public async Task ThePriceGateSerializesRefreshWork()
    {
        using var gate = new SemaphoreSlim(1, 1);
        var active = 0;
        var maxActive = 0;

        async Task Work()
        {
            var nowActive = Interlocked.Increment(ref active);
            lock (gate)
            {
                maxActive = Math.Max(maxActive, nowActive);
            }

            await Task.Delay(25).ConfigureAwait(false);
            Interlocked.Decrement(ref active);
        }

        await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ =>
                App.RunPlannerPricesGatedAsync(gate, Work, CancellationToken.None)))
            .ConfigureAwait(false);

        Assert.AreEqual(1, maxActive, "Gated price refreshes must never overlap.");
        Assert.AreEqual(1, gate.CurrentCount, "The gate must be free again afterwards.");
    }

    [TestMethod]
    public async Task ThePriceGateReleasesAfterAFaultAndNeverRunsCancelledWork()
    {
        using var gate = new SemaphoreSlim(1, 1);
        var threw = false;
        try
        {
            await App.RunPlannerPricesGatedAsync(
                gate, () => throw new InvalidOperationException("fetch failed"), CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        Assert.IsTrue(threw);
        Assert.AreEqual(1, gate.CurrentCount, "A faulting fetch must still release the gate.");

        // A waiter cancelled while queued runs nothing and releases nothing it never took.
        await gate.WaitAsync().ConfigureAwait(false);
        var ran = false;
        using var waitCancel = new CancellationTokenSource();
        var waiting = App.RunPlannerPricesGatedAsync(
            gate, () => { ran = true; return Task.CompletedTask; }, waitCancel.Token);
        waitCancel.Cancel();
        var cancelled = false;
        try
        {
            await waiting.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        finally
        {
            gate.Release();
        }

        Assert.IsTrue(cancelled);
        Assert.IsFalse(ran);
        Assert.AreEqual(1, gate.CurrentCount);
    }

    [TestMethod]
    public void AppRoutesBothPriceRefreshesThroughTheOneGateAndItsLockedBody()
    {
        var gateField = typeof(global::Hisingen.App.App).GetField(
            "settingsPriceGate", BindingFlags.Instance | BindingFlags.NonPublic);
        var lockedBody = typeof(global::Hisingen.App.App).GetMethod(
            "RefreshPlannerPricesLockedAsync", BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.IsNotNull(gateField, "App must keep the one settingsPriceGate both paths share.");
        Assert.AreEqual(typeof(SemaphoreSlim), gateField!.FieldType);
        Assert.IsNotNull(lockedBody, "The fetch body must have a gate-held locked form the settings path can call.");
    }
}
