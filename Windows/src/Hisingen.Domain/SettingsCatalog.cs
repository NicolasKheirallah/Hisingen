using System.Globalization;
using System.Text;

namespace Hisingen.Domain;

/// <summary>
/// One searchable Settings destination. Stable ids and sections use the source raw values so a
/// saved selection keeps its meaning across the port.
/// </summary>
public sealed record SettingsDestination(
    string StableId,
    string LabelKey,
    string Section,
    IReadOnlyList<string> SearchTerms,
    bool RequiresSignIn,
    string? RequiresFeature);

/// <summary>
/// The 29 searchable destinations in the canonical order of docs/windows/FEATURE-PARITY.md.
/// Each entry carries the source label, section and folded alias terms; the two gating flags
/// describe the account or feature scope of the controls behind it.
/// </summary>
public static class SettingsCatalog
{
    public const string PanelId = "panel";
    public const string ChargingLayoutId = "chargingLayout";
    public const string NowControlsId = "nowControls";
    public const string VehicleCapabilitiesId = "vehicleCapabilities";

    public static readonly IReadOnlyList<SettingsDestination> All =
    [
        Destination("account", "Account", "accounts",
            "login sign in sign out polestar volvo credentials VIN demo mode quota data portal test connection", requiresSignIn: true),
        Destination("remoteAuthorization", "Remote Command Permissions", "accounts",
            "remote command authorize authorization commands polestar volvo restricted scopes approved permissions reauthenticate", requiresSignIn: true),
        Destination("garage", "Garage & Fleet", "accounts",
            "fleet nickname rename vehicle switch active vehicle theme per vehicle reorder", requiresSignIn: true),
        Destination("vehicleReferences", "Vehicle References", "accounts",
            "warranty service date delivery usable battery capacity wltp override kilometrage", requiresSignIn: true),
        Destination("appearance", "Appearance & Themes", "appearance",
            "theme color dark light mode create theme default"),
        Destination("vehicleAppearance", "Vehicle Presentation", "appearance",
            "image vehicle perspective battery range model badge license plate display name first reading"),
        Destination("menuBar", "Menu Bar", "appearance",
            "menu bar tint status icon style display"),
        Destination(PanelId, "Panel", "appearance",
            "floating charging panel window size density auto close"),
        Destination("general", "Language & Units", "general",
            "general language time format clock am pm 24h 12h distance units temperature pressure fuel consumption launch login"),
        Destination("electricity", "Electricity Rate", "electricity",
            "rate price zone tariff country market spot elspot elpris contract markup vat tax night fixed cost kwh grid carbon intensity emissions overstay idle fee parking grace"),
        Destination("plannerSettings", "Charging Planner", "electricity",
            "smart charging planner charging power cheapest hours estimate", requiresFeature: "smartChargingPlanner"),
        Destination("homeCharging", "Home Charging", "electricity",
            "connected services home assistant nexblue easee zaptec wallbox charger account pair", requiresSignIn: true),
        Destination("electricitySupplier", "Electricity Supplier", "electricity",
            "connected services tibber supplier token home quarter hour", requiresSignIn: true),
        Destination("gridTariff", "Grid Tariff", "electricity",
            "network fee fuse capacity charge grid tariff operator vattenfall"),
        Destination("houseMeter", "House Meter", "electricity",
            "connected services perific enegic house meter hushållsmätare han port load balancing", requiresSignIn: true),
        Destination("tabLayout", "Tabs & Cards", "tabsAndCards",
            "tab card layout sections order reorder hide show customize custom widgets rows per page pagination history log"),
        Destination(NowControlsId, "Controls on Now", "tabsAndCards",
            "quick control actions limit step lock climate windows honk tailgate now"),
        Destination(ChargingLayoutId, "Charging Stat Order", "tabsAndCards",
            "charging order statistics stat rows rearrange details"),
        Destination("vehicleData", "Vehicle Data", "features",
            "data fetch readings telemetry VIN charging schedules air quality vehicle location maps weather software status diagnostics real time updates", requiresSignIn: true),
        Destination("remoteFeatures", "Remote Controls", "features",
            "remote commands lock climate charge window software remote feature", requiresSignIn: true),
        Destination(VehicleCapabilitiesId, "Vehicle Capability Matrix", "features",
            "capability matrix supported available TPMS support export", requiresSignIn: true),
        Destination("automation", "Automations", "features",
            "autostart auto start routines calendar preconditioning schedule event cheap window sleep awake keep mac awake sleep prevention"),
        Destination("notifications", "Notifications", "notifications",
            "alert warning sound quiet hours low battery unlock rain threshold delay private banners mute badge daily summary", requiresFeature: "notifications"),
        Destination("plannerAlerts", "Charging Planner Alerts", "notifications",
            "charging planner notifications notify cheap window lead time tomorrow prices price threshold alert level quiet", requiresFeature: "smartChargingPlanner"),
        Destination("privacy", "Privacy", "privacyData",
            "privacy dashboard screenshot redaction blur VIN plate coordinates device owner command authentication touch id"),
        Destination("localData", "SQLite Storage & Data", "privacyData",
            "history location retention database prune samples erase sign out exports backup"),
        Destination("backup", "Settings Backup", "privacyData",
            "settings actions transfer export import backup reset preferences"),
        Destination("diagnostics", "Diagnostics", "updates",
            "diagnostics provider status refresh rate limit log filter clear export support"),
        Destination("updates", "Hisingen Updates", "updates",
            "app automatic update check download version frequency interval channel release about", requiresFeature: "updateChecks")
    ];

    public static SettingsDestination? Find(string? stableId) =>
        string.IsNullOrEmpty(stableId) ? null : All.FirstOrDefault(d => d.StableId == stableId);

    /// <summary>Hides destinations whose account or feature prerequisite is not met.</summary>
    public static IReadOnlyList<SettingsDestination> Visible(
        IReadOnlyList<SettingsDestination> catalog,
        bool signedIn,
        IReadOnlySet<string> enabledFeatures) =>
        [.. catalog.Where(destination =>
            (!destination.RequiresSignIn || signedIn)
            && (destination.RequiresFeature is null
                || enabledFeatures.Any(feature => NormalizeFeature(feature) == NormalizeFeature(destination.RequiresFeature))))];

    // Source group names are camelCase while the catalog emits kebab-case AppFeature IDs.
    private static string NormalizeFeature(string value) =>
        new([.. value.Where(character => character is not ('-' or '_')).Select(char.ToLowerInvariant)]);

    private static SettingsDestination Destination(
        string stableId,
        string labelKey,
        string section,
        string aliases,
        bool requiresSignIn = false,
        string? requiresFeature = null) =>
        new(stableId, labelKey, section, SettingsTerms.Split(aliases), requiresSignIn, requiresFeature);
}

/// <summary>
/// Folds text the way SettingsNavigation.swift does: case- and diacritic-insensitive, split on
/// anything that is not a letter or a digit. Latin diacritics fold to their base letter while
/// every other script keeps its own letters, so a Korean or Chinese label stays searchable.
/// </summary>
internal static class SettingsTerms
{
    public static string[] Split(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var folded = new StringBuilder(text.Length);
        foreach (var character in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            folded.Append(char.ToLowerInvariant(character));
        }

        var terms = new List<string>();
        var start = -1;
        for (var index = 0; index <= folded.Length; index++)
        {
            // Keep every letter once diacritics are folded away: the catalog ships Korean,
            // Japanese and Chinese labels, and dropping them would make search ASCII-only.
            var isTermCharacter = index < folded.Length && char.IsLetterOrDigit(folded[index]);
            if (isTermCharacter && start < 0)
            {
                start = index;
            }
            else if (!isTermCharacter && start >= 0)
            {
                terms.Add(folded.ToString(start, index - start));
                start = -1;
            }
        }

        return [.. terms];
    }
}

/// <summary>
/// Case-insensitive search over the destination label and folded alias terms. Every query term
/// must prefix at least one word, matching the source's allSatisfy/hasPrefix rule. Results keep
/// the catalog's ordinal position so keyboard navigation never jumps between relevance ranks.
/// </summary>
public static class SettingsSearch
{
    public static IReadOnlyList<SettingsDestination> Search(
        string? query, IReadOnlyList<SettingsDestination> catalog, string? sectionTitle = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        var terms = SettingsTerms.Split(query);
        if (terms.Length == 0)
        {
            return [.. catalog];
        }

        // A query that names the section keeps every destination in it, matching the source
        // sidebar where typing "privacy" still lists all of Privacy & Data.
        var sectionMatches = MatchesSection(SettingsTerms.Split(sectionTitle), terms);
        return [.. catalog.Where(destination =>
            sectionMatches || Matches(destination, terms))];
    }

    private static bool MatchesSection(IReadOnlyList<string> sectionWords, IReadOnlyList<string> terms) =>
        sectionWords.Count > 0 && terms.All(term =>
            sectionWords.Any(word => word.StartsWith(term, StringComparison.Ordinal)));

    private static bool Matches(SettingsDestination destination, IReadOnlyList<string> terms)
    {
        var labelWords = SettingsTerms.Split(destination.LabelKey);
        foreach (var term in terms)
        {
            var found = labelWords.Any(word => word.StartsWith(term, StringComparison.Ordinal))
                || destination.SearchTerms.Any(word => word.StartsWith(term, StringComparison.Ordinal));
            if (!found)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Keyboard-only actions a global shortcut may trigger. Every value navigates, refreshes or
/// toggles Hisingen's own panel; none sends a command to a car.
/// </summary>
public enum HotkeyAction
{
    Panel,
    Refresh,
    Now,
    Plan,
    Log,
    Car,
    Settings
}

/// <summary>Modifier bits shared by the stored binding and the Win32 registration layer.</summary>
[Flags]
public enum HotkeyModifierKeys
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Windows = 8
}

/// <summary>One editable shortcut. The key is an uppercase letter, so VirtualKey is its Win32 code.</summary>
public readonly record struct HotkeyBinding(HotkeyAction Action, HotkeyModifierKeys Modifiers, char Key)
{
    public int VirtualKey => char.ToUpperInvariant(Key);
}

/// <summary>
/// Pure storage codec for global shortcuts. A value is a canonical modifier-and-letter string,
/// never a command or an identifier. Unknown, duplicate-modifier and bare-letter values fall back
/// to the action's default so a hand-edited preference cannot block the app at startup.
/// </summary>
public static class HotkeyBindings
{
    public const string PreferenceKeyPrefix = "hotkey_action_";

    public static readonly IReadOnlyList<HotkeyAction> Actions =
        [HotkeyAction.Panel, HotkeyAction.Refresh, HotkeyAction.Now, HotkeyAction.Plan,
         HotkeyAction.Log, HotkeyAction.Car, HotkeyAction.Settings];

    public static string PreferenceKey(HotkeyAction action) =>
        PreferenceKeyPrefix + action.ToString().ToLowerInvariant();

    public static HotkeyBinding Default(HotkeyAction action) =>
        new(action, HotkeyModifierKeys.Control | HotkeyModifierKeys.Alt, DefaultLetter(action));

    public static string DefaultText(HotkeyAction action) => Serialize(Default(action));

    /// <summary>Parses one stored value for one action. Returns null when it is not a shortcut.</summary>
    public static HotkeyBinding? Parse(string? text, HotkeyAction action)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var modifiers = HotkeyModifierKeys.None;
        char? key = null;
        foreach (var token in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length == 1 && char.IsAsciiLetter(token[0]))
            {
                if (key is not null)
                {
                    return null;
                }

                key = char.ToUpperInvariant(token[0]);
                continue;
            }

            var flag = token.ToLowerInvariant() switch
            {
                "ctrl" or "control" => HotkeyModifierKeys.Control,
                "alt" => HotkeyModifierKeys.Alt,
                "shift" => HotkeyModifierKeys.Shift,
                "win" or "windows" => HotkeyModifierKeys.Windows,
                _ => HotkeyModifierKeys.None
            };
            if (flag == HotkeyModifierKeys.None || (modifiers & flag) != 0)
            {
                return null;
            }

            modifiers |= flag;
        }

        return key is null || modifiers == HotkeyModifierKeys.None
            ? null
            : new HotkeyBinding(action, modifiers, key.Value);
    }

    /// <summary>Writes the canonical order: Win, Ctrl, Alt, Shift, then the letter.</summary>
    public static string Serialize(HotkeyBinding binding)
    {
        var parts = new List<string>(5);
        if ((binding.Modifiers & HotkeyModifierKeys.Windows) != 0)
        {
            parts.Add("Win");
        }

        if ((binding.Modifiers & HotkeyModifierKeys.Control) != 0)
        {
            parts.Add("Ctrl");
        }

        if ((binding.Modifiers & HotkeyModifierKeys.Alt) != 0)
        {
            parts.Add("Alt");
        }

        if ((binding.Modifiers & HotkeyModifierKeys.Shift) != 0)
        {
            parts.Add("Shift");
        }

        parts.Add(char.ToUpperInvariant(binding.Key).ToString());
        return string.Join("+", parts);
    }

    public static string Normalize(string? text, HotkeyAction action) =>
        Serialize(Parse(text, action) ?? Default(action));

    /// <summary>Two actions bound to the same combination would fight over the same Win32 key.</summary>
    public static bool HasConflict(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        var combinations = new HashSet<(HotkeyModifierKeys, int)>();
        foreach (var binding in bindings.Values)
        {
            if (!combinations.Add((binding.Modifiers, binding.VirtualKey)))
            {
                return true;
            }
        }

        return false;
    }

    private static char DefaultLetter(HotkeyAction action) => action switch
    {
        HotkeyAction.Panel => 'P',
        HotkeyAction.Refresh => 'R',
        HotkeyAction.Now => 'N',
        HotkeyAction.Plan => 'T',
        HotkeyAction.Log => 'L',
        HotkeyAction.Car => 'C',
        HotkeyAction.Settings => 'S',
        _ => 'P'
    };
}

/// <summary>
/// The settings-transfer allowlist from PreferencesStore+SettingsTransfer.swift, kept in the
/// Domain layer so resets can be reasoned about without persistence or platform APIs. Identity,
/// credential, privacy-consent and history-data keys stay outside the list on purpose.
/// </summary>
public static class SettingsResetPolicy
{
    public static readonly IReadOnlyList<string> TransferableKeys =
    [
        "charging_stat_order", "floating_charging_panel", "privacy_redaction_enabled",
        "statusbar_display_option", "panel_size", "content_density",
        "custom_panel_size_enabled", "custom_panel_width", "custom_panel_height",
        "wide_card_layout", "panel_close_behavior", "car_render_angle",
        "vehicle_model_badge_position", "registration_badge_position", "now_readings_position",
        "now_first_reading", "now_quick_controls", "now_limit_step", "custom_themes_v1",
        "vehicle_label_format", "distance_unit", "temperature_unit", "pressure_unit",
        "fuel_volume_unit", "fuel_economy_unit", "energy_consumption_unit",
        "history_sample_retention_days", "interface_language", "time_format",
        "tint_menu_bar_icon", "launch_at_login", "his_appearanceMode", "app_theme",
        "enabled_features_v2", "store_charging_history", "private_notification_details",
        "low_battery_threshold", "automatically_check_for_updates",
        "automatically_download_updates", "update_check_interval", "show_warning_badge",
        "grid_carbon_intensity_g_per_kwh", "tab_composition_v1", "history_page_sizes"
    ];

    private static readonly string[] TransferablePrefixes =
        ["notify_", "remote_", "night_", "electricity_", "grid_tariff_", "theme_for_", "hotkey_"];

    // A key that names a secret is rejected before the prefix and exact checks run.
    private static readonly string[] ForbiddenFragments =
        ["email", "password", "secret", "api_key", "session", "token", "vin", "nickname"];

    public static bool IsTransferable(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }

        if (ForbiddenFragments.Any(fragment => key.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return TransferableKeys.Contains(key, StringComparer.Ordinal)
            || TransferablePrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>
    /// Consent, sign-in and automation switches that an archive must never grant. Import skips
    /// these keys and unknown ones instead of refusing the whole archive.
    /// </summary>
    public static readonly IReadOnlyList<string> ProtectedKeys =
    [
        "persist_location_history", "onboarding_complete", "automation_enabled",
        "polestar_connection_mode", "volvo_session_identity", "require_biometrics_for_remote_controls",
        "explicit_sign_out"
    ];

    public static bool IsProtected(string? key) =>
        !string.IsNullOrEmpty(key) && ProtectedKeys.Contains(key, StringComparer.Ordinal);
}
