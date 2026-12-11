using System;
using Hisingen.App.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The card's one status must name the reason the figures carry, never a neighbouring one.
/// Live regression: with the Smart Charging Planner feature off, the figures say
/// PlannerNotConfigured and the Now card read "Prices unavailable right now", sending the
/// reader after a market problem that a single setting would have fixed. The demand-cap
/// notice was likewise swallowed into a silent "current price only" card, and a spot market
/// with no token or zone was also reported as missing prices. The producer-level tests below
/// chain App.PlannerNoticeOf (the decision ApplyPlannerPrices makes) into the projection
/// mapping, covering the at-target, charging-details-off, and tomorrow-not-published reasons
/// that used to fall through to NoPrices, a bare dash, or nothing at all.
/// </summary>
[TestClass]
public sealed class ChargingPlannerCardProjectionTests
{
    [TestMethod]
    public void AnUnconfiguredPlannerReadsAsUnconfiguredNotAsMissingPrices()
    {
        // The live state: feature off, no price series, no bars.
        Assert.AreEqual(
            ChargingPlannerStatus.PlannerNotConfigured,
            App.PlannerStatusOf(PlanPlannerNotice.PlannerNotConfigured, hasPriceNow: false, hasPriceBars: false));
        // An explicit notice wins over any inferred price state.
        Assert.AreEqual(
            ChargingPlannerStatus.PlannerNotConfigured,
            App.PlannerStatusOf(PlanPlannerNotice.PlannerNotConfigured, hasPriceNow: true, hasPriceBars: true));
    }

    [TestMethod]
    public void AnUnconfiguredSpotMarketReadsAsUnconfiguredNotAsMissingPrices()
    {
        Assert.AreEqual(
            ChargingPlannerStatus.SpotNotConfigured,
            App.PlannerStatusOf(PlanPlannerNotice.SpotNotConfigured, hasPriceNow: false, hasPriceBars: false));
    }

    [TestMethod]
    public void TheDemandCapNoticeIsNotSwallowedByAPresentPrice()
    {
        // The cap case still carries a current price and chart bars; it used to map to None
        // and the card showed a bare current price with no reason for the missing window.
        Assert.AreEqual(
            ChargingPlannerStatus.DemandCapNoData,
            App.PlannerStatusOf(PlanPlannerNotice.DemandCapNoData, hasPriceNow: true, hasPriceBars: true));
        Assert.AreEqual(
            ChargingPlannerStatus.DemandCapNoData,
            App.PlannerStatusOf(PlanPlannerNotice.DemandCapNoData, hasPriceNow: false, hasPriceBars: false));
    }

    [TestMethod]
    public void TheOutlookNoticesKeepTheirOwnMessages()
    {
        Assert.AreEqual(
            ChargingPlannerStatus.LongerThanOutlook,
            App.PlannerStatusOf(PlanPlannerNotice.ChargeLongerThanOutlook, hasPriceNow: true, hasPriceBars: true));
        Assert.AreEqual(
            ChargingPlannerStatus.TomorrowNotPublished,
            App.PlannerStatusOf(PlanPlannerNotice.PricesArriveLater, hasPriceNow: true, hasPriceBars: true));
    }

    [TestMethod]
    public void MissingPricesSplitOnWhetherAnyPriceIsShown()
    {
        Assert.AreEqual(
            ChargingPlannerStatus.CurrentPriceUnavailable,
            App.PlannerStatusOf(PlanPlannerNotice.PricesUnavailable, hasPriceNow: false, hasPriceBars: true));
        Assert.AreEqual(
            ChargingPlannerStatus.NoPrices,
            App.PlannerStatusOf(PlanPlannerNotice.PricesUnavailable, hasPriceNow: false, hasPriceBars: false));
    }

    [TestMethod]
    public void WithoutANoticeTheCardInfersOnlyFromWhatIsShown()
    {
        Assert.AreEqual(
            ChargingPlannerStatus.None,
            App.PlannerStatusOf(PlanPlannerNotice.None, hasPriceNow: true, hasPriceBars: true));
        Assert.AreEqual(
            ChargingPlannerStatus.CurrentPriceUnavailable,
            App.PlannerStatusOf(PlanPlannerNotice.None, hasPriceNow: false, hasPriceBars: true));
        Assert.AreEqual(
            ChargingPlannerStatus.NoPrices,
            App.PlannerStatusOf(PlanPlannerNotice.None, hasPriceNow: false, hasPriceBars: false));
    }

    [TestMethod]
    public void EveryNonNoneStatusRaisesHasStatusAndItsOwnFlag()
    {
        var cases = new[]
        {
            (PlanPlannerNotice.PlannerNotConfigured, ChargingPlannerStatus.PlannerNotConfigured,
                new Func<ChargingPlannerViewModel, bool>(model => model.IsPlannerNotConfigured)),
            (PlanPlannerNotice.SpotNotConfigured, ChargingPlannerStatus.SpotNotConfigured,
                new Func<ChargingPlannerViewModel, bool>(model => model.IsSpotNotConfigured)),
            (PlanPlannerNotice.DemandCapNoData, ChargingPlannerStatus.DemandCapNoData,
                new Func<ChargingPlannerViewModel, bool>(model => model.IsDemandCapNoData)),
            (PlanPlannerNotice.ChargeLongerThanOutlook, ChargingPlannerStatus.LongerThanOutlook,
                new Func<ChargingPlannerViewModel, bool>(model => model.IsLongerThanOutlook)),
            (PlanPlannerNotice.PricesArriveLater, ChargingPlannerStatus.TomorrowNotPublished,
                new Func<ChargingPlannerViewModel, bool>(model => model.IsTomorrowNotPublished)),
            (PlanPlannerNotice.PricesUnavailable, ChargingPlannerStatus.NoPrices,
                new Func<ChargingPlannerViewModel, bool>(model => model.IsNoPrices)),
            (PlanPlannerNotice.AlreadyAtTarget, ChargingPlannerStatus.AlreadyAtTarget,
                new Func<ChargingPlannerViewModel, bool>(model => model.IsAlreadyAtTarget)),
            (PlanPlannerNotice.ChargingDetailsOff, ChargingPlannerStatus.ChargingDetailsOff,
                new Func<ChargingPlannerViewModel, bool>(model => model.IsChargingDetailsOff))
        };
        foreach (var (notice, expected, flag) in cases)
        {
            var model = new ChargingPlannerViewModel
            {
                Status = App.PlannerStatusOf(notice, hasPriceNow: false, hasPriceBars: false),
                IsEmpty = true
            };
            Assert.AreEqual(expected, model.Status, notice.ToString());
            Assert.IsTrue(model.HasStatus, notice.ToString());
            Assert.IsTrue(flag(model), notice.ToString());
            // An explicit status replaces the empty line rather than stacking under it.
            Assert.IsFalse(model.ShowEmpty, notice.ToString());
        }
    }

    [TestMethod]
    public void TheNoneStatusLeavesTheCardWithoutAMessage()
    {
        var model = new ChargingPlannerViewModel
        {
            Status = App.PlannerStatusOf(PlanPlannerNotice.None, hasPriceNow: true, hasPriceBars: false),
            IsEmpty = true
        };

        Assert.AreEqual(ChargingPlannerStatus.None, model.Status);
        Assert.IsFalse(model.HasStatus);
        Assert.IsFalse(model.IsPlannerNotConfigured);
        Assert.IsFalse(model.IsSpotNotConfigured);
        Assert.IsFalse(model.IsDemandCapNoData);
        Assert.IsFalse(model.IsAlreadyAtTarget);
        Assert.IsFalse(model.IsChargingDetailsOff);
        Assert.IsTrue(model.ShowEmpty);
    }

    [TestMethod]
    public void ProducerBatteryAtTargetExplainsTheMissingWindow()
    {
        // P0-3a: battery at target, energy needed is zero, no window, price present. This
        // used to be Notice=None with unexplained dash figures on the card.
        var notice = App.PlannerNoticeOf(
            hasPrice: true, spotNotConfigured: false,
            alreadyAtTarget: App.IsAlreadyAtTarget(80, 80), demandCapConfigured: false,
            neededKwh: 0, windowFound: false, automaticSeries: true, tomorrowPublished: true);

        Assert.AreEqual(PlanPlannerNotice.AlreadyAtTarget, notice);
        Assert.AreEqual(
            ChargingPlannerStatus.AlreadyAtTarget,
            App.PlannerStatusOf(notice, hasPriceNow: true, hasPriceBars: true));
    }

    [TestMethod]
    public void ProducerChargingDetailsOffIsItsOwnNoticeNotMissingPrices()
    {
        // P0-3b: ApplyPlannerPrices returns early when Charging details is off. The real
        // reason is threaded through as its own notice instead of inferring NoPrices.
        Assert.AreEqual(
            ChargingPlannerStatus.ChargingDetailsOff,
            App.PlannerStatusOf(
                PlanPlannerNotice.ChargingDetailsOff, hasPriceNow: false, hasPriceBars: false));
    }

    [TestMethod]
    public void ProducerUnpublishedTomorrowExplainsTheMissingWindow()
    {
        // Prices exist for today, tomorrow's automatic file has not landed, and the charge
        // fits nowhere in what is published: tomorrow, not "too long", is the reason.
        var notice = App.PlannerNoticeOf(
            hasPrice: true, spotNotConfigured: false, alreadyAtTarget: false,
            demandCapConfigured: false, neededKwh: 20, windowFound: false,
            automaticSeries: true, tomorrowPublished: false);

        Assert.AreEqual(PlanPlannerNotice.PricesArriveLater, notice);
        Assert.AreEqual(
            ChargingPlannerStatus.TomorrowNotPublished,
            App.PlannerStatusOf(notice, hasPriceNow: true, hasPriceBars: true));
    }

    [TestMethod]
    public void ProducerCompleteOutlookThatCannotFitTheChargeIsTooLong()
    {
        var notice = App.PlannerNoticeOf(
            hasPrice: true, spotNotConfigured: false, alreadyAtTarget: false,
            demandCapConfigured: false, neededKwh: 20, windowFound: false,
            automaticSeries: true, tomorrowPublished: true);

        Assert.AreEqual(PlanPlannerNotice.ChargeLongerThanOutlook, notice);
        Assert.AreEqual(
            ChargingPlannerStatus.LongerThanOutlook,
            App.PlannerStatusOf(notice, hasPriceNow: true, hasPriceBars: true));

        // A fixed tariff series always covers tomorrow, so it can never blame publication.
        Assert.AreEqual(
            PlanPlannerNotice.ChargeLongerThanOutlook,
            App.PlannerNoticeOf(
                hasPrice: true, spotNotConfigured: false, alreadyAtTarget: false,
                demandCapConfigured: false, neededKwh: 20, windowFound: false,
                automaticSeries: false, tomorrowPublished: false));
    }

    [TestMethod]
    public void ProducerPrecedenceKeepsMissingPricesAndAtTargetAheadOfTheCap()
    {
        // R2-B P3-2a order: at-target, then HA ownership, then missing prices, then cap.
        // At-target therefore outranks a missing series as well as the cap.
        Assert.AreEqual(
            PlanPlannerNotice.AlreadyAtTarget,
            App.PlannerNoticeOf(
                hasPrice: false, spotNotConfigured: true, alreadyAtTarget: true,
                demandCapConfigured: true, neededKwh: 0, windowFound: false,
                automaticSeries: true, tomorrowPublished: false));
        Assert.AreEqual(
            PlanPlannerNotice.AlreadyAtTarget,
            App.PlannerNoticeOf(
                hasPrice: false, spotNotConfigured: false, alreadyAtTarget: true,
                demandCapConfigured: true, neededKwh: 0, windowFound: false,
                automaticSeries: true, tomorrowPublished: false));
        // Without the at-target fact, missing prices still outrank the cap.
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
        // Nothing to charge explains the missing window better than the household cap.
        Assert.AreEqual(
            PlanPlannerNotice.AlreadyAtTarget,
            App.PlannerNoticeOf(
                hasPrice: true, spotNotConfigured: false, alreadyAtTarget: true,
                demandCapConfigured: true, neededKwh: 0, windowFound: false,
                automaticSeries: true, tomorrowPublished: false));
        Assert.AreEqual(
            PlanPlannerNotice.None,
            App.PlannerNoticeOf(
                hasPrice: true, spotNotConfigured: false, alreadyAtTarget: false,
                demandCapConfigured: false, neededKwh: 20, windowFound: true,
                automaticSeries: true, tomorrowPublished: false));
    }

    [TestMethod]
    public void IsAlreadyAtTargetMatchesTheNeededEnergyTruncation()
    {
        Assert.IsTrue(App.IsAlreadyAtTarget(80, 80));
        Assert.IsTrue(App.IsAlreadyAtTarget(90, 80));
        Assert.IsTrue(App.IsAlreadyAtTarget(80.9, 80));
        Assert.IsFalse(App.IsAlreadyAtTarget(79.9, 80));
        Assert.IsFalse(App.IsAlreadyAtTarget(null, 80));
        Assert.IsFalse(App.IsAlreadyAtTarget(90, null));
        Assert.IsFalse(App.IsAlreadyAtTarget(double.NaN, 80));
    }

    [TestMethod]
    public void PlannerChargeDurationIsTheNeededEnergyAtThePlanningPower()
    {
        Assert.AreEqual(TimeSpan.FromHours(18), App.PlannerChargeDuration(36, 2));
        Assert.AreEqual(TimeSpan.FromMinutes(20), App.PlannerChargeDuration(1, 3));
        Assert.AreEqual(TimeSpan.Zero, App.PlannerChargeDuration(0, 7.4));
        Assert.AreEqual(TimeSpan.Zero, App.PlannerChargeDuration(10, 0));
    }

    [TestMethod]
    public void PricesLoadOnlyWhileARefreshIsInFlightWithNothingShownYet()
    {
        Assert.IsTrue(App.PlannerPricesLoading(
            priceRefreshInFlight: true, hasPriceNow: false, hasPriceBars: false));
        Assert.IsFalse(App.PlannerPricesLoading(
            priceRefreshInFlight: true, hasPriceNow: true, hasPriceBars: false));
        Assert.IsFalse(App.PlannerPricesLoading(
            priceRefreshInFlight: true, hasPriceNow: false, hasPriceBars: true));
        Assert.IsFalse(App.PlannerPricesLoading(
            priceRefreshInFlight: false, hasPriceNow: false, hasPriceBars: false));
    }

    [TestMethod]
    public void TomorrowStatusUsesTheFormattedPublicationTimeOrNoTimeAtAll()
    {
        // R2-B P3-2b: the card must name the publication time the producer formatted
        // for this zone, never a hardcoded clock time; with none, it invents no time.
        var model = new ChargingPlannerViewModel
        {
            Status = ChargingPlannerStatus.TomorrowNotPublished,
            TomorrowPublicationTimeText = "15:00"
        };

        Assert.AreEqual("15:00", model.TomorrowPublicationTimeText);
        Assert.IsTrue(model.IsTomorrowNotPublished);
        StringAssert.Contains(
            ChargingPlannerViewModel.TomorrowStatusText(model.TomorrowPublicationTimeText), "15:00");
        StringAssert.Contains(ChargingPlannerViewModel.TomorrowStatusText("09:30"), "09:30");
        Assert.AreEqual(
            "Tomorrow's prices are not published yet",
            ChargingPlannerViewModel.TomorrowStatusText(null));
        Assert.AreEqual(
            "Tomorrow's prices are not published yet",
            ChargingPlannerViewModel.TomorrowStatusText(string.Empty));
        Assert.AreEqual(
            "Tomorrow's prices are not published yet",
            ChargingPlannerViewModel.TomorrowStatusText("  "));

        // The stale hardcoded time must be gone from the card source entirely.
        Assert.IsFalse(
            AppSourceText("Views/ChargingPlannerCard.xaml.cs").Contains("14:15", StringComparison.Ordinal),
            "The card still hardcodes a publication time.");
    }

    private static string AppSourceText(string relativePath) =>
        System.IO.File.ReadAllText(System.IO.Path.Combine(
            RepositoryRootText(), "Windows", "src", "Hisingen.App",
            relativePath.Replace('/', System.IO.Path.DirectorySeparatorChar)));

    private static string RepositoryRootText()
    {
        var roots = new System.Collections.Generic.List<string?>
        {
            Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"),
            AppContext.BaseDirectory
        };
        foreach (var start in roots)
        {
            var directory = start is null ? null : new System.IO.DirectoryInfo(start);
            while (directory is not null)
            {
                if (System.IO.Directory.Exists(System.IO.Path.Combine(
                        directory.FullName, "Windows", "src", "Hisingen.App")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root not found from the test assembly.");
    }

    [TestMethod]
    public void ProvenancePrefersTheCurrentPriceAndCarriesTheTibberFallback()
    {
        var figures = new PlanFigures(
            PriceNow: new PlanReading(
                1.5, "Swedish spot (SE3)", UsedFallback: true,
                FallbackReason: "Tibber did not answer with a usable SEK series, so Swedish spot prices are used."),
            PlannedAveragePrice: new PlanReading(1.2, "Swedish spot (SE3)", UsedFallback: true));

        var provenance = App.PlannerProvenanceOf(figures);

        Assert.IsNotNull(provenance);
        Assert.AreEqual("Swedish spot (SE3)", provenance.Value.Source);
        Assert.IsTrue(provenance.Value.UsedFallback);
        StringAssert.Contains(provenance.Value.FallbackReason, "Tibber did not answer");
    }

    [TestMethod]
    public void ProvenanceFallsBackToTheWindowReadingWhenThereIsNoCurrentPrice()
    {
        var figures = new PlanFigures(
            CheapestWindowStart: new PlanTimeReading(
                DateTimeOffset.UnixEpoch, "Swedish spot (SE1)", UsedFallback: true,
                FallbackReason: "Tibber did not answer"));

        var provenance = App.PlannerProvenanceOf(figures);

        Assert.IsNotNull(provenance);
        Assert.AreEqual("Swedish spot (SE1)", provenance.Value.Source);
        Assert.IsTrue(provenance.Value.UsedFallback);
        Assert.IsNull(App.PlannerProvenanceOf(null));
        Assert.IsNull(App.PlannerProvenanceOf(new PlanFigures()));
    }
}
