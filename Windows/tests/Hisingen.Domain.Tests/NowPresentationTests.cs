using System;
using System.Collections.Generic;
using System.Linq;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Deterministic vectors for Now placement, Now controls, plan timing and price windows.</summary>
[TestClass]
public sealed class NowPresentationTests
{
    private static readonly DateTimeOffset Now = At(2026, 1, 15, 12, 0);

    private static DateTimeOffset At(int year, int month, int day, int hour, int minute = 0) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    // Plan timing tests below pin the zone so their wall-clock starts are UTC; Home-zone cases live in TimeBugFixTests.
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    private static HashSet<NowFeatureFlag> Features(params NowFeatureFlag[] flags) =>
        new(flags);

    private static HashSet<NowFeatureFlag> EveryFeature() =>
        new(Enum.GetValues<NowFeatureFlag>());

    private static HashSet<NowCapability> Capabilities(params NowCapability[] values) =>
        new(values);

    private static NowVehicleContext Vehicle(
        VehiclePowertrain powertrain = VehiclePowertrain.BatteryElectric,
        bool supportsWeather = true,
        bool supportsOpenings = true,
        bool supportsTyres = true,
        bool supportsLocation = true,
        bool supportsHomeCharger = true) =>
        new(true, powertrain, supportsWeather, supportsOpenings, supportsTyres,
            supportsLocation, supportsHomeCharger);

    private static NowCardTelemetry Telemetry(
        bool identity = false,
        bool receipts = false,
        bool attention = false,
        bool exceptions = false,
        bool weather = false,
        bool charging = false,
        bool homeCharger = false,
        bool fuel = false,
        bool readiness = false,
        bool openings = false,
        bool tyres = false,
        bool location = false) =>
        new(identity, receipts, attention, exceptions, weather, charging, homeCharger,
            fuel, readiness, openings, tyres, location);

    private static NowCardTelemetry EveryReading() => Telemetry(
        identity: true, receipts: true, attention: true, exceptions: true, weather: true,
        charging: true, homeCharger: true, fuel: true, readiness: true, openings: true,
        tyres: true, location: true);

    private static NowCardAvailability Availability(
        NowCardKind kind,
        NowPlacementContext context,
        HashSet<NowFeatureFlag>? features = null) =>
        kind.PlacementAvailability(features ?? EveryFeature(), context);

    // Now quick controls

    [TestMethod]
    public void DefaultQuickControlsAreLocksClimateCharging()
    {
        CollectionAssert.AreEqual(
            new[] { NowQuickControl.Locks, NowQuickControl.Climate, NowQuickControl.Charging },
            NowQuickControls.Defaults.ToArray());
        CollectionAssert.AreEqual(
            new[]
            {
                NowQuickControl.Locks, NowQuickControl.Climate, NowQuickControl.Charging,
                NowQuickControl.ChargeLimit, NowQuickControl.CurrentLimit, NowQuickControl.AirCleaning,
                NowQuickControl.Windows, NowQuickControl.Locate, NowQuickControl.Tailgate
            },
            NowQuickControls.All.ToArray());
    }

    [TestMethod]
    public void StoredQuickControlsFallBackOnMissingRawAndDropUnknownNames()
    {
        CollectionAssert.AreEqual(
            NowQuickControls.Defaults.ToArray(), NowQuickControls.ParseStored(null).ToArray());
        Assert.AreEqual(0, NowQuickControls.ParseStored(string.Empty).Count);

        var parsed = NowQuickControls.ParseStored("tailgate,locks,unknown,climate,,chargeLimit");
        CollectionAssert.AreEqual(
            new[]
            {
                NowQuickControl.Tailgate, NowQuickControl.Locks,
                NowQuickControl.Climate, NowQuickControl.ChargeLimit
            },
            parsed.ToArray());
        Assert.AreEqual("tailgate,locks,climate,chargeLimit", NowQuickControls.Serialize(parsed));
    }

    [TestMethod]
    public void TrayControlsDefaultToSixCardsAndNormalizeOrder()
    {
        CollectionAssert.AreEqual(TrayQuickControls.Defaults.ToArray(),
            TrayQuickControls.ParseStored(null).ToArray());
        Assert.AreEqual(TrayQuickControls.Maximum, TrayQuickControls.Defaults.Count);

        var parsed = TrayQuickControls.ParseStored(
            "tailgate,locks,tailgate,climate,charging,chargeLimit,currentLimit,windows,locate");
        CollectionAssert.AreEqual(
            new[]
            {
                NowQuickControl.Tailgate, NowQuickControl.Locks, NowQuickControl.Climate,
                NowQuickControl.Charging, NowQuickControl.ChargeLimit, NowQuickControl.CurrentLimit
            },
            parsed.ToArray());
        Assert.AreEqual(TrayQuickControls.Maximum, parsed.Count);
        Assert.AreEqual("tailgate,locks,climate,charging,chargeLimit,currentLimit",
            TrayQuickControls.Serialize(parsed));
    }

    [TestMethod]
    public void AnExplicitlyEmptyTraySelectionStaysEmpty()
    {
        Assert.AreEqual(0, TrayQuickControls.ParseStored(string.Empty).Count);
        Assert.AreEqual(string.Empty, TrayQuickControls.Serialize([]));
    }

    [TestMethod]
    public void RemoteFeaturesOffStillShowTheCarStateControls()
    {
        var result = NowQuickControls.Applicable(
            NowQuickControls.All, Features(), hasElectricRange: true,
            Capabilities(), supportsTrunkControl: true);

        CollectionAssert.AreEqual(
            new[] { NowQuickControl.Locks, NowQuickControl.Climate, NowQuickControl.Charging },
            result.ToArray());
    }

    [TestMethod]
    public void ChargingStateNeedsElectricRangeWhenRemoteFeaturesAreOff()
    {
        var result = NowQuickControls.Applicable(
            NowQuickControls.All, Features(), hasElectricRange: false,
            Capabilities(), supportsTrunkControl: true);

        CollectionAssert.AreEqual(
            new[] { NowQuickControl.Locks, NowQuickControl.Climate }, result.ToArray());
    }

    [TestMethod]
    public void ACommandDrawsOnlyWhenItsOwnFeatureAndCapabilityArePresent()
    {
        var result = NowQuickControls.Applicable(
            NowQuickControls.All,
            Features(NowFeatureFlag.RemoteWindows),
            hasElectricRange: true,
            Capabilities(NowCapability.Windows),
            supportsTrunkControl: true);

        CollectionAssert.AreEqual(
            new[]
            {
                NowQuickControl.Locks, NowQuickControl.Climate,
                NowQuickControl.Charging, NowQuickControl.Windows
            },
            result.ToArray());
    }

    [TestMethod]
    public void CommandsTheCarDoesNotReportAreDropped()
    {
        var features = Features(
            NowFeatureFlag.RemoteClimate, NowFeatureFlag.RemotePreCleaning,
            NowFeatureFlag.RemoteCharging, NowFeatureFlag.RemoteLocks,
            NowFeatureFlag.RemoteWindows, NowFeatureFlag.RemoteHonkFlash);
        var result = NowQuickControls.Applicable(
            NowQuickControls.All, features, hasElectricRange: true,
            Capabilities(NowCapability.ChargeTarget, NowCapability.ChargingCurrentLimit),
            supportsTrunkControl: false);

        CollectionAssert.AreEqual(
            new[]
            {
                NowQuickControl.Locks, NowQuickControl.Climate, NowQuickControl.Charging,
                NowQuickControl.ChargeLimit, NowQuickControl.CurrentLimit
            },
            result.ToArray());
    }

    [TestMethod]
    public void LimitControlsNeedRemoteChargingElectricRangeAndMatchingCapability()
    {
        var withoutFeature = NowQuickControls.Applicable(
            [NowQuickControl.ChargeLimit, NowQuickControl.CurrentLimit],
            Features(NowFeatureFlag.RemoteLocks), hasElectricRange: true,
            Capabilities(NowCapability.ChargeTarget, NowCapability.ChargingCurrentLimit),
            supportsTrunkControl: false);
        var withoutRange = NowQuickControls.Applicable(
            [NowQuickControl.ChargeLimit, NowQuickControl.CurrentLimit],
            Features(NowFeatureFlag.RemoteCharging), hasElectricRange: false,
            Capabilities(NowCapability.ChargeTarget, NowCapability.ChargingCurrentLimit),
            supportsTrunkControl: false);
        var withoutCapability = NowQuickControls.Applicable(
            [NowQuickControl.ChargeLimit, NowQuickControl.CurrentLimit],
            Features(NowFeatureFlag.RemoteCharging), hasElectricRange: true,
            Capabilities(NowCapability.ChargingCurrentLimit), supportsTrunkControl: false);

        Assert.AreEqual(0, withoutFeature.Count);
        Assert.AreEqual(0, withoutRange.Count);
        CollectionAssert.AreEqual(new[] { NowQuickControl.CurrentLimit }, withoutCapability.ToArray());
    }

    [TestMethod]
    public void ApplicableKeepsTheReaderOrderAndAnEmptySelectionDrawsNothing()
    {
        var result = NowQuickControls.Applicable(
            [NowQuickControl.Tailgate, NowQuickControl.Locks, NowQuickControl.Windows],
            EveryFeature(), hasElectricRange: true,
            Capabilities(NowCapability.Windows), supportsTrunkControl: true);
        CollectionAssert.AreEqual(
            new[] { NowQuickControl.Tailgate, NowQuickControl.Locks, NowQuickControl.Windows },
            result.ToArray());

        Assert.AreEqual(0, NowQuickControls.Applicable(
            [], EveryFeature(), true, Capabilities(), true).Count);
    }

    // Now card placement

    [TestMethod]
    public void NowCardsHaveStableIdentitiesAndFeatureKeys()
    {
        CollectionAssert.AreEqual(
            new[]
            {
                "vehicle-hero", "vehicle-receipts", "vehicle-attention", "vehicle-exceptions",
                "vehicle-weather", "vehicle-charging", "vehicle-home-charger",
                "vehicle-fuel-engine", "vehicle-readiness", "vehicle-openings",
                "vehicle-tyres", "vehicle-location"
            },
            Enum.GetValues<NowCardKind>().Select(kind => kind.StableId()).ToArray());

        Assert.AreEqual(NowFeatureFlag.VehicleWeather, NowCardKind.Weather.Feature());
        Assert.AreEqual(NowFeatureFlag.ChargingDetails, NowCardKind.Charging.Feature());
        Assert.AreEqual(NowFeatureFlag.ExteriorStatus, NowCardKind.Openings.Feature());
        Assert.IsNull(NowCardKind.Receipts.Feature());
        Assert.IsNull(NowCardKind.Readiness.Feature());
    }

    [TestMethod]
    public void PlacementChecksTheFeatureBeforeTelemetry()
    {
        var context = new NowPlacementContext(Vehicle(), EveryReading());
        var features = Features();

        Assert.AreEqual(NowCardAvailability.SwitchedOff, Availability(NowCardKind.Hero, context, features));
        Assert.AreEqual(NowCardAvailability.SwitchedOff, Availability(NowCardKind.Weather, context, features));
        Assert.AreEqual(NowCardAvailability.SwitchedOff, Availability(NowCardKind.Charging, context, features));
        Assert.AreEqual(NowCardAvailability.SwitchedOff, Availability(NowCardKind.Openings, context, features));
        Assert.AreEqual(NowCardAvailability.SwitchedOff, Availability(NowCardKind.Tyres, context, features));
        Assert.AreEqual(NowCardAvailability.SwitchedOff, Availability(NowCardKind.Location, context, features));
        Assert.AreEqual(NowCardAvailability.SwitchedOff, Availability(NowCardKind.Readiness, context, features));
        Assert.AreEqual(NowCardAvailability.Drawable, Availability(NowCardKind.Receipts, context, features));
    }

    [TestMethod]
    public void NoSelectedVehicleNeverBecomesAnEmptyDrawableCard()
    {
        var context = new NowPlacementContext(null, EveryReading(), HomeChargerSignedIn: true);
        foreach (var kind in Enum.GetValues<NowCardKind>())
        {
            Assert.AreEqual(NowCardAvailability.NotReported, Availability(kind, context), kind.ToString());
        }
    }

    [TestMethod]
    public void MissingTelemetryIsNotReportedRatherThanZero()
    {
        var context = new NowPlacementContext(Vehicle(), Telemetry());

        Assert.AreEqual(NowCardAvailability.NotReported, Availability(NowCardKind.Hero, context));
        Assert.AreEqual(NowCardAvailability.NotReported, Availability(NowCardKind.Charging, context));
        Assert.AreEqual(NowCardAvailability.NotReported, Availability(NowCardKind.Weather, context));
        Assert.AreEqual(NowCardAvailability.NotReported, Availability(NowCardKind.Tyres, context));
        Assert.AreEqual(NowCardAvailability.NotReported, Availability(NowCardKind.Openings, context));

        var withCharging = context with { Telemetry = Telemetry(charging: true) };
        Assert.AreEqual(NowCardAvailability.Drawable, Availability(NowCardKind.Charging, withCharging));
    }

    [TestMethod]
    public void HomeChargerChecksSignInBeforeSupportAndReadings()
    {
        var vehicle = Vehicle();
        var signedOut = new NowPlacementContext(vehicle, EveryReading());
        Assert.AreEqual(NowCardAvailability.NotSignedIn, Availability(NowCardKind.HomeCharger, signedOut));

        var signedIn = new NowPlacementContext(vehicle, EveryReading(), HomeChargerSignedIn: true);
        Assert.AreEqual(NowCardAvailability.Drawable, Availability(NowCardKind.HomeCharger, signedIn));

        var unsupported = signedIn with { Vehicle = Vehicle(supportsHomeCharger: false) };
        Assert.AreEqual(NowCardAvailability.NotSupported, Availability(NowCardKind.HomeCharger, unsupported));

        var noReading = signedIn with { Telemetry = Telemetry() };
        Assert.AreEqual(NowCardAvailability.NotReported, Availability(NowCardKind.HomeCharger, noReading));
    }

    [TestMethod]
    public void UnsupportedDrivetrainAndCapabilityAreReportedAsSuch()
    {
        var combustion = new NowPlacementContext(Vehicle(VehiclePowertrain.Combustion), EveryReading());
        Assert.AreEqual(NowCardAvailability.NotSupported, Availability(NowCardKind.Charging, combustion));
        Assert.AreEqual(NowCardAvailability.Drawable, Availability(NowCardKind.FuelEngine, combustion));

        var noTyres = new NowPlacementContext(Vehicle(supportsTyres: false), EveryReading());
        Assert.AreEqual(NowCardAvailability.NotSupported, Availability(NowCardKind.Tyres, noTyres));

        var hybrid = new NowPlacementContext(
            Vehicle(VehiclePowertrain.PlugInHybrid), EveryReading());
        Assert.AreEqual(NowCardAvailability.Drawable, Availability(NowCardKind.Charging, hybrid));
        Assert.AreEqual(NowCardAvailability.Drawable, Availability(NowCardKind.FuelEngine, hybrid));

        var noHealthFeature = Features(NowFeatureFlag.VehicleImage);
        Assert.AreEqual(NowCardAvailability.SwitchedOff,
            Availability(NowCardKind.Readiness, hybrid, noHealthFeature));
        Assert.AreEqual(NowCardAvailability.Drawable,
            Availability(NowCardKind.Readiness, hybrid, Features(NowFeatureFlag.VehicleHealth)));
    }

    // Plan timeline

    [TestMethod]
    public void DailyRepeatIsStrictlyAfterNowAcrossMidnight()
    {
        var schedule = new PlanSchedule(ScheduleKind.GlobalCharging, StartHour: 7, StartMinute: 30);

        Assert.AreEqual(At(2026, 2, 11, 7, 30), PlanTimeline.NextStart(schedule, At(2026, 2, 10, 12, 0), Utc));
        Assert.AreEqual(At(2026, 2, 10, 7, 30), PlanTimeline.NextStart(schedule, At(2026, 2, 10, 7, 29), Utc));
        // A request exactly at the start time is for the following day, not this instant.
        Assert.AreEqual(At(2026, 2, 11, 7, 30), PlanTimeline.NextStart(schedule, At(2026, 2, 10, 7, 30), Utc));
    }

    [TestMethod]
    public void WeeklyStartCrossesTheWeekBoundaryInIsoWeekdays()
    {
        var now = Now; // Thursday 2026-01-15
        Assert.AreEqual(4, (int)PlanWeekday.Thursday);
        Assert.AreEqual(7, (int)PlanWeekday.Sunday);

        var monday = new PlanSchedule(ScheduleKind.Climate, StartHour: 7, StartMinute: 30,
            Weekdays: [PlanWeekday.Monday]);
        var friday = monday with { Weekdays = [PlanWeekday.Friday] };
        var sunday = monday with { Weekdays = [PlanWeekday.Sunday] };

        Assert.AreEqual(At(2026, 1, 19, 7, 30), PlanTimeline.NextStart(monday, now, Utc));
        Assert.AreEqual(At(2026, 1, 16, 7, 30), PlanTimeline.NextStart(friday, now, Utc));
        Assert.AreEqual(At(2026, 1, 18, 7, 30), PlanTimeline.NextStart(sunday, now, Utc));
    }

    [TestMethod]
    public void WeeklyStartCrossesTheYearBoundary()
    {
        var thursday = new PlanSchedule(ScheduleKind.Departure, StartHour: 8,
            Weekdays: [PlanWeekday.Thursday]);

        Assert.AreEqual(At(2027, 1, 7, 8, 0),
            PlanTimeline.NextStart(thursday, At(2026, 12, 31, 12, 0), Utc));
    }

    [TestMethod]
    public void UtcZoneHasNoDaylightSavingJumps()
    {
        var daily = new PlanSchedule(ScheduleKind.GlobalCharging, StartHour: 3);
        // The UTC zone has no jumps, so the 03:00 start stays at 03:00 UTC.
        Assert.AreEqual(At(2026, 3, 29, 3, 0),
            PlanTimeline.NextStart(daily, At(2026, 3, 29, 1, 30), Utc));

        var beforeRepeat = new PlanSchedule(ScheduleKind.GlobalCharging, StartHour: 1, StartMinute: 30);
        Assert.AreEqual(At(2026, 10, 25, 1, 30),
            PlanTimeline.NextStart(beforeRepeat, At(2026, 10, 25, 0, 30), Utc));
    }

    [TestMethod]
    public void OneShotIsFutureOnlyAndInactiveSchedulesHaveNoStart()
    {
        var future = new PlanSchedule(ScheduleKind.Climate, OneShotDate: At(2026, 1, 16, 7, 0));
        var past = future with { OneShotDate = At(2026, 1, 14, 7, 0) };

        Assert.AreEqual(At(2026, 1, 16, 7, 0), PlanTimeline.NextStart(future, Now, Utc));
        Assert.IsNull(PlanTimeline.NextStart(past, Now, Utc));
        Assert.IsNull(PlanTimeline.NextStart(future with { IsActive = false }, Now, Utc));
    }

    [TestMethod]
    public void NoWeekdaysOnlyRepeatsDailyForGlobalCharging()
    {
        var global = new PlanSchedule(ScheduleKind.GlobalCharging, StartHour: 7);
        var climate = global with { Kind = ScheduleKind.Climate };
        var location = global with { Kind = ScheduleKind.LocationCharging };
        var departure = global with { Kind = ScheduleKind.Departure };
        var now = At(2026, 2, 10, 12, 0);

        Assert.AreEqual(At(2026, 2, 11, 7, 0), PlanTimeline.NextStart(global, now, Utc));
        Assert.IsNull(PlanTimeline.NextStart(climate, now, Utc));
        Assert.IsNull(PlanTimeline.NextStart(location, now, Utc));
        Assert.IsNull(PlanTimeline.NextStart(departure, now, Utc));
    }

    [TestMethod]
    public void ScheduleIdentityPrefersBackendIdAndStaysStable()
    {
        var schedule = new PlanSchedule(ScheduleKind.Climate, StartHour: 7, StartMinute: 30,
            EndHour: 8, EndMinute: 0, Weekdays: [PlanWeekday.Friday, PlanWeekday.Monday],
            LocationName: "Home");
        var identical = schedule with { Weekdays = [PlanWeekday.Monday, PlanWeekday.Friday] };

        Assert.AreEqual(PlanTimeline.Identity(schedule), PlanTimeline.Identity(identical));
        Assert.IsTrue(PlanTimeline.Identity(schedule).StartsWith("climate|local-climate-7:30-1,5|8:0||Home", StringComparison.Ordinal));
        Assert.AreEqual("climate|row-42", PlanTimeline.Identity(schedule with { BackendId = "row-42" }));
        Assert.AreNotEqual(PlanTimeline.Identity(schedule),
            PlanTimeline.Identity(schedule with { LocationName = "Work" }));
        Assert.AreNotEqual(PlanTimeline.Identity(schedule),
            PlanTimeline.Identity(schedule with { OneShotDate = At(2026, 2, 10, 7, 30) }));
    }

    // Charging planner

    private static PlannerPriceSlot Slot(DateTimeOffset start, int minutes, double price) =>
        new(start, start.AddMinutes(minutes), price);

    private static PlannerPriceSlot[] Hourly(DateTimeOffset start, params double[] prices) =>
        prices.Select((price, index) => Slot(start.AddHours(index), 60, price)).ToArray();

    private static PlannerPriceSlot[] Quarters(DateTimeOffset start, int count, Func<int, double> priceAt) =>
        Enumerable.Range(0, count)
            .Select(index => Slot(start.AddMinutes(15 * index), 15, priceAt(index)))
            .ToArray();

    [TestMethod]
    public void NeededEnergyAppliesTheLossFactorAndGuards()
    {
        Assert.AreEqual(49.5, ChargingPlannerSupport.NeededEnergyKwh(10, 100, 50), 1e-9);
        Assert.AreEqual(0.0, ChargingPlannerSupport.NeededEnergyKwh(90, 90, 50));
        Assert.AreEqual(0.0, ChargingPlannerSupport.NeededEnergyKwh(95, 90, 50));
        Assert.AreEqual(0.0, ChargingPlannerSupport.NeededEnergyKwh(null, 90, 50));
        Assert.AreEqual(0.0, ChargingPlannerSupport.NeededEnergyKwh(50, null, 50));
        Assert.AreEqual(0.0, ChargingPlannerSupport.NeededEnergyKwh(50, 90, 0));
        // The target comparison truncates the battery reading but the energy uses the fraction.
        Assert.AreEqual(0.055, ChargingPlannerSupport.NeededEnergyKwh(89.9, 90, 50), 1e-9);
    }

    [TestMethod]
    public void SuggestedZoneFollowsLatitudeThresholds()
    {
        Assert.AreEqual(PlannerZone.Se1, ChargingPlannerSupport.SuggestedZone(65.6));
        Assert.AreEqual(PlannerZone.Se2, ChargingPlannerSupport.SuggestedZone(63.8));
        Assert.AreEqual(PlannerZone.Se3, ChargingPlannerSupport.SuggestedZone(59.9));
        Assert.AreEqual(PlannerZone.Se3, ChargingPlannerSupport.SuggestedZone(58.4));
        Assert.AreEqual(PlannerZone.Se4, ChargingPlannerSupport.SuggestedZone(57.7));
        Assert.AreEqual(PlannerZone.Se4, ChargingPlannerSupport.SuggestedZone(55.6));
        Assert.AreEqual(7.2, ChargingPlannerSupport.PowerKw(7200, true, 3.7), 1e-9);
        Assert.AreEqual(11.0, ChargingPlannerSupport.PowerKw(7200, false, 11.0), 1e-9);
        Assert.AreEqual(11.0, ChargingPlannerSupport.PowerKw(null, true, 11.0), 1e-9);
        Assert.AreEqual(6.48, ChargingPlannerSupport.PowerKw(6.48, 7.4), 1e-9);
        Assert.AreEqual(7.4, ChargingPlannerSupport.PowerKw(double.PositiveInfinity, 7.4), 1e-9);
        Assert.AreEqual(7.4, ChargingPlannerSupport.PowerKw(0.0, 7.4), 1e-9);
    }

    [TestMethod]
    public void CheapestWindowPicksTheContiguousValleyAndReportsSavings()
    {
        var prices = Hourly(At(2026, 2, 10, 0),
            2.0, 1.5, 0.5, 0.4, 0.6, 1.2, 2.2, 3.0, 3.5, 4.0, 4.5, 5.0,
            5.5, 5.0, 4.0, 3.0, 2.5, 2.0, 1.8, 1.6, 1.4, 1.3, 1.2, 1.1);
        var plan = ChargingPlanner.CheapestWindow(prices, At(2026, 2, 10, 3), 14, 7);

        Assert.IsNotNull(plan);
        Assert.AreEqual(At(2026, 2, 10, 3), plan.Value.Start);
        Assert.AreEqual(At(2026, 2, 10, 5), plan.Value.End);
        Assert.AreEqual(2.0, plan.Value.Hours, 1e-9);
        Assert.AreEqual(0.5, plan.Value.AveragePrice, 1e-9);
        Assert.AreEqual(0.4, plan.Value.CurrentPrice, 1e-9);
        Assert.AreEqual(-1.4, plan.Value.Savings, 1e-9);
    }

    [TestMethod]
    public void CheapestWindowSkipsPastSlots()
    {
        var prices = Hourly(At(2026, 2, 10, 0), 0.1, 0.1, 9.0, 9.0, 1.0, 1.0, 1.0, 1.0);
        var plan = ChargingPlanner.CheapestWindow(prices, At(2026, 2, 10, 2), 2, 1);

        Assert.IsNotNull(plan);
        Assert.AreEqual(At(2026, 2, 10, 4), plan.Value.Start);
    }

    [TestMethod]
    public void CheapestWindowPricesOnlyTheUsedPartOfItsLastInterval()
    {
        var midnight = At(2026, 2, 10, 0);
        var now = midnight.AddMinutes(45);
        var plan = ChargingPlanner.CheapestWindow(
            Hourly(midnight, 0, 10, 6), now, 1, 2, TimeSpan.FromMinutes(15));

        Assert.IsNotNull(plan);
        Assert.AreEqual(now, plan.Value.Start);
        Assert.AreEqual(now.AddMinutes(30), plan.Value.End);
        Assert.AreEqual(5d, plan.Value.AveragePrice, 1e-9);
    }

    [TestMethod]
    public void HourlyTariffWeightsQuartersAndLeavesUncoveredHoursOut()
    {
        var midnight = At(2026, 10, 25, 0);
        var prices = Quarters(midnight, 11, index => index < 2 ? -2 : 4);
        var result = ChargingPlannerSupport.HourlySeries(prices);

        Assert.HasCount(2, result);
        Assert.AreEqual(new PlannerPriceSlot(midnight, midnight.AddHours(1), 1d), result[0]);
        Assert.AreEqual(new PlannerPriceSlot(midnight.AddHours(1), midnight.AddHours(2), 4d), result[1]);
    }

    [TestMethod]
    public void CheapestWindowUsesTheFirstFutureSlotWhenNoPriceCoversNow()
    {
        PlannerPriceSlot[] prices =
        [
            Slot(At(2026, 2, 10, 0), 60, 0.2),
            Slot(At(2026, 2, 10, 2), 60, 0.8),
            Slot(At(2026, 2, 10, 3), 60, 0.9)
        ];

        var plan = ChargingPlanner.CheapestWindow(
            prices, At(2026, 2, 10, 1, 15), energyKwh: 1, chargerPowerKw: 1);

        Assert.IsNotNull(plan);
        Assert.AreEqual(At(2026, 2, 10, 2), plan.Value.Start);
        Assert.AreEqual(At(2026, 2, 10, 3), plan.Value.End);
        Assert.AreEqual(0.8, plan.Value.CurrentPrice, 1e-9);
    }

    [TestMethod]
    public void QuarterPricesProduceAWholeHourWindowOnAQuarterBoundary()
    {
        var prices = Quarters(At(2026, 2, 10, 0), 96,
            index => index / 4 == 2 && index % 4 < 3 ? 0.2 : 1.0);
        var plan = ChargingPlanner.CheapestWindow(prices, At(2026, 2, 10, 1), 11, 11);

        Assert.IsNotNull(plan);
        Assert.AreEqual(At(2026, 2, 10, 1, 45), plan.Value.Start);
        Assert.AreEqual(At(2026, 2, 10, 2, 45), plan.Value.End);
        Assert.AreEqual(0.4, plan.Value.AveragePrice, 1e-9);
    }

    [TestMethod]
    public void GranularityRoundsTheRunUpToAWholeNumberOfSteps()
    {
        var prices = Quarters(At(2026, 2, 10, 0), 96,
            index => index is >= 8 and < 16 ? 0.1 : 1.0);
        var now = At(2026, 2, 10, 0);

        var hourly = ChargingPlanner.CheapestWindow(prices, now, 10, 7, TimeSpan.FromHours(1));
        var quarter = ChargingPlanner.CheapestWindow(prices, now, 10, 7, TimeSpan.FromMinutes(15));

        Assert.IsNotNull(hourly);
        Assert.IsNotNull(quarter);
        Assert.AreEqual(2.0, hourly.Value.Hours, 1e-9);
        Assert.AreEqual(1.5, quarter.Value.Hours, 1e-9);
        Assert.AreEqual(At(2026, 2, 10, 2), quarter.Value.Start);
        Assert.AreEqual(At(2026, 2, 10, 3, 30), quarter.Value.End);
    }

    [TestMethod]
    public void TiesResolveToTheEarliestWindow()
    {
        var prices = Hourly(At(2026, 2, 10, 0),
            1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0);
        var plan = ChargingPlanner.CheapestWindow(prices, At(2026, 2, 10, 0), 2, 1);

        Assert.IsNotNull(plan);
        Assert.AreEqual(At(2026, 2, 10, 0), plan.Value.Start);
    }

    [TestMethod]
    public void CheapestWindowNeedsEnergyPowerCoverageAndHorizon()
    {
        var flat = Hourly(At(2026, 2, 10, 0), 1.0, 1.0, 1.0, 1.0, 1.0);
        // Five hourly slots cover exactly the five hours 5 kWh at 1 kW needs. The horizon
        // guard needs a shorter series than that, as in the source's 3-slot vector.
        var shortHorizon = Hourly(At(2026, 2, 10, 0), 1.0, 1.0, 1.0);
        Assert.IsNull(ChargingPlanner.CheapestWindow([], At(2026, 2, 10, 0), 10, 7));
        Assert.IsNull(ChargingPlanner.CheapestWindow(flat, At(2026, 2, 10, 0), 0, 7));
        Assert.IsNull(ChargingPlanner.CheapestWindow(flat, At(2026, 2, 10, 0), 10, 0));
        Assert.IsNull(ChargingPlanner.CheapestWindow(shortHorizon, At(2026, 2, 10, 0), 5, 1));

        PlannerPriceSlot[] gapped =
        [
            Slot(At(2026, 2, 10, 0), 60, 1.0),
            Slot(At(2026, 2, 10, 2), 60, 1.0)
        ];
        Assert.IsNull(ChargingPlanner.CheapestWindow(gapped, At(2026, 2, 10, 0), 2, 1));
    }

    [TestMethod]
    public void CurrentPricePrefersTheLatestCoveringSlotAndHorizonUsesTheLastEnd()
    {
        var prices = Hourly(At(2026, 2, 10, 0), 1.0, 2.0, 3.0, 4.0);

        Assert.AreEqual(2.0, ChargingPlanner.CurrentPrice(prices, At(2026, 2, 10, 1, 30)));
        Assert.IsNull(ChargingPlanner.CurrentPrice(prices, At(2026, 2, 9, 23)));
        Assert.AreEqual(At(2026, 2, 10, 4), ChargingPlanner.DataHorizonEnd(prices));
        Assert.IsNull(ChargingPlanner.DataHorizonEnd([]));
    }

    // Fixed-rate series

    private static double PriceAtHour(IReadOnlyList<PlannerPriceSlot> series, DateTimeOffset hour) =>
        series.First(slot => slot.Start == hour).SekPerKwh;

    private static TimeZoneInfo StockholmZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
        }
    }

    [TestMethod]
    public void FixedSeriesFloorsTheStartAndKeepsTheLastHourBeforeTheLimit()
    {
        var series = ChargingPlannerSupport.FixedSeries(
            1.5, At(2026, 2, 10, 3, 20), length: TimeSpan.FromHours(4), zone: TimeZoneInfo.Utc);

        Assert.AreEqual(5, series.Count);
        Assert.AreEqual(At(2026, 2, 10, 3), series[0].Start);
        Assert.AreEqual(At(2026, 2, 10, 4), series[0].End);
        Assert.AreEqual(At(2026, 2, 10, 7), series[^1].Start);
        Assert.AreEqual(At(2026, 2, 10, 8), series[^1].End);
        Assert.IsTrue(series.All(slot => slot.SekPerKwh == 1.5));
    }

    [TestMethod]
    public void FixedSeriesExcludesASlotStartingExactlyAtTheLimit()
    {
        var series = ChargingPlannerSupport.FixedSeries(
            1.5, At(2026, 2, 10, 3), length: TimeSpan.FromHours(4), zone: TimeZoneInfo.Utc);

        Assert.AreEqual(4, series.Count);
        Assert.AreEqual(At(2026, 2, 10, 6), series[^1].Start);
        Assert.AreEqual(At(2026, 2, 10, 7), series[^1].End);
    }

    [TestMethod]
    public void FixedSeriesClampsNegativeRatesAndUsesTheDayRateWithoutANightTariff()
    {
        var flat = ChargingPlannerSupport.FixedSeries(
            -1.5, At(2026, 2, 10, 22), length: TimeSpan.FromHours(2), zone: TimeZoneInfo.Utc);
        Assert.IsTrue(flat.All(slot => slot.SekPerKwh == 0.0));

        var negativeNight = ChargingPlannerSupport.FixedSeries(
            2.0, At(2026, 2, 10, 22), nightPricePerKwh: -0.5,
            length: TimeSpan.FromHours(1), zone: TimeZoneInfo.Utc);
        Assert.AreEqual(0.0, negativeNight[0].SekPerKwh);
    }

    [TestMethod]
    public void FixedSeriesNightTariffWrapsAcrossMidnight()
    {
        var series = ChargingPlannerSupport.FixedSeries(
            2.0, At(2026, 2, 10, 20), nightPricePerKwh: 0.5,
            nightStartHour: 22, nightEndHour: 6, length: TimeSpan.FromHours(12), zone: TimeZoneInfo.Utc);

        Assert.AreEqual(12, series.Count);
        Assert.AreEqual(2.0, PriceAtHour(series, At(2026, 2, 10, 21)));
        Assert.AreEqual(0.5, PriceAtHour(series, At(2026, 2, 10, 22)));
        Assert.AreEqual(0.5, PriceAtHour(series, At(2026, 2, 10, 23)));
        Assert.AreEqual(0.5, PriceAtHour(series, At(2026, 2, 11, 5)));
        Assert.AreEqual(2.0, PriceAtHour(series, At(2026, 2, 11, 6)));
    }

    [TestMethod]
    public void FixedSeriesNightTariffInsideOneDayDoesNotWrap()
    {
        var series = ChargingPlannerSupport.FixedSeries(
            2.0, At(2026, 2, 10, 6), nightPricePerKwh: 0.5,
            nightStartHour: 8, nightEndHour: 16, length: TimeSpan.FromHours(24), zone: TimeZoneInfo.Utc);

        Assert.AreEqual(2.0, PriceAtHour(series, At(2026, 2, 10, 7)));
        Assert.AreEqual(0.5, PriceAtHour(series, At(2026, 2, 10, 8)));
        Assert.AreEqual(0.5, PriceAtHour(series, At(2026, 2, 10, 15)));
        Assert.AreEqual(2.0, PriceAtHour(series, At(2026, 2, 10, 16)));
    }

    [TestMethod]
    public void FixedSeriesUsesAbsoluteHoursAcrossTheStockholmClockChange()
    {
        // 2026-03-29 jumps 02:00 CET to 03:00 CEST; slots stay one absolute hour long.
        // The horizon is absolute too: 00:30 UTC + 3 h = 03:30 UTC, so four hourly starts
        // (00:00, 01:00, 02:00 and 03:00 UTC) fall before it. macOS counts them the same way.
        var beforeJump = new DateTimeOffset(2026, 3, 29, 1, 30, 0, TimeSpan.FromHours(1));
        var series = ChargingPlannerSupport.FixedSeries(
            1.0, beforeJump, length: TimeSpan.FromHours(3), zone: StockholmZone());

        Assert.AreEqual(4, series.Count);
        Assert.AreEqual(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.FromHours(1)), series[0].Start);
        Assert.AreEqual(new DateTimeOffset(2026, 3, 29, 3, 0, 0, TimeSpan.FromHours(2)), series[1].Start);
        Assert.AreEqual(new DateTimeOffset(2026, 3, 29, 5, 0, 0, TimeSpan.FromHours(2)), series[^1].Start);
        Assert.AreEqual(TimeSpan.FromHours(1), series[0].End - series[0].Start);
        Assert.AreEqual(TimeSpan.FromHours(1), series[1].End - series[1].Start);
    }

    [TestMethod]
    public void FlatFixedSeriesProducesAZeroSavingPlanAtTheEarliestMoment()
    {
        var now = At(2026, 2, 10, 3, 20);
        var series = ChargingPlannerSupport.FixedSeries(
            1.5, now, length: TimeSpan.FromHours(4), zone: TimeZoneInfo.Utc);
        var plan = ChargingPlanner.CheapestWindow(series, now, 14, 7);

        if (plan is null)
        {
            Assert.Fail("A flat series should always produce a plan.");
            return;
        }

        Assert.AreEqual(now, plan.Value.Start);
        Assert.AreEqual(0.0, plan.Value.Savings, 1e-9);
    }

    [TestMethod]
    public void FixedSeriesNightTariffMakesWaitingCheaper()
    {
        var now = At(2026, 2, 10, 18);
        var series = ChargingPlannerSupport.FixedSeries(
            2.0, now, nightPricePerKwh: 0.5, length: TimeSpan.FromHours(24), zone: TimeZoneInfo.Utc);
        var plan = ChargingPlanner.CheapestWindow(series, now, 14, 7);

        if (plan is null)
        {
            Assert.Fail("A night tariff should produce a plan.");
            return;
        }

        Assert.AreEqual(At(2026, 2, 10, 22), plan.Value.Start);
        Assert.IsTrue(plan.Value.Savings > 0);
    }

    // Fixed-duration windows

    [TestMethod]
    public void FixedWindowRejectsAnImpossibleDurationOrRange()
    {
        var range = new PlannerWindow(At(2026, 2, 10, 0), At(2026, 2, 10, 3));
        var prices = Hourly(At(2026, 2, 10, 0), 1.0, 1.0, 1.0);
        Func<PlannerWindow, bool> allowed = _ => true;

        Assert.IsInstanceOfType(
            ChargingPlanner.CheapestWindow(prices, range, TimeSpan.Zero, allowed),
            typeof(PlannerFixedWindow.Unavailable));
        Assert.IsInstanceOfType(
            ChargingPlanner.CheapestWindow(prices, range, TimeSpan.FromMinutes(-1), allowed),
            typeof(PlannerFixedWindow.Unavailable));
        Assert.IsInstanceOfType(
            ChargingPlanner.CheapestWindow(prices, range, TimeSpan.FromHours(4), allowed),
            typeof(PlannerFixedWindow.Unavailable));
        Assert.IsInstanceOfType(
            ChargingPlanner.CheapestWindow(prices, new PlannerWindow(range.End, range.Start),
                TimeSpan.FromHours(1), allowed),
            typeof(PlannerFixedWindow.Unavailable));
    }

    [TestMethod]
    public void FixedWindowReportsMissingPricesForAnEmptyOrPartialSeries()
    {
        var range = new PlannerWindow(At(2026, 2, 10, 0), At(2026, 2, 10, 3));
        Func<PlannerWindow, bool> allowed = _ => true;

        Assert.IsInstanceOfType(
            ChargingPlanner.CheapestWindow([], range, TimeSpan.FromHours(1), allowed),
            typeof(PlannerFixedWindow.MissingPrices));
        Assert.IsInstanceOfType(
            ChargingPlanner.CheapestWindow(
                Hourly(At(2026, 2, 10, 0), 1.0, 1.0), range, TimeSpan.FromHours(1), allowed),
            typeof(PlannerFixedWindow.MissingPrices));

        PlannerPriceSlot[] shifted =
        [
            Slot(At(2026, 2, 10, 1), 60, 1.0),
            Slot(At(2026, 2, 10, 2), 60, 1.0),
            Slot(At(2026, 2, 10, 3), 60, 1.0)
        ];
        Assert.IsInstanceOfType(
            ChargingPlanner.CheapestWindow(shifted, range, TimeSpan.FromHours(1), allowed),
            typeof(PlannerFixedWindow.MissingPrices));
    }

    [TestMethod]
    public void FixedWindowRejectsGapsOverlapsAndInvalidPrices()
    {
        var range = new PlannerWindow(At(2026, 2, 10, 0), At(2026, 2, 10, 2));
        Func<PlannerWindow, bool> allowed = _ => true;

        PlannerPriceSlot[] gap =
        [
            Slot(At(2026, 2, 10, 0), 60, 1.0),
            Slot(At(2026, 2, 10, 1).AddMinutes(1), 59, 1.0)
        ];
        Assert.IsInstanceOfType(
            ChargingPlanner.CheapestWindow(gap, range, TimeSpan.FromHours(1), allowed),
            typeof(PlannerFixedWindow.MissingPrices));

        PlannerPriceSlot[] overlapping =
        [
            Slot(At(2026, 2, 10, 0), 90, 1.0),
            Slot(At(2026, 2, 10, 1), 60, 1.0)
        ];
        Assert.IsInstanceOfType(
            ChargingPlanner.CheapestWindow(overlapping, range, TimeSpan.FromHours(1), allowed),
            typeof(PlannerFixedWindow.MissingPrices));

        PlannerPriceSlot[] nonFinite =
        [
            Slot(At(2026, 2, 10, 0), 60, double.NaN),
            Slot(At(2026, 2, 10, 1), 60, 1.0)
        ];
        Assert.IsInstanceOfType(
            ChargingPlanner.CheapestWindow(nonFinite, range, TimeSpan.FromHours(1), allowed),
            typeof(PlannerFixedWindow.MissingPrices));
    }

    [TestMethod]
    public void FixedWindowIgnoresSlotsTouchingTheRangeEdges()
    {
        var range = new PlannerWindow(At(2026, 2, 10, 0), At(2026, 2, 10, 2));
        PlannerPriceSlot[] touching =
        [
            Slot(At(2026, 2, 9, 23), 60, 1.0),
            new(At(2026, 2, 10, 0), At(2026, 2, 10, 0), 1.0),
            Slot(At(2026, 2, 10, 0), 60, 1.0),
            Slot(At(2026, 2, 10, 1), 60, 1.0),
            Slot(At(2026, 2, 10, 2), 60, 1.0)
        ];
        var result = ChargingPlanner.CheapestWindow(touching, range, TimeSpan.FromHours(1), _ => true);

        if (result is not PlannerFixedWindow.Available available)
        {
            Assert.Fail("Slots that only touch the range must be ignored, not break coverage.");
            return;
        }

        Assert.AreEqual(At(2026, 2, 10, 0), available.Window.Start);
        Assert.AreEqual(At(2026, 2, 10, 1), available.Window.End);
    }

    [TestMethod]
    public void FixedWindowAcceptsASlotThatStartedBeforeTheRange()
    {
        var range = new PlannerWindow(At(2026, 2, 10, 2), At(2026, 2, 10, 4));
        PlannerPriceSlot[] prices = [Slot(At(2026, 2, 10, 0), 240, 1.0)];
        var result = ChargingPlanner.CheapestWindow(prices, range, TimeSpan.FromHours(1), _ => true);

        if (result is not PlannerFixedWindow.Available available)
        {
            Assert.Fail("A slot covering the range from before its start is valid coverage.");
            return;
        }

        Assert.AreEqual(At(2026, 2, 10, 2), available.Window.Start);
        Assert.AreEqual(At(2026, 2, 10, 3), available.Window.End);
    }

    [TestMethod]
    public void FixedWindowHonoursTheCanScheduleGate()
    {
        var range = new PlannerWindow(At(2026, 2, 10, 2), At(2026, 2, 10, 6));
        var prices = Hourly(At(2026, 2, 10, 2), 2.0, 0.5, 0.5, 2.0);

        Assert.IsInstanceOfType(
            ChargingPlanner.CheapestWindow(prices, range, TimeSpan.FromHours(1), _ => false),
            typeof(PlannerFixedWindow.Unavailable));

        var blocked = new PlannerWindow(At(2026, 2, 10, 3), At(2026, 2, 10, 4));
        var result = ChargingPlanner.CheapestWindow(
            prices, range, TimeSpan.FromHours(1), window => window != blocked);

        if (result is not PlannerFixedWindow.Available available)
        {
            Assert.Fail("A later schedulable window should still be found.");
            return;
        }

        // Only the exact 03:00-04:00 candidate is gated. Both cheap hours cost the same, so
        // 03:01-04:01 ties that blocked window and wins as the earliest strictly better start.
        Assert.AreEqual(At(2026, 2, 10, 3, 1), available.Window.Start);
        Assert.AreEqual(At(2026, 2, 10, 4, 1), available.Window.End);
    }

    [TestMethod]
    public void FixedWindowWeightsPartialSlotOverlapBySeconds()
    {
        var range = new PlannerWindow(At(2026, 2, 10, 0), At(2026, 2, 10, 3));
        var prices = Hourly(At(2026, 2, 10, 0), 1.0, 0.0, 1.0);
        var blocked = new PlannerWindow(At(2026, 2, 10, 1), At(2026, 2, 10, 2));
        var result = ChargingPlanner.CheapestWindow(
            prices, range, TimeSpan.FromHours(1), window => window != blocked);

        if (result is not PlannerFixedWindow.Available available)
        {
            Assert.Fail("A partially overlapping window should be schedulable.");
            return;
        }

        // The fully free 01:00-02:00 candidate is gated. The cheapest remaining candidates
        // overlap it for 59 of their 60 minutes (00:59 and 01:01); the minute scan keeps 00:59
        // because later ties are not strictly cheaper.
        Assert.AreEqual(At(2026, 2, 10, 0, 59), available.Window.Start);
        Assert.AreEqual(At(2026, 2, 10, 1, 59), available.Window.End);
    }

    [TestMethod]
    public void FixedWindowRoundsTheFirstCandidateUpToTheNextMinute()
    {
        var start = At(2026, 2, 10, 2).AddSeconds(30);
        var range = new PlannerWindow(start, At(2026, 2, 10, 3).AddSeconds(30));
        PlannerPriceSlot[] prices =
        [
            Slot(At(2026, 2, 10, 2), 60, 1.0),
            new(At(2026, 2, 10, 3), At(2026, 2, 10, 3).AddSeconds(30), 1.0)
        ];
        var result = ChargingPlanner.CheapestWindow(prices, range, TimeSpan.FromMinutes(30), _ => true);

        if (result is not PlannerFixedWindow.Available available)
        {
            Assert.Fail("The range is fully covered, so a window must be available.");
            return;
        }

        Assert.AreEqual(At(2026, 2, 10, 2, 1), available.Window.Start);
        Assert.AreEqual(At(2026, 2, 10, 2, 31), available.Window.End);
    }

    [TestMethod]
    public void FixedWindowTiesResolveToTheEarliestCandidate()
    {
        var range = new PlannerWindow(At(2026, 2, 10, 0), At(2026, 2, 10, 3));
        var prices = Hourly(At(2026, 2, 10, 0), 1.0, 1.0, 1.0);
        var result = ChargingPlanner.CheapestWindow(prices, range, TimeSpan.FromHours(1), _ => true);

        if (result is not PlannerFixedWindow.Available available)
        {
            Assert.Fail("A flat series should produce a window.");
            return;
        }

        Assert.AreEqual(At(2026, 2, 10, 0), available.Window.Start);
    }

    // Planner decisions

    private static PlannerChargeWindow Plan(DateTimeOffset start, TimeSpan span) =>
        new(start, start + span, span.TotalHours, 10, 0.5, 1.0, 5.0);

    [TestMethod]
    public void WindowNotificationFiresInsideTheLeadAndSpanAndDedupesOnTheAnnouncedEnd()
    {
        var now = At(2026, 2, 10, 12);
        var plan = Plan(now.AddMinutes(6), TimeSpan.FromHours(2));
        Assert.IsTrue(ChargingPlannerDecisions.ShouldNotifyWindowStart(plan, now, 15, null));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldNotifyWindowStart(plan, now, 15, plan.End));

        var future = Plan(now.AddHours(1), TimeSpan.FromHours(2));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldNotifyWindowStart(future, now, 30, null));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldNotifyWindowStart(future, now.AddMinutes(29), 30, null));
        Assert.IsTrue(ChargingPlannerDecisions.ShouldNotifyWindowStart(future, now.AddMinutes(30), 30, null));

        var past = Plan(now.AddHours(-3), TimeSpan.FromHours(2));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldNotifyWindowStart(past, now, 15, null));

        var later = Plan(now.AddMinutes(15), TimeSpan.FromHours(1));
        Assert.IsTrue(ChargingPlannerDecisions.ShouldNotifyWindowStart(later, now, 15, past.End));
    }

    [TestMethod]
    public void SlidingChargeNowWindowNotifiesOnce()
    {
        var windowStart = At(2026, 2, 10, 1, 45);
        DateTimeOffset? announcedEnd = null;
        var count = 0;
        for (var minute = 0; minute < 120; minute++)
        {
            var now = windowStart.AddMinutes(minute);
            var plan = Plan(now, TimeSpan.FromHours(2));
            if (ChargingPlannerDecisions.ShouldNotifyWindowStart(plan, now, 0, announcedEnd))
            {
                count++;
                announcedEnd = plan.End;
            }
        }

        Assert.AreEqual(1, count);
    }

    [TestMethod]
    public void AutoStartRequiresAPluggedIdleCarInsideTheWindow()
    {
        var now = At(2026, 2, 10, 12);
        var active = Plan(now.AddHours(-1), TimeSpan.FromHours(2));
        Assert.IsTrue(ChargingPlannerDecisions.ShouldAutoStartCharging(
            active, now, PlannerChargerConnection.Connected, DomainChargingState.Idle));
        Assert.IsTrue(ChargingPlannerDecisions.ShouldAutoStartCharging(
            active, now, PlannerChargerConnection.Connected, DomainChargingState.Unknown));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldAutoStartCharging(
            active, now, PlannerChargerConnection.Disconnected, DomainChargingState.Idle));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldAutoStartCharging(
            active, now, PlannerChargerConnection.Fault, DomainChargingState.Idle));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldAutoStartCharging(
            active, now, PlannerChargerConnection.Connected, DomainChargingState.Charging));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldAutoStartCharging(
            active, now, PlannerChargerConnection.Connected, DomainChargingState.SmartCharging));

        Assert.IsTrue(ChargingPlannerDecisions.ShouldAutoStartCharging(
            Plan(now, TimeSpan.FromHours(1)), now,
            PlannerChargerConnection.Connected, DomainChargingState.Idle));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldAutoStartCharging(
            Plan(now.AddHours(-1), TimeSpan.FromHours(1)), now,
            PlannerChargerConnection.Connected, DomainChargingState.Idle));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldAutoStartCharging(
            Plan(now.AddHours(2), TimeSpan.FromHours(2)), now,
            PlannerChargerConnection.Connected, DomainChargingState.Idle));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldAutoStartCharging(
            Plan(now.AddHours(-4), TimeSpan.FromHours(2)), now,
            PlannerChargerConnection.Connected, DomainChargingState.Idle));
    }

    [TestMethod]
    public void StopAtWindowEndHonoursTheGraceAndTheCable()
    {
        var window = new PlannerWindow(At(2026, 2, 10, 3), At(2026, 2, 10, 5));
        Assert.AreEqual(TimeSpan.FromHours(1), ChargingPlannerDecisions.StopWindowGrace);

        Assert.IsTrue(ChargingPlannerDecisions.ShouldStopChargingAtWindowEnd(
            window, At(2026, 2, 10, 5), PlannerChargerConnection.Connected, DomainChargingState.Charging));
        Assert.IsTrue(ChargingPlannerDecisions.ShouldStopChargingAtWindowEnd(
            window, At(2026, 2, 10, 5, 59), PlannerChargerConnection.Connected, DomainChargingState.SmartCharging));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldStopChargingAtWindowEnd(
            window, At(2026, 2, 10, 4, 59), PlannerChargerConnection.Connected, DomainChargingState.Charging));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldStopChargingAtWindowEnd(
            window, At(2026, 2, 10, 6), PlannerChargerConnection.Connected, DomainChargingState.Charging));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldStopChargingAtWindowEnd(
            window, At(2026, 2, 10, 5), PlannerChargerConnection.Connected, DomainChargingState.Complete));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldStopChargingAtWindowEnd(
            window, At(2026, 2, 10, 5), PlannerChargerConnection.Disconnected, DomainChargingState.Charging));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldStopChargingAtWindowEnd(
            null, At(2026, 2, 10, 5), PlannerChargerConnection.Connected, DomainChargingState.Charging));
    }

    [TestMethod]
    public void SleepAssertionNeedsAnOpenWindowAndBothConsents()
    {
        var window = new PlannerWindow(At(2026, 2, 10, 3), At(2026, 2, 10, 5));
        Assert.IsTrue(ChargingPlannerDecisions.ShouldPreventSleep(
            window, At(2026, 2, 9, 22), true, true));
        Assert.IsTrue(ChargingPlannerDecisions.ShouldPreventSleep(
            window, At(2026, 2, 10, 4), true, true));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldPreventSleep(
            window, At(2026, 2, 10, 5), true, true));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldPreventSleep(
            window, At(2026, 2, 10, 4), false, true));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldPreventSleep(
            window, At(2026, 2, 10, 4), true, false));
        Assert.IsFalse(ChargingPlannerDecisions.ShouldPreventSleep(
            null, At(2026, 2, 10, 4), true, true));
    }
}
