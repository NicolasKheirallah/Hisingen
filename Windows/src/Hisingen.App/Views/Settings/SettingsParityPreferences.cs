using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;

namespace Hisingen.App.Views.Settings;

/// <summary>
/// Settings-only descriptors and codecs that arrived after the first Windows preferences slice.
/// Secrets never live here: the direct-charger accounts and provider keys use protected storage.
/// </summary>
internal static class SettingsParityPreferences
{
    /// <summary>The macOS key for the sign-out erase switch. The old Windows spelling is an alias.</summary>
    public static readonly PreferenceDescriptor<bool> EraseHistoryOnSignOut =
        new(RenamedSettings.EraseHistoryOnSignOutKey, false, value => value, transferable: false);

    /// <summary>
    /// The reader's fleet order. macOS stores normalized VINs; a Windows fleet can hold the same
    /// VIN under two accounts, so the stored value is the provider, account and VIN together.
    /// </summary>
    public static readonly PreferenceDescriptor<string> GarageVehicleOrder =
        new(RenamedSettings.GarageVehicleOrderKey, "[]",
            value => string.IsNullOrWhiteSpace(value) ? "[]" : value, transferable: false);

    /// <summary>Off by default: restricted Volvo command scopes need Volvo's application approval.</summary>
    public static readonly PreferenceDescriptor<bool> RestrictedVolvoScopes =
        new("volvo_restricted_scopes_enabled", false, value => value, transferable: false);

    /// <summary>The connector account ids restored by the direct-charger construction contract.</summary>
    public static readonly IReadOnlyList<string> DirectChargerSources =
        (string[])["easee", "zaptec", "nexblue"];

    public static PreferenceDescriptor<string> DirectChargerAccount(string source) => new(
        "direct_charger_" + source + "_account", string.Empty,
        value => (value ?? string.Empty).Trim(), transferable: false);

    public static readonly PreferenceDescriptor<string> DirectChargerSource =
        new("direct_charger_source", string.Empty,
            value => value is "easee" or "zaptec" or "nexblue" ? value : string.Empty,
            transferable: false);

    /// <summary>
    /// Reads the current erase switch. A store that still only has the old key is migrated once;
    /// callers then see one value whichever spelling wrote it.
    /// </summary>
    public static bool ReadEraseHistoryOnSignOut(PreferencesStore preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (preferences.Keys(PreferenceScope.Global).Contains(EraseHistoryOnSignOut.Key, StringComparer.Ordinal))
        {
            var current = preferences.Get(EraseHistoryOnSignOut);
            // Keep the old spelling in step for host code that still reads it.
            if (preferences.Get(LegacyEraseOnSignOut) != current)
            {
                preferences.Set(LegacyEraseOnSignOut, current);
            }

            return current;
        }

        var legacy = preferences.Get(LegacyEraseOnSignOut);
        if (legacy)
        {
            preferences.Set(EraseHistoryOnSignOut, true);
        }

        return legacy;
    }

    /// <summary>
    /// Writes the current key and mirrors it into the legacy one so a build that still reads the
    /// old name keeps the same sign-out behavior during the migration window.
    /// </summary>
    public static void WriteEraseHistoryOnSignOut(PreferencesStore preferences, bool value)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        preferences.Set(EraseHistoryOnSignOut, value);
        preferences.Set(LegacyEraseOnSignOut, value);
    }

    /// <summary>Copies a value between the two spellings at startup, whichever one exists.</summary>
    public static void MigrateEraseHistoryKey(PreferencesStore preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var keys = preferences.Keys(PreferenceScope.Global);
        var hasCurrent = keys.Contains(EraseHistoryOnSignOut.Key, StringComparer.Ordinal);
        var hasLegacy = keys.Contains(LegacyEraseOnSignOut.Key, StringComparer.Ordinal);
        if (hasCurrent == hasLegacy)
        {
            return;
        }

        if (hasLegacy)
        {
            preferences.Set(EraseHistoryOnSignOut, preferences.Get(LegacyEraseOnSignOut));
        }
        else
        {
            preferences.Set(LegacyEraseOnSignOut, preferences.Get(EraseHistoryOnSignOut));
        }
    }

    public static IReadOnlyList<FleetVehicle> OrderedFleet(
        PreferencesStore preferences, IEnumerable<FleetVehicle> vehicles)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(vehicles);
        var order = ReadOrder(preferences);
        return vehicles
            .OrderBy(vehicle => order.TryGetValue(StorageKey(vehicle.Scope), out var rank) ? rank : int.MaxValue)
            .ThenBy(vehicle => vehicle.Vin, StringComparer.OrdinalIgnoreCase)
            .ThenBy(vehicle => StorageKey(vehicle.Scope), StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Moves the row at <paramref name="index"/>. The same VIN can be held by two accounts, so a
    /// caller that already knows the row passes its position rather than a VIN.
    /// </summary>
    public static void MoveFleetVehicle(
        PreferencesStore preferences, IReadOnlyList<FleetVehicle> ordered, int index, int offset)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(ordered);
        var keys = ordered.Select(vehicle => StorageKey(vehicle.Scope)).ToList();
        var target = index + offset;
        if (index < 0 || target < 0 || target >= keys.Count)
        {
            return;
        }

        (keys[index], keys[target]) = (keys[target], keys[index]);
        preferences.Set(GarageVehicleOrder, JsonSerializer.Serialize(keys));
    }

    public static void ResetFleetOrder(PreferencesStore preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        preferences.Set(GarageVehicleOrder, "[]");
    }

    private static PreferenceDescriptor<bool> LegacyEraseOnSignOut => new(
        RenamedSettings.EraseDataOnSignOutLegacyKey, false, value => value, transferable: false);

    private static Dictionary<string, int> ReadOrder(PreferencesStore preferences)
    {
        string[]? keys;
        try
        {
            keys = JsonSerializer.Deserialize<string[]>(preferences.Get(GarageVehicleOrder));
        }
        catch (JsonException)
        {
            return new Dictionary<string, int>(StringComparer.Ordinal);
        }

        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        if (keys is null)
        {
            return order;
        }

        for (var index = 0; index < keys.Length; index++)
        {
            if (!string.IsNullOrWhiteSpace(keys[index]))
            {
                order.TryAdd(keys[index], index);
            }
        }

        return order;
    }

    private static string StorageKey(TripHistoryScope scope) =>
        scope.Provider + "\u001f" + scope.AccountId + "\u001f" + scope.Vin.ToUpperInvariant();
}
