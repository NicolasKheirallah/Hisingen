using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Checks the pure state machine behind the four native surfaces: tab selection, history,
/// confirmed deep links, and the rule that an absent reading is never drawn as a value.
/// </summary>
[TestClass]
public sealed class ViewNavigationTests
{
    [TestMethod]
    public void InitialStateOpensNowWithNoHistory()
    {
        var state = ViewNavigation.Initial;

        Assert.AreEqual(ViewSurface.Now, state.SelectedTab);
        Assert.IsNull(state.AnchorId);
        Assert.IsFalse(state.CanGoBack);
        Assert.IsFalse(state.CanGoForward);
        Assert.IsNull(state.PendingDeepLink);
        Assert.AreEqual(0, state.BackStack.Count);
        Assert.AreEqual(0, state.ForwardStack.Count);
    }

    [TestMethod]
    public void TabSelectionUsesTheFourPagesAndTheirAccessibleNames()
    {
        var state = ViewNavigation.Initial
            .SelectTab(ViewSurface.Plan)
            .SelectTab(ViewSurface.Log)
            .SelectTab(ViewSurface.Car);

        Assert.AreEqual(ViewSurface.Car, state.SelectedTab);
        Assert.AreEqual(3, state.BackStack.Count);
        CollectionAssert.AreEqual(
            new[] { ViewSurface.Now, ViewSurface.Plan, ViewSurface.Log },
            state.BackStack.Select(entry => entry.Surface).ToArray());

        foreach (var surface in Enum.GetValues<ViewSurface>())
        {
            Assert.AreEqual(
                BuiltInTabs.Title(ViewSurfaces.Tab(surface)),
                ViewSurfaces.AccessibleName(surface));
            Assert.IsTrue(ViewSurfaces.TryParse(ViewSurfaces.Token(surface), out var parsed));
            Assert.AreEqual(surface, parsed);
        }

        Assert.IsFalse(ViewSurfaces.TryParse("settings", out _));
        Assert.AreEqual(ViewSurface.Now, ViewSurfaces.FromTab(BuiltInTab.Vehicle));
        Assert.AreEqual(ViewSurface.Plan, ViewSurfaces.FromTab(BuiltInTab.Controls));
        Assert.AreEqual(ViewSurface.Log, ViewSurfaces.FromTab(BuiltInTab.History));
        Assert.AreEqual(ViewSurface.Car, ViewSurfaces.FromTab(BuiltInTab.Info));
    }

    [TestMethod]
    public void ReselectingTheCurrentTabDoesNotAddAHistoryEntry()
    {
        var state = ViewNavigation.Initial.SelectTab(BuiltInTab.Vehicle);

        Assert.AreSame(ViewNavigation.Initial, state);
        Assert.AreEqual(0, state.BackStack.Count);

        var anchored = state.SelectTab(ViewSurface.Now, "vehicle-hero");
        Assert.AreEqual("vehicle-hero", anchored.AnchorId);
        Assert.AreEqual(1, anchored.BackStack.Count);
        Assert.AreSame(anchored, anchored.SelectTab(ViewSurface.Now, "vehicle-hero"));
    }

    [TestMethod]
    public void BackAndForwardWalkTheSelectionHistory()
    {
        var state = ViewNavigation.Initial.SelectTab(ViewSurface.Plan).SelectTab(ViewSurface.Log);

        var back = state.GoBack();
        Assert.AreEqual(ViewSurface.Plan, back.SelectedTab);
        Assert.AreEqual(1, back.BackStack.Count);
        Assert.AreEqual(1, back.ForwardStack.Count);
        Assert.AreEqual(ViewSurface.Log, back.ForwardStack[0].Surface);

        var forward = back.GoForward();
        Assert.AreEqual(ViewSurface.Log, forward.SelectedTab);
        Assert.AreEqual(2, forward.BackStack.Count);
        Assert.AreEqual(0, forward.ForwardStack.Count);
    }

    [TestMethod]
    public void ANewSelectionClearsTheForwardHistory()
    {
        var back = ViewNavigation.Initial.SelectTab(ViewSurface.Plan).SelectTab(ViewSurface.Log).GoBack();
        Assert.IsTrue(back.CanGoForward);

        var fresh = back.SelectTab(ViewSurface.Car);
        Assert.AreEqual(ViewSurface.Car, fresh.SelectedTab);
        Assert.IsFalse(fresh.CanGoForward);
        Assert.AreEqual(0, fresh.ForwardStack.Count);
    }

    [TestMethod]
    public void BackAndForwardAreNoOpsAtTheEndsOfTheHistory()
    {
        Assert.AreSame(ViewNavigation.Initial, ViewNavigation.Initial.GoBack());
        Assert.AreSame(ViewNavigation.Initial, ViewNavigation.Initial.GoForward());

        var last = ViewNavigation.Initial.SelectTab(ViewSurface.Car);
        Assert.AreSame(last, last.GoForward());
    }

    [TestMethod]
    public void TheHistoryIsBounded()
    {
        var state = ViewNavigation.Initial;
        for (var index = 0; index < 40; index++)
        {
            state = state.SelectTab(index % 2 == 0 ? ViewSurface.Plan : ViewSurface.Log);
        }

        Assert.AreEqual(ViewNavigation.HistoryLimit, state.BackStack.Count);
        for (var index = 0; index < ViewNavigation.HistoryLimit; index++)
        {
            state = state.GoBack();
        }

        Assert.IsFalse(state.CanGoBack);
        Assert.AreEqual(ViewNavigation.HistoryLimit, state.ForwardStack.Count);
    }

    [TestMethod]
    public void AnUnconfirmedDeepLinkDoesNotMoveTheReader()
    {
        var result = ViewNavigation.Initial.OpenDeepLink("hisingen://log/trips");

        Assert.AreEqual(DeepLinkStatus.NeedsConfirmation, result.Status);
        Assert.AreEqual(ViewSurface.Now, result.State.SelectedTab);
        Assert.AreEqual(0, result.State.BackStack.Count);
        var pending = result.State.PendingDeepLink;
        Assert.IsTrue(pending.HasValue);
        Assert.AreEqual("hisingen://log/trips", pending!.Value.Link);
        Assert.AreEqual(ViewSurface.Log, pending.Value.Surface);
        Assert.AreEqual("trips", pending.Value.AnchorId);
    }

    [TestMethod]
    public void ConfirmingADeepLinkNavigatesOnceAndClearsTheRequest()
    {
        var requested = ViewNavigation.Initial.OpenDeepLink("hisingen://car/powertrain").State;
        var confirmed = requested.ConfirmPending();

        Assert.AreEqual(ViewSurface.Car, confirmed.SelectedTab);
        Assert.AreEqual("powertrain", confirmed.AnchorId);
        Assert.IsNull(confirmed.PendingDeepLink);
        Assert.AreEqual(1, confirmed.BackStack.Count);
        Assert.AreSame(confirmed, confirmed.ConfirmPending());
        Assert.AreEqual(ViewSurface.Now, confirmed.GoBack().SelectedTab);
    }

    [TestMethod]
    public void ExplicitNavigationCancelsAnUnconfirmedDeepLink()
    {
        var requested = ViewNavigation.Initial.OpenDeepLink("hisingen://plan").State;

        var replaced = requested.SelectTab(ViewSurface.Car);
        Assert.IsNull(replaced.PendingDeepLink);
        Assert.AreEqual(ViewSurface.Car, replaced.ConfirmPending().SelectedTab);

        var again = ViewNavigation.Initial.OpenDeepLink("hisingen://plan").State;
        Assert.IsNull(again.GoBack().PendingDeepLink);
        Assert.IsNull(again.CancelPending().PendingDeepLink);
    }

    [TestMethod]
    public void ANewerLinkReplacesThePendingConfirmation()
    {
        var first = ViewNavigation.Initial.OpenDeepLink("hisingen://plan").State;
        var second = first.OpenDeepLink("hisingen://car").State;

        Assert.AreEqual(ViewSurface.Car, second.PendingDeepLink!.Value.Surface);
        var confirmed = second.ConfirmPending();
        Assert.AreEqual(ViewSurface.Car, confirmed.SelectedTab);
        Assert.IsNull(confirmed.PendingDeepLink);
        Assert.AreEqual(ViewSurface.Now, confirmed.BackStack[0].Surface);
    }

    [TestMethod]
    public void AConfirmedDeepLinkNavigatesImmediately()
    {
        var result = ViewNavigation.Initial.OpenDeepLink("hisingen://car/powertrain", confirmed: true);

        Assert.AreEqual(DeepLinkStatus.Navigated, result.Status);
        Assert.AreEqual(ViewSurface.Car, result.State.SelectedTab);
        Assert.AreEqual("powertrain", result.State.AnchorId);
        Assert.IsNull(result.State.PendingDeepLink);
    }

    [TestMethod]
    public void UnknownOrSmuggledDeepLinksAreIgnored()
    {
        string?[] links =
        [
            null,
            string.Empty,
            "hisingen://settings",
            "hisingen://now/a/b",
            "hisingen://now?tab=car",
            "hisingen://now/bad%20anchor",
            "hisingen://now/",
            "hisingen://"
        ];

        foreach (var link in links)
        {
            var result = ViewNavigation.Initial.OpenDeepLink(link, confirmed: true);
            Assert.AreEqual(DeepLinkStatus.Ignored, result.Status, link ?? "<null>");
            Assert.AreSame(ViewNavigation.Initial, result.State);
            Assert.IsNull(result.State.PendingDeepLink);
        }
    }

    [TestMethod]
    public void BareSurfaceTokensAreAcceptedAsInAppLinks()
    {
        var result = ViewNavigation.Initial.OpenDeepLink("now:vehicle-hero", confirmed: true);
        Assert.AreEqual(DeepLinkStatus.Ignored, result.Status);

        var direct = ViewNavigation.Initial.OpenDeepLink("plan", confirmed: true);
        Assert.AreEqual(DeepLinkStatus.Navigated, direct.Status);
        Assert.AreEqual(ViewSurface.Plan, direct.State.SelectedTab);
        Assert.IsNull(direct.State.AnchorId);
    }

    [TestMethod]
    public void MissingNowReadingIsNeverDrawnAsZero()
    {
        var empty = SurfaceReadouts.FromNowCard(NowCardAvailability.NotReported, "0");
        Assert.AreEqual(SurfaceDataState.Unavailable, empty.State);
        Assert.IsFalse(empty.HasValue);
        Assert.IsNull(empty.Value);
        Assert.AreEqual("Unavailable", empty.DisplayText);
        Assert.AreEqual("not-reported", empty.Reason);

        var present = SurfaceReadouts.FromNowCard(NowCardAvailability.Drawable, "42%");
        Assert.AreEqual(SurfaceDataState.Ready, present.State);
        Assert.AreEqual("42%", present.Value);
        Assert.AreEqual("42%", present.DisplayText);

        var blank = SurfaceReadouts.FromNowCard(NowCardAvailability.Drawable, "  ");
        Assert.AreEqual(SurfaceDataState.Unavailable, blank.State);
        Assert.AreEqual("not-reported", blank.Reason);
    }

    [TestMethod]
    public void NowPlacementAvailabilityGatesTheRenderedValue()
    {
        var noVehicle = new NowPlacementContext(
            null, new NowCardTelemetry(), false);
        var features = new HashSet<NowFeatureFlag> { NowFeatureFlag.VehicleImage };

        var gated = SurfaceReadouts.FromNowCard(NowCardKind.Hero, noVehicle, features, "0");
        Assert.AreEqual(SurfaceDataState.Unavailable, gated.State);
        Assert.AreEqual("not-reported", gated.Reason);

        var switchedOff = SurfaceReadouts.FromNowCard(
            NowCardKind.Hero, noVehicle, new HashSet<NowFeatureFlag>(), "42%");
        Assert.AreEqual(SurfaceDataState.Unavailable, switchedOff.State);
        Assert.AreEqual("switched-off", switchedOff.Reason);

        var signedOut = SurfaceReadouts.FromNowCard(NowCardAvailability.NotSignedIn, "42%");
        Assert.AreEqual("not-signed-in", signedOut.Reason);

        var unsupported = SurfaceReadouts.FromNowCard(NowCardAvailability.NotSupported, "42%");
        Assert.AreEqual("not-supported", unsupported.Reason);
    }

    [TestMethod]
    public void OnlyReportedOrLabelledCachedSpecificationsCarryAValue()
    {
        var missing = SpecificationAvailability.EvaluateVerdict(
            SpecificationCategory.Identity, true, false, false, true);
        var readout = SurfaceReadouts.FromSpecification(missing, "0");
        Assert.AreEqual(SurfaceDataState.Unavailable, readout.State);
        Assert.AreEqual("not-reported", readout.Reason);
        Assert.IsFalse(readout.HasValue);

        var cached = SpecificationAvailability.EvaluateVerdict(
            SpecificationCategory.Identity, true, true, true, true);
        var offline = SurfaceReadouts.FromSpecification(cached, "2024");
        Assert.AreEqual(SurfaceDataState.Ready, offline.State);
        Assert.AreEqual("cached", offline.Reason);
        Assert.AreEqual("2024", offline.Value);

        var switchedOff = new SpecificationAvailabilityVerdict(
            SpecificationCategory.Identity, SpecificationAvailabilityCode.SwitchedOff);
        Assert.AreEqual("switched-off",
            SurfaceReadouts.FromSpecification(switchedOff, "2024").Reason);
    }

    [TestMethod]
    public void EmptyHistoryDiffersFromAnUnavailableReading()
    {
        var empty = SurfaceReadouts.FromHistory(0, "0");
        Assert.AreEqual(SurfaceDataState.Empty, empty.State);
        Assert.IsNull(empty.Value);
        Assert.AreEqual("No content", empty.DisplayText);
        Assert.AreEqual("empty", empty.Reason);

        var present = SurfaceReadouts.FromHistory(2, "18 kWh");
        Assert.AreEqual(SurfaceDataState.Ready, present.State);
        Assert.AreEqual("18 kWh", present.Value);

        var unreadable = SurfaceReadouts.FromHistory(2, string.Empty);
        Assert.AreEqual(SurfaceDataState.Unavailable, unreadable.State);
        Assert.AreEqual("not-reported", unreadable.Reason);
    }

    [TestMethod]
    public void LoadingNeverSuppliesAValue()
    {
        var loading = SurfaceReadouts.Loading();

        Assert.AreEqual(SurfaceDataState.Loading, loading.State);
        Assert.IsNull(loading.Value);
        Assert.IsFalse(loading.HasValue);
        Assert.AreEqual("Loading", loading.DisplayText);
        Assert.AreEqual("loading", loading.Reason);
    }

    [TestMethod]
    public void SettingsDestinationsFollowTheirSignInAndFeatureGates()
    {
        var account = SettingsCatalog.Find("account")!;
        var signedOut = SurfaceReadouts.FromSettings(account, false, new HashSet<string>());
        Assert.AreEqual(SurfaceDataState.Unavailable, signedOut.State);
        Assert.AreEqual("gated", signedOut.Reason);

        var signedIn = SurfaceReadouts.FromSettings(account, true, new HashSet<string>());
        Assert.AreEqual(SurfaceDataState.Ready, signedIn.State);
        Assert.AreEqual("Account", signedIn.Value);

        var planner = SettingsCatalog.Find("plannerSettings")!;
        var withoutFeature = SurfaceReadouts.FromSettings(planner, true, new HashSet<string>());
        Assert.AreEqual(SurfaceDataState.Unavailable, withoutFeature.State);

        var withFeature = SurfaceReadouts.FromSettings(
            planner, true, new HashSet<string> { "smart-charging-planner" });
        Assert.AreEqual(SurfaceDataState.Ready, withFeature.State);
        Assert.AreEqual("Charging Planner", withFeature.Value);
    }
}
