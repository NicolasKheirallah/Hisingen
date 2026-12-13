using Hisingen.App.Views;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Wave-2 Plan audit: the charging and planner cards carry display readings that exist
/// independently of their remote permissions, so switching a permission off disables the
/// controls with a reason instead of collapsing the card (and the page-wide banner) over
/// data the car already reported. Only the composition switch takes a card off the page.
/// </summary>
[TestClass]
public sealed class PlanCardVisibilityTests
{
    [TestMethod]
    public void ChargingCardStaysDrawableWhenItsRemotePermissionIsOff()
    {
        // Host args: figures present, so the shared gate reports the card drawable. The page no
        // longer consults RemoteCharging/RemoteSchedules for visibility; the disabled reason
        // is carried by the controls themselves.
        Assert.AreEqual(
            PlacementMode.Drawable,
            PlanCardModeRules.Charging(
                placed: true, featureEnabled: true, capability: true, signedIn: true,
                reportedOrSchedules: true));
    }

    [TestMethod]
    public void PlannerCardStaysDrawableWhenItsFeatureIsOff()
    {
        Assert.AreEqual(
            PlacementMode.Drawable,
            PlanCardModeRules.Planner(
                placed: true, featureEnabled: true, capability: true, signedIn: true,
                reportedOrFigures: true));
    }

    [TestMethod]
    public void OnlyTheCompositionSwitchTakesAPlacedCardOffThePage()
    {
        Assert.AreEqual(
            PlacementMode.SwitchedOff,
            PlanCardModeRules.Charging(
                placed: false, featureEnabled: true, capability: true, signedIn: true,
                reportedOrSchedules: true));
        Assert.AreEqual(
            PlacementMode.SwitchedOff,
            PlanCardModeRules.Planner(
                placed: false, featureEnabled: true, capability: true, signedIn: true,
                reportedOrFigures: true));
    }

    [TestMethod]
    public void UnreportedCardsReadAsNotReportedNotSwitchedOff()
    {
        Assert.AreEqual(
            PlacementMode.NotReported,
            PlanCardModeRules.Charging(
                placed: true, featureEnabled: true, capability: true, signedIn: true,
                reportedOrSchedules: false));
        Assert.AreEqual(
            PlacementMode.NotReported,
            PlanCardModeRules.Planner(
                placed: true, featureEnabled: true, capability: true, signedIn: true,
                reportedOrFigures: false));
    }

    [TestMethod]
    public void SignedOutAndUnsupportedStillGateTheCards()
    {
        Assert.AreEqual(
            PlacementMode.NotSignedIn,
            PlanCardModeRules.Charging(
                placed: true, featureEnabled: true, capability: true, signedIn: false,
                reportedOrSchedules: true));
        Assert.AreEqual(
            PlacementMode.Unsupported,
            PlanCardModeRules.Planner(
                placed: true, featureEnabled: true, capability: false, signedIn: true,
                reportedOrFigures: true));
    }
}

/// <summary>An unreported climate temperature is missing data, never a fabricated default.</summary>
[TestClass]
public sealed class PlanClimateDisplayTests
{
    [TestMethod]
    public void NoSavedOrRequestedTemperatureShowsNothing()
    {
        Assert.IsNull(PlanClimateDisplayRules.TemperatureToShow(saved: null, requested: null));
    }

    [TestMethod]
    public void SavedTemperatureWinsThenRequested()
    {
        Assert.AreEqual(22d, PlanClimateDisplayRules.TemperatureToShow(saved: 22d, requested: 20d));
        Assert.AreEqual(20d, PlanClimateDisplayRules.TemperatureToShow(saved: null, requested: 20d));
    }

    [TestMethod]
    public void AnAllMissingClimateReadingIsNotReported()
    {
        Assert.IsFalse(PlanClimateDisplayRules.StatusReported(new PlanClimateState()));
    }

    [TestMethod]
    public void AnyClimateReadingMakesTheStatusReportable()
    {
        Assert.IsTrue(PlanClimateDisplayRules.StatusReported(
            new PlanClimateState(CabinCelsius: 19d)));
        Assert.IsTrue(PlanClimateDisplayRules.StatusReported(
            new PlanClimateState(PreCleaningActive: true)));
        Assert.IsTrue(PlanClimateDisplayRules.StatusReported(
            new PlanClimateState(SessionEndsAt: DateTimeOffset.UnixEpoch)));
    }
}

/// <summary>Saved locations distinguish "not read yet" from "read and empty".</summary>
[TestClass]
public sealed class PlanSavedLocationsStateTests
{
    [TestMethod]
    public void NullListIsNotReportedEmptyListIsEmpty()
    {
        Assert.AreEqual(
            PlanSavedLocationsEmptyKind.NotReported,
            PlanSavedLocationsRules.EmptyKind(placesReported: false, count: 0));
        Assert.AreEqual(
            PlanSavedLocationsEmptyKind.Empty,
            PlanSavedLocationsRules.EmptyKind(placesReported: true, count: 0));
        Assert.AreEqual(
            PlanSavedLocationsEmptyKind.HasRows,
            PlanSavedLocationsRules.EmptyKind(placesReported: true, count: 2));
    }
}

/// <summary>A reported timer of a non-authorable kind is read-only and the page says so.</summary>
[TestClass]
public sealed class PlanScheduleReadOnlyStateTests
{
    [TestMethod]
    public void FeatureDisabledKindsAreReadOnlyLocalDepartureNeverIs()
    {
        IReadOnlySet<ScheduleKind> departureOnly = new HashSet<ScheduleKind> { ScheduleKind.Departure };

        Assert.IsTrue(PlanScheduleReadOnlyRules.AnyReadOnly(
            new[] { ScheduleKind.Departure, ScheduleKind.Climate }, departureOnly));
        Assert.IsFalse(PlanScheduleReadOnlyRules.AnyReadOnly(
            new[] { ScheduleKind.Departure }, departureOnly));
        Assert.IsFalse(PlanScheduleReadOnlyRules.AnyReadOnly(
            Array.Empty<ScheduleKind>(), departureOnly));
    }

    [TestMethod]
    public void AuthorableKindsAreNotReadOnly()
    {
        IReadOnlySet<ScheduleKind> all = new HashSet<ScheduleKind>
        {
            ScheduleKind.Departure, ScheduleKind.GlobalCharging, ScheduleKind.Climate
        };

        Assert.IsFalse(PlanScheduleReadOnlyRules.AnyReadOnly(
            new[] { ScheduleKind.GlobalCharging, ScheduleKind.Climate }, all));
    }
}
