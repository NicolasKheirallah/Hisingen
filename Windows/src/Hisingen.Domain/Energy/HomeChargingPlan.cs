namespace Hisingen.Domain;

/// <summary>What a Home Assistant charging plan is asked to deliver by its deadline.</summary>
public enum HomePlanTargetKind
{
    /// <summary>Deliver this much energy through the charger by the deadline.</summary>
    AddKwh,

    /// <summary>Bring the vehicle to this battery percentage by the deadline.</summary>
    ReachPercent
}

public static class HomePlanTargetKinds
{
    public static string RawValue(this HomePlanTargetKind kind) => kind switch
    {
        HomePlanTargetKind.AddKwh => "add_kwh",
        HomePlanTargetKind.ReachPercent => "reach_percent",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static HomePlanTargetKind? FromRaw(string? raw) => raw switch
    {
        "add_kwh" => HomePlanTargetKind.AddKwh,
        "reach_percent" => HomePlanTargetKind.ReachPercent,
        _ => null
    };
}

public readonly record struct HomePlanTarget(HomePlanTargetKind Kind, double Value)
{
    public bool IsUsable => double.IsFinite(Value) && Value > 0;
}

/// <summary>The phase the Home Assistant component reports for a plan.</summary>
public enum HomePlanPhase
{
    Idle,
    Scheduled,
    Charging,
    WaitingForPower,
    Delayed,
    Holding,
    Override,
    Complete,
    Unlikely,
    Attention,
    Cancelled,
    Expired
}

public static class HomePlanPhases
{
    public static string RawValue(this HomePlanPhase phase) => phase switch
    {
        HomePlanPhase.WaitingForPower => "waiting_for_power",
        HomePlanPhase.Idle => "idle",
        HomePlanPhase.Scheduled => "scheduled",
        HomePlanPhase.Charging => "charging",
        HomePlanPhase.Delayed => "delayed",
        HomePlanPhase.Holding => "holding",
        HomePlanPhase.Override => "override",
        HomePlanPhase.Complete => "complete",
        HomePlanPhase.Unlikely => "unlikely",
        HomePlanPhase.Attention => "attention",
        HomePlanPhase.Cancelled => "cancelled",
        HomePlanPhase.Expired => "expired",
        _ => throw new ArgumentOutOfRangeException(nameof(phase))
    };

    /// <summary>An unknown phase is not guessed into a real one.</summary>
    public static HomePlanPhase? FromRaw(string? raw) => raw switch
    {
        "idle" => HomePlanPhase.Idle,
        "scheduled" => HomePlanPhase.Scheduled,
        "charging" => HomePlanPhase.Charging,
        "waiting_for_power" => HomePlanPhase.WaitingForPower,
        "delayed" => HomePlanPhase.Delayed,
        "holding" => HomePlanPhase.Holding,
        "override" => HomePlanPhase.Override,
        "complete" => HomePlanPhase.Complete,
        "unlikely" => HomePlanPhase.Unlikely,
        "attention" => HomePlanPhase.Attention,
        "cancelled" => HomePlanPhase.Cancelled,
        "expired" => HomePlanPhase.Expired,
        _ => null
    };

    /// <summary>Whether the phase closes the plan record.</summary>
    public static bool IsTerminal(this HomePlanPhase phase) => phase is
        HomePlanPhase.Idle or HomePlanPhase.Complete or HomePlanPhase.Cancelled or HomePlanPhase.Expired;
}

/// <summary>One stretch the component plans to charge in, and its average price when known.</summary>
public readonly record struct HomePlannedWindow(
    DateTimeOffset Start, DateTimeOffset End, double? AveragePricePerKwh)
{
    public bool IsUsable => End > Start;
}

/// <summary>
/// A plan's state as the Home Assistant component reports it in the plan status sensor's
/// attributes. Every field that the component did not send stays null or empty; nothing here is
/// filled in from a previous plan or from a default.
/// </summary>
public sealed record HomeChargingPlanStatus
{
    public string? PlanId { get; init; }
    public HomePlanPhase Phase { get; init; } = HomePlanPhase.Idle;
    public HomePlanTarget? Target { get; init; }
    public DateTimeOffset? Deadline { get; init; }
    public IReadOnlyList<HomePlannedWindow> Windows { get; init; } = Array.Empty<HomePlannedWindow>();
    /// <summary>Null when the integration reported none; never read as zero.</summary>
    public double? DeliveredKwh { get; init; }
    public double? RemainingKwh { get; init; }
    public double? RateKw { get; init; }
    public DateTimeOffset? ExpectedFinish { get; init; }
    public double? EstimatedCost { get; init; }
    public string? Currency { get; init; }
    public string? PriceSource { get; init; }
    public bool IsHeld { get; init; }
    public bool HasOverride { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public string? Message { get; init; }
    public DateTimeOffset? UpdatedAt { get; init; }

    public bool IsTerminal => Phase.IsTerminal();
}

/// <summary>
/// The plan Hisingen last handed to Home Assistant, kept so the vehicle-side scheduler keeps
/// deferring while Home Assistant is unreachable and across a relaunch.
/// </summary>
public sealed record HomeChargingPlanRecord
{
    public required string PlanId { get; init; }
    public required string Vin { get; init; }
    public required string ChargerId { get; init; }
    public required DateTimeOffset Deadline { get; init; }
    public required DateTimeOffset SubmittedAt { get; init; }

    /// <summary>Set when Home Assistant reported the plan finished, cancelled or expired.</summary>
    public DateTimeOffset? EndedAt { get; init; }
}

public static class HomeChargingOwnership
{
    /// <summary>Home Assistant keeps ownership briefly past the deadline: the last window may
    /// still be running.</summary>
    public static readonly TimeSpan GraceAfterDeadline = TimeSpan.FromHours(1);

    /// <summary>Whether Home Assistant is running a plan for this vehicle, so the vehicle-side
    /// scheduler must wait.</summary>
    public static bool IsHomeAssistantOwned(string? vin, HomeChargingPlanRecord? record, DateTimeOffset now)
    {
        if (record is null || record.EndedAt is not null || string.IsNullOrWhiteSpace(vin)
            || !string.Equals(record.Vin, vin, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return now < record.Deadline + GraceAfterDeadline;
    }

    /// <summary>The record after a status report: a terminal phase closes it, and a status for a
    /// different plan id never closes this one.</summary>
    public static HomeChargingPlanRecord? Updated(
        HomeChargingPlanRecord? record, HomeChargingPlanStatus? status, DateTimeOffset now)
    {
        if (record is null || record.EndedAt is not null || status is null)
        {
            return record;
        }

        if (status.PlanId is { Length: > 0 } reported)
        {
            if (!string.Equals(reported, record.PlanId, StringComparison.Ordinal))
            {
                return record;
            }
        }
        else if (status.UpdatedAt is not { } updatedAt || updatedAt < record.SubmittedAt)
        {
            // A status with no plan id is only trusted when it was written after the submission;
            // an older one is the sensor still showing the previous plan.
            return record;
        }

        return status.IsTerminal ? record with { EndedAt = now } : record;
    }
}

/// <summary>Why a Home Assistant plan call did not produce a usable answer.</summary>
public enum HomeChargingPlanFailure
{
    /// <summary>The paired charger is not a Home Assistant charger, which is the only kind that
    /// runs plans.</summary>
    NeedsHomeAssistant,

    /// <summary>The plan belongs to another vehicle or charger than the one paired.</summary>
    NotPaired,

    /// <summary>Home Assistant has no <c>hisingen_home_charging</c> component installed.</summary>
    ComponentNotInstalled,

    /// <summary>Home Assistant could not be reached, or the answer was transient.</summary>
    Unreachable,

    /// <summary>Home Assistant understood the call and refused it.</summary>
    Rejected,

    /// <summary>The service answered, but not with a plan status this app can read.</summary>
    MalformedResponse
}
