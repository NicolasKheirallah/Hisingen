using System.Globalization;

namespace Hisingen.Domain;

/// <summary>
/// Whether a stored ownership assumption can produce report figures. The existing
/// <see cref="Depreciation"/> model owns the arithmetic; this is the input contract the report and
/// its editor share so neither can print a zero that reads as "this car did not lose value".
/// </summary>
public enum VehicleOwnershipValidationCode
{
    Valid,
    PurchasePriceMissing,
    PurchasePriceOutOfRange,
    PurchaseDateInFuture,
    AnnualDeclineOutOfRange
}

/// <summary>The two report fields a period report takes from the reader's own ownership figures.</summary>
public sealed record VehicleOwnershipReport(
    DepreciationFigure? Depreciation,
    string? Basis)
{
    public bool HasFigures => Depreciation is not null;
}

/// <summary>
/// The ownership input contract for the Period Report. It wraps the existing
/// <see cref="DepreciationAssumption"/> model rather than introducing a second assumption type.
/// </summary>
public static class VehicleOwnership
{
    /// <summary>Stable preference key the ownership editor and the report reader share.</summary>
    public const string PreferenceKey = "vehicle_ownership";

    /// <summary>A purchase price above this is treated as a typo rather than a car price.</summary>
    public const double MaximumPurchasePrice = 100_000_000;

    /// <summary>The future grace is one day, so a clock a few hours ahead still validates.</summary>
    public static readonly TimeSpan FuturePurchaseGrace = TimeSpan.FromDays(1);

    public static VehicleOwnershipValidationCode Validate(
        DepreciationAssumption assumption,
        DateTimeOffset now)
    {
        var clean = assumption.Sanitized;
        if (!double.IsFinite(clean.PurchasePrice) || clean.PurchasePrice <= 0)
        {
            return VehicleOwnershipValidationCode.PurchasePriceMissing;
        }

        if (clean.PurchasePrice > MaximumPurchasePrice)
        {
            return VehicleOwnershipValidationCode.PurchasePriceOutOfRange;
        }

        if (clean.PurchaseDate > now.Add(FuturePurchaseGrace))
        {
            return VehicleOwnershipValidationCode.PurchaseDateInFuture;
        }

        if (!double.IsFinite(assumption.AnnualDeclinePercent)
            || assumption.AnnualDeclinePercent < 0
            || assumption.AnnualDeclinePercent > DepreciationAssumption.MaximumAnnualDeclinePercent)
        {
            return VehicleOwnershipValidationCode.AnnualDeclineOutOfRange;
        }

        return VehicleOwnershipValidationCode.Valid;
    }

    /// <summary>
    /// The figures a report prints for one window, or an empty report when the reader has not
    /// supplied a usable assumption. The basis line names the price, date and rate that were used.
    /// </summary>
    public static VehicleOwnershipReport Report(
        DepreciationAssumption? assumption,
        ReportPeriod period,
        string currencySymbol)
    {
        if (assumption is not { } owned
            || Validate(owned, period.End) != VehicleOwnershipValidationCode.Valid)
        {
            return new VehicleOwnershipReport(null, null);
        }

        var figure = Depreciation.Figure(owned, period);
        return figure is null
            ? new VehicleOwnershipReport(null, null)
            : new VehicleOwnershipReport(figure, Depreciation.BasisText(owned, currencySymbol));
    }

    /// <summary>
    /// Applies the ownership fields to an already-built report input. This is the exact hook a
    /// report surface calls after it has collected trips, charges and maintenance.
    /// </summary>
    public static PeriodReportInput Apply(
        PeriodReportInput input,
        DepreciationAssumption? assumption)
    {
        ArgumentNullException.ThrowIfNull(input);
        var ownership = Report(assumption, input.Period, input.CurrencySymbol);
        return input with
        {
            Depreciation = ownership.Depreciation,
            DepreciationBasis = ownership.Basis
        };
    }

    /// <summary>
    /// A single reader-facing sentence for the ownership editor. It never implies a market value,
    /// because Hisingen cannot see this car's condition or local market.
    /// </summary>
    public static string BasisText(DepreciationAssumption assumption, string currencySymbol) =>
        Depreciation.BasisText(assumption, currencySymbol);

    /// <summary>Percent-of-remaining-value per year, already clamped for display.</summary>
    public static double DisplayDeclinePercent(DepreciationAssumption assumption) =>
        assumption.Sanitized.AnnualDeclinePercent;

    public static string DisplayPurchasePrice(DepreciationAssumption assumption, string currencySymbol) =>
        string.Format(
            CultureInfo.CurrentCulture,
            "{0} {1:0}",
            currencySymbol,
            assumption.Sanitized.PurchasePrice);
}
