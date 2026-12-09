namespace Hisingen.Domain;

/// <summary>How the electricity rate behind every charge-cost figure is chosen.</summary>
public enum ElectricityRateMode
{
    Fixed,
    Automatic
}

/// <summary>
/// Everything needed to turn a stored spot cost into the figure on the bill. The conversion is
/// affine in the spot price, so history stores the raw market cost once and every display
/// re-derives the billed cost: changing the markup re-prices past sessions.
/// </summary>
/// <remarks>
/// Retail price per kWh = (spot + markup + other charges) x VAT. Spot prices exclude VAT, energy
/// tax and grid fees; the markup and whatever tax and grid fees are counted come in as ore/kWh as
/// written on an invoice.
/// </remarks>
public readonly record struct ElectricityRatePolicy(
    ElectricityRateMode Mode,
    double MarkupOrePerKwh,
    double OtherChargesOrePerKwh,
    bool IncludesVAT)
{
    /// <summary>Swedish VAT on electricity, applied to the whole retail price.</summary>
    public const double VatMultiplier = 1.25;

    public bool IsAutomatic => Mode == ElectricityRateMode.Automatic;

    /// <summary>Per-kWh amount added to the spot price, in SEK, before VAT.</summary>
    private double AddersSek => (MarkupOrePerKwh + OtherChargesOrePerKwh) / 100;

    private double Vat => IncludesVAT ? VatMultiplier : 1;

    /// <summary>SEK/kWh paid for energy drawn at a given spot price.</summary>
    public double RetailPrice(double spotSekPerKwh) => (spotSekPerKwh + AddersSek) * Vat;

    /// <summary>SEK/kWh paid for energy drawn at a given spot price, with the grid company's
    /// transfer fee added once for the slot's own span. The grid fee is already VAT-inclusive, so
    /// it is added after the retail calculation rather than inside it.</summary>
    public double RetailPrice(double spotSekPerKwh, GridTariff tariff, DateTimeOffset from, DateTimeOffset to) =>
        RetailPrice(spotSekPerKwh) + tariff.AverageFeePerKwh(from, to);

    /// <summary>SEK for a session whose energy cost at raw spot prices is <paramref name="spotCost"/>.</summary>
    public double RetailCost(double spotCost, double energyKwh) => (spotCost + energyKwh * AddersSek) * Vat;

    /// <summary>SEK for a session with the grid transfer fee included over its real span.</summary>
    public double RetailCost(
        double spotCost, double energyKwh, GridTariff tariff, DateTimeOffset from, DateTimeOffset to) =>
        RetailCost(spotCost, energyKwh) + energyKwh * tariff.AverageFeePerKwh(from, to);
}

/// <summary>A session's resolved cost and whether it had to fall back to the fixed tariff.</summary>
public readonly record struct ResolvedCost(double Amount, bool UsedFallback);

/// <summary>Energy and cost attribution shared by charging and trip figures.</summary>
public static class EnergyPricing
{
    /// <summary>
    /// The charger's metered cost is the wall-side figure the bill sees, so it outranks every
    /// battery-side estimate. Otherwise automatic mode prices from the stored market cost, a
    /// session the spot series never covered keeps its stored or tariff figure, and only a session
    /// with no price of its own falls back to the fixed tariff (reported through
    /// <see cref="ResolvedCost.UsedFallback"/>).
    /// </summary>
    public static ResolvedCost ResolveCost(
        ElectricityRatePolicy policy,
        double? wallboxCost,
        bool hasWallbox,
        double? spotCost,
        double energyKwh,
        double? storedCost,
        double? tariffPricePerKwh,
        double fallbackPricePerKwh,
        ChargingSessionPlace place = ChargingSessionPlace.Home,
        bool costManuallyEdited = false)
    {
        // A reader-entered cost or tariff is a deliberate correction, so it outranks the charger's
        // measured total as well as every automatic figure.
        if (costManuallyEdited)
        {
            if (storedCost is { } manual)
            {
                return new ResolvedCost(manual, false);
            }

            if (tariffPricePerKwh is { } manualTariff)
            {
                return new ResolvedCost(manualTariff * energyKwh, false);
            }
        }

        if (wallboxCost is { } measured)
        {
            return new ResolvedCost(measured, false);
        }

        // A charger-only session whose cost could not be completed: zero, not a guess.
        if (hasWallbox && energyKwh <= 0)
        {
            return new ResolvedCost(0, true);
        }

        if (OwnSessionCost(policy, place, spotCost, energyKwh, storedCost, tariffPricePerKwh) is { } own)
        {
            return new ResolvedCost(own, false);
        }

        return new ResolvedCost(fallbackPricePerKwh * energyKwh, true);
    }

    private static double? OwnSessionCost(
        ElectricityRatePolicy policy,
        ChargingSessionPlace place,
        double? spotCost,
        double energyKwh,
        double? storedCost,
        double? tariffPricePerKwh)
    {
        // Automatic spot pricing is a home-charging contract; a public session is someone else's
        // meter and keeps its own stored or tariff figure.
        if (place == ChargingSessionPlace.Home && policy.IsAutomatic && spotCost is { } spot)
        {
            return policy.RetailCost(spot, energyKwh);
        }

        if (storedCost is { } stored)
        {
            return stored;
        }

        return tariffPricePerKwh is { } tariff ? tariff * energyKwh : null;
    }
}

/// <summary>
/// What a trip costs to drive, from the same rate policy the charging figures use. A trip has no
/// stored cost to resolve, only energy the car burned between two odometer readings; any input
/// that cannot be supplied honestly stays null rather than becoming an estimate.
/// </summary>
public static class TripCost
{
    /// <summary>Lower and upper end of the plausible reported-consumption band, inclusive.</summary>
    public const double MinPlausibleConsumptionKwhPer100Km = 2.0;
    public const double MaxPlausibleConsumptionKwhPer100Km = 60.0;

    /// <summary>
    /// Energy a trip used. Consumption outside the plausible band is a misread, not an economy
    /// figure, and is dropped the same way the efficiency chart drops it.
    /// </summary>
    public static double? EnergyKwh(double distanceKm, double? consumptionKwhPer100Km)
    {
        if (!(distanceKm > 0) || consumptionKwhPer100Km is not { } consumption ||
            !double.IsFinite(consumption) ||
            consumption < MinPlausibleConsumptionKwhPer100Km ||
            consumption > MaxPlausibleConsumptionKwhPer100Km)
        {
            return null;
        }

        return distanceKm * consumption / 100;
    }

    public static double? Cost(double? energyKwh, double? pricePerKwh)
    {
        if (energyKwh is not { } energy || !(energy > 0) || !double.IsFinite(energy) ||
            pricePerKwh is not { } price || !(price > 0) || !double.IsFinite(price))
        {
            return null;
        }

        return energy * price;
    }
}
