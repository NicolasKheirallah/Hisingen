using Hisingen.Domain;
using Hisingen.Persistence.Preferences;

namespace Hisingen.App.Platform;

/// <summary>Builds the shared readout policy from saved language, clock and distance choices.</summary>
public static class AppDisplayPreferences
{
    public static ResolvedHomeTimeZone ResolveHomeTimeZone(PreferencesStore? preferences) =>
        ResolvedHomeTimeZone.From(CreateFormatPolicy(preferences).HomeZone);

    public static FormatPolicy CreateFormatPolicy(PreferencesStore? preferences) =>
        CreateFormatPolicy(preferences, LocaleCatalog.Resolve(AppLanguage.EffectiveLanguageTag));

    /// <summary>The same mapping with an explicit locale, for tests and callers without WinRT.</summary>
    public static FormatPolicy CreateFormatPolicy(PreferencesStore? preferences, LocaleInfo locale)
    {
        var distance = preferences?.Get(PreferenceKeys.DistanceUnit) == "miles"
            ? global::Hisingen.Domain.DistanceUnit.Miles
            : global::Hisingen.Domain.DistanceUnit.Kilometers;
        var clock = preferences?.Get(PreferenceKeys.TimeFormat) == "12h"
            ? ClockCycle.TwelveHour
            : ClockCycle.TwentyFourHour;
        var temperature = preferences?.Get(PreferenceKeys.TemperatureUnit) == "fahrenheit"
            ? TemperatureUnitKind.Fahrenheit
            : TemperatureUnitKind.Celsius;

        return new FormatPolicy(
            locale,
            DistanceUnit: distance,
            TemperatureUnit: temperature,
            Clock: clock,
            ClockOverride: true,
            FuelVolume: ConsumptionUnits.FuelVolume(preferences?.Get(PreferenceKeys.FuelVolumeUnit)),
            FuelEconomy: ConsumptionUnits.FuelEconomy(preferences?.Get(PreferenceKeys.FuelEconomyUnit)),
            Consumption: ConsumptionUnits.EnergyConsumption(preferences?.Get(PreferenceKeys.EnergyConsumptionUnit)),
            Pressure: PressureUnitExtensions.Parse(preferences?.Get(PreferenceKeys.TyrePressureUnit)));
    }
}
