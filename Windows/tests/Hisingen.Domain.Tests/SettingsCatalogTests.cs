using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Checks the settings catalog, search and reset policy against the source inventory.</summary>
[TestClass]
public sealed class SettingsCatalogTests
{
    private static readonly string[] CanonicalIds =
    [
        "account", "remoteAuthorization", "garage", "vehicleReferences",
        "appearance", "vehicleAppearance", "menuBar", "panel", "general",
        "electricity", "plannerSettings", "homeCharging", "electricitySupplier", "gridTariff",
        "houseMeter", "tabLayout", "nowControls", "chargingLayout",
        "vehicleData", "remoteFeatures", "vehicleCapabilities", "automation",
        "notifications", "plannerAlerts", "privacy", "localData", "backup", "diagnostics", "updates"
    ];

    private static readonly string[] CanonicalSections =
    [
        "accounts", "accounts", "accounts", "accounts",
        "appearance", "appearance", "appearance", "appearance", "general",
        "electricity", "electricity", "electricity", "electricity", "electricity", "electricity",
        "tabsAndCards", "tabsAndCards", "tabsAndCards",
        "features", "features", "features", "features",
        "notifications", "notifications", "privacyData", "privacyData", "privacyData", "updates", "updates"
    ];

    private static readonly string[] CanonicalTransferableKeys =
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

    private static string[] Ids(IEnumerable<SettingsDestination> destinations) =>
        destinations.Select(d => d.StableId).ToArray();

    [TestMethod]
    public void CatalogHasTwentyNineUniqueIdsInCanonicalOrder()
    {
        Assert.AreEqual(29, SettingsCatalog.All.Count);
        Assert.AreEqual(29, Ids(SettingsCatalog.All).Distinct(StringComparer.Ordinal).Count());
        CollectionAssert.AreEqual(CanonicalIds, Ids(SettingsCatalog.All));
    }

    [TestMethod]
    public void EveryDestinationCarriesItsSourceLabelSectionAndFoldedTerms()
    {
        CollectionAssert.AreEqual(CanonicalSections, SettingsCatalog.All.Select(d => d.Section).ToArray());

        foreach (var destination in SettingsCatalog.All)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(destination.LabelKey), destination.StableId);
            Assert.IsTrue(destination.SearchTerms.Count > 0, destination.StableId);
            Assert.IsTrue(destination.SearchTerms.All(term => term == term.ToLowerInvariant()), destination.StableId);
            Assert.IsTrue(destination.SearchTerms.All(term => term.Length > 0), destination.StableId);
            Assert.AreEqual(destination.StableId, SettingsCatalog.Find(destination.StableId)?.StableId);
        }

        Assert.IsNull(SettingsCatalog.Find("not-a-setting"));
        Assert.IsNull(SettingsCatalog.Find(null));
    }

    [TestMethod]
    public void EmptyQueryReturnsEveryDestinationInCatalogOrder()
    {
        var expected = Ids(SettingsCatalog.All);
        CollectionAssert.AreEqual(expected, Ids(SettingsSearch.Search(string.Empty, SettingsCatalog.All)));
        CollectionAssert.AreEqual(expected, Ids(SettingsSearch.Search("   ", SettingsCatalog.All)));
        CollectionAssert.AreEqual(expected, Ids(SettingsSearch.Search(null, SettingsCatalog.All)));
        Assert.AreEqual(29, SettingsSearch.Search("!!", SettingsCatalog.All).Count);
    }

    [TestMethod]
    public void SearchMatchesLabelsCaseInsensitively()
    {
        CollectionAssert.AreEqual(
            new[] { "garage" },
            Ids(SettingsSearch.Search("GARAGE", SettingsCatalog.All)));
        CollectionAssert.AreEqual(
            new[] { "panel" },
            Ids(SettingsSearch.Search("PANEL", SettingsCatalog.All)));
        Assert.IsTrue(Ids(SettingsSearch.Search("sqlite storage", SettingsCatalog.All)).Contains("localData"));
    }

    [TestMethod]
    public void SearchMatchesPartialAndDiacriticFoldedAliasTerms()
    {
        Assert.IsTrue(Ids(SettingsSearch.Search("auth", SettingsCatalog.All)).Contains("remoteAuthorization"));
        Assert.IsTrue(Ids(SettingsSearch.Search("HUSH", SettingsCatalog.All)).Contains("houseMeter"));
        Assert.IsTrue(Ids(SettingsSearch.Search("elpris", SettingsCatalog.All)).Contains("electricity"));
        Assert.IsTrue(Ids(SettingsSearch.Search("night", SettingsCatalog.All)).Contains("electricity"));
    }

    [TestMethod]
    public void SearchRequiresEveryQueryTerm()
    {
        CollectionAssert.AreEqual(
            new[] { "plannerSettings", "plannerAlerts" },
            Ids(SettingsSearch.Search("charging planner", SettingsCatalog.All)));
        CollectionAssert.AreEqual(
            new[] { "nowControls", "remoteFeatures" },
            Ids(SettingsSearch.Search("lock climate", SettingsCatalog.All)));
        Assert.AreEqual(0, SettingsSearch.Search("lock zzxwv", SettingsCatalog.All).Count);
    }

    [TestMethod]
    public void SearchKeepsLettersFromEveryScriptAndMatchesSectionTitles()
    {
        var localized = new SettingsDestination(
            "localized", "차량 데이터", "features", ["vehicle"], false, null);
        CollectionAssert.AreEqual(
            new[] { "localized" },
            Ids(SettingsSearch.Search("차량", [localized])));
        CollectionAssert.AreEqual(
            new[] { "localized" },
            Ids(SettingsSearch.Search("데이터", [localized])));

        var privacy = SettingsCatalog.All.Where(item => item.Section == "privacyData").ToArray();
        CollectionAssert.AreEqual(
            new[] { "privacy", "localData", "backup" },
            Ids(SettingsSearch.Search("privacy", privacy, "Privacy & data")));
        var notifications = SettingsCatalog.All.Where(item => item.Section == "notifications").ToArray();
        CollectionAssert.AreEqual(
            new[] { "notifications", "plannerAlerts" },
            Ids(SettingsSearch.Search("notifications", notifications, "Notifications")));
    }

    [TestMethod]
    public void UnknownQueryReturnsNoDestinations()
    {
        Assert.AreEqual(0, SettingsSearch.Search("qzxwv", SettingsCatalog.All).Count);
        Assert.AreEqual(0, SettingsSearch.Search("zzz yyy", SettingsCatalog.All).Count);
    }

    [TestMethod]
    public void SearchKeepsOrdinalStableCatalogOrdering()
    {
        var matches = SettingsSearch.Search("vehicle", SettingsCatalog.All);
        Assert.IsTrue(matches.Count > 1);

        var positions = matches
            .Select(destination => Array.IndexOf(CanonicalIds, destination.StableId))
            .ToArray();
        for (var index = 1; index < positions.Length; index++)
        {
            Assert.IsTrue(positions[index - 1] < positions[index], "Results must follow catalog order.");
        }

        CollectionAssert.AreEqual(
            Ids(SettingsSearch.Search("VEHICLE", SettingsCatalog.All)), Ids(matches));
    }

    [TestMethod]
    public void SignInGatingFollowsAccountAndVehicleScope()
    {
        var requiresSignIn = SettingsCatalog.All.Where(d => d.RequiresSignIn).Select(d => d.StableId).ToArray();
        CollectionAssert.AreEqual(
            new[]
            {
                "account", "remoteAuthorization", "garage", "vehicleReferences",
                "homeCharging", "electricitySupplier", "houseMeter",
                "vehicleData", "remoteFeatures", "vehicleCapabilities"
            },
            requiresSignIn);

        var noFeatures = new HashSet<string>();
        Assert.AreEqual(17, SettingsCatalog.Visible(SettingsCatalog.All, false, noFeatures).Count);
        Assert.AreEqual(27, SettingsCatalog.Visible(SettingsCatalog.All, true, noFeatures).Count);

        var allFeatures = new HashSet<string>(new[]
        {
            "smartChargingPlanner", "remoteControls", "notifications", "updateChecks"
        });
        Assert.AreEqual(29, SettingsCatalog.Visible(SettingsCatalog.All, true, allFeatures).Count);
        Assert.IsTrue(SettingsCatalog.Visible(SettingsCatalog.All, false, allFeatures)
            .All(d => !d.RequiresSignIn));
    }

    [TestMethod]
    public void FeatureGatingFollowsOwnerDestinations()
    {
        Assert.AreEqual("smartChargingPlanner", SettingsCatalog.Find("plannerSettings")!.RequiresFeature);
        Assert.AreEqual("smartChargingPlanner", SettingsCatalog.Find("plannerAlerts")!.RequiresFeature);
        Assert.IsNull(SettingsCatalog.Find("notifications")!.RequiresFeature,
            "The Notifications page stays reachable while its own toggle is off.");
        Assert.IsNull(SettingsCatalog.Find("updates")!.RequiresFeature,
            "The Updates page stays reachable while its own toggle is off.");
        // Consent is granted on this destination, so consent cannot be what reveals it.
        Assert.IsNull(SettingsCatalog.Find("remoteFeatures")!.RequiresFeature);
        Assert.IsNull(SettingsCatalog.Find("appearance")!.RequiresFeature);

        var plannerOnly = new HashSet<string>(new[] { "smartChargingPlanner" });
        var visible = Ids(SettingsCatalog.Visible(SettingsCatalog.All, true, plannerOnly));
        Assert.IsTrue(visible.Contains("plannerSettings"));
        Assert.IsTrue(visible.Contains("plannerAlerts"));
        Assert.IsTrue(visible.Contains("remoteFeatures"));
        Assert.IsTrue(visible.Contains("notifications"));
        Assert.IsTrue(visible.Contains("updates"),
            "A reader can open Updates and switch checks on without visiting Features first.");
    }

    [TestMethod]
    public void TransferableKeysMirrorTheSourceAllowlist()
    {
        Assert.AreEqual(44, SettingsResetPolicy.TransferableKeys.Count);
        CollectionAssert.AreEqual(CanonicalTransferableKeys, SettingsResetPolicy.TransferableKeys.ToArray());

        foreach (var key in new[]
        {
            "panel_size", "time_format", "his_appearanceMode", "history_page_sizes",
            "enabled_features_v2", "privacy_redaction_enabled", "private_notification_details"
        })
        {
            Assert.IsTrue(SettingsResetPolicy.IsTransferable(key), key);
        }

        foreach (var key in new[]
        {
            "notify_low_battery", "remote_charge_target", "night_rate_start",
            "electricity_price_per_kwh", "grid_tariff_kind", "grid_tariff_fuse",
            "theme_for_volvo"
        })
        {
            Assert.IsTrue(SettingsResetPolicy.IsTransferable(key), key);
        }
    }

    [TestMethod]
    public void IsTransferableExcludesIdentityCredentialConsentAndHistoryKeys()
    {
        foreach (var key in new[]
        {
            "owner_email", "account_password", "client_secret", "api_key", "refresh_token",
            "volvo_session_identity", "vehicle_vin", "vehicle_nickname",
            "persist_location_history", "require_biometrics_for_remote_controls", "privacy_consent_v1",
            "history_selected_session_v1", "history_hidden_trips_v1", "cached_vehicle_snapshots_v1",
            "command_receipts_v1", "charging_baselines_v1", "planner_notified_window_ends_v2",
            "history_trips_v1", "notify_session_alert"
        })
        {
            Assert.IsFalse(SettingsResetPolicy.IsTransferable(key), key);
        }

        Assert.IsFalse(SettingsResetPolicy.IsTransferable(string.Empty));
        Assert.IsFalse(SettingsResetPolicy.IsTransferable(null));
    }

    [TestMethod]
    public void DiagnosticsDestinationIsVisibleWithoutSignIn()
    {
        var destination = SettingsCatalog.Find("diagnostics");
        Assert.IsNotNull(destination);
        Assert.AreEqual("updates", destination!.Section);
        Assert.IsFalse(destination.RequiresSignIn);
        Assert.IsNull(destination.RequiresFeature);
        Assert.IsTrue(SettingsCatalog.Visible(SettingsCatalog.All, false, new HashSet<string>())
            .Any(item => item.StableId == "diagnostics"));
        Assert.IsTrue(SettingsSearch.Search("rate limit", SettingsCatalog.All)
            .Any(item => item.StableId == "diagnostics"));
    }

    [TestMethod]
    public void HotkeyDefaultsAreCanonicalAndRoundTrip()
    {
        foreach (var action in HotkeyBindings.Actions)
        {
            var text = HotkeyBindings.DefaultText(action);
            var binding = HotkeyBindings.Parse(text, action);
            Assert.IsNotNull(binding, text);
            Assert.AreEqual(action, binding!.Value.Action);
            Assert.AreEqual(text, HotkeyBindings.Serialize(binding.Value));
            Assert.AreEqual(text, HotkeyBindings.Normalize(text.ToLowerInvariant(), action));
        }

        Assert.AreEqual("Ctrl+Alt+P", HotkeyBindings.DefaultText(HotkeyAction.Panel));
        Assert.AreEqual(
            "Win+Ctrl+Alt+Shift+P",
            HotkeyBindings.Serialize(new HotkeyBinding(
                HotkeyAction.Panel,
                HotkeyModifierKeys.Windows | HotkeyModifierKeys.Control | HotkeyModifierKeys.Alt
                    | HotkeyModifierKeys.Shift,
                'p')));
    }

    [TestMethod]
    public void HotkeyParserRejectsBareKeysDuplicatesAndUnknownTokens()
    {
        foreach (var invalid in new string?[]
                 {
                     null, string.Empty, "   ", "P", "Ctrl+Alt+1", "Ctrl+Alt+F1",
                     "Ctrl+Alt+P+Q", "Ctrl+Ctrl+P", "Ctrl+Alt+P+Something", "Ctrl+Alt+æ"
                 })
        {
            Assert.IsNull(HotkeyBindings.Parse(invalid, HotkeyAction.Panel), invalid ?? "null");
        }

        var parsed = HotkeyBindings.Parse("shift+alt+control+p", HotkeyAction.Refresh);
        Assert.IsNotNull(parsed);
        Assert.AreEqual("Ctrl+Alt+Shift+P", HotkeyBindings.Serialize(parsed!.Value));
        Assert.AreEqual(80, parsed.Value.VirtualKey);
    }

    [TestMethod]
    public void HotkeyPreferenceKeysAreTransferableButNeverCredentialShaped()
    {
        var markers = new[] { "email", "password", "secret", "api_key", "session", "token", "vin", "nickname" };
        foreach (var action in HotkeyBindings.Actions)
        {
            var key = HotkeyBindings.PreferenceKey(action);
            Assert.IsTrue(key.StartsWith("hotkey_action_", StringComparison.Ordinal), key);
            Assert.IsFalse(markers.Any(marker => key.Contains(marker, StringComparison.OrdinalIgnoreCase)), key);
            Assert.IsTrue(SettingsResetPolicy.IsTransferable(key), key);
        }

        Assert.IsFalse(SettingsResetPolicy.IsTransferable("hotkey_action_token"));
    }

    [TestMethod]
    public void DuplicateShortcutsAreDetectedBeforeRegistration()
    {
        var bindings = HotkeyBindings.Actions.ToDictionary(
            action => action, action => HotkeyBindings.Default(action));
        Assert.IsFalse(HotkeyBindings.HasConflict(bindings));

        bindings[HotkeyAction.Settings] = bindings[HotkeyAction.Panel];
        Assert.IsTrue(HotkeyBindings.HasConflict(bindings));
        Assert.IsFalse(HotkeyBindings.HasConflict(
            bindings.Where(item => item.Key != HotkeyAction.Panel)
                .ToDictionary(item => item.Key, item => item.Value)));
    }
}
