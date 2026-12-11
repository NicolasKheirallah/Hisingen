using System;
using System.Collections.Generic;

namespace Hisingen.Domain;

/// <summary>Normalised charging states for the provider-independent domain contracts.</summary>
public enum DomainChargingState
{
    Unknown,
    Charging,
    SmartCharging,
    Paused,
    Scheduled,
    Idle,
    Complete,
    Discharging,
    Fault
}

/// <summary>Decodes the Volvo-style charging-status tokens without involving a provider.</summary>
public static class DomainChargingStateMapping
{
    private const string V2Prefix = "CHARGING_STATUS_V2_";
    private const string StatusPrefix = "CHARGING_STATUS_";

    /// <summary>Decode a raw token; a missing or unrecognized token stays unknown.</summary>
    public static DomainChargingState FromRaw(string? raw)
    {
        var key = Normalize(raw ?? string.Empty);
        return key switch
        {
            "CHARGING" or "CHARGING_TOWARDS_MIN_SOC" or "CHARGING_IS_EN_ROUTE" or "FAST_CHARGING"
                => DomainChargingState.Charging,
            "SMART_CHARGING" or "SMART_CHARGING_WILL_NOT_FINISH"
                => DomainChargingState.SmartCharging,
            "SMART_CHARGING_PAUSED" or "CHARGING_PAUSED" or "PAUSED"
                => DomainChargingState.Paused,
            "SCHEDULED" or "SCHEDULED_WILL_COMPLETE" or "SCHEDULED_CANNOT_COMPLETE"
                or "SCHEDULED_CHARGING_WILL_COMPLETE" or "SCHEDULED_CHARGING_CANNOT_COMPLETE"
                => DomainChargingState.Scheduled,
            "IDLE" or "NOT_CHARGING"
                => DomainChargingState.Idle,
            "DONE" or "CHARGE_LEVEL_IS_GOOD_TO_GO" or "CHARGING_COMPLETE" or "FULLY_CHARGED"
                => DomainChargingState.Complete,
            "DISCHARGING" or "V2H" or "V2L" or "DISCHARGING_V2H" or "DISCHARGING_V2L"
                => DomainChargingState.Discharging,
            "ERROR" or "FAULT" or "CHARGING_ERROR"
                => DomainChargingState.Fault,
            _ => DomainChargingState.Unknown
        };
    }

    private static string Normalize(string raw)
    {
        var key = raw.Trim().ToUpperInvariant();
        while (true)
        {
            // The V2 prefix contains the shorter one, so it has to be stripped first.
            if (key.StartsWith(V2Prefix, StringComparison.Ordinal))
            {
                key = key[V2Prefix.Length..];
                continue;
            }

            if (key.StartsWith(StatusPrefix, StringComparison.Ordinal))
            {
                key = key[StatusPrefix.Length..];
                continue;
            }

            return key;
        }
    }
}

public static class DomainChargingStateExtensions
{
    /// <summary>Only charging and smart charging count as active, independent of a power reading.</summary>
    public static bool IsActivelyCharging(this DomainChargingState state) =>
        state is DomainChargingState.Charging or DomainChargingState.SmartCharging;
}

/// <summary>Shared reading-age window: ten minutes old, with a sixty-second clock-skew grace.</summary>
public static class VehicleFreshness
{
    public static readonly TimeSpan MaximumAge = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan FutureGrace = TimeSpan.FromSeconds(60);

    /// <summary>A cached snapshot or an undated reading can never be fresh.</summary>
    public static bool IsFresh(DateTimeOffset? reportedAt, bool isCached, DateTimeOffset now)
    {
        if (isCached || reportedAt is not { } date)
        {
            return false;
        }

        var age = now - date;
        return age >= -FutureGrace && age <= MaximumAge;
    }
}

/// <summary>Inputs to the charging-completion calculation, supplied by the caller at a fixed instant.</summary>
public readonly record struct ChargingCompletionInputs(
    DomainChargingState ChargingState,
    int? EstimatedTimeToTargetMinutes,
    int? DiagnosticsTimeToTargetMinutes,
    int? EstimatedTimeToFullMinutes,
    double? BatteryPercentage,
    int? ChargeTargetPercentage,
    DateTimeOffset? ChargingReportedAt,
    DateTimeOffset? VehicleReportedAt,
    DateTimeOffset FetchedAt,
    bool IsCached);

/// <summary>Deterministic charging estimates and data-age answers for one reading and one instant.</summary>
public readonly record struct ChargingCompletion(ChargingCompletionInputs Inputs, DateTimeOffset Now)
{
    private static readonly TimeSpan ChargingOldDataLimit = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan NormalOldDataLimit = TimeSpan.FromHours(1);
    private static readonly TimeSpan StalePollGrace = TimeSpan.FromSeconds(120);

    /// <summary>First positive estimate, in target / diagnostic / full order.</summary>
    public int? RemainingMinutes
    {
        get
        {
            if (Inputs.EstimatedTimeToTargetMinutes is { } target && target > 0)
            {
                return target;
            }

            if (Inputs.DiagnosticsTimeToTargetMinutes is { } diagnostics && diagnostics > 0)
            {
                return diagnostics;
            }

            if (Inputs.EstimatedTimeToFullMinutes is { } full && full > 0)
            {
                return full;
            }

            return null;
        }
    }

    /// <summary>A complete state or a pack at (or just under) its target counts as done.</summary>
    public bool IsComplete
    {
        get
        {
            if (Inputs.ChargingState == DomainChargingState.Complete)
            {
                return true;
            }

            if (Inputs.BatteryPercentage is not { } battery)
            {
                return false;
            }

            return Inputs.ChargeTargetPercentage is { } target
                ? battery >= target - 0.5
                : battery >= 99.5;
        }
    }

    /// <summary>A target estimate, not a full-charge estimate, names the destination.</summary>
    public bool EstimateIsTargetBased =>
        (Inputs.EstimatedTimeToTargetMinutes ?? Inputs.DiagnosticsTimeToTargetMinutes ?? 0) > 0;

    /// <summary>The reading is old relative to the vehicle report, or the fetch when that is absent.</summary>
    public bool HasOldData
    {
        get
        {
            var timestamp = Inputs.VehicleReportedAt ?? Inputs.FetchedAt;
            var limit = Inputs.ChargingState.IsActivelyCharging() ? ChargingOldDataLimit : NormalOldDataLimit;
            return Now - timestamp > limit;
        }
    }

    /// <summary>A two-minute poll grace hides a broken connection only while the poll could still land.</summary>
    public bool IsStale => Now - Inputs.FetchedAt >= StalePollGrace && HasOldData;

    /// <summary>Whether the charging reading itself is inside the shared freshness window.</summary>
    public bool HasFreshReading =>
        VehicleFreshness.IsFresh(Inputs.ChargingReportedAt, Inputs.IsCached, Now);

    /// <summary>Base timestamp plus the remaining minutes, only while that instant is still ahead.</summary>
    public DateTimeOffset? EstimatedCompletion
    {
        get
        {
            if (!Inputs.ChargingState.IsActivelyCharging()
                || RemainingMinutes is not { } minutes || minutes <= 0
                || HasOldData)
            {
                return null;
            }

            var baseDate = Inputs.ChargingReportedAt ?? Inputs.VehicleReportedAt ?? Inputs.FetchedAt;
            var completion = baseDate.AddMinutes(minutes);
            return completion > Now ? completion : null;
        }
    }
}

/// <summary>Opening states, matching the provider's numeric report values.</summary>
public enum DomainOpeningState
{
    Unknown = 0,
    Open = 1,
    Closed = 2,
    Ajar = 3
}

/// <summary>Domain-level readiness verdicts, independent of presentation text.</summary>
public enum ReadinessStatus
{
    Reported,
    Attention,

    /// <summary>
    /// Everything reported so far passes, but the set is incomplete: some readings are still
    /// unreported, so the verdict must not read as a complete pass. Mirrors
    /// <see cref="NowOpeningsVerdict.PartiallyReported"/>; only the openings check produces it,
    /// because every other check reads a single value.
    /// </summary>
    Partial,

    Unknown
}

/// <summary>One readiness row: a stable identifier and its verdict.</summary>
public readonly record struct ReadinessCheck(string Id, ReadinessStatus Status);

/// <summary>Inputs to the readiness checks. Date fields carry the report time of each reading.</summary>
public readonly record struct VehicleReadinessInputs(
    bool HasElectricRange,
    bool HasFuelRange,
    double? BatteryPercentage,
    double? FuelLevelPercent,
    bool? IsLocked,
    IReadOnlyList<DomainOpeningState>? Openings,
    IReadOnlyList<string>? ReportedWarnings,
    IReadOnlyList<string>? Warnings,
    int LowBatteryThreshold,
    bool IsCached,
    DateTimeOffset? BatteryReportedAt,
    DateTimeOffset? FuelReportedAt,
    DateTimeOffset? LocksReportedAt,
    DateTimeOffset? OpeningsReportedAt,
    DateTimeOffset? HealthReportedAt,
    DateTimeOffset Now);

public static class VehicleReadiness
{
    /// <summary>Build the checks in display order, omitting rows the vehicle does not report.</summary>
    public static IReadOnlyList<ReadinessCheck> Checks(VehicleReadinessInputs inputs)
    {
        var checks = new List<ReadinessCheck>();

        if (inputs.HasElectricRange)
        {
            var fresh = VehicleFreshness.IsFresh(inputs.BatteryReportedAt, inputs.IsCached, inputs.Now);
            var status = fresh && inputs.BatteryPercentage is { } battery
                ? battery <= inputs.LowBatteryThreshold ? ReadinessStatus.Attention : ReadinessStatus.Reported
                : ReadinessStatus.Unknown;
            checks.Add(new ReadinessCheck("battery", status));
        }

        if (inputs.HasFuelRange)
        {
            var fresh = VehicleFreshness.IsFresh(inputs.FuelReportedAt, inputs.IsCached, inputs.Now);
            var status = fresh && inputs.FuelLevelPercent is not null
                ? ReadinessStatus.Reported
                : ReadinessStatus.Unknown;
            checks.Add(new ReadinessCheck("fuel", status));
        }

        var locksFresh = VehicleFreshness.IsFresh(inputs.LocksReportedAt, inputs.IsCached, inputs.Now);
        var locksStatus = !locksFresh || inputs.IsLocked is null
            ? ReadinessStatus.Unknown
            : inputs.IsLocked == true ? ReadinessStatus.Reported : ReadinessStatus.Attention;
        checks.Add(new ReadinessCheck("locks", locksStatus));

        if (inputs.Openings is { Count: > 0 } openings)
        {
            var fresh = VehicleFreshness.IsFresh(inputs.OpeningsReportedAt, inputs.IsCached, inputs.Now);
            // Judge the reported subset, as NowOpeningsSummary does for the Now card: a panel
            // the car never reported must not turn reported-closed panels into Unknown, and a
            // reported open panel needs attention even when others are unreported. Staleness
            // still outranks every reported state, as it does for the checks above. Locking is
            // judged by the locks row, so both all-closed verdicts collapse to Reported here.
            var verdict = NowOpeningsPresentation.Summarize(openings, inputs.IsLocked).Verdict;
            var status = !fresh
                ? ReadinessStatus.Unknown
                : verdict switch
                {
                    NowOpeningsVerdict.Open => ReadinessStatus.Attention,
                    NowOpeningsVerdict.PartiallyReported => ReadinessStatus.Partial,
                    NowOpeningsVerdict.AllClosedLocked or NowOpeningsVerdict.AllClosed =>
                        ReadinessStatus.Reported,
                    _ => ReadinessStatus.Unknown
                };
            checks.Add(new ReadinessCheck("openings", status));
        }

        var healthFresh = VehicleFreshness.IsFresh(inputs.HealthReportedAt, inputs.IsCached, inputs.Now);
        // The raw warnings field must be present and non-empty before the sanitised list can be
        // trusted; an absent or empty raw report stays unknown either way.
        var hasReportedWarnings = inputs.ReportedWarnings is { Count: > 0 };
        var warnings = inputs.Warnings ?? [];
        var healthStatus = !healthFresh || !hasReportedWarnings
            ? ReadinessStatus.Unknown
            : warnings.Count == 0 ? ReadinessStatus.Reported : ReadinessStatus.Attention;
        checks.Add(new ReadinessCheck("health", healthStatus));

        return checks;
    }

    /// <summary>
    /// Verdict for a planned departure. The guards run in the same order as the source app, and
    /// the completion instant is measured from the charging report, not from the fetch.
    /// </summary>
    public static DepartureAssessment AssessDeparture(DepartureAssessmentInputs inputs)
    {
        if (inputs.Departure <= inputs.Now)
        {
            return new DepartureAssessment(DepartureAssessmentCode.FutureDepartureRequired);
        }

        if (!VehicleFreshness.IsFresh(inputs.BatteryReportedAt, inputs.IsCached, inputs.Now)
            || inputs.BatteryPercentage is not { } battery
            || inputs.ChargeTargetPercentage is not { } target)
        {
            return new DepartureAssessment(DepartureAssessmentCode.FreshBatteryAndTargetRequired);
        }

        if (battery >= target)
        {
            return new DepartureAssessment(DepartureAssessmentCode.TargetReached);
        }

        // One completion contract serves the charging card and this verdict: it owns the freshness
        // window, the first-positive estimate order and the completion instant measured from the
        // charging report rather than from the fetch.
        var completion = new ChargingCompletion(
            new ChargingCompletionInputs(
                inputs.ChargingState,
                inputs.EstimatedTimeToTargetMinutes,
                inputs.DiagnosticsTimeToTargetMinutes,
                inputs.EstimatedTimeToFullMinutes,
                inputs.BatteryPercentage,
                inputs.ChargeTargetPercentage,
                inputs.ChargingReportedAt,
                inputs.BatteryReportedAt,
                inputs.Now,
                inputs.IsCached),
            inputs.Now);

        // A poll that has not landed for two minutes, over an old vehicle report, is a broken
        // connection rather than a live estimate.
        if (!completion.HasFreshReading || completion.IsStale)
        {
            return new DepartureAssessment(DepartureAssessmentCode.ChargingEstimateUnavailable);
        }

        if (inputs.Connection is DomainChargerConnection.Disconnected or DomainChargerConnection.Fault
            || !inputs.ChargingState.IsActivelyCharging())
        {
            return new DepartureAssessment(ChargingExplanation(inputs));
        }

        if (completion.RemainingMinutes is null || inputs.ChargingReportedAt is null)
        {
            return new DepartureAssessment(DepartureAssessmentCode.ChargingEstimateUnavailable);
        }

        if (completion.EstimatedCompletion is not { } completionAt)
        {
            return new DepartureAssessment(DepartureAssessmentCode.EstimateNeedsNewReading);
        }

        // The destination follows the first *present* target estimate, even when it is zero; the
        // duration follows the first positive one. This mirrors the source app.
        var destination = completion.EstimateIsTargetBased
            ? ChargingEstimateDestinationCode.TargetPercentage
            : ChargingEstimateDestinationCode.FullCharge;
        var verdict = completionAt <= inputs.Departure
            ? DepartureAssessmentCode.FinishesBeforeDeparture
            : DepartureAssessmentCode.FinishesAfterDeparture;
        return new DepartureAssessment(verdict, destination);
    }

    private static DepartureAssessmentCode ChargingExplanation(DepartureAssessmentInputs inputs)
    {
        // Connection defects outrank the charging-state fault, as in the source explanation.
        if (inputs.Connection == DomainChargerConnection.Fault)
        {
            return DepartureAssessmentCode.ConnectionFault;
        }

        if (inputs.ChargingState == DomainChargingState.Fault)
        {
            return DepartureAssessmentCode.ChargingFault;
        }

        if (inputs.Connection == DomainChargerConnection.Disconnected)
        {
            return DepartureAssessmentCode.CableDisconnected;
        }

        return inputs.ChargingState switch
        {
            DomainChargingState.Scheduled => DepartureAssessmentCode.ChargingScheduled,
            DomainChargingState.Paused => DepartureAssessmentCode.SmartChargingPaused,
            DomainChargingState.Complete => DepartureAssessmentCode.ChargingComplete,
            DomainChargingState.Charging or DomainChargingState.SmartCharging =>
                inputs.PowerWatts is > 0
                    ? DepartureAssessmentCode.ActiveChargingWithPower
                    : DepartureAssessmentCode.ActiveChargingWithoutPower,
            DomainChargingState.Discharging => DepartureAssessmentCode.Discharging,
            DomainChargingState.Idle => inputs.Connection == DomainChargerConnection.Connected
                ? DepartureAssessmentCode.IdleWithCableConnected
                : DepartureAssessmentCode.Idle,
            _ => DepartureAssessmentCode.UnknownChargingState
        };
    }
}

/// <summary>Charger connection states carried by the provider-independent contracts.</summary>
public enum DomainChargerConnection
{
    Connected,
    Disconnected,
    Fault,
    Unknown
}

/// <summary>
/// Stable departure verdicts. Callers map these to their own text; the codes are safe to store
/// and to compare independently of locale.
/// </summary>
public enum DepartureAssessmentCode
{
    FutureDepartureRequired,
    FreshBatteryAndTargetRequired,
    TargetReached,
    ChargingEstimateUnavailable,
    ConnectionFault,
    ChargingFault,
    CableDisconnected,
    ChargingScheduled,
    SmartChargingPaused,
    ChargingComplete,
    ActiveChargingWithPower,
    ActiveChargingWithoutPower,
    Discharging,
    IdleWithCableConnected,
    Idle,
    UnknownChargingState,
    EstimateNeedsNewReading,
    FinishesBeforeDeparture,
    FinishesAfterDeparture
}

/// <summary>The goal of a charging estimate, as a stable code rather than formatted text.</summary>
public enum ChargingEstimateDestinationCode
{
    TargetPercentage,
    /// <summary>The source names a charge target even when no percentage was reported.</summary>
    ChargeTarget,
    FullCharge
}

/// <summary>A departure verdict and, when an estimate was used, the goal it was aiming at.</summary>
public readonly record struct DepartureAssessment(
    DepartureAssessmentCode Code,
    ChargingEstimateDestinationCode? EstimateDestination = null);

/// <summary>Inputs to a departure assessment, all captured at one instant.</summary>
public readonly record struct DepartureAssessmentInputs(
    DateTimeOffset Now,
    DateTimeOffset Departure,
    double? BatteryPercentage,
    int? ChargeTargetPercentage,
    bool IsCached,
    DateTimeOffset? BatteryReportedAt,
    DateTimeOffset? ChargingReportedAt,
    DomainChargingState ChargingState,
    DomainChargerConnection Connection,
    int? PowerWatts,
    int? EstimatedTimeToTargetMinutes,
    int? DiagnosticsTimeToTargetMinutes,
    int? EstimatedTimeToFullMinutes);

public enum ScheduleKind
{
    GlobalCharging,
    LocationCharging,
    Departure,
    Climate
}

/// <summary>Stable validation outcomes; callers choose their own presentation text.</summary>
public enum ScheduleValidationCode
{
    Valid,
    KindMismatch,
    InvalidStart,
    InvalidEnd,
    WeekdaysNotAllowed,
    NegativeIndex
}

/// <summary>The schedule fields validation reads.</summary>
public readonly record struct VehicleScheduleInput(
    ScheduleKind Kind,
    int? StartHour,
    int? StartMinute,
    int? EndHour,
    int? EndMinute,
    int WeekdayCount,
    int? Index);

public static class VehicleScheduleValidation
{
    /// <summary>Validate in the same order the schedule commands reject bad input.</summary>
    public static ScheduleValidationCode Validate(VehicleScheduleInput schedule, ScheduleKind expectedKind)
    {
        if (schedule.Kind != expectedKind)
        {
            return ScheduleValidationCode.KindMismatch;
        }

        if (!IsInRange(schedule.StartHour, 0, 23) || !IsInRange(schedule.StartMinute, 0, 59))
        {
            return ScheduleValidationCode.InvalidStart;
        }

        if (schedule.Kind == ScheduleKind.GlobalCharging)
        {
            if (!IsInRange(schedule.EndHour, 0, 23) || !IsInRange(schedule.EndMinute, 0, 59))
            {
                return ScheduleValidationCode.InvalidEnd;
            }

            if (schedule.WeekdayCount != 0)
            {
                return ScheduleValidationCode.WeekdaysNotAllowed;
            }
        }

        if (schedule.Index is { } index && index < 0)
        {
            return ScheduleValidationCode.NegativeIndex;
        }

        return ScheduleValidationCode.Valid;
    }

    private static bool IsInRange(int? value, int lowerInclusive, int upperInclusive) =>
        value is { } number && number >= lowerInclusive && number <= upperInclusive;
}
