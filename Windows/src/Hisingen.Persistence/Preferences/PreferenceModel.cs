using System.Text.Json;
using System.Collections.Concurrent;
using Hisingen.Domain;

namespace Hisingen.Persistence.Preferences;

public enum PreferenceScopeKind
{
    Global = 0,
    Account = 1,
    Vehicle = 2
}

/// <summary>
/// Identifies one preferences partition. Account keys combine the provider and account so
/// two providers with the same account identifier cannot share settings. Vehicle keys are
/// normalized exactly as trip-history VINs are.
/// </summary>
public readonly record struct PreferenceScope(PreferenceScopeKind Kind, string Key)
{
    public static PreferenceScope Global => new(PreferenceScopeKind.Global, string.Empty);

    public static PreferenceScope Account(string provider, string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        return new PreferenceScope(PreferenceScopeKind.Account, $"{provider}|{accountId}");
    }

    public static PreferenceScope Vehicle(string vin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vin);
        return new PreferenceScope(PreferenceScopeKind.Vehicle, vin.Trim().ToUpperInvariant());
    }
}

/// <summary>
/// A typed preference with its authoritative default and the coercion applied to every
/// stored value. Coercion runs on both read and write so hand-edited or older values can
/// never escape the valid range.
/// </summary>
internal interface IPreferenceDescriptor
{
    string Key { get; }
    bool Transferable { get; }
    string? Normalize(string raw);
}

public sealed class PreferenceDescriptor<T> : IPreferenceDescriptor
{
    private readonly Func<T, T> coerce;

    public PreferenceDescriptor(
        string key,
        T defaultValue,
        Func<T, T> coerce,
        bool transferable = false,
        bool nonSecretIdentityKey = false)
    {
        Key = RequireKey(key, nonSecretIdentityKey);
        Default = defaultValue;
        this.coerce = coerce ?? throw new ArgumentNullException(nameof(coerce));
        Transferable = transferable;
        PreferenceDescriptorRegistry.Register(this);
    }

    public string Key { get; }
    public T Default { get; }
    public bool Transferable { get; }

    public T Coerce(T value) => coerce(value);

    string? IPreferenceDescriptor.Normalize(string raw)
    {
        try
        {
            var value = JsonSerializer.Deserialize<T>(raw);
            return value is null ? null : JsonSerializer.Serialize(Coerce(value));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string RequireKey(string key, bool nonSecretIdentityKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (!nonSecretIdentityKey && CredentialKeyDetector.IsCredentialKey(key))
        {
            throw new ArgumentException(
                $"A preference key must not name a credential: '{key}'.", nameof(key));
        }

        return key;
    }
}

internal static class PreferenceDescriptorRegistry
{
    private static readonly ConcurrentDictionary<string, IPreferenceDescriptor> Descriptors =
        new(StringComparer.Ordinal);

    public static void Register(IPreferenceDescriptor descriptor) =>
        Descriptors[descriptor.Key] = descriptor;

    public static bool TryGet(string key, out IPreferenceDescriptor descriptor) =>
        Descriptors.TryGetValue(key, out descriptor!);
}

/// <summary>
/// Defense in depth: preferences are never a credential store. Import, descriptors and
/// direct writes all refuse keys that look like secrets.
/// </summary>
public static class CredentialKeyDetector
{
    private static readonly string[] Markers =
        ["email", "password", "secret", "api_key", "session", "token", "vin", "nickname"];

    public static bool IsCredentialKey(string key) =>
        Markers.Any(marker => key.Contains(marker, StringComparison.OrdinalIgnoreCase));
}

public static class PreferenceKeys
{
    public static readonly PreferenceDescriptor<string> TimeFormat =
        new("time_format", "24h", value => value is "12h" ? "12h" : "24h", transferable: true);

    public static readonly PreferenceDescriptor<string> InterfaceLanguage =
        new("interface_language", "system", SettingsBindings.NormalizeLanguage, true);

    public static readonly PreferenceDescriptor<string> AppearanceMode =
        new("his_appearanceMode", "system", value => value is "light" or "dark" ? value : "system", true);

    public static readonly PreferenceDescriptor<string> AppTheme =
        new("app_theme", "hisingen", value => string.IsNullOrWhiteSpace(value) ? "hisingen" : value, true);

    public static readonly PreferenceDescriptor<string> PanelSize =
        new("panel_size", "standard",
            value => value is "compact" or "standard" or "wide" or "large" or "grand" ? value : "standard", true);

    /// <summary>The expanded window frame, stored as "x,y,width,height". Device-local and not
    /// transferable, like the floating panel frame.</summary>
    public static readonly PreferenceDescriptor<string> MainWindowFrame =
        new("main_window_frame_v1", string.Empty, CoerceWindowFrame);

    public static readonly PreferenceDescriptor<string> ContentDensity =
        new("content_density", "standard",
            value => value is "compact" or "standard" or "relaxed" ? value : "standard", true);

    /// <summary>Auto-show follows charging until the reader dismisses the floating panel.</summary>
    public static readonly PreferenceDescriptor<bool> FloatingChargingPanel =
        new("floating_charging_panel", false, value => value, true);

    public static readonly PreferenceDescriptor<string> DistanceUnit =
        new("distance_unit", "kilometers", value => value is "miles" ? value : "kilometers", true);

    public static readonly PreferenceDescriptor<string> FuelVolumeUnit =
        new("fuel_volume_unit", "liters", ConsumptionUnits.FuelVolumeKey, true);

    public static readonly PreferenceDescriptor<string> FuelEconomyUnit =
        new("fuel_economy_unit", "l_per_100km", ConsumptionUnits.FuelEconomyKey, true);

    public static readonly PreferenceDescriptor<string> EnergyConsumptionUnit =
        new("energy_consumption_unit", "kwh_per_100km", ConsumptionUnits.EnergyConsumptionKey, true);

    public static readonly PreferenceDescriptor<string> ChargingStats =
        new("charging_stat_order", "[]", value => ChargingStatOrder.Write(ChargingStatOrder.Read(value)), true);

    public static readonly PreferenceDescriptor<bool> TrayStatusIcon = new("tray_status_icon", true, value => value, false);
    public static readonly PreferenceDescriptor<bool> TrayVehicleTooltip = new("tray_vehicle_tooltip", true, value => value, false);
    public static readonly PreferenceDescriptor<bool> TaskbarChargingProgress = new("taskbar_charging_progress", true, value => value, false);

    public static readonly PreferenceDescriptor<string> TemperatureUnit =
        new("temperature_unit", "celsius", value => value is "fahrenheit" ? value : "celsius", true);

    public static readonly PreferenceDescriptor<string> TyrePressureUnit =
        new("pressure_unit", "kpa",
            value => value is "bar" or "bars" ? "bar"
                : value is "psi" ? "psi"
                : value is "kpa" or "kilopascals" or "kPa" ? "kpa" : "kpa", true);

    /// <summary>The render angle the image service is asked for: 1 is front three-quarter, then
    /// 2 front, 0 side, 3 rear three-quarter, 4 rear and 5 overhead, as on macOS. 100 and above
    /// name the pictures with a background.</summary>
    public static readonly PreferenceDescriptor<int> CarRenderAngle =
        new("car_render_angle", 1, value => value is >= 0 and <= 199 ? value : 1, true);

    public static readonly PreferenceDescriptor<int> NowLimitStep =
        new("now_limit_step", 5, value => value == 10 ? 10 : 5, true);

    public static readonly PreferenceDescriptor<double> ElectricityPricePerKwh =
        new("electricity_price_per_kwh", 2.0,
            value => double.IsFinite(value) && value > 0 ? value : 2.0, true);

    public static readonly PreferenceDescriptor<string> ElectricityCurrencySymbol =
        new("electricity_currency_symbol", "kr",
            value => string.IsNullOrWhiteSpace(value) || value.Length > 8 || value.Contains('\n')
                ? "kr" : value, true);

    public static readonly PreferenceDescriptor<bool> ElectricityIncludesVat =
        new("electricity_includes_vat", true, value => value, true);

    public static readonly PreferenceDescriptor<int> HistorySampleRetentionDays =
        new("history_sample_retention_days", 90,
            value => value is 30 or 90 or 180 or 365 ? value : 90, true);

    public static readonly PreferenceDescriptor<double> RemoteClimateTemperature =
        new("remote_climate_temperature_v2", 21.0,
            value => double.IsFinite(value)
                ? Math.Round(Math.Clamp(value, 16.0, 30.0) * 2, MidpointRounding.AwayFromZero) / 2
                : 21.0, true);

    // Location consent is deliberately not transferable: an archive must never grant it.
    // Redaction and private notification details do travel in the source transfer format.
    public static readonly PreferenceDescriptor<bool> PersistLocationHistory =
        new("persist_location_history", false, value => value);

    // Charging history is an explicit opt-in in the source store; the recorder checks this before
    // admitting any session or charging sample.
    public static readonly PreferenceDescriptor<bool> StoreChargingHistory =
        new("store_charging_history", false, value => value, true);

    public static readonly PreferenceDescriptor<bool> ShareVehicleLocationForWeather =
        new("share_vehicle_location_for_weather", false, value => value);

    public static readonly PreferenceDescriptor<bool> PrivacyRedactionEnabled =
        new("privacy_redaction_enabled", false, value => value, true);

    public static readonly PreferenceDescriptor<bool> PrivateNotificationDetails =
        new("private_notification_details", true, value => value, true);

    public static readonly PreferenceDescriptor<bool> RequireBiometricsForRemoteControls =
        new("require_biometrics_for_remote_controls", false, value => value);

    public static readonly PreferenceDescriptor<bool> AutomaticallyCheckForUpdates =
        new("automatically_check_for_updates", true, value => value, true);

    public static readonly PreferenceDescriptor<bool> LaunchAtLogin =
        new("launch_at_login", false, value => value, true);

    /// <summary>The data the reader lets Hisingen request. Remote commands are never stored here:
    /// they follow their own consent switch.</summary>
    public static readonly PreferenceDescriptor<string[]> EnabledDataFeatures =
        new("enabled_features_v2",
            AppFeatures.DefaultEnabled.Select(AppFeatures.Id).Order(StringComparer.Ordinal).ToArray(),
            value => AppFeatures.All.Where(feature => !AppFeatures.IsRemoteControl(feature))
                .Select(AppFeatures.Id).Where(value.Contains).Order(StringComparer.Ordinal).ToArray(),
            transferable: true);

    public static readonly PreferenceDescriptor<bool> OnboardingComplete =
        new("onboarding_complete", false, value => value, transferable: false);

    /// <summary>Explicit opt-in for unattended automation. Default off: no rule can fire until the
    /// reader turns it on. Global and non-transferable like other consent-like choices.</summary>
    public static readonly PreferenceDescriptor<bool> AutomationEnabled =
        new("automation_enabled", false, value => value, transferable: false);

    /// <summary>Onboarding choice of starter preset. Non-transferable: no archive carries it.</summary>
    public static readonly PreferenceDescriptor<string> OnboardingPreset =
        new("onboarding_preset", "none",
            value => value is "recommended" or "safe" or "remote" ? value : "none", transferable: false);

    /// <summary>Remote-control consent from onboarding. Default off (fail closed). Non-transferable, and
    /// outside every transfer prefix, so consent never travels in a settings export.</summary>
    public static readonly PreferenceDescriptor<bool> RemoteControlsConsent =
        new("consent_remote_controls", false, value => value, transferable: false);

    /// <summary>
    /// Which remote-command families the reader explicitly allowed after granting consent. The
    /// default is empty: consent alone never opts into a family. Not transferable: a settings
    /// archive must never grant remote access.
    /// </summary>
    public static readonly PreferenceDescriptor<string[]> EnabledRemoteFeatures =
        new("enabled_remote_features_v1",
            Array.Empty<string>(),
            value => AppFeatures.All.Where(AppFeatures.IsRemoteControl)
                .Select(AppFeatures.Id)
                .Where(value.Contains)
                .ToArray(),
            transferable: false);

    public static readonly PreferenceDescriptor<string> PolestarConnectionMode =
        new("polestar_connection_mode", "polestarID",
            value => value is "polestarID" or "dataPortal" or "augmented" ? value : "polestarID");

    /// <summary>The portal's daily call counter. Non-transferable: an archive must not refill a
    /// budget the account already spent. A state from an earlier UTC day refills on first use.</summary>
    public static readonly PreferenceDescriptor<PolestarQuotaBudgetState> PolestarQuotaBudget =
        new("polestar_quota_budget", default, value => value, transferable: false);

    /// <summary>The read grant's requested/granted scopes, tier and grant time. Non-transferable
    /// and non-secret: a settings archive must not imply an authorization.</summary>
    public static readonly PreferenceDescriptor<string> VolvoScopeRecord =
        new("volvo_scope_record_v1", string.Empty, value => value, transferable: false);

    // The source key names the identity-provider kind ("legacy" or "volvoID"), not a token.
    // It carries no secret and is required for Volvo scope fallback decisions.
    public static readonly PreferenceDescriptor<string> VolvoSessionIdentity =
        new("volvo_session_identity", "legacy",
            value => value is "volvoID" or "legacy" ? value : "legacy", nonSecretIdentityKey: true);

    /// <summary>Vehicle-derived mirrors that a full vehicle erase removes before reader-authored ones.</summary>
    public static readonly string[] VehicleDerivedKeys =
        ["cached_vehicle_snapshots_v1", "command_receipts_v1", "charging_baselines_v1",
         "planner_notified_window_ends_v2", "planner_window_v1"];

    /// <summary>All per-VIN keys, in erase order: derived state first, then reader-authored state.</summary>
    public static readonly string[] VehicleKeys =
    [
        .. VehicleDerivedKeys,
        "app_theme", "polestar_vehicle_nicknames_v1", "history_selected_session_v1", "history_hidden_trips_v1",
        "vehicle_in_service_dates_v1", "vehicle_specification_overrides_v1", "dismissed_software_events_v1",
        "vehicle_themes_v1", "detached_vehicles_v1", "muted_vehicle_vins_v1"
    ];

    private static readonly HashSet<string> TransferableKeys =
        new(AllDescriptors.Where(descriptor => descriptor.Transferable).Select(descriptor => descriptor.Key),
            StringComparer.Ordinal);

    private static readonly string[] TransferablePrefixes = ["notify_", "remote_", "night_", "electricity_", "theme_for_"];

    private static string CoerceWindowFrame(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var parts = value.Split(',');
        return parts.Length == 4
            && int.TryParse(parts[0], out _)
            && int.TryParse(parts[1], out _)
            && int.TryParse(parts[2], out var width)
            && int.TryParse(parts[3], out var height)
            && width > 0
            && height > 0
                ? value
                : string.Empty;
    }

    private static IEnumerable<IPreferenceDescriptor> AllDescriptors =>
    [
        TimeFormat, InterfaceLanguage, AppearanceMode, AppTheme, PanelSize, MainWindowFrame, ContentDensity, FloatingChargingPanel, DistanceUnit,
        TemperatureUnit, TyrePressureUnit, ChargingStats, TrayStatusIcon, TrayVehicleTooltip, TaskbarChargingProgress,
        FuelVolumeUnit, FuelEconomyUnit, EnergyConsumptionUnit,
        CarRenderAngle, NowLimitStep, ElectricityPricePerKwh, ElectricityCurrencySymbol, ElectricityIncludesVat,
        HistorySampleRetentionDays, RemoteClimateTemperature, PersistLocationHistory, StoreChargingHistory,
        ShareVehicleLocationForWeather, PrivacyRedactionEnabled,
        PrivateNotificationDetails, RequireBiometricsForRemoteControls, AutomaticallyCheckForUpdates,
        LaunchAtLogin, EnabledDataFeatures, OnboardingComplete, AutomationEnabled, OnboardingPreset, RemoteControlsConsent,
        EnabledRemoteFeatures,
        PolestarConnectionMode, VolvoSessionIdentity, SettingsBindings.QuietHoursEnabled,
        SettingsBindings.QuietHoursStart, SettingsBindings.QuietHoursEnd
    ];

    /// <summary>
    /// The single transferability gate for reset, export, import and counts. It is the union of
    /// the descriptor-declared preferences, the source prefix allowlist and the shipped Domain
    /// policy keys, minus credential-shaped names. No transfer path keeps its own list.
    /// </summary>
    public static bool IsTransferable(string? key) =>
        !string.IsNullOrEmpty(key)
        && !CredentialKeyDetector.IsCredentialKey(key)
        && (TransferableKeys.Contains(key)
            || TransferablePrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal))
            || SettingsResetPolicy.IsTransferable(key));

    /// <summary>Applies descriptor coercion to an imported value, rejecting a wrong JSON type.</summary>
    public static bool TryNormalize(string key, string raw, out string normalized)
    {
        if (TryDescriptor(key, out var descriptor))
        {
            var value = descriptor.Normalize(raw);
            normalized = value ?? string.Empty;
            return value is not null;
        }

        normalized = raw;
        return true;
    }

    /// <summary>
    /// Validates one settings-transfer wire value. Known keys are coerced by the exact descriptor
    /// used by PreferencesStore. Opaque source keys still require a scalar or an encoded JSON
    /// primitive, never an arbitrary object or array.
    /// </summary>
    public static bool TryNormalizeTransferValue(
        string key, JsonElement wireValue, out string storageValue, out string transferValue)
    {
        storageValue = string.Empty;
        transferValue = string.Empty;
        if (TryDescriptor(key, out var descriptor))
        {
            var raw = wireValue.ValueKind is JsonValueKind.String or JsonValueKind.Number
                or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Array or JsonValueKind.Object
                ? wireValue.ValueKind == JsonValueKind.String
                    ? wireValue.GetString() ?? string.Empty
                    : wireValue.GetRawText()
                : null;
            if (raw is null)
            {
                return false;
            }

            var normalized = descriptor.Normalize(raw);
            if (normalized is null && wireValue.ValueKind == JsonValueKind.String)
            {
                normalized = descriptor.Normalize(JsonSerializer.Serialize(raw));
            }

            if (normalized is null)
            {
                return false;
            }

            storageValue = normalized;
            transferValue = DecodeNormalizedValue(normalized);
            return true;
        }

        if (wireValue.ValueKind is not (JsonValueKind.String or JsonValueKind.Number
            or JsonValueKind.True or JsonValueKind.False))
        {
            return false;
        }

        var wire = wireValue.ValueKind == JsonValueKind.String
            ? wireValue.GetString() ?? string.Empty
            : wireValue.GetRawText();
        storageValue = NormalizeOpaqueValue(wire, out var isString);
        transferValue = isString ? wire : storageValue;
        return true;
    }

    private static bool TryDescriptor(string key, out IPreferenceDescriptor descriptor)
    {
        foreach (var candidate in AllDescriptors)
        {
            if (!string.Equals(candidate.Key, key, StringComparison.Ordinal))
            {
                continue;
            }

            descriptor = candidate;
            return true;
        }

        return PreferenceDescriptorRegistry.TryGet(key, out descriptor);
    }

    private static string DecodeNormalizedValue(string normalized)
    {
        try
        {
            using var document = JsonDocument.Parse(normalized);
            return document.RootElement.ValueKind == JsonValueKind.String
                ? document.RootElement.GetString() ?? string.Empty
                : document.RootElement.GetRawText();
        }
        catch (JsonException)
        {
            return normalized;
        }
    }

    private static string NormalizeOpaqueValue(string value, out bool isString)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind is JsonValueKind.String or JsonValueKind.Number
                or JsonValueKind.True or JsonValueKind.False)
            {
                isString = false;
                return document.RootElement.GetRawText();
            }
        }
        catch (JsonException)
        {
            // A plain transfer string is encoded below.
        }

        isString = true;
        return JsonSerializer.Serialize(value);
    }
}
