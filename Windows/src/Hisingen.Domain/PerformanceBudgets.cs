namespace Hisingen.Domain;

/// <summary>Stable surface identifiers shared by the budget contract and its reports.</summary>
public static class BudgetSurface
{
    public const string ColdStart = "cold_start";
    public const string WarmPanel = "warm_panel";
    public const string IdleCpu = "idle_cpu";
    public const string IdleMemory = "idle_memory";
    public const string ActiveMemory = "active_memory";
    public const string HistoryQuery = "history_query";
    public const string SoakDuration = "soak_duration";
}

/// <summary>Stable reason codes. Callers compare these constants, not prose.</summary>
public static class BudgetReasonCodes
{
    public const string WithinBudget = "within_budget";
    public const string WithinTolerance = "within_tolerance";
    public const string ExceedsBudget = "exceeds_budget";
    public const string BelowMinimum = "below_minimum";
    public const string MissingMeasurement = "missing_measurement";
    public const string InvalidMeasurement = "invalid_measurement";
    public const string UnknownSurface = "unknown_surface";
    public const string IncompleteMeasurements = "incomplete_measurements";
    public const string PhysicalHostPending = "physical_host_pending";
    public const string BudgetsExceeded = "budgets_exceeded";
    public const string GatesSatisfied = "gates_satisfied";
}

/// <summary>Maximum budgets are ceilings; the soak is a required minimum duration.</summary>
public enum BudgetDirection
{
    Maximum,
    Minimum
}

/// <summary>NotMeasured is the zero value, so an unset result cannot read as a pass.</summary>
public enum BudgetStatus
{
    NotMeasured,
    Pass,
    Fail
}

/// <summary>The evidence attached to a report. Pending is the zero value for safety.</summary>
public enum PerformanceEvidenceState
{
    Pending,
    PhysicalHostVerified
}

/// <summary>One surface's limit, absolute noise allowance, direction and unit.</summary>
public readonly record struct BudgetSpec(
    string Name,
    double Limit,
    double Tolerance,
    BudgetDirection Direction,
    string Unit)
{
    /// <summary>The last value that still passes, including the tolerance band.</summary>
    public double AcceptedBoundary => Direction == BudgetDirection.Minimum
        ? Limit - Tolerance
        : Limit + Tolerance;
}

/// <summary>
/// The Windows targets from the test strategy. This type holds limits only; measurements are
/// supplied separately and are never derived from the limits.
/// </summary>
public sealed record PerformanceBudget(
    double ColdStartSeconds,
    double WarmPanelMilliseconds,
    double IdleCpuPercent,
    double IdleMemoryMegabytes,
    double ActiveMemoryMegabytes,
    double HistoryQueryMilliseconds,
    double SoakDurationHours,
    double ToleranceFraction = 0.01)
{
    public static PerformanceBudget Shipped { get; } = new(2, 150, 0.5, 100, 200, 100, 24);

    public IReadOnlyList<BudgetSpec> Surfaces => new[]
    {
        new BudgetSpec(BudgetSurface.ColdStart, ColdStartSeconds,
            ColdStartSeconds * ToleranceFraction, BudgetDirection.Maximum, "s"),
        new BudgetSpec(BudgetSurface.WarmPanel, WarmPanelMilliseconds,
            WarmPanelMilliseconds * ToleranceFraction, BudgetDirection.Maximum, "ms"),
        new BudgetSpec(BudgetSurface.IdleCpu, IdleCpuPercent,
            IdleCpuPercent * ToleranceFraction, BudgetDirection.Maximum, "%"),
        new BudgetSpec(BudgetSurface.IdleMemory, IdleMemoryMegabytes,
            IdleMemoryMegabytes * ToleranceFraction, BudgetDirection.Maximum, "MB"),
        new BudgetSpec(BudgetSurface.ActiveMemory, ActiveMemoryMegabytes,
            ActiveMemoryMegabytes * ToleranceFraction, BudgetDirection.Maximum, "MB"),
        new BudgetSpec(BudgetSurface.HistoryQuery, HistoryQueryMilliseconds,
            HistoryQueryMilliseconds * ToleranceFraction, BudgetDirection.Maximum, "ms"),
        new BudgetSpec(BudgetSurface.SoakDuration, SoakDurationHours,
            SoakDurationHours * ToleranceFraction, BudgetDirection.Minimum, "h")
    };

    public BudgetSpec? Find(string name)
    {
        foreach (var spec in Surfaces)
        {
            if (spec.Name == name)
            {
                return spec;
            }
        }

        return null;
    }
}

/// <summary>The comparison of one supplied measurement against one surface of the budget.</summary>
public readonly record struct BudgetResult(
    string Name,
    BudgetStatus Status,
    string ReasonCode,
    double? Measured,
    double? Limit,
    double? Tolerance,
    BudgetDirection Direction,
    string Unit);

/// <summary>
/// Compares measurements against the contract. A null or non-finite measurement is recorded as
/// NotMeasured: no default, budget value or placeholder is ever substituted for a reading.
/// </summary>
public static class BudgetEvaluator
{
    public static BudgetResult Evaluate(string name, double? measured, PerformanceBudget budget)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(budget);

        if (budget.Find(name) is not { } spec)
        {
            return new BudgetResult(
                name, BudgetStatus.NotMeasured, BudgetReasonCodes.UnknownSurface,
                measured, null, null, BudgetDirection.Maximum, string.Empty);
        }

        if (measured is null)
        {
            return new BudgetResult(
                name, BudgetStatus.NotMeasured, BudgetReasonCodes.MissingMeasurement,
                null, spec.Limit, spec.Tolerance, spec.Direction, spec.Unit);
        }

        if (!double.IsFinite(measured.Value))
        {
            return new BudgetResult(
                name, BudgetStatus.NotMeasured, BudgetReasonCodes.InvalidMeasurement,
                null, spec.Limit, spec.Tolerance, spec.Direction, spec.Unit);
        }

        if (spec.Direction == BudgetDirection.Minimum)
        {
            if (measured.Value >= spec.Limit)
            {
                return Pass(name, measured, spec, BudgetReasonCodes.WithinBudget);
            }

            return measured.Value >= spec.AcceptedBoundary
                ? Pass(name, measured, spec, BudgetReasonCodes.WithinTolerance)
                : new BudgetResult(name, BudgetStatus.Fail, BudgetReasonCodes.BelowMinimum,
                    measured, spec.Limit, spec.Tolerance, spec.Direction, spec.Unit);
        }

        if (measured.Value <= spec.Limit)
        {
            return Pass(name, measured, spec, BudgetReasonCodes.WithinBudget);
        }

        return measured.Value <= spec.AcceptedBoundary
            ? Pass(name, measured, spec, BudgetReasonCodes.WithinTolerance)
            : new BudgetResult(name, BudgetStatus.Fail, BudgetReasonCodes.ExceedsBudget,
                measured, spec.Limit, spec.Tolerance, spec.Direction, spec.Unit);
    }

    private static BudgetResult Pass(string name, double? measured, BudgetSpec spec, string reasonCode) =>
        new(name, BudgetStatus.Pass, reasonCode, measured, spec.Limit, spec.Tolerance,
            spec.Direction, spec.Unit);
}

/// <summary>
/// Per-surface results plus the conditions under which they were taken. Gates need every
/// contract surface measured and passing on the physical host with the documented dataset.
/// </summary>
public sealed record BudgetReport(
    PerformanceBudget Budget,
    IReadOnlyList<BudgetResult> Results,
    PerformanceEvidenceState Evidence = PerformanceEvidenceState.Pending)
{
    public bool AllMeasured => Budget.Surfaces.All(spec =>
        Results.Any(result => result.Name == spec.Name && result.Status != BudgetStatus.NotMeasured));

    public bool AreGatesSatisfied =>
        Evidence == PerformanceEvidenceState.PhysicalHostVerified
        && AllMeasured
        && Results.Count > 0
        && Results.All(result => result.Status == BudgetStatus.Pass);

    public string GateReasonCode
    {
        get
        {
            if (Evidence != PerformanceEvidenceState.PhysicalHostVerified)
            {
                return BudgetReasonCodes.PhysicalHostPending;
            }

            if (!AllMeasured || Results.Any(result => result.Status == BudgetStatus.NotMeasured))
            {
                return BudgetReasonCodes.IncompleteMeasurements;
            }

            return Results.Any(result => result.Status == BudgetStatus.Fail)
                ? BudgetReasonCodes.BudgetsExceeded
                : BudgetReasonCodes.GatesSatisfied;
        }
    }

    /// <summary>
    /// Evaluates every surface of the budget. A key that is absent from the supplied readings stays
    /// unmeasured, so a shorter dictionary cannot be presented as a complete run.
    /// </summary>
    public static BudgetReport Build(
        PerformanceBudget budget,
        IReadOnlyDictionary<string, double?> measurements,
        PerformanceEvidenceState evidence = PerformanceEvidenceState.Pending)
    {
        ArgumentNullException.ThrowIfNull(budget);
        ArgumentNullException.ThrowIfNull(measurements);

        var results = new List<BudgetResult>(budget.Surfaces.Count);
        foreach (var spec in budget.Surfaces)
        {
            measurements.TryGetValue(spec.Name, out var measured);
            results.Add(BudgetEvaluator.Evaluate(spec.Name, measured, budget));
        }

        return new BudgetReport(budget, results, evidence);
    }
}
