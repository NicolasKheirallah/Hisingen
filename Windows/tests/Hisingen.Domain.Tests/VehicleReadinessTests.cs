using System;
using System.Collections.Generic;
using System.Linq;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Deterministic vectors for the charging-completion, readiness and schedule contracts.</summary>
[TestClass]
public sealed class VehicleReadinessTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    private static ChargingCompletionInputs Inputs(
        DomainChargingState state = DomainChargingState.Charging,
        int? target = null,
        int? diagnostics = null,
        int? full = null,
        double? battery = null,
        int? chargeTarget = null,
        DateTimeOffset? chargingReportedAt = null,
        DateTimeOffset? vehicleReportedAt = null,
        DateTimeOffset? fetchedAt = null,
        bool isCached = false)
        => new(state, target, diagnostics, full, battery, chargeTarget,
            chargingReportedAt, vehicleReportedAt, fetchedAt ?? Now, isCached);

    private static ChargingCompletion Evaluate(ChargingCompletionInputs inputs) => new(inputs, Now);

    private static VehicleReadinessInputs Readiness(
        bool hasElectricRange = false,
        bool hasFuelRange = false,
        double? battery = null,
        double? fuel = null,
        bool? locked = null,
        IReadOnlyList<DomainOpeningState>? openings = null,
        IReadOnlyList<string>? reportedWarnings = null,
        IReadOnlyList<string>? warnings = null,
        int lowBatteryThreshold = 15,
        bool isCached = false,
        DateTimeOffset? batteryAt = null,
        DateTimeOffset? fuelAt = null,
        DateTimeOffset? locksAt = null,
        DateTimeOffset? openingsAt = null,
        DateTimeOffset? healthAt = null,
        DateTimeOffset? now = null)
        => new(hasElectricRange, hasFuelRange, battery, fuel, locked, openings,
            reportedWarnings, warnings, lowBatteryThreshold, isCached,
            batteryAt ?? Now, fuelAt ?? Now, locksAt ?? Now, openingsAt ?? Now, healthAt ?? Now,
            now ?? Now);

    private static ReadinessStatus StatusFor(VehicleReadinessInputs inputs, string id) =>
        VehicleReadiness.Checks(inputs).Single(check => check.Id == id).Status;

    private static ScheduleValidationCode Validate(
        ScheduleKind kind = ScheduleKind.Climate,
        int? startHour = 7,
        int? startMinute = 30,
        int? endHour = null,
        int? endMinute = null,
        int weekdayCount = 0,
        int? index = null,
        ScheduleKind? expected = null)
        => VehicleScheduleValidation.Validate(
            new VehicleScheduleInput(kind, startHour, startMinute, endHour, endMinute, weekdayCount, index),
            expected ?? kind);

    [TestMethod]
    [DataRow("CHARGING", DomainChargingState.Charging)]
    [DataRow("CHARGING_TOWARDS_MIN_SOC", DomainChargingState.Charging)]
    [DataRow("CHARGING_IS_EN_ROUTE", DomainChargingState.Charging)]
    [DataRow("FAST_CHARGING", DomainChargingState.Charging)]
    [DataRow("SMART_CHARGING", DomainChargingState.SmartCharging)]
    [DataRow("SMART_CHARGING_WILL_NOT_FINISH", DomainChargingState.SmartCharging)]
    [DataRow("SMART_CHARGING_PAUSED", DomainChargingState.Paused)]
    [DataRow("CHARGING_PAUSED", DomainChargingState.Paused)]
    [DataRow("PAUSED", DomainChargingState.Paused)]
    [DataRow("SCHEDULED", DomainChargingState.Scheduled)]
    [DataRow("SCHEDULED_WILL_COMPLETE", DomainChargingState.Scheduled)]
    [DataRow("SCHEDULED_CANNOT_COMPLETE", DomainChargingState.Scheduled)]
    [DataRow("SCHEDULED_CHARGING_WILL_COMPLETE", DomainChargingState.Scheduled)]
    [DataRow("SCHEDULED_CHARGING_CANNOT_COMPLETE", DomainChargingState.Scheduled)]
    [DataRow("IDLE", DomainChargingState.Idle)]
    [DataRow("NOT_CHARGING", DomainChargingState.Idle)]
    [DataRow("DONE", DomainChargingState.Complete)]
    [DataRow("CHARGE_LEVEL_IS_GOOD_TO_GO", DomainChargingState.Complete)]
    [DataRow("CHARGING_COMPLETE", DomainChargingState.Complete)]
    [DataRow("FULLY_CHARGED", DomainChargingState.Complete)]
    [DataRow("DISCHARGING", DomainChargingState.Discharging)]
    [DataRow("V2H", DomainChargingState.Discharging)]
    [DataRow("V2L", DomainChargingState.Discharging)]
    [DataRow("DISCHARGING_V2H", DomainChargingState.Discharging)]
    [DataRow("DISCHARGING_V2L", DomainChargingState.Discharging)]
    [DataRow("ERROR", DomainChargingState.Fault)]
    [DataRow("FAULT", DomainChargingState.Fault)]
    [DataRow("CHARGING_ERROR", DomainChargingState.Fault)]
    public void DomainChargingStateMapsDocumentedTokens(string raw, DomainChargingState expected)
    {
        Assert.AreEqual(expected, DomainChargingStateMapping.FromRaw(raw));
    }

    [TestMethod]
    [DataRow("charging_status_v2_CHARGING", DomainChargingState.Charging)]
    [DataRow("CHARGING_STATUS_SMART_CHARGING_PAUSED", DomainChargingState.Paused)]
    [DataRow("charging_status_DONE", DomainChargingState.Complete)]
    [DataRow("  charging  ", DomainChargingState.Charging)]
    [DataRow("CHARGING_STATUS_V2_CHARGING_STATUS_FAST_CHARGING", DomainChargingState.Charging)]
    [DataRow("", DomainChargingState.Unknown)]
    [DataRow("Cable Connected Ac", DomainChargingState.Unknown)]
    public void DomainChargingStateStripsPrefixesAndLeavesUnrecognizedTokensUnknown(
        string raw, DomainChargingState expected)
    {
        Assert.AreEqual(expected, DomainChargingStateMapping.FromRaw(raw));
        Assert.AreEqual(DomainChargingState.Unknown, DomainChargingStateMapping.FromRaw(null));
    }

    [TestMethod]
    public void DomainChargingStateIsActivelyChargingOnlyForChargingStates()
    {
        Assert.IsTrue(DomainChargingState.Charging.IsActivelyCharging());
        Assert.IsTrue(DomainChargingState.SmartCharging.IsActivelyCharging());

        foreach (var state in new[]
                 {
                     DomainChargingState.Unknown, DomainChargingState.Paused, DomainChargingState.Scheduled,
                     DomainChargingState.Idle, DomainChargingState.Complete, DomainChargingState.Discharging,
                     DomainChargingState.Fault
                 })
        {
            Assert.IsFalse(state.IsActivelyCharging(), state.ToString());
        }
    }

    [TestMethod]
    public void RemainingMinutesUsesFirstPositiveEstimateInPriorityOrder()
    {
        Assert.AreEqual(20, Evaluate(Inputs(target: 20, diagnostics: 35, full: 50)).RemainingMinutes);
        Assert.AreEqual(35, Evaluate(Inputs(target: 0, diagnostics: 35, full: 50)).RemainingMinutes);
        Assert.AreEqual(45, Evaluate(Inputs(diagnostics: -5, full: 45)).RemainingMinutes);
        Assert.IsNull(Evaluate(Inputs(target: 0, diagnostics: -1)).RemainingMinutes);
    }

    [TestMethod]
    public void IsCompleteHonoursStateTargetAndDefaultThreshold()
    {
        Assert.IsTrue(Evaluate(Inputs(state: DomainChargingState.Complete)).IsComplete);
        Assert.IsTrue(Evaluate(Inputs(state: DomainChargingState.Idle, battery: 79.5, chargeTarget: 80)).IsComplete);
        Assert.IsFalse(Evaluate(Inputs(state: DomainChargingState.Idle, battery: 79.4, chargeTarget: 80)).IsComplete);
        Assert.IsTrue(Evaluate(Inputs(state: DomainChargingState.Idle, battery: 99.5)).IsComplete);
        Assert.IsFalse(Evaluate(Inputs(state: DomainChargingState.Idle, battery: 99.4)).IsComplete);
        Assert.IsFalse(Evaluate(Inputs(state: DomainChargingState.Idle)).IsComplete);
    }

    [TestMethod]
    public void EstimateIsTargetBasedFollowsTheFirstTargetEstimate()
    {
        Assert.IsTrue(Evaluate(Inputs(target: 12)).EstimateIsTargetBased);
        Assert.IsTrue(Evaluate(Inputs(diagnostics: 12)).EstimateIsTargetBased);
        Assert.IsFalse(Evaluate(Inputs(target: 0, diagnostics: 25)).EstimateIsTargetBased);
        Assert.IsFalse(Evaluate(Inputs(full: 30)).EstimateIsTargetBased);
        Assert.IsFalse(Evaluate(Inputs()).EstimateIsTargetBased);
    }

    [TestMethod]
    public void EstimatedCompletionUsesChargingThenVehicleThenFetchTimestamp()
    {
        var chargingAt = Now.AddMinutes(-1);
        var vehicleAt = Now.AddMinutes(-3);
        var fetchedAt = Now.AddMinutes(-5);

        var fromCharging = Evaluate(Inputs(target: 30, chargingReportedAt: chargingAt,
            vehicleReportedAt: vehicleAt, fetchedAt: fetchedAt));
        Assert.AreEqual(chargingAt.AddMinutes(30), fromCharging.EstimatedCompletion);

        var fromVehicle = Evaluate(Inputs(target: 30, vehicleReportedAt: vehicleAt, fetchedAt: fetchedAt));
        Assert.AreEqual(vehicleAt.AddMinutes(30), fromVehicle.EstimatedCompletion);

        var fromFetch = Evaluate(Inputs(target: 30, fetchedAt: fetchedAt));
        Assert.AreEqual(fetchedAt.AddMinutes(30), fromFetch.EstimatedCompletion);
    }

    [TestMethod]
    public void EstimatedCompletionIsNilWhenNotChargingOldOrAlreadyPast()
    {
        Assert.IsNull(Evaluate(Inputs(state: DomainChargingState.Idle, target: 30)).EstimatedCompletion);
        Assert.IsNull(Evaluate(Inputs()).EstimatedCompletion);
        Assert.IsNull(Evaluate(Inputs(
            target: 5, chargingReportedAt: Now.AddMinutes(-5))).EstimatedCompletion);
        Assert.IsNull(Evaluate(Inputs(
            target: 4, chargingReportedAt: Now.AddMinutes(-5))).EstimatedCompletion);
        Assert.IsNull(Evaluate(Inputs(
            target: 30, chargingReportedAt: Now.AddMinutes(-1),
            vehicleReportedAt: Now.AddMinutes(-16))).EstimatedCompletion);
    }

    [TestMethod]
    public void HasOldDataUsesChargingOrNormalThresholdWithStrictBoundary()
    {
        Assert.IsFalse(Evaluate(Inputs(
            state: DomainChargingState.Charging, vehicleReportedAt: Now.AddMinutes(-15))).HasOldData);
        Assert.IsTrue(Evaluate(Inputs(
            state: DomainChargingState.Charging,
            vehicleReportedAt: Now.AddMinutes(-15).AddSeconds(-1))).HasOldData);
        Assert.IsTrue(Evaluate(Inputs(
            state: DomainChargingState.SmartCharging, vehicleReportedAt: Now.AddMinutes(-16))).HasOldData);

        Assert.IsFalse(Evaluate(Inputs(
            state: DomainChargingState.Idle, vehicleReportedAt: Now.AddMinutes(-60))).HasOldData);
        Assert.IsTrue(Evaluate(Inputs(
            state: DomainChargingState.Idle,
            vehicleReportedAt: Now.AddMinutes(-60).AddSeconds(-1))).HasOldData);
    }

    [TestMethod]
    public void HasOldDataFallsBackToFetchedAtWhenVehicleReportIsAbsent()
    {
        Assert.IsFalse(Evaluate(Inputs(
            state: DomainChargingState.Idle, fetchedAt: Now.AddMinutes(-60))).HasOldData);
        Assert.IsTrue(Evaluate(Inputs(
            state: DomainChargingState.Idle, fetchedAt: Now.AddMinutes(-61))).HasOldData);
    }

    [TestMethod]
    public void IsStaleGrantsTwoMinutesAfterTheLastPoll()
    {
        Assert.IsFalse(Evaluate(Inputs(
            vehicleReportedAt: Now.AddMinutes(-30), fetchedAt: Now.AddSeconds(-119))).IsStale);
        Assert.IsTrue(Evaluate(Inputs(
            vehicleReportedAt: Now.AddMinutes(-30), fetchedAt: Now.AddSeconds(-120))).IsStale);
        Assert.IsFalse(Evaluate(Inputs(
            vehicleReportedAt: Now, fetchedAt: Now.AddSeconds(-120))).IsStale);
    }

    [TestMethod]
    public void HasFreshReadingRequiresAnUncachedDatedReadingInsideTheWindow()
    {
        Assert.IsFalse(Evaluate(Inputs()).HasFreshReading);
        Assert.IsFalse(Evaluate(Inputs(chargingReportedAt: Now, isCached: true)).HasFreshReading);
        Assert.IsFalse(Evaluate(Inputs(chargingReportedAt: Now.AddSeconds(61))).HasFreshReading);
        Assert.IsTrue(Evaluate(Inputs(chargingReportedAt: Now.AddSeconds(60))).HasFreshReading);
        Assert.IsTrue(Evaluate(Inputs(chargingReportedAt: Now.AddMinutes(-10))).HasFreshReading);
        Assert.IsFalse(Evaluate(Inputs(
            chargingReportedAt: Now.AddMinutes(-10).AddSeconds(-1))).HasFreshReading);
    }

    [TestMethod]
    public void BatteryCheckExistsOnlyForElectricDrivetrains()
    {
        Assert.IsFalse(VehicleReadiness.Checks(Readiness()).Any(check => check.Id == "battery"));
        Assert.AreEqual(1, VehicleReadiness.Checks(Readiness(hasElectricRange: true, battery: 50))
            .Count(check => check.Id == "battery"));
    }

    [TestMethod]
    public void BatteryStatusFollowsFreshnessAndTheLowThreshold()
    {
        Assert.AreEqual(ReadinessStatus.Attention, StatusFor(
            Readiness(hasElectricRange: true, battery: 15, lowBatteryThreshold: 15), "battery"));
        Assert.AreEqual(ReadinessStatus.Reported, StatusFor(
            Readiness(hasElectricRange: true, battery: 16, lowBatteryThreshold: 15), "battery"));
        Assert.AreEqual(ReadinessStatus.Unknown, StatusFor(
            Readiness(hasElectricRange: true, battery: 10, batteryAt: Now.AddMinutes(-11)), "battery"));
        Assert.AreEqual(ReadinessStatus.Unknown, StatusFor(
            Readiness(hasElectricRange: true), "battery"));
    }

    [TestMethod]
    public void FuelCheckIsReportedOnlyForFreshPresentValues()
    {
        Assert.IsFalse(VehicleReadiness.Checks(Readiness()).Any(check => check.Id == "fuel"));
        Assert.AreEqual(ReadinessStatus.Reported,
            StatusFor(Readiness(hasFuelRange: true, fuel: 8), "fuel"));
        Assert.AreEqual(ReadinessStatus.Unknown,
            StatusFor(Readiness(hasFuelRange: true), "fuel"));
        Assert.AreEqual(ReadinessStatus.Unknown,
            StatusFor(Readiness(hasFuelRange: true, fuel: 8, fuelAt: Now.AddMinutes(-11)), "fuel"));
    }

    [TestMethod]
    public void LockStatusSeparatesReportedUnlockedAndUnknown()
    {
        Assert.AreEqual(ReadinessStatus.Reported, StatusFor(Readiness(locked: true), "locks"));
        Assert.AreEqual(ReadinessStatus.Attention, StatusFor(Readiness(locked: false), "locks"));
        Assert.AreEqual(ReadinessStatus.Unknown, StatusFor(Readiness(), "locks"));
        Assert.AreEqual(ReadinessStatus.Unknown,
            StatusFor(Readiness(locked: true, locksAt: Now.AddMinutes(-11)), "locks"));
    }

    [TestMethod]
    public void OpeningsCheckIsOmittedEmptyOrClassifiedByStateAndFreshness()
    {
        Assert.IsFalse(VehicleReadiness.Checks(Readiness()).Any(check => check.Id == "openings"));
        Assert.IsFalse(VehicleReadiness.Checks(Readiness(openings: []))
            .Any(check => check.Id == "openings"));

        Assert.AreEqual(ReadinessStatus.Reported,
            StatusFor(Readiness(openings: [DomainOpeningState.Closed]), "openings"));
        Assert.AreEqual(ReadinessStatus.Reported,
            StatusFor(Readiness(openings:
                [DomainOpeningState.Closed, DomainOpeningState.Closed]), "openings"));
        Assert.AreEqual(ReadinessStatus.Attention,
            StatusFor(Readiness(openings: [DomainOpeningState.Closed, DomainOpeningState.Ajar]), "openings"));
        Assert.AreEqual(ReadinessStatus.Attention,
            StatusFor(Readiness(openings: [DomainOpeningState.Open]), "openings"));
        // A reported subset that is all closed passes as Partial, mirroring
        // NowOpeningsVerdict.PartiallyReported: unreported panels neither poison the verdict
        // into Unknown nor let it read as a complete pass. (This assertion replaced the old
        // Unknown expectation, which encoded the defect where one unreported panel hid every
        // reported one.)
        Assert.AreEqual(ReadinessStatus.Partial,
            StatusFor(Readiness(openings: [DomainOpeningState.Closed, DomainOpeningState.Unknown]), "openings"));
        Assert.AreEqual(ReadinessStatus.Partial,
            StatusFor(Readiness(openings:
            [
                DomainOpeningState.Closed, DomainOpeningState.Closed,
                DomainOpeningState.Unknown, DomainOpeningState.Unknown
            ]), "openings"));
        // Any reported open panel needs attention even when others are unreported.
        Assert.AreEqual(ReadinessStatus.Attention,
            StatusFor(Readiness(openings: [DomainOpeningState.Open, DomainOpeningState.Unknown]), "openings"));
        Assert.AreEqual(ReadinessStatus.Attention,
            StatusFor(Readiness(openings:
            [
                DomainOpeningState.Closed, DomainOpeningState.Ajar, DomainOpeningState.Unknown
            ]), "openings"));
        // Nothing reported at all stays Unknown.
        Assert.AreEqual(ReadinessStatus.Unknown,
            StatusFor(Readiness(openings: [DomainOpeningState.Unknown]), "openings"));
        Assert.AreEqual(ReadinessStatus.Unknown,
            StatusFor(Readiness(openings:
                [DomainOpeningState.Unknown, DomainOpeningState.Unknown]), "openings"));
        // Staleness still outranks every reported state, including a partial report.
        Assert.AreEqual(ReadinessStatus.Unknown,
            StatusFor(Readiness(openings: [DomainOpeningState.Open],
                openingsAt: Now.AddMinutes(-11)), "openings"));
        Assert.AreEqual(ReadinessStatus.Unknown,
            StatusFor(Readiness(openings: [DomainOpeningState.Closed, DomainOpeningState.Unknown],
                openingsAt: Now.AddMinutes(-11)), "openings"));
    }

    [TestMethod]
    public void HealthRequiresTheRawWarningsFieldBeforeTrustingTheSanitisedList()
    {
        Assert.AreEqual(ReadinessStatus.Unknown, StatusFor(Readiness(), "health"));
        Assert.AreEqual(ReadinessStatus.Unknown,
            StatusFor(Readiness(reportedWarnings: [], warnings: []), "health"));
        Assert.AreEqual(ReadinessStatus.Reported,
            StatusFor(Readiness(reportedWarnings: ["Tyre pressure"], warnings: []), "health"));
        Assert.AreEqual(ReadinessStatus.Attention,
            StatusFor(Readiness(reportedWarnings: ["Tyre pressure"], warnings: ["Tyre pressure"]), "health"));
        Assert.AreEqual(ReadinessStatus.Unknown,
            StatusFor(Readiness(reportedWarnings: ["Tyre pressure"], warnings: [],
                healthAt: Now.AddMinutes(-11)), "health"));
    }

    [TestMethod]
    public void ReadinessChecksUseStableIdsInDisplayOrder()
    {
        var checks = VehicleReadiness.Checks(Readiness(
            hasElectricRange: true,
            hasFuelRange: true,
            battery: 50,
            fuel: 50,
            locked: true,
            openings: [DomainOpeningState.Closed],
            reportedWarnings: ["Warning"],
            warnings: []));

        CollectionAssert.AreEqual(
            new[] { "battery", "fuel", "locks", "openings", "health" },
            checks.Select(check => check.Id).ToArray());
    }

    [TestMethod]
    public void ScheduleValidationRejectsTheWrongKind()
    {
        Assert.AreEqual(ScheduleValidationCode.KindMismatch,
            Validate(kind: ScheduleKind.Climate, expected: ScheduleKind.GlobalCharging));
    }

    [TestMethod]
    public void ScheduleValidationRequiresAValidStartTime()
    {
        Assert.AreEqual(ScheduleValidationCode.InvalidStart, Validate(startHour: null));
        Assert.AreEqual(ScheduleValidationCode.InvalidStart, Validate(startMinute: null));
        Assert.AreEqual(ScheduleValidationCode.InvalidStart, Validate(startHour: 24));
        Assert.AreEqual(ScheduleValidationCode.InvalidStart, Validate(startHour: -1));
        Assert.AreEqual(ScheduleValidationCode.InvalidStart, Validate(startMinute: 60));
        Assert.AreEqual(ScheduleValidationCode.InvalidStart, Validate(startMinute: -1));

        Assert.AreEqual(ScheduleValidationCode.Valid, Validate(startHour: 0, startMinute: 0));
        Assert.AreEqual(ScheduleValidationCode.Valid, Validate(startHour: 23, startMinute: 59));
    }

    [TestMethod]
    public void ScheduleValidationGlobalChargingRequiresEndTimeAndNoWeekdays()
    {
        Assert.AreEqual(ScheduleValidationCode.InvalidEnd,
            Validate(kind: ScheduleKind.GlobalCharging));
        Assert.AreEqual(ScheduleValidationCode.InvalidEnd,
            Validate(kind: ScheduleKind.GlobalCharging, endHour: 24, endMinute: 0));
        Assert.AreEqual(ScheduleValidationCode.InvalidEnd,
            Validate(kind: ScheduleKind.GlobalCharging, endHour: 10, endMinute: 60));

        Assert.AreEqual(ScheduleValidationCode.WeekdaysNotAllowed,
            Validate(kind: ScheduleKind.GlobalCharging, endHour: 17, endMinute: 0, weekdayCount: 1));
        Assert.AreEqual(ScheduleValidationCode.Valid,
            Validate(kind: ScheduleKind.GlobalCharging, endHour: 17, endMinute: 0, weekdayCount: 0));
        Assert.AreEqual(ScheduleValidationCode.Valid,
            Validate(kind: ScheduleKind.LocationCharging, weekdayCount: 3));
    }

    [TestMethod]
    public void ScheduleValidationRejectsNegativeIndex()
    {
        Assert.AreEqual(ScheduleValidationCode.NegativeIndex, Validate(index: -1));
        Assert.AreEqual(ScheduleValidationCode.Valid, Validate(index: 0));
        Assert.AreEqual(ScheduleValidationCode.Valid, Validate(index: null));
    }

    [TestMethod]
    public void ScheduleValidationReportsTheFirstFailingRule()
    {
        Assert.AreEqual(ScheduleValidationCode.KindMismatch, VehicleScheduleValidation.Validate(
            new VehicleScheduleInput(ScheduleKind.Climate, null, null, null, null, 0, -1),
            ScheduleKind.GlobalCharging));
        Assert.AreEqual(ScheduleValidationCode.InvalidStart, Validate(startHour: 99, index: -1));
        Assert.AreEqual(ScheduleValidationCode.InvalidEnd,
            Validate(kind: ScheduleKind.GlobalCharging, endHour: 99, index: -1));
        Assert.AreEqual(ScheduleValidationCode.WeekdaysNotAllowed,
            Validate(kind: ScheduleKind.GlobalCharging, endHour: 17, endMinute: 0,
                weekdayCount: 1, index: -1));
    }

    private static DepartureAssessmentInputs Departure(
        DateTimeOffset? now = null,
        DateTimeOffset? departure = null,
        double? battery = 60,
        int? chargeTarget = 80,
        bool isCached = false,
        DateTimeOffset? batteryAt = null,
        DateTimeOffset? chargingAt = null,
        bool batteryReported = true,
        bool chargingReported = true,
        DomainChargingState state = DomainChargingState.Charging,
        DomainChargerConnection connection = DomainChargerConnection.Connected,
        int? powerWatts = 5000,
        int? targetMinutes = 20,
        int? diagnosticsMinutes = null,
        int? fullMinutes = 90)
    {
        var instant = now ?? Now;
        return new DepartureAssessmentInputs(instant, departure ?? instant.AddMinutes(30),
            battery, chargeTarget, isCached,
            batteryReported ? batteryAt ?? instant : null,
            chargingReported ? chargingAt ?? instant : null,
            state, connection, powerWatts, targetMinutes, diagnosticsMinutes, fullMinutes);
    }

    [TestMethod]
    public void DepartureAssessmentUsesTargetEstimateWhenItFinishesBeforeDeparture()
    {
        var result = VehicleReadiness.AssessDeparture(Departure());
        Assert.AreEqual(DepartureAssessmentCode.FinishesBeforeDeparture, result.Code);
        Assert.AreEqual(ChargingEstimateDestinationCode.TargetPercentage, result.EstimateDestination);

        // Completion exactly at departure still counts as before departure.
        Assert.AreEqual(DepartureAssessmentCode.FinishesBeforeDeparture,
            VehicleReadiness.AssessDeparture(Departure(departure: Now.AddMinutes(20))).Code);
    }

    [TestMethod]
    public void DepartureAssessmentUsesFullEstimateWhenItFinishesAfterDeparture()
    {
        var result = VehicleReadiness.AssessDeparture(Departure(targetMinutes: null));
        Assert.AreEqual(DepartureAssessmentCode.FinishesAfterDeparture, result.Code);
        Assert.AreEqual(ChargingEstimateDestinationCode.FullCharge, result.EstimateDestination);

        // A present zero target estimate names the destination even though the duration falls
        // through to the diagnostic estimate.
        var diagnostics = VehicleReadiness.AssessDeparture(
            Departure(targetMinutes: 0, diagnosticsMinutes: 40, fullMinutes: 90));
        Assert.AreEqual(DepartureAssessmentCode.FinishesAfterDeparture, diagnostics.Code);
        Assert.AreEqual(ChargingEstimateDestinationCode.FullCharge, diagnostics.EstimateDestination);
    }

    [TestMethod]
    public void DepartureAssessmentRequiresAFutureDeparture()
    {
        Assert.AreEqual(DepartureAssessmentCode.FutureDepartureRequired,
            VehicleReadiness.AssessDeparture(Departure(departure: Now)).Code);
        Assert.AreEqual(DepartureAssessmentCode.FutureDepartureRequired,
            VehicleReadiness.AssessDeparture(Departure(departure: Now.AddMinutes(-1))).Code);
    }

    [TestMethod]
    public void DepartureAssessmentRequiresFreshBatteryAndTargetValues()
    {
        Assert.AreEqual(DepartureAssessmentCode.FreshBatteryAndTargetRequired,
            VehicleReadiness.AssessDeparture(Departure(battery: null)).Code);
        Assert.AreEqual(DepartureAssessmentCode.FreshBatteryAndTargetRequired,
            VehicleReadiness.AssessDeparture(Departure(chargeTarget: null)).Code);
        Assert.AreEqual(DepartureAssessmentCode.FreshBatteryAndTargetRequired,
            VehicleReadiness.AssessDeparture(Departure(batteryReported: false)).Code);
        Assert.AreEqual(DepartureAssessmentCode.FreshBatteryAndTargetRequired,
            VehicleReadiness.AssessDeparture(Departure(batteryAt: Now.AddMinutes(-11))).Code);
        Assert.AreEqual(DepartureAssessmentCode.FreshBatteryAndTargetRequired,
            VehicleReadiness.AssessDeparture(Departure(isCached: true)).Code);
    }

    [TestMethod]
    public void DepartureAssessmentStopsWhenTheTargetIsAlreadyReached()
    {
        Assert.AreEqual(DepartureAssessmentCode.TargetReached,
            VehicleReadiness.AssessDeparture(Departure(battery: 80, chargeTarget: 80)).Code);
        Assert.AreEqual(DepartureAssessmentCode.TargetReached,
            VehicleReadiness.AssessDeparture(Departure(battery: 82, chargeTarget: 80)).Code);
        Assert.AreEqual(DepartureAssessmentCode.FinishesBeforeDeparture,
            VehicleReadiness.AssessDeparture(Departure(battery: 79.9, chargeTarget: 80)).Code);
    }

    [TestMethod]
    public void DepartureAssessmentNamesTheChargingGateWithStableCodes()
    {
        Assert.AreEqual(DepartureAssessmentCode.ConnectionFault,
            VehicleReadiness.AssessDeparture(Departure(connection: DomainChargerConnection.Fault)).Code);
        Assert.AreEqual(DepartureAssessmentCode.ConnectionFault,
            VehicleReadiness.AssessDeparture(Departure(
                connection: DomainChargerConnection.Fault, state: DomainChargingState.Fault)).Code);
        Assert.AreEqual(DepartureAssessmentCode.CableDisconnected,
            VehicleReadiness.AssessDeparture(Departure(connection: DomainChargerConnection.Disconnected)).Code);
        Assert.AreEqual(DepartureAssessmentCode.ChargingFault,
            VehicleReadiness.AssessDeparture(Departure(state: DomainChargingState.Fault)).Code);
        Assert.AreEqual(DepartureAssessmentCode.SmartChargingPaused,
            VehicleReadiness.AssessDeparture(Departure(state: DomainChargingState.Paused)).Code);
        Assert.AreEqual(DepartureAssessmentCode.ChargingScheduled,
            VehicleReadiness.AssessDeparture(Departure(state: DomainChargingState.Scheduled)).Code);
        Assert.AreEqual(DepartureAssessmentCode.IdleWithCableConnected,
            VehicleReadiness.AssessDeparture(Departure(state: DomainChargingState.Idle)).Code);
        // Power appears only in the explanation Swift gives when charging is not active. A live
        // charge with an estimate still finishes, whether or not this reading confirms power.
        Assert.AreEqual(DepartureAssessmentCode.FinishesBeforeDeparture,
            VehicleReadiness.AssessDeparture(Departure(powerWatts: null)).Code);
        Assert.AreEqual(DepartureAssessmentCode.FinishesBeforeDeparture,
            VehicleReadiness.AssessDeparture(Departure(powerWatts: 1)).Code);
    }

    [TestMethod]
    public void DepartureAssessmentRejectsStaleChargingEstimates()
    {
        Assert.AreEqual(DepartureAssessmentCode.ChargingEstimateUnavailable,
            VehicleReadiness.AssessDeparture(Departure(chargingAt: Now.AddMinutes(-11))).Code);
        Assert.AreEqual(DepartureAssessmentCode.ChargingEstimateUnavailable,
            VehicleReadiness.AssessDeparture(Departure(chargingReported: false)).Code);
        Assert.AreEqual(DepartureAssessmentCode.ChargingEstimateUnavailable,
            VehicleReadiness.AssessDeparture(Departure(
                targetMinutes: 0, diagnosticsMinutes: -1, fullMinutes: 0)).Code);
    }

    [TestMethod]
    public void DepartureAssessmentRefusesEstimatesThatAlreadyFinished()
    {
        Assert.AreEqual(DepartureAssessmentCode.EstimateNeedsNewReading,
            VehicleReadiness.AssessDeparture(Departure(
                chargingAt: Now.AddMinutes(-10), targetMinutes: 1)).Code);
    }
}
