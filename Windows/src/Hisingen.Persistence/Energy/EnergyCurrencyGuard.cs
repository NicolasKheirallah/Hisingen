namespace Hisingen.Persistence.Energy;

/// <summary>
/// A Tibber home can bill in its own market currency. The planner's arithmetic and the grid
/// tariff are written in the reader's currency, so a non-SEK series is either converted with an
/// explicit rate the reader supplied or refused. It is never relabelled as SEK.
/// </summary>
public static class EnergyCurrencyGuard
{
    public const string Sek = "SEK";

    /// <summary>Upper-cases a reported ISO code; an absent code stays null instead of becoming SEK.</summary>
    public static string? Normalize(string? currency) =>
        currency?.Trim().ToUpperInvariant() is { Length: > 0 } value ? value : null;

    public static bool IsSek(string? currency) =>
        string.Equals(Normalize(currency), Sek, StringComparison.Ordinal);

    /// <summary>
    /// Converts a series to SEK only when the home already bills in SEK, or when a finite,
    /// positive rate in SEK per home-currency unit is configured. A missing or invalid rate
    /// leaves <paramref name="converted"/> empty and returns false so the caller refuses the series.
    /// </summary>
    public static bool TryConvertToSek(
        IReadOnlyList<PriceSlot> slots,
        string? homeCurrency,
        double sekPerCurrencyUnit,
        out IReadOnlyList<PriceSlot> converted)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var currency = Normalize(homeCurrency);
        if (currency is null)
        {
            converted = [];
            return false;
        }

        if (currency == Sek)
        {
            converted = slots;
            return true;
        }

        if (!double.IsFinite(sekPerCurrencyUnit) || sekPerCurrencyUnit <= 0)
        {
            converted = [];
            return false;
        }

        converted = slots.Select(slot => slot with
        {
            SekPerKwh = slot.SekPerKwh * sekPerCurrencyUnit
        }).ToArray();
        return true;
    }
}
