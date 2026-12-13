namespace Hisingen.Domain;

public enum FuelVolumeUnit { Liters, GallonsUs, GallonsUk }
public enum FuelEconomyUnit { LitersPer100Km, MilesPerGallonUs, MilesPerGallonUk, KmPerLiter }
public enum EnergyConsumptionUnit { KwhPer100Km, KwhPer100Miles, MilesPerKwh }

public static class ConsumptionUnits
{
    public const double LitersPerUsGallon = 3.785411784;
    public const double LitersPerUkGallon = 4.54609;
    private const double KmPerMile = VolvoTelemetry.KilometersPerMile;

    public static string FuelVolumeKey(string? value) => value switch
    {
        "gallons" or "gallons_us" => "gallons_us",
        "gallons_uk" => "gallons_uk",
        _ => "liters"
    };

    public static string FuelEconomyKey(string? value) => value switch
    {
        "milesPerGallon" or "mpg_us" => "mpg_us",
        "mpg_uk" => "mpg_uk",
        "km_per_l" => "km_per_l",
        _ => "l_per_100km"
    };

    public static string EnergyConsumptionKey(string? value) => value switch
    {
        "milesPerKwh" or "mi_per_kwh" => "mi_per_kwh",
        "kwh_per_100mi" => "kwh_per_100mi",
        _ => "kwh_per_100km"
    };

    public static FuelVolumeUnit FuelVolume(string? key) => FuelVolumeKey(key) switch
    {
        "gallons_us" => FuelVolumeUnit.GallonsUs,
        "gallons_uk" => FuelVolumeUnit.GallonsUk,
        _ => FuelVolumeUnit.Liters
    };

    public static FuelEconomyUnit FuelEconomy(string? key) => FuelEconomyKey(key) switch
    {
        "mpg_us" => FuelEconomyUnit.MilesPerGallonUs,
        "mpg_uk" => FuelEconomyUnit.MilesPerGallonUk,
        "km_per_l" => FuelEconomyUnit.KmPerLiter,
        _ => FuelEconomyUnit.LitersPer100Km
    };

    public static EnergyConsumptionUnit EnergyConsumption(string? key) => EnergyConsumptionKey(key) switch
    {
        "mi_per_kwh" => EnergyConsumptionUnit.MilesPerKwh,
        "kwh_per_100mi" => EnergyConsumptionUnit.KwhPer100Miles,
        _ => EnergyConsumptionUnit.KwhPer100Km
    };

    public static double LitersPerUnit(this FuelVolumeUnit unit) => unit switch
    {
        FuelVolumeUnit.GallonsUs => LitersPerUsGallon,
        FuelVolumeUnit.GallonsUk => LitersPerUkGallon,
        _ => 1d
    };

    public static string Suffix(this FuelVolumeUnit unit) => unit switch
    {
        FuelVolumeUnit.GallonsUs => "US gal",
        FuelVolumeUnit.GallonsUk => "UK gal",
        _ => "L"
    };

    public static string Suffix(this FuelEconomyUnit unit) => unit switch
    {
        FuelEconomyUnit.MilesPerGallonUs => "mpg (US)",
        FuelEconomyUnit.MilesPerGallonUk => "mpg (UK)",
        FuelEconomyUnit.KmPerLiter => "km/L",
        _ => "L/100 km"
    };

    public static (double Value, string Suffix) Convert(this FuelEconomyUnit unit, double litersPer100Km) => unit switch
    {
        FuelEconomyUnit.MilesPerGallonUs => (100 / KmPerMile * LitersPerUsGallon / litersPer100Km, "mpg (US)"),
        FuelEconomyUnit.MilesPerGallonUk => (100 / KmPerMile * LitersPerUkGallon / litersPer100Km, "mpg (UK)"),
        FuelEconomyUnit.KmPerLiter => (100 / litersPer100Km, "km/L"),
        _ => (litersPer100Km, "L/100 km")
    };

    public static double Convert(this EnergyConsumptionUnit unit, double kwhPer100Km) => unit switch
    {
        EnergyConsumptionUnit.KwhPer100Miles => kwhPer100Km * KmPerMile,
        EnergyConsumptionUnit.MilesPerKwh => 100 / KmPerMile / kwhPer100Km,
        _ => kwhPer100Km
    };

    public static string Suffix(this EnergyConsumptionUnit unit) => unit switch
    {
        EnergyConsumptionUnit.KwhPer100Miles => "kWh/100 mi",
        EnergyConsumptionUnit.MilesPerKwh => "mi/kWh",
        _ => "kWh/100 km"
    };
}
