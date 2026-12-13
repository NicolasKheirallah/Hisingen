using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hisingen.Persistence.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>Checks the settings archive and the read-only history backup gate against the source rules.</summary>
[TestClass]
public sealed class SettingsTransferTests
{
    private static Dictionary<string, string> Parsed(string archive)
    {
        using var document = JsonDocument.Parse(archive);
        return document.RootElement.EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.GetString()!, StringComparer.Ordinal);
    }

    private static JsonObject ValidBackup()
    {
        var root = new JsonObject
        {
            ["schema"] = HistoryBackupValidator.Schema,
            ["exportedAt"] = "2026-02-10T08:00:00.0000000+00:00",
            ["includesCoordinates"] = false,
            ["provenance"] = HistoryBackupValidator.MacOsProvenance
        };
        foreach (var collection in HistoryBackupValidator.Collections)
        {
            root[collection] = new JsonArray();
        }

        return root;
    }

    private static HistoryBackupValidationResult Validate(JsonObject backup, bool allowLocation = false) =>
        HistoryBackupValidator.Validate(
            backup.ToJsonString(), new HistoryBackupValidationOptions { AllowLocation = allowLocation });

    private static string Data(string json) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(json));

    [TestMethod]
    public void ExportKeepsOnlyAllowlistedKeysAndDropsForbiddenFragments()
    {
        var prefs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["distance_unit"] = "miles",
            ["history_page_sizes"] = "[20,50]",
            ["notify_charge_complete"] = "true",
            ["electricity_price_per_kwh"] = "3.5",
            ["theme_for_Y"] = "circuitBlue",
            ["polestar-email"] = "someone@example.com",
            ["theme_for_vin"] = "circuitBlue",
            ["api_key"] = "secret",
            ["session_token"] = "secret",
            ["nickname"] = "Car",
            ["volvo_session_identity"] = "legacy",
            ["persist_location_history"] = "true",
            ["first_launch_complete"] = "true",
            ["charging_sessions_v1"] = "[]"
        };

        var values = Parsed(SettingsTransfer.Export(prefs));

        CollectionAssert.AreEquivalent(
            new[]
            {
                "distance_unit", "history_page_sizes", "notify_charge_complete",
                "electricity_price_per_kwh", "theme_for_Y"
            },
            values.Keys.ToArray());
        Assert.AreEqual("miles", values["distance_unit"]);
        Assert.AreEqual("true", values["notify_charge_complete"]);
        Assert.AreEqual("circuitBlue", values["theme_for_Y"]);
    }

    [TestMethod]
    public void ExportRemovesRemoteFeatureGrantsFromTheFeaturesArray()
    {
        var prefs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["enabled_features_v2"] =
                "[\"notifications\",\"remote-locks\",\"remote-climate\",\"smart-charging-planner\",\"unknown-feature\"]"
        };

        var archive = SettingsTransfer.Export(prefs);
        using var features = JsonDocument.Parse(Parsed(archive)["enabled_features_v2"]);
        var ids = features.RootElement.EnumerateArray().Select(item => item.GetString()).ToArray();

        CollectionAssert.AreEqual(new[] { "notifications", "smart-charging-planner" }, ids);
    }

    [TestMethod]
    public void ExportRoundTripsThroughImportWithoutTouchingNonTransferableKeys()
    {
        var prefs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["distance_unit"] = "miles",
            ["app_theme"] = "hisingen",
            ["persist_location_history"] = "true"
        };
        var archive = SettingsTransfer.Export(prefs);
        var target = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["panel_size"] = "wide",
            ["persist_location_history"] = "false",
            ["volvo_session_identity"] = "volvoID"
        };

        SettingsTransfer.Import(archive, target);

        Assert.AreEqual("miles", target["distance_unit"]);
        Assert.AreEqual("hisingen", target["app_theme"]);
        Assert.IsFalse(target.ContainsKey("panel_size"), "Transferable keys are reset on import.");
        Assert.AreEqual("false", target["persist_location_history"]);
        Assert.AreEqual("volvoID", target["volvo_session_identity"]);
        Assert.AreEqual("miles", SettingsTransfer.Import(archive)["distance_unit"]);
    }

    [TestMethod]
    public void ImportRefusesAnOversizedArchiveBeforeParsing()
    {
        var target = new Dictionary<string, string>(StringComparer.Ordinal) { ["distance_unit"] = "miles" };
        var archive = "{\"filler\":\"" + new string('x', SettingsTransfer.MaximumArchiveBytes) + "\"}";

        Assert.ThrowsExactly<InvalidDataException>(() => SettingsTransfer.Import(archive, target));
        Assert.AreEqual("miles", target["distance_unit"]);
    }

    [TestMethod]
    public void ImportRefusesCredentialKeysWithoutPartialWrites()
    {
        var target = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["distance_unit"] = "miles",
            ["persist_location_history"] = "false"
        };
        var archive = "{\"distance_unit\":\"kilometers\",\"polestar-email\":\"someone@example.com\"}";

        Assert.ThrowsExactly<InvalidDataException>(() => SettingsTransfer.Import(archive, target));
        Assert.AreEqual("miles", target["distance_unit"]);
        Assert.AreEqual("false", target["persist_location_history"]);
    }

    [TestMethod]
    public void ImportSkipsNonTransferableKeysFromAMixedArchive()
    {
        var target = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["persist_location_history"] = "false",
            ["onboarding_complete"] = "false",
            ["automation_enabled"] = "false",
            ["polestar_connection_mode"] = "polestarID",
            ["panel_size"] = "wide"
        };
        const string archive = """
            {"distance_unit":"miles","onboarding_complete":true,"automation_enabled":true,
             "persist_location_history":true,"polestar_connection_mode":"dataPortal","explicit_sign_out":true}
            """;

        SettingsTransfer.Import(archive, target);

        Assert.AreEqual("miles", target["distance_unit"]);
        Assert.IsFalse(target.ContainsKey("panel_size"), "Transferable keys are reset on import.");
        Assert.AreEqual("false", target["persist_location_history"]);
        Assert.AreEqual("false", target["onboarding_complete"]);
        Assert.AreEqual("false", target["automation_enabled"]);
        Assert.AreEqual("polestarID", target["polestar_connection_mode"]);
        Assert.IsFalse(target.ContainsKey("explicit_sign_out"));
    }

    [TestMethod]
    public void ExportNeverCarriesConsentAutomationOrIdentityKeys()
    {
        var prefs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["distance_unit"] = "miles",
            ["onboarding_complete"] = "true",
            ["automation_enabled"] = "true",
            ["persist_location_history"] = "true",
            ["require_biometrics_for_remote_controls"] = "true",
            ["polestar_connection_mode"] = "dataPortal"
        };

        var values = Parsed(SettingsTransfer.Export(prefs));

        CollectionAssert.AreEqual(new[] { "distance_unit" }, values.Keys.ToArray());
    }

    [TestMethod]
    public void ResetAndImportUseTheSameTransferableKeySet()
    {
        var target = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["distance_unit"] = "miles",
            ["panel_size"] = "wide",
            ["notify_charge_complete"] = "true",
            ["persist_location_history"] = "false",
            ["onboarding_complete"] = "false"
        };

        SettingsTransfer.Import("{\"time_format\":\"12h\"}", target);

        CollectionAssert.AreEquivalent(
            new[] { "time_format", "persist_location_history", "onboarding_complete" },
            target.Keys.ToArray());
    }

    [TestMethod]
    public void ImportReadsMacXmlPropertyListArchives()
    {
        const string plist = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>distance_unit</key><string>miles</string>
              <key>panel_size</key><string>large</string>
              <key>custom_panel_size_enabled</key><true/>
              <key>enabled_features_v2</key>
              <array><string>notifications</string><string>remote-locks</string></array>
              <key>history_page_sizes</key><dict><key>history</key><integer>10</integer></dict>
              <key>persist_location_history</key><true/>
            </dict>
            </plist>
            """;
        var target = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["panel_size"] = "wide",
            ["persist_location_history"] = "false"
        };

        SettingsTransfer.Import(plist, target);

        Assert.AreEqual("miles", target["distance_unit"]);
        Assert.AreEqual("large", target["panel_size"]);
        Assert.AreEqual("true", target["custom_panel_size_enabled"]);
        Assert.AreEqual("{\"history\":10}", target["history_page_sizes"]);
        Assert.AreEqual("false", target["persist_location_history"], "Consent never travels in an archive.");
        using var features = JsonDocument.Parse(target["enabled_features_v2"]);
        CollectionAssert.AreEqual(
            new[] { "notifications" },
            features.RootElement.EnumerateArray().Select(item => item.GetString()).ToArray());
    }

    [TestMethod]
    public void ImportRefusesBinaryPropertyListsWithAClearError()
    {
        var target = new Dictionary<string, string>(StringComparer.Ordinal) { ["distance_unit"] = "miles" };

        var error = Assert.ThrowsExactly<InvalidDataException>(() =>
            SettingsTransfer.Import("bplist00binary", target));

        StringAssert.Contains(error.Message, "Binary property lists");
        Assert.AreEqual("miles", target["distance_unit"]);
    }

    [TestMethod]
    public void ImportRefusesCredentialKeysAndUnsupportedValuesInPropertyLists()
    {
        var target = new Dictionary<string, string>(StringComparer.Ordinal) { ["distance_unit"] = "miles" };
        const string credential = """
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0"><dict>
              <key>distance_unit</key><string>kilometers</string>
              <key>owner_email</key><string>someone@example.com</string>
            </dict></plist>
            """;
        Assert.ThrowsExactly<InvalidDataException>(() => SettingsTransfer.Import(credential, target));
        Assert.AreEqual("miles", target["distance_unit"]);

        const string unsupported = """
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0"><dict>
              <key>distance_unit</key><date>2026-01-01T00:00:00Z</date>
            </dict></plist>
            """;
        Assert.ThrowsExactly<InvalidDataException>(() => SettingsTransfer.Import(unsupported, target));
        Assert.AreEqual("miles", target["distance_unit"]);
    }

    [TestMethod]
    public void ImportRefusesDeeplyNestedPropertyListsInsteadOfOverflowingTheStack()
    {
        var nested = "<string>x</string>";
        for (var depth = 0; depth < 200; depth++)
        {
            nested = "<array>" + nested + "</array>";
        }

        var plist = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
            + "<plist version=\"1.0\"><dict>"
            + "<key>distance_unit</key><string>miles</string>"
            + "<key>history_page_sizes</key>" + nested
            + "</dict></plist>";
        var target = new Dictionary<string, string>(StringComparer.Ordinal) { ["distance_unit"] = "kilometers" };

        var error = Assert.ThrowsExactly<InvalidDataException>(() => SettingsTransfer.Import(plist, target));

        StringAssert.Contains(error.Message, "nested too deeply");
        Assert.AreEqual("kilometers", target["distance_unit"]);
    }

    [TestMethod]
    public void ImportReadsMacPropertyListDataForThemesLayoutAndOverstayRules()
    {
        const string themeJson = """
            [{"id":"11111111-1111-4111-8111-111111111111","name":"Night",
              "accentHex":"#B5770F","lightBackgroundHex":"#FFFFFF","darkBackgroundHex":"#000000"}]
            """;
        const string layoutJson = """
            {"version":5,"tabContents":{"builtin:vehicle":["battery"]},
             "hiddenItems":[],"customTabs":[{"id":"22222222-2222-4222-8222-222222222222",
             "name":"Mine","symbol":"star.fill"}],"tabOrder":["builtin:vehicle"]}
            """;
        const string overstayJson = """
            [{"id":"33333333-3333-4333-8333-333333333333","scope":"charger",
              "target":"CHARGER-1","graceMinutes":10,"amount":60,"unit":"per_hour","currencySymbol":"kr"}]
            """;
        var plist = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
            + "<plist version=\"1.0\"><dict>"
            + "<key>distance_unit</key><string>miles</string>"
            + "<key>custom_themes_v1</key><data>" + Data(themeJson) + "</data>"
            + "<key>tab_composition_v1</key><data>" + Data(layoutJson) + "</data>"
            + "<key>electricity_overstay_rules_v1</key><data>" + Data(overstayJson) + "</data>"
            + "</dict></plist>";

        var result = SettingsTransfer.ImportWithReport(plist);

        Assert.IsFalse(result.HasNotes, string.Join("; ", result.Notes.Select(note => note.Reason)));
        Assert.AreEqual("miles", result.Values["distance_unit"]);
        using var themes = JsonDocument.Parse(result.Values["custom_themes_v1"]);
        Assert.AreEqual("Night", themes.RootElement[0].GetProperty("name").GetString());
        using var layout = JsonDocument.Parse(result.Values["tab_composition_v1"]);
        Assert.AreEqual("22222222-2222-4222-8222-222222222222",
            layout.RootElement.GetProperty("customTabs")[0].GetProperty("id").GetString());
        CollectionAssert.AreEqual(
            new[] { "battery" },
            layout.RootElement.GetProperty("tabContents").GetProperty("builtin:vehicle")
                .EnumerateArray().Select(item => item.GetString()).ToArray());
        using var overstay = JsonDocument.Parse(result.Values["electricity_overstay_rules_v1"]);
        var rule = overstay.RootElement[0];
        Assert.AreEqual("CHARGER-1", rule.GetProperty("target").GetString());
        Assert.AreEqual("per_hour", rule.GetProperty("unit").GetString());
        Assert.AreEqual(10, rule.GetProperty("graceMinutes").GetInt32());
    }

    [TestMethod]
    public void ImportSkipsMalformedPropertyListDataWithANote()
    {
        const string overstayJson = """
            [{"id":"33333333-3333-4333-8333-333333333333","scope":"charger",
              "target":"CHARGER-1","graceMinutes":10,"amount":60,"unit":"per_hour","currencySymbol":"kr"}]
            """;
        var plist = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
            + "<plist version=\"1.0\"><dict>"
            + "<key>distance_unit</key><string>miles</string>"
            + "<key>custom_themes_v1</key><data>%%not-base64%%</data>"
            + "<key>tab_composition_v1</key><data>" + Data("[1,2]") + "</data>"
            + "<key>electricity_overstay_rules_v1</key><data>" + Data(overstayJson) + "</data>"
            + "</dict></plist>";
        var target = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["custom_themes_v1"] = "[]",
            ["tab_composition_v1"] = "{}",
            ["electricity_overstay_rules_v1"] = "[]"
        };

        var notes = SettingsTransfer.ImportWithReport(plist, target);

        CollectionAssert.AreEquivalent(
            new[] { "custom_themes_v1", "tab_composition_v1" },
            notes.Select(note => note.Key).ToArray());
        StringAssert.Contains(string.Join("; ", notes.Select(note => note.Reason)), "base64");
        StringAssert.Contains(string.Join("; ", notes.Select(note => note.Reason)), "JSON object");
        Assert.IsFalse(target.ContainsKey("custom_themes_v1"));
        Assert.IsFalse(target.ContainsKey("tab_composition_v1"));
        Assert.AreEqual("miles", target["distance_unit"]);
        using var overstay = JsonDocument.Parse(target["electricity_overstay_rules_v1"]);
        Assert.AreEqual("per_hour", overstay.RootElement[0].GetProperty("unit").GetString());
    }

    [TestMethod]
    public void ImportRefusesCredentialMaterialInsidePropertyListData()
    {
        const string themeJson = "[{\"id\":\"theme\",\"access_token\":\"abcdefghijklmnopqrstuvwxyz012345\"}]";
        var plist = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
            + "<plist version=\"1.0\"><dict>"
            + "<key>distance_unit</key><string>miles</string>"
            + "<key>custom_themes_v1</key><data>" + Data(themeJson) + "</data>"
            + "</dict></plist>";
        var target = new Dictionary<string, string>(StringComparer.Ordinal) { ["distance_unit"] = "kilometers" };

        Assert.ThrowsExactly<InvalidDataException>(() => SettingsTransfer.Import(plist, target));
        Assert.AreEqual("kilometers", target["distance_unit"]);
    }

    [TestMethod]
    public void CustomThemeSelectionsExportWithoutBeingTreatedAsTokens()
    {
        var prefs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["app_theme"] = "custom:11111111-1111-4111-8111-111111111111",
            ["theme_for_polestar"] = "custom:22222222-2222-4222-8222-222222222222"
        };

        var json = SettingsTransfer.Export(prefs);
        var plist = SettingsTransfer.ExportPropertyList(prefs);

        // The audit masks the UUID only in its private copy; the export keeps the real ID.
        StringAssert.Contains(json, "custom:11111111-1111-4111-8111-111111111111");
        StringAssert.Contains(json, "custom:22222222-2222-4222-8222-222222222222");
        StringAssert.Contains(plist, "custom:11111111-1111-4111-8111-111111111111");
    }

    [TestMethod]
    public void PlistUsesMacLanguageAndPressureNames()
    {
        var prefs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["interface_language"] = "sv",
            ["pressure_unit"] = "kpa"
        };

        var plist = SettingsTransfer.ExportPropertyList(prefs);

        StringAssert.Contains(plist, "<string>swedish</string>");
        StringAssert.Contains(plist, "<string>kilopascals</string>");
    }

    [TestMethod]
    public void PlistUsesMacSupportedFallbacksForWindowsOnlyVocabulary()
    {
        var prefs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["interface_language"] = "nn",
            ["pressure_unit"] = "bar",
            ["update_check_interval"] = "manual"
        };

        var plist = SettingsTransfer.ExportPropertyList(prefs);

        // macOS has one Norwegian, no bar pressure unit and no manual update interval.
        StringAssert.Contains(plist, "<string>norwegian</string>");
        StringAssert.Contains(plist, "<string>kilopascals</string>");
        StringAssert.Contains(plist, "<string>daily</string>");
    }

    [TestMethod]
    public void UuidShapedSecretUnderANonIdentifierFieldIsStillRefused()
    {
        var prefs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["custom_themes_v1"] =
                """[{"id":"11111111-1111-4111-8111-111111111111","apiKey":"22222222-2222-4222-8222-222222222222"}]"""
        };

        Assert.ThrowsExactly<ExportAuditException>(() => SettingsTransfer.Export(prefs));
        Assert.ThrowsExactly<ExportAuditException>(() => SettingsTransfer.ExportPropertyList(prefs));
    }

    [TestMethod]
    public void WideCardLayoutIsNotExportedToAPropertyList()
    {
        // The wide-card layout had no reader on Windows, so it left the macOS allowlist:
        // a property-list export no longer carries the key at all.
        var prefs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["wide_card_layout"] = "two-columns"
        };

        var plist = SettingsTransfer.ExportPropertyList(prefs);

        Assert.IsFalse(plist.Contains("wide_card_layout", StringComparison.Ordinal));
    }

    [TestMethod]
    public void PropertyListExportRoundTripsThemesLayoutAndOverstayRules()
    {
        const string themeJson = """
            [{"id":"11111111-1111-4111-8111-111111111111","name":"Night",
              "accentHex":"#B5770F","lightBackgroundHex":"#FFFFFF","darkBackgroundHex":"#000000"}]
            """;
        const string layoutJson = """
            {"version":5,"tabContents":{"builtin:vehicle":["battery"]},
             "hiddenItems":[],"customTabs":[{"id":"22222222-2222-4222-8222-222222222222",
             "name":"Mine","symbol":"star.fill"}],"tabOrder":["builtin:vehicle"]}
            """;
        const string overstayJson = """
            [{"Id":"33333333-3333-4333-8333-333333333333","Scope":"Charger",
              "Target":"CHARGER-1","GraceMinutes":10,"Amount":60,"Unit":"perHour","CurrencySymbol":"kr"}]
            """;
        var prefs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["distance_unit"] = "miles",
            ["enabled_features_v2"] = "[\"notifications\",\"remote-locks\"]",
            ["custom_themes_v1"] = themeJson,
            ["tab_composition_v1"] = layoutJson,
            ["electricity_overstay_rules_v1"] = overstayJson,
            ["grid_tariff_kind"] = "elvia",
            ["hotkey_panel"] = "Ctrl+Alt+P",
            ["session_token"] = "abcdefghijklmnopqrstuvwxyz012345",
            ["polestar-email"] = "someone@example.com"
        };

        var json = SettingsTransfer.Export(prefs);
        var plist = SettingsTransfer.ExportPropertyList(prefs);

        StringAssert.Contains(json, "grid_tariff_kind");
        Assert.IsFalse(json.Contains("session_token", StringComparison.Ordinal));
        Assert.IsFalse(json.Contains("someone@example.com", StringComparison.Ordinal));
        StringAssert.StartsWith(plist, "<?xml");
        StringAssert.Contains(plist, "<data>");
        Assert.IsFalse(plist.Contains("grid_tariff_kind", StringComparison.Ordinal),
            "The macOS importer refuses a key outside its allowlist.");
        Assert.IsFalse(plist.Contains("hotkey_panel", StringComparison.Ordinal));
        Assert.IsFalse(plist.Contains("session_token", StringComparison.Ordinal));
        Assert.IsFalse(plist.Contains("someone@example.com", StringComparison.Ordinal));
        Assert.IsFalse(plist.Contains("remote-locks", StringComparison.Ordinal));

        var imported = SettingsTransfer.ImportWithReport(plist);

        Assert.IsFalse(imported.HasNotes, string.Join("; ", imported.Notes.Select(note => note.Reason)));
        Assert.AreEqual("miles", imported.Values["distance_unit"]);
        using var features = JsonDocument.Parse(imported.Values["enabled_features_v2"]);
        CollectionAssert.AreEqual(
            new[] { "notifications" },
            features.RootElement.EnumerateArray().Select(item => item.GetString()).ToArray());
        using var themes = JsonDocument.Parse(imported.Values["custom_themes_v1"]);
        Assert.AreEqual("Night", themes.RootElement[0].GetProperty("name").GetString());
        using var layout = JsonDocument.Parse(imported.Values["tab_composition_v1"]);
        Assert.AreEqual("Mine",
            layout.RootElement.GetProperty("customTabs")[0].GetProperty("name").GetString());
        using var overstay = JsonDocument.Parse(imported.Values["electricity_overstay_rules_v1"]);
        var rule = overstay.RootElement[0];
        Assert.AreEqual("charger", rule.GetProperty("scope").GetString());
        Assert.AreEqual("per_hour", rule.GetProperty("unit").GetString());
        Assert.AreEqual("CHARGER-1", rule.GetProperty("target").GetString());
        Assert.AreEqual(10, rule.GetProperty("graceMinutes").GetInt32());
        Assert.IsFalse(rule.TryGetProperty("GraceMinutes", out _));
        Assert.IsFalse(rule.TryGetProperty("Unit", out _));
    }

    [TestMethod]
    public void BothExportsKeepConsentIdentityAndSecretKeysHome()
    {
        var prefs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["distance_unit"] = "miles",
            ["session_token"] = "abcdefghijklmnopqrstuvwxyz012345",
            ["polestar-email"] = "someone@example.com",
            ["api_key"] = "secret",
            ["nickname"] = "Car",
            ["theme_for_vin"] = "circuitBlue",
            ["persist_location_history"] = "true",
            ["onboarding_complete"] = "true",
            ["automation_enabled"] = "true",
            ["require_biometrics_for_remote_controls"] = "true",
            ["polestar_connection_mode"] = "dataPortal",
            ["volvo_session_identity"] = "volvoID"
        };

        foreach (var archive in new[] { SettingsTransfer.Export(prefs), SettingsTransfer.ExportPropertyList(prefs) })
        {
            StringAssert.Contains(archive, "distance_unit");
            foreach (var forbidden in new[]
                     {
                         "session_token", "polestar-email", "api_key", "nickname", "theme_for_vin",
                         "persist_location_history", "onboarding_complete", "automation_enabled",
                         "require_biometrics_for_remote_controls", "polestar_connection_mode",
                         "volvo_session_identity", "someone@example.com"
                     })
            {
                Assert.IsFalse(archive.Contains(forbidden, StringComparison.Ordinal), forbidden);
            }
        }
    }

    [TestMethod]
    public void BothExportsStillRefuseASecretHiddenInATransferableValue()
    {
        var prefs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["notify_webhook"] = "https://example.invalid/hook?access_token=abcdefghijklmnopqrstuvwxyz012345"
        };
        var structured = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["custom_themes_v1"] =
                "[{\"id\":\"theme\",\"access_token\":\"abcdefghijklmnopqrstuvwxyz012345\"}]"
        };

        Assert.ThrowsExactly<ExportAuditException>(() => SettingsTransfer.Export(prefs));
        Assert.ThrowsExactly<ExportAuditException>(() => SettingsTransfer.ExportPropertyList(prefs));
        Assert.ThrowsExactly<ExportAuditException>(() => SettingsTransfer.Export(structured));
        Assert.ThrowsExactly<ExportAuditException>(() => SettingsTransfer.ExportPropertyList(structured));
    }

    [TestMethod]
    public void ImportRejectsMalformedArchivesAndUnsupportedValuesAtomically()
    {
        var target = new Dictionary<string, string>(StringComparer.Ordinal) { ["app_theme"] = "hisingen" };
        string[] archives =
        [
            "not json",
            "[]",
            "{\"time_format\":null}",
            "{\"time_format\":[1,2]}",
            "{\"time_format\":{\"value\":\"12h\"}}"
        ];

        foreach (var archive in archives)
        {
            Assert.ThrowsExactly<InvalidDataException>(() => SettingsTransfer.Import(archive, target));
            Assert.AreEqual("hisingen", target["app_theme"], archive);
        }
    }

    [TestMethod]
    public void ImportResetsTransferableKeysThatAreAbsentFromTheArchive()
    {
        var target = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["app_theme"] = "charcoalGold",
            ["panel_size"] = "grand",
            ["notify_low_battery"] = "true",
            ["persist_location_history"] = "false"
        };

        SettingsTransfer.Import("{\"distance_unit\":\"miles\"}", target);

        Assert.IsFalse(target.ContainsKey("app_theme"));
        Assert.IsFalse(target.ContainsKey("panel_size"));
        Assert.IsFalse(target.ContainsKey("notify_low_battery"));
        Assert.AreEqual("miles", target["distance_unit"]);
        Assert.AreEqual("false", target["persist_location_history"]);
    }

    [TestMethod]
    public void ImportMigratesRenamedThemeIdentifiersFromOlderArchives()
    {
        var target = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["vehicle_themes_v1"] = "{\"Y\":\"swedishGold\"}"
        };
        var archive = "{\"app_theme\":\"swedishGold\",\"theme_for_car\":\"\\\"cyanRacing\\\"\"}";

        SettingsTransfer.Import(archive, target);

        Assert.AreEqual("charcoalGold", target["app_theme"]);
        Assert.AreEqual("\"circuitBlue\"", target["theme_for_car"]);
        Assert.AreEqual("{\"Y\":\"charcoalGold\"}", target["vehicle_themes_v1"]);
    }

    [TestMethod]
    public void ImportFiltersRemoteFeaturesFromIncomingArchive()
    {
        var target = new Dictionary<string, string>(StringComparer.Ordinal);
        var archive = "{\"enabled_features_v2\":\"[\\\"notifications\\\",\\\"remote-locks\\\"]\"}";

        SettingsTransfer.Import(archive, target);

        using var features = JsonDocument.Parse(target["enabled_features_v2"]);
        var ids = features.RootElement.EnumerateArray().Select(item => item.GetString()).ToArray();
        CollectionAssert.AreEqual(new[] { "notifications" }, ids);
    }

    [TestMethod]
    public void ValidBackupWithThirteenCollectionsAndMacOsProvenancePasses()
    {
        var backup = ValidBackup();

        var result = Validate(backup);

        Assert.IsTrue(result.IsValid, string.Join("; ", result.Errors));
        Assert.AreEqual(0, result.Errors.Count);
        Assert.AreEqual(13, result.Collections.Count);
        Assert.AreEqual(HistoryBackupValidator.MacOsProvenance, result.Provenance);
        Assert.IsFalse(result.IncludesCoordinates);

        backup.Remove("provenance");
        Assert.IsTrue(Validate(backup).IsValid, "The source format predates the provenance field.");
    }

    [TestMethod]
    public void ForwardAndUnknownBackupSchemaVersionsAreRefused()
    {
        var backup = ValidBackup();
        backup["schema"] = "hisingen-backup-v2";
        var forward = Validate(backup);
        Assert.IsFalse(forward.IsValid);
        StringAssert.Contains(string.Join("; ", forward.Errors), "newer schema version");

        backup["schema"] = "hisingen-backup-v0";
        Assert.IsFalse(Validate(backup).IsValid);

        backup["schema"] = "hisingen-export-v1";
        Assert.IsFalse(Validate(backup).IsValid);
    }

    [TestMethod]
    public void MissingMalformedOrUnknownBackupFieldsAreRefused()
    {
        var backup = ValidBackup();
        backup.Remove("telemetry");
        Assert.IsFalse(Validate(backup).IsValid);

        backup = ValidBackup();
        backup["chargingSamples"] = new JsonObject();
        Assert.IsFalse(Validate(backup).IsValid);

        backup = ValidBackup();
        backup["tripTags"] = new JsonArray();
        Assert.IsFalse(Validate(backup).IsValid);

        backup = ValidBackup();
        backup["exportedAt"] = "not-a-timestamp";
        Assert.IsFalse(Validate(backup).IsValid);
    }

    [TestMethod]
    public void LocationDataRequiresExplicitConsent()
    {
        var backup = ValidBackup();
        backup["includesCoordinates"] = true;
        backup["telemetry"] = new JsonArray(new JsonObject
        {
            ["latitude"] = 57.7,
            ["longitude"] = 11.9
        });

        var refused = Validate(backup);
        Assert.IsFalse(refused.IsValid);
        StringAssert.Contains(string.Join("; ", refused.Errors), "explicit location consent");

        var accepted = Validate(backup, allowLocation: true);
        Assert.IsTrue(accepted.IsValid, string.Join("; ", accepted.Errors));
        Assert.IsTrue(accepted.IncludesCoordinates);
    }

    [TestMethod]
    public void LocationDataIsRefusedWhenTheExportFlagSaysNo()
    {
        var backup = ValidBackup();
        backup["chargingSessions"] = new JsonArray(new JsonObject { ["locationName"] = "Home/Garage" });

        var result = Validate(backup, allowLocation: true);

        Assert.IsFalse(result.IsValid);
        StringAssert.Contains(string.Join("; ", result.Errors), "without an export consent flag");
    }

    [TestMethod]
    public void CredentialFieldsInBackupCollectionsAreRejected()
    {
        var backup = ValidBackup();
        backup["remoteCommands"] = new JsonArray(new JsonObject { ["accessToken"] = "abc" });

        var result = Validate(backup, allowLocation: true);

        Assert.IsFalse(result.IsValid);
        StringAssert.Contains(string.Join("; ", result.Errors), "credential material");
    }

    [TestMethod]
    public void OnlyMacOsMigrationProvenanceIsAccepted()
    {
        var backup = ValidBackup();
        backup["provenance"] = "windows";
        Assert.IsFalse(Validate(backup).IsValid);

        backup["provenance"] = "macos-to-windows";
        var result = Validate(backup);
        Assert.IsTrue(result.IsValid, string.Join("; ", result.Errors));
        Assert.AreEqual(HistoryBackupValidator.MigrationProvenance, result.Provenance);
    }

    [TestMethod]
    public void OversizedMalformedAndWrongRootBackupsAreRefused()
    {
        var oversized = HistoryBackupValidator.Validate(
            ValidBackup().ToJsonString(),
            new HistoryBackupValidationOptions { MaximumBytes = Encoding.UTF8.GetByteCount("{}") });
        Assert.IsFalse(oversized.IsValid);

        Assert.IsFalse(HistoryBackupValidator.Validate("not json").IsValid);
        Assert.IsFalse(HistoryBackupValidator.Validate("[]").IsValid);
        Assert.IsFalse(HistoryBackupValidator.Validate(null!).IsValid);
    }
}
