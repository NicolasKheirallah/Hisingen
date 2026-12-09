using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class OwnershipDepreciationTests
{
    private static readonly ReportPeriod December = new(
        ReportCadence.Monthly,
        new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static DepreciationAssumption Assumption(double price = 500_000, double decline = 20) =>
        new(price, new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero), decline);

    [TestMethod]
    public void AUsableAssumptionProducesFiguresAndANamedBasis()
    {
        var report = VehicleOwnership.Report(Assumption(), December, "kr");

        Assert.IsTrue(report.HasFigures);
        Assert.IsTrue(report.Depreciation!.ValueAtStart > report.Depreciation.ValueAtEnd);
        Assert.IsTrue(report.Depreciation.PeriodLoss > 0);
        StringAssert.Contains(report.Basis!, "20%");
        StringAssert.Contains(report.Basis!, "Hisingen does not estimate a market value");
    }

    [TestMethod]
    public void AMissingPriceProducesNoFiguresInsteadOfZero()
    {
        var report = VehicleOwnership.Report(Assumption(price: 0), December, "kr");

        Assert.IsFalse(report.HasFigures);
        Assert.IsNull(report.Depreciation);
        Assert.IsNull(report.Basis);
    }

    [TestMethod]
    public void ApplyFillsOnlyTheOwnershipFieldsOnAReportInput()
    {
        var input = new PeriodReportInput(
            "Car", "VIN", December, [], [], [], null, null, null, null,
            "kr", DistanceUnit.Kilometers, December.End, Redacted: true);

        var applied = VehicleOwnership.Apply(input, Assumption());

        Assert.IsTrue(applied.Depreciation is not null);
        Assert.IsTrue(applied.DepreciationBasis is not null);
        Assert.AreSame(input.Trips, applied.Trips);
        Assert.AreEqual(input.CurrencySymbol, applied.CurrencySymbol);
    }

    [TestMethod]
    public void InvalidInputsAreNamedRatherThanSilentlyClampedIntoFigures()
    {
        Assert.AreEqual(
            VehicleOwnershipValidationCode.PurchasePriceMissing,
            VehicleOwnership.Validate(Assumption(price: 0), December.End));
        Assert.AreEqual(
            VehicleOwnershipValidationCode.PurchasePriceOutOfRange,
            VehicleOwnership.Validate(Assumption(price: VehicleOwnership.MaximumPurchasePrice + 1), December.End));
        Assert.AreEqual(
            VehicleOwnershipValidationCode.PurchaseDateInFuture,
            VehicleOwnership.Validate(
                new DepreciationAssumption(
                    100_000, December.End.AddDays(30), 10),
                December.End));
        Assert.AreEqual(
            VehicleOwnershipValidationCode.AnnualDeclineOutOfRange,
            VehicleOwnership.Validate(
                new DepreciationAssumption(100_000, new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero), 75),
                December.End));
    }

    [TestMethod]
    public void AStoredAssumptionIsUsedThroughTheExistingDepreciationCalculator()
    {
        var assumption = Assumption(decline: 10);
        var expected = Depreciation.Figure(assumption, December);

        var report = VehicleOwnership.Report(assumption, December, "kr");

        Assert.AreEqual(expected!.ValueAtStart, report.Depreciation!.ValueAtStart, 1e-9);
        Assert.AreEqual(expected.ValueAtEnd, report.Depreciation.ValueAtEnd, 1e-9);
    }

    [TestMethod]
    public void TheEditorSentenceNeverClaimsAMarketValue()
    {
        var text = VehicleOwnership.BasisText(Assumption(), "kr");

        StringAssert.Contains(text, "does not estimate a market value");
        Assert.AreEqual(20, VehicleOwnership.DisplayDeclinePercent(Assumption()), 1e-9);
    }
}
