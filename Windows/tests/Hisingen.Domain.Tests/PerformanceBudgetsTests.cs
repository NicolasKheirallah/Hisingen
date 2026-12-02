using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class PerformanceBudgetsTests
{
    private static readonly PerformanceBudget Budget = PerformanceBudget.Shipped;

    private static Dictionary<string, double?> AllPassing() => new()
    {
        [BudgetSurface.ColdStart] = 1.8,
        [BudgetSurface.WarmPanel] = 120,
        [BudgetSurface.IdleCpu] = 0.3,
        [BudgetSurface.IdleMemory] = 80,
        [BudgetSurface.ActiveMemory] = 150,
        [BudgetSurface.HistoryQuery] = 80,
        [BudgetSurface.SoakDuration] = 24
    };

    [TestMethod]
    public void ShippedBudgetEncodesTheTestStrategyTargets()
    {
        Assert.AreEqual(2.0, Budget.ColdStartSeconds, 1e-9);
        Assert.AreEqual(150.0, Budget.WarmPanelMilliseconds, 1e-9);
        Assert.AreEqual(0.5, Budget.IdleCpuPercent, 1e-9);
        Assert.AreEqual(100.0, Budget.IdleMemoryMegabytes, 1e-9);
        Assert.AreEqual(200.0, Budget.ActiveMemoryMegabytes, 1e-9);
        Assert.AreEqual(100.0, Budget.HistoryQueryMilliseconds, 1e-9);
        Assert.AreEqual(24.0, Budget.SoakDurationHours, 1e-9);
        Assert.AreEqual(0.01, Budget.ToleranceFraction, 1e-9);
        Assert.AreEqual(7, Budget.Surfaces.Count);
    }

    [TestMethod]
    [DataRow(BudgetSurface.ColdStart, 2.0, BudgetDirection.Maximum, "s")]
    [DataRow(BudgetSurface.WarmPanel, 150.0, BudgetDirection.Maximum, "ms")]
    [DataRow(BudgetSurface.IdleCpu, 0.5, BudgetDirection.Maximum, "%")]
    [DataRow(BudgetSurface.IdleMemory, 100.0, BudgetDirection.Maximum, "MB")]
    [DataRow(BudgetSurface.ActiveMemory, 200.0, BudgetDirection.Maximum, "MB")]
    [DataRow(BudgetSurface.HistoryQuery, 100.0, BudgetDirection.Maximum, "ms")]
    [DataRow(BudgetSurface.SoakDuration, 24.0, BudgetDirection.Minimum, "h")]
    public void EachSurfaceHasTheDocumentedLimitDirectionAndUnit(
        string name, double limit, BudgetDirection direction, string unit)
    {
        var spec = Budget.Find(name);
        Assert.IsNotNull(spec);
        Assert.AreEqual(limit, spec!.Value.Limit, 1e-9);
        Assert.AreEqual(direction, spec.Value.Direction);
        Assert.AreEqual(unit, spec.Value.Unit);
    }

    [TestMethod]
    [DataRow(BudgetSurface.ColdStart, 2.0)]
    [DataRow(BudgetSurface.WarmPanel, 150.0)]
    [DataRow(BudgetSurface.IdleCpu, 0.5)]
    [DataRow(BudgetSurface.IdleMemory, 100.0)]
    [DataRow(BudgetSurface.ActiveMemory, 200.0)]
    [DataRow(BudgetSurface.HistoryQuery, 100.0)]
    [DataRow(BudgetSurface.SoakDuration, 24.0)]
    public void ExactLimitPassesWithoutTolerance(string name, double limit)
    {
        var result = BudgetEvaluator.Evaluate(name, limit, Budget);

        Assert.AreEqual(BudgetStatus.Pass, result.Status);
        Assert.AreEqual(BudgetReasonCodes.WithinBudget, result.ReasonCode);
        Assert.AreEqual(limit, result.Measured!.Value, 1e-9);
        Assert.AreEqual(limit, result.Limit!.Value, 1e-9);
    }

    [TestMethod]
    [DataRow(BudgetSurface.ColdStart)]
    [DataRow(BudgetSurface.WarmPanel)]
    [DataRow(BudgetSurface.IdleCpu)]
    [DataRow(BudgetSurface.IdleMemory)]
    [DataRow(BudgetSurface.ActiveMemory)]
    [DataRow(BudgetSurface.HistoryQuery)]
    [DataRow(BudgetSurface.SoakDuration)]
    public void MidTolerancePassesWithToleranceReason(string name)
    {
        var spec = Budget.Find(name)!.Value;
        var insideTolerance = (spec.Limit + spec.AcceptedBoundary) / 2;

        var result = BudgetEvaluator.Evaluate(name, insideTolerance, Budget);

        Assert.AreEqual(BudgetStatus.Pass, result.Status);
        Assert.AreEqual(BudgetReasonCodes.WithinTolerance, result.ReasonCode);
    }

    [TestMethod]
    [DataRow(BudgetSurface.ColdStart)]
    [DataRow(BudgetSurface.WarmPanel)]
    [DataRow(BudgetSurface.IdleCpu)]
    [DataRow(BudgetSurface.IdleMemory)]
    [DataRow(BudgetSurface.ActiveMemory)]
    [DataRow(BudgetSurface.HistoryQuery)]
    [DataRow(BudgetSurface.SoakDuration)]
    public void ToleranceBoundaryIsInclusive(string name)
    {
        var spec = Budget.Find(name)!.Value;

        var result = BudgetEvaluator.Evaluate(name, spec.AcceptedBoundary, Budget);

        Assert.AreEqual(BudgetStatus.Pass, result.Status);
        Assert.AreEqual(BudgetReasonCodes.WithinTolerance, result.ReasonCode);
        Assert.AreEqual(spec.AcceptedBoundary, result.Measured!.Value, 1e-9);
    }

    [TestMethod]
    [DataRow(BudgetSurface.ColdStart)]
    [DataRow(BudgetSurface.WarmPanel)]
    [DataRow(BudgetSurface.IdleCpu)]
    [DataRow(BudgetSurface.IdleMemory)]
    [DataRow(BudgetSurface.ActiveMemory)]
    [DataRow(BudgetSurface.HistoryQuery)]
    [DataRow(BudgetSurface.SoakDuration)]
    public void BeyondToleranceFailsWithStableReasonCode(string name)
    {
        var spec = Budget.Find(name)!.Value;
        var step = Math.Max(1e-6, spec.Limit * 1e-6);
        var outside = spec.Direction == BudgetDirection.Minimum
            ? spec.AcceptedBoundary - step
            : spec.AcceptedBoundary + step;

        var result = BudgetEvaluator.Evaluate(name, outside, Budget);

        Assert.AreEqual(BudgetStatus.Fail, result.Status);
        var expected = spec.Direction == BudgetDirection.Minimum
            ? BudgetReasonCodes.BelowMinimum
            : BudgetReasonCodes.ExceedsBudget;
        Assert.AreEqual(expected, result.ReasonCode);
    }

    [TestMethod]
    public void ToleranceIsOnePercentOfEveryLimit()
    {
        foreach (var spec in Budget.Surfaces)
        {
            Assert.AreEqual(spec.Limit * 0.01, spec.Tolerance, 1e-12, spec.Name);
        }
    }

    [TestMethod]
    public void SoakIsAMinimumSoLongerRunsStillPass()
    {
        Assert.AreEqual(BudgetStatus.Fail,
            BudgetEvaluator.Evaluate(BudgetSurface.SoakDuration, 23, Budget).Status);
        Assert.AreEqual(BudgetReasonCodes.WithinTolerance,
            BudgetEvaluator.Evaluate(BudgetSurface.SoakDuration, 23.9, Budget).ReasonCode);
        Assert.AreEqual(BudgetReasonCodes.WithinBudget,
            BudgetEvaluator.Evaluate(BudgetSurface.SoakDuration, 24, Budget).ReasonCode);
        Assert.AreEqual(BudgetStatus.Pass,
            BudgetEvaluator.Evaluate(BudgetSurface.SoakDuration, 25, Budget).Status);
    }

    [TestMethod]
    [DataRow(BudgetSurface.ColdStart)]
    [DataRow(BudgetSurface.WarmPanel)]
    [DataRow(BudgetSurface.IdleCpu)]
    [DataRow(BudgetSurface.IdleMemory)]
    [DataRow(BudgetSurface.ActiveMemory)]
    [DataRow(BudgetSurface.HistoryQuery)]
    [DataRow(BudgetSurface.SoakDuration)]
    public void MissingMeasurementIsNotMeasuredWithoutInventingAValue(string name)
    {
        var result = BudgetEvaluator.Evaluate(name, null, Budget);

        Assert.AreEqual(BudgetStatus.NotMeasured, result.Status);
        Assert.AreEqual(BudgetReasonCodes.MissingMeasurement, result.ReasonCode);
        Assert.IsNull(result.Measured);
        Assert.IsNotNull(result.Limit, "The contract limit is known even when the reading is absent.");
    }

    [TestMethod]
    public void NonFiniteMeasurementsAreNotMeasured()
    {
        foreach (var bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            var result = BudgetEvaluator.Evaluate(BudgetSurface.ColdStart, bad, Budget);

            Assert.AreEqual(BudgetStatus.NotMeasured, result.Status);
            Assert.AreEqual(BudgetReasonCodes.InvalidMeasurement, result.ReasonCode);
            Assert.IsNull(result.Measured);
        }
    }

    [TestMethod]
    public void UnknownAndBlankSurfacesAreNotMeasured()
    {
        var unknown = BudgetEvaluator.Evaluate("not_a_surface", 0.5, Budget);
        Assert.AreEqual(BudgetStatus.NotMeasured, unknown.Status);
        Assert.AreEqual(BudgetReasonCodes.UnknownSurface, unknown.ReasonCode);
        Assert.IsNull(unknown.Limit);
        Assert.IsNull(unknown.Tolerance);
        Assert.AreEqual(0.5, unknown.Measured!.Value, 1e-9);

        var blank = BudgetEvaluator.Evaluate("  ", 1, Budget);
        Assert.AreEqual(BudgetReasonCodes.UnknownSurface, blank.ReasonCode);
    }

    [TestMethod]
    public void NullInputsAreRejected()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => BudgetEvaluator.Evaluate(null!, 1, Budget));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => BudgetEvaluator.Evaluate(BudgetSurface.ColdStart, 1, null!));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => BudgetReport.Build(null!, AllPassing()));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => BudgetReport.Build(Budget, null!));
    }

    [TestMethod]
    public void ReportAggregatesEverySurfaceWhenAllAreMeasured()
    {
        var report = BudgetReport.Build(
            Budget, AllPassing(), PerformanceEvidenceState.PhysicalHostVerified);

        Assert.AreEqual(7, report.Results.Count);
        Assert.IsTrue(report.AllMeasured);
        Assert.IsTrue(report.AreGatesSatisfied);
        Assert.AreEqual(BudgetReasonCodes.GatesSatisfied, report.GateReasonCode);
        Assert.IsTrue(report.Results.All(result => result.Status == BudgetStatus.Pass));
    }

    [TestMethod]
    public void PartialMeasurementsCannotSatisfyGates()
    {
        var partial = new Dictionary<string, double?>
        {
            [BudgetSurface.ColdStart] = 1.8,
            [BudgetSurface.WarmPanel] = 120
        };

        var report = BudgetReport.Build(
            Budget, partial, PerformanceEvidenceState.PhysicalHostVerified);

        Assert.AreEqual(7, report.Results.Count);
        Assert.IsFalse(report.AllMeasured);
        Assert.IsFalse(report.AreGatesSatisfied);
        Assert.AreEqual(BudgetReasonCodes.IncompleteMeasurements, report.GateReasonCode);
        Assert.AreEqual(2, report.Results.Count(result => result.Status != BudgetStatus.NotMeasured));
        var missing = report.Results.Where(result => result.ReasonCode == BudgetReasonCodes.MissingMeasurement).ToArray();
        Assert.AreEqual(5, missing.Length);
        Assert.IsTrue(missing.All(result => result.Measured is null));
    }

    [TestMethod]
    public void EmptyMeasurementsCannotSatisfyGates()
    {
        var report = BudgetReport.Build(
            Budget, new Dictionary<string, double?>(), PerformanceEvidenceState.PhysicalHostVerified);

        Assert.IsFalse(report.AllMeasured);
        Assert.IsFalse(report.AreGatesSatisfied);
        Assert.AreEqual(BudgetReasonCodes.IncompleteMeasurements, report.GateReasonCode);
    }

    [TestMethod]
    public void PendingPhysicalHostConditionsBlockSatisfiedGates()
    {
        var report = BudgetReport.Build(
            Budget, AllPassing(), PerformanceEvidenceState.Pending);

        Assert.AreEqual(PerformanceEvidenceState.Pending, report.Evidence);
        Assert.IsTrue(report.AllMeasured);
        Assert.IsFalse(report.AreGatesSatisfied);
        Assert.AreEqual(BudgetReasonCodes.PhysicalHostPending, report.GateReasonCode);
    }

    [TestMethod]
    public void DefaultEvidenceIsPending()
    {
        var report = BudgetReport.Build(Budget, AllPassing());

        Assert.AreEqual(PerformanceEvidenceState.Pending, report.Evidence);
        Assert.IsFalse(report.AreGatesSatisfied);
        Assert.AreEqual(BudgetReasonCodes.PhysicalHostPending, report.GateReasonCode);
    }

    [TestMethod]
    public void HandBuiltPartialPassListCannotClaimSuccess()
    {
        var report = new BudgetReport(
            Budget,
            new[]
            {
                new BudgetResult(
                    BudgetSurface.ColdStart, BudgetStatus.Pass, BudgetReasonCodes.WithinBudget,
                    1.8, 2, 0.02, BudgetDirection.Maximum, "s")
            },
            PerformanceEvidenceState.PhysicalHostVerified);

        Assert.IsFalse(report.AllMeasured);
        Assert.IsFalse(report.AreGatesSatisfied);
        Assert.AreEqual(BudgetReasonCodes.IncompleteMeasurements, report.GateReasonCode);
    }

    [TestMethod]
    public void ExtraneousNotMeasuredResultBlocksGates()
    {
        var complete = BudgetReport.Build(
            Budget, AllPassing(), PerformanceEvidenceState.PhysicalHostVerified);
        var withUnknown = new BudgetReport(
            Budget,
            complete.Results.Append(new BudgetResult(
                "not_a_surface", BudgetStatus.NotMeasured, BudgetReasonCodes.UnknownSurface,
                null, null, null, BudgetDirection.Maximum, string.Empty)).ToArray(),
            PerformanceEvidenceState.PhysicalHostVerified);

        Assert.IsTrue(withUnknown.AllMeasured);
        Assert.IsFalse(withUnknown.AreGatesSatisfied);
        Assert.AreEqual(BudgetReasonCodes.IncompleteMeasurements, withUnknown.GateReasonCode);
    }

    [TestMethod]
    public void SingleFailingSurfaceBlocksGates()
    {
        var measurements = AllPassing();
        measurements[BudgetSurface.IdleMemory] = 140;

        var report = BudgetReport.Build(
            Budget, measurements, PerformanceEvidenceState.PhysicalHostVerified);

        Assert.IsTrue(report.AllMeasured);
        Assert.IsFalse(report.AreGatesSatisfied);
        Assert.AreEqual(BudgetReasonCodes.BudgetsExceeded, report.GateReasonCode);
        var idle = report.Results.Single(result => result.Name == BudgetSurface.IdleMemory);
        Assert.AreEqual(BudgetStatus.Fail, idle.Status);
        Assert.AreEqual(BudgetReasonCodes.ExceedsBudget, idle.ReasonCode);
    }
}
