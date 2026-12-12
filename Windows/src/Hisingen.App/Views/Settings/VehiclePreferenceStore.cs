using System.Text.Json;
using Hisingen.Persistence.Preferences;

namespace Hisingen.App.Views.Settings;

/// <summary>
/// Per-VIN reads and writes for the vehicle-scoped keys from PreferenceKeys.VehicleKeys. Values
/// stay in the preferences database under the normalized VIN scope; a corrupt JSON map degrades
/// to an empty map rather than inventing a nickname, theme or specification.
/// </summary>
internal static class VehiclePreferenceStore
{
    public static string Nickname(PreferencesStore preferences, string vin) =>
        Map(preferences, SettingsPreferences.Nicknames, vin)
            .GetValueOrDefault(Key(vin), string.Empty);

    public static void SetNickname(PreferencesStore preferences, string vin, string nickname)
    {
        var map = Map(preferences, SettingsPreferences.Nicknames, vin);
        var key = Key(vin);
        if (string.IsNullOrWhiteSpace(nickname))
        {
            map.Remove(key);
        }
        else
        {
            map[key] = nickname.Trim();
        }

        WriteMap(preferences, SettingsPreferences.Nicknames, vin, map);
    }

    public static string Theme(PreferencesStore preferences, string vin) =>
        Map(preferences, SettingsPreferences.VehicleThemes, vin)
            .GetValueOrDefault(Key(vin), string.Empty);

    /// <summary>A brand-wide default between the per-car override and the global theme.</summary>
    public static string BrandTheme(PreferencesStore preferences, string provider) =>
        preferences.Get(BrandThemeKey(provider));

    public static void SetBrandTheme(PreferencesStore preferences, string provider, string rawId) =>
        preferences.Set(BrandThemeKey(provider), rawId);

    private static PreferenceDescriptor<string> BrandThemeKey(string provider) => new(
        "theme_for_" + provider.Trim().ToLowerInvariant(), string.Empty,
        value => string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim());

    public static void SetTheme(PreferencesStore preferences, string vin, string rawId)
    {
        var map = Map(preferences, SettingsPreferences.VehicleThemes, vin);
        var key = Key(vin);
        if (string.IsNullOrWhiteSpace(rawId))
        {
            map.Remove(key);
        }
        else
        {
            map[key] = rawId.Trim();
        }

        WriteMap(preferences, SettingsPreferences.VehicleThemes, vin, map);
    }

    public static bool IsDetached(PreferencesStore preferences, string vin) =>
        preferences.Get(SettingsPreferences.Detached, PreferenceScope.Vehicle(vin));

    public static void SetDetached(PreferencesStore preferences, string vin, bool detached) =>
        preferences.Set(SettingsPreferences.Detached, detached, PreferenceScope.Vehicle(vin));

    public static double? InServiceSeconds(PreferencesStore preferences, string vin)
    {
        var value = preferences.Get(SettingsPreferences.InServiceDate, PreferenceScope.Vehicle(vin));
        return value > 0 ? value : null;
    }

    public static void SetInServiceSeconds(PreferencesStore preferences, string vin, double? seconds) =>
        preferences.Set(SettingsPreferences.InServiceDate, seconds ?? 0, PreferenceScope.Vehicle(vin));

    public static (double? Capacity, double? Range) Specification(PreferencesStore preferences, string vin)
    {
        var raw = preferences.Get(SettingsPreferences.Specification, PreferenceScope.Vehicle(vin));
        if (string.IsNullOrWhiteSpace(raw) || raw == "{}")
        {
            return (null, null);
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (null, null);
            }

            static double? Number(JsonElement root, string name) =>
                root.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.Number
                && value.TryGetDouble(out var number)
                && double.IsFinite(number)
                && number > 0
                    ? number
                    : null;

            return (Number(document.RootElement, "usableBatteryCapacityKwh"),
                Number(document.RootElement, "wltpRangeKm"));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    public static void SetSpecification(
        PreferencesStore preferences, string vin, double? capacityKwh, double? rangeKm)
    {
        // A zero, negative or non-finite figure is not a reading; it is stored as unknown.
        capacityKwh = capacityKwh is > 0 && double.IsFinite(capacityKwh.Value) ? capacityKwh : null;
        rangeKm = rangeKm is > 0 && double.IsFinite(rangeKm.Value) ? rangeKm : null;
        var payload = JsonSerializer.Serialize(new Dictionary<string, double?>
        {
            ["usableBatteryCapacityKwh"] = capacityKwh,
            ["wltpRangeKm"] = rangeKm
        });
        preferences.Set(SettingsPreferences.Specification, payload, PreferenceScope.Vehicle(vin));
    }

    private static Dictionary<string, string> Map(
        PreferencesStore preferences, PreferenceDescriptor<string> descriptor, string vin)
    {
        var raw = preferences.Get(descriptor, PreferenceScope.Vehicle(vin));
        if (string.IsNullOrWhiteSpace(raw) || raw == "{}")
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(raw)
                ?? new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private static void WriteMap(
        PreferencesStore preferences,
        PreferenceDescriptor<string> descriptor,
        string vin,
        Dictionary<string, string> map) =>
        preferences.Set(descriptor, JsonSerializer.Serialize(map), PreferenceScope.Vehicle(vin));

    private static string Key(string vin) => vin.Trim().ToUpperInvariant();
}
