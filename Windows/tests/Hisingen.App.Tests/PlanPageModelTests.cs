using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>Pins the small row models the Plan authors bind without starting a WinUI window.</summary>
[TestClass]
public sealed class PlanPageModelTests
{
    [TestMethod]
    public void AScheduleRowNamesItsReportedState()
    {
        var row = new PlanScheduleRow
        {
            TimeText = "07:30",
            KindText = "Climate",
            DetailText = "Mon Tue",
            StateText = "Reported by the car"
        };

        StringAssert.Contains(row.SummaryText, "Climate");
        StringAssert.Contains(row.SummaryText, "Mon Tue");
        StringAssert.Contains(row.SummaryText, "Reported by the car");
        StringAssert.Contains(row.AutomationName, "07:30");
    }

    [TestMethod]
    public void PlanPageStateNamesLoadingEmptyAndNoControlsInsteadOfBlankCards()
    {
        Assert.AreEqual(
            new PlanSurfaceState(Loading: true, Empty: false, NoControls: false),
            PlanSurfaceStateRules.Evaluate(
                isLoading: true, composedCardOnly: false, nothingReported: false,
                placedControls: true, anyControl: true));

        Assert.AreEqual(
            new PlanSurfaceState(Loading: false, Empty: true, NoControls: false),
            PlanSurfaceStateRules.Evaluate(
                isLoading: false, composedCardOnly: false, nothingReported: true,
                placedControls: true, anyControl: false));

        Assert.AreEqual(
            new PlanSurfaceState(Loading: false, Empty: false, NoControls: true),
            PlanSurfaceStateRules.Evaluate(
                isLoading: false, composedCardOnly: false, nothingReported: false,
                placedControls: true, anyControl: false));

        Assert.AreEqual(
            new PlanSurfaceState(Loading: false, Empty: false, NoControls: false),
            PlanSurfaceStateRules.Evaluate(
                isLoading: false, composedCardOnly: false, nothingReported: false,
                placedControls: true, anyControl: true));

        // A single composed card never draws the page-level empty or no-controls notices.
        Assert.AreEqual(
            new PlanSurfaceState(Loading: false, Empty: false, NoControls: false),
            PlanSurfaceStateRules.Evaluate(
                isLoading: false, composedCardOnly: true, nothingReported: true,
                placedControls: true, anyControl: false));
    }

    [TestMethod]
    public void ChargerTimerDraftKeepsThePreviewedValuesAndRepeatDays()
    {
        var draft = new PlanChargerTimerDraft(22, 30, 6, 15, new[] { 1, 3, 5 }, true, 2);

        Assert.AreEqual(22, draft.StartHour);
        Assert.AreEqual(30, draft.StartMinute);
        Assert.AreEqual(6, draft.EndHour);
        Assert.AreEqual(15, draft.EndMinute);
        CollectionAssert.AreEqual(new[] { 1, 3, 5 }, draft.RepeatDays.ToArray());
        Assert.IsTrue(draft.Enabled);
        Assert.AreEqual(2, draft.ScheduleIndex);
    }

    [TestMethod]
    public void ASavedLocationKeepsOptionalCoordinatesWithTheExistingShape()
    {
        var place = new SavedChargeLocation("loc-1", "Home", 16, 40, true, 57.7, 11.9);

        Assert.AreEqual("loc-1", place.Id);
        Assert.AreEqual("Home", place.Name);
        Assert.AreEqual(16, place.AmpLimit);
        Assert.AreEqual(40, place.MinimumCharge);
        Assert.IsTrue(place.OptimisedCharging);
        Assert.AreEqual(57.7, place.Latitude);
        Assert.AreEqual(11.9, place.Longitude);

        var reported = new SavedChargeLocation("loc-2", null, null, null, false);
        Assert.IsNull(reported.Latitude);
        Assert.IsNull(reported.Longitude);
    }

    [TestMethod]
    public void RoutineChoicesMatchMacAndCarryExplicitValues()
    {
        var choices = PlanPage.MacRoutineStepChoices(engineRuntimeMinutes: 12);

        CollectionAssert.AreEqual(
            new[]
            {
                CommandCase.StartClimate, CommandCase.StopClimate,
                CommandCase.StartPreCleaning, CommandCase.StopPreCleaning,
                CommandCase.Lock, CommandCase.Unlock, CommandCase.OpenWindows,
                CommandCase.CloseWindows, CommandCase.OpenTailgate, CommandCase.CloseTailgate,
                CommandCase.StartEngine, CommandCase.StopEngine
            },
            choices.Select(choice => choice.Command).Take(12).ToArray());
        Assert.IsFalse(choices.Any(choice => choice.Command is CommandCase.SetAmpLimit
            or CommandCase.ScheduleOta or CommandCase.InstallOtaNow or CommandCase.CancelOta
            or CommandCase.FlashLights or CommandCase.HonkAndFlash or CommandCase.HonkHorn
            or CommandCase.SetGlobalChargeTimer or CommandCase.SetClimateTimer));
        Assert.AreEqual("12", choices.Single(choice => choice.Command == CommandCase.StartEngine)
            .Parameters["minutes"]);
        CollectionAssert.AreEqual(
            new[] { "50", "60", "70", "80", "90", "100" },
            choices.Where(choice => choice.Command == CommandCase.SetChargeTarget)
                .Select(choice => choice.Parameters["percent"]).ToArray());
    }

    [TestMethod]
    public void ChargeControlsCarryTheVehicleBoundsAndPerCommandSupport()
    {
        var bounds = VehicleChargeBounds.From(20, 6, 64, 80);
        var controls = new PlanChargeControls(bounds, CanSetTarget: true, CanSetCurrent: false, LastKnown: true);

        Assert.AreEqual(20, controls.Bounds.TargetRange.Lower);
        Assert.AreEqual(64, controls.Bounds.AmperageRange.Upper);
        Assert.AreEqual(80, controls.Bounds.DailyTarget);
        Assert.IsTrue(controls.CanSetTarget);
        Assert.IsFalse(controls.CanSetCurrent);
        Assert.IsTrue(controls.LastKnown);
    }

    [TestMethod]
    public void LastKnownControlsKeepTheCarBoundsAndPerFieldLocationWrites()
    {
        var bounds = VehicleChargeBounds.From(20, 6, 64, 80);
        var locations = new PlanLocationWrites(
            Create: true, Rename: true, Amperage: false, MinimumSoc: true,
            Optimisation: true, Delete: true, AmperageManagedByVehicle: true);
        var controls = new PlanChargeControls(
            bounds, CanSetTarget: false, CanSetCurrent: false, LastKnown: true)
        {
            Locations = locations
        };

        Assert.AreEqual(new IntegerRange(20, 100), controls.Bounds.TargetRange);
        Assert.AreEqual(new IntegerRange(6, 64), controls.Bounds.AmperageRange);
        Assert.IsTrue(controls.LastKnown);
        Assert.IsTrue(controls.Locations.Create);
        Assert.IsFalse(controls.Locations.Amperage);
        Assert.IsTrue(controls.Locations.AmperageManagedByVehicle);
    }
}
