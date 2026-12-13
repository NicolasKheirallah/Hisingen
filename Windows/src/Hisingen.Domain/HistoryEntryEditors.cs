using System.Globalization;

namespace Hisingen.Domain;

public enum HistoryEditValidationCode
{
    Valid,
    MissingDate,
    FutureDate,
    InvalidVolume,
    InvalidPrice,
    InvalidOdometer,
    InvalidTitle,
    InvalidCost,
    InvalidKind
}

/// <summary>One fill-up as the reader typed it. Missing numbers stay null, never zero.</summary>
public sealed record FuelFillDraft(
    DateTimeOffset Date,
    double? Liters,
    double? PricePerLiter,
    double? OdometerKm = null,
    string? Station = null,
    string? Note = null);

/// <summary>One maintenance entry as the reader typed it.</summary>
public sealed record MaintenanceDraft(
    DateTimeOffset Date,
    MaintenanceKind Kind,
    string? Title,
    int? OdometerKm = null,
    double? Cost = null,
    string? Note = null);

/// <summary>
/// Validates reader-entered fuel and maintenance rows before they reach SQLite. Every rule is
/// pure so the dialog and the store agree on what can be saved.
/// </summary>
public static class HistoryEntryValidation
{
    public const int MaximumTitleLength = 120;
    public const int MaximumNoteLength = 500;
    public const double MaximumLiters = 500;
    public const double MaximumPricePerLiter = 1_000;
    public const int MaximumOdometerKm = 5_000_000;
    public const double MaximumCost = 10_000_000;

    public static HistoryEditValidationCode Validate(FuelFillDraft draft, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.Date == default)
        {
            return HistoryEditValidationCode.MissingDate;
        }

        if (draft.Date > now.AddDays(1))
        {
            return HistoryEditValidationCode.FutureDate;
        }

        if (draft.Liters is not { } liters || !double.IsFinite(liters) || liters <= 0 || liters > MaximumLiters)
        {
            return HistoryEditValidationCode.InvalidVolume;
        }

        if (draft.PricePerLiter is { } price
            && (!double.IsFinite(price) || price < 0 || price > MaximumPricePerLiter))
        {
            return HistoryEditValidationCode.InvalidPrice;
        }

        if (draft.OdometerKm is { } odometer
            && (!double.IsFinite(odometer) || odometer < 0 || odometer > MaximumOdometerKm))
        {
            return HistoryEditValidationCode.InvalidOdometer;
        }

        if ((draft.Station?.Length ?? 0) > MaximumTitleLength
            || (draft.Note?.Length ?? 0) > MaximumNoteLength)
        {
            return HistoryEditValidationCode.InvalidTitle;
        }

        return HistoryEditValidationCode.Valid;
    }

    public static HistoryEditValidationCode Validate(MaintenanceDraft draft, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.Date == default)
        {
            return HistoryEditValidationCode.MissingDate;
        }

        if (draft.Date > now.AddDays(1))
        {
            return HistoryEditValidationCode.FutureDate;
        }

        if (!Enum.IsDefined(draft.Kind))
        {
            return HistoryEditValidationCode.InvalidKind;
        }

        if (string.IsNullOrWhiteSpace(draft.Title)
            || draft.Title.Trim().Length > MaximumTitleLength
            || (draft.Note?.Length ?? 0) > MaximumNoteLength)
        {
            return HistoryEditValidationCode.InvalidTitle;
        }

        if (draft.OdometerKm is { } odometer
            && (odometer < 0 || odometer > MaximumOdometerKm))
        {
            return HistoryEditValidationCode.InvalidOdometer;
        }

        if (draft.Cost is { } cost
            && (!double.IsFinite(cost) || cost < 0 || cost > MaximumCost))
        {
            return HistoryEditValidationCode.InvalidCost;
        }

        return HistoryEditValidationCode.Valid;
    }

    public static string? Message(HistoryEditValidationCode code) => code switch
    {
        HistoryEditValidationCode.Valid => null,
        HistoryEditValidationCode.MissingDate => "Choose a date.",
        HistoryEditValidationCode.FutureDate => "The date cannot be in the future.",
        HistoryEditValidationCode.InvalidVolume => "Enter a volume between 0 and 500 litres.",
        HistoryEditValidationCode.InvalidPrice => "Enter a price per litre between 0 and 1,000.",
        HistoryEditValidationCode.InvalidOdometer => "Enter an odometer reading between 0 and 5,000,000 km.",
        HistoryEditValidationCode.InvalidTitle => "Enter a title and keep the note short.",
        HistoryEditValidationCode.InvalidCost => "Enter a cost between 0 and 10,000,000.",
        _ => "The entry could not be saved."
    };

    public static double? Liters(double? volume, FuelVolumeUnit unit) =>
        volume is { } value && double.IsFinite(value) && value >= 0
            ? value * unit.LitersPerUnit()
            : null;

    public static string FormatVolume(double liters, string suffix) =>
        liters.ToString("0.0", CultureInfo.InvariantCulture) + " " + suffix;
}
