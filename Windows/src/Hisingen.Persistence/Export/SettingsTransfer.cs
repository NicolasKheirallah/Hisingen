using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Security;

namespace Hisingen.Persistence.Export;

/// <summary>
/// The allowlisted settings archive from PreferencesStore+SettingsTransfer.swift. Presentation,
/// unit, notification and update preferences travel; identity, credentials, privacy consent,
/// history data and remote-command grants stay on the machine. Values are opaque strings, which
/// is how PreferencesStore already stores a coerced preference. <see cref="Export"/> writes the
/// Windows-to-Windows JSON archive; <see cref="ExportPropertyList"/> writes the XML property list
/// the macOS app imports, including its theme, tab-layout and overstay data payloads.
/// </summary>
public static class SettingsTransfer
{
    public const int MaximumArchiveBytes = 1_000_000;

    private const string FeaturesKey = "enabled_features_v2";
    private const string AppThemeKey = "app_theme";
    private const string ThemePrefix = "theme_for_";
    private const string VehicleThemesKey = "vehicle_themes_v1";
    private const string CustomThemesKey = "custom_themes_v1";
    private const string TabCompositionKey = "tab_composition_v1";
    private const string OverstayRulesKey = "electricity_overstay_rules_v1";

    // Theme, tab and rule identifiers are UUIDs. They are identifiers rather than credentials,
    // so the archive audit masks them instead of refusing a legitimate export as an opaque token.
    private static readonly Regex IdentifierPattern = new(
        @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // The audit reads human-readable JSON. Escaping a structured value's quotes as \u0022
    // would glue an escape to the following word and fake a 17-character VIN.
    private static readonly JsonSerializerOptions AuditJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // The fields the macOS Codable definitions read, in their encoded camelCase spelling.
    private static readonly string[] CustomThemeFields =
        ["id", "name", "accentHex", "lightBackgroundHex", "darkBackgroundHex"];

    private static readonly string[] OverstayRuleFields =
        ["id", "scope", "target", "graceMinutes", "amount", "unit", "currencySymbol"];

    // PreferencesStore+SettingsTransfer.swift's exact allowlist. The macOS importer refuses an
    // archive with any key outside it, so a plist export omits Windows-only transferable keys
    // such as grid_tariff_ and hotkey_ instead of producing an archive the Mac cannot read.
    private static readonly HashSet<string> MacOsTransferableKeys = new(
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
    ], StringComparer.Ordinal);

    private static readonly string[] MacOsTransferablePrefixes =
        ["notify_", "remote_", "night_", "electricity_", "theme_for_"];

    // AppFeature.swift: only known, non-remote identifiers survive a transfer.
    private static readonly HashSet<string> SafeFeatures = new(
    [
        "vehicle-identity", "owner-greeting", "vehicle-image", "charging-details",
        "vehicle-availability", "vehicle-health", "exterior-status", "tyre-and-warnings",
        "software-updates", "charging-schedule", "charge-locations", "climate-status",
        "trip-meters", "connectivity-diagnostics", "air-quality", "battery-diagnostics",
        "vehicle-weather", "vehicle-location", "multiple-vehicles", "notifications",
        "update-checks", "real-time-updates", "smart-charging-planner"
    ], StringComparer.Ordinal);

    // PreferencesStore+Migration.swift renamedThemeIdentifiers.
    private static readonly IReadOnlyDictionary<string, string> RenamedThemes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["swedishGold"] = "charcoalGold",
            ["cyanRacing"] = "circuitBlue"
        };

    /// <summary>Builds an archive from the transferable subset of <paramref name="prefs"/>.</summary>
    public static string Export(IReadOnlyDictionary<string, string> prefs)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        var values = TransferableValues(prefs);
        Audit(values, "settings.json");
        return JsonSerializer.Serialize(values);
    }

    /// <summary>
    /// Builds the transferable subset the macOS app imports as an XML property list. Custom themes,
    /// the tab composition and overstay rules travel as property-list data holding the same UTF-8
    /// JSON the macOS app stores. Windows-only transferable keys (the <c>grid_tariff_</c> and
    /// <c>hotkey_</c> families and app-only preferences) are omitted because the macOS importer
    /// refuses an archive naming a key outside its own allowlist. The JSON export stays the
    /// Windows-to-Windows format and is not read by the macOS app; this is the reciprocal one.
    /// </summary>
    public static string ExportPropertyList(IReadOnlyDictionary<string, string> prefs)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        var values = TransferableValues(prefs, macOsOnly: true);
        Audit(values, "settings.plist");

        var dictionary = new XElement("dict");
        foreach (var (key, value) in values)
        {
            dictionary.Add(new XElement("key", key));
            dictionary.Add(ToPropertyListValue(key, value));
        }

        var plist = new XElement("plist", new XAttribute("version", "1.0"), dictionary);
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
            + "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" "
            + "\"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n"
            + plist + "\n";
    }

    private static Dictionary<string, string> TransferableValues(
        IReadOnlyDictionary<string, string> prefs, bool macOsOnly = false)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in prefs)
        {
            if (!PreferenceKeys.IsTransferable(key)
                || (macOsOnly && !IsMacOsTransferable(key)))
            {
                continue;
            }

            values[key] = key == FeaturesKey ? TransferableFeatures(value) : value;
        }

        return values;
    }

    private static bool IsThemeSelectionKey(string key) =>
        string.Equals(key, AppThemeKey, StringComparison.Ordinal)
        || key.StartsWith(ThemePrefix, StringComparison.Ordinal);

    private static bool IsMacOsTransferable(string key) => MacOsTransferableKeys.Contains(key)
        || MacOsTransferablePrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal));

    private static void Audit(IReadOnlyDictionary<string, string> values, string documentName)
    {
        // The last step before the file picker writes: a transferable key whose value smuggled a
        // raw VIN, a coordinate or a token is refused whole. Structured collections carry
        // generated UUID identifiers; only those fields are masked for the audit. A UUID-shaped
        // secret under any other field must still reach the audit and refuse the export.
        var audited = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
        {
            audited[key] = AuditValue(key, value);
        }

        ExportAudit.InspectOrThrow(
            documentName, JsonSerializer.Serialize(audited, AuditJson), context: "settings");
    }

    private static string AuditValue(string key, string value)
    {
        if (IsThemeSelectionKey(key))
        {
            return MaskThemeIdentifier(value);
        }

        if (!IsDataKey(key))
        {
            return value;
        }

        try
        {
            using var document = JsonDocument.Parse(UnwrapStoredText(value));
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                MaskDataIdentifiers(document.RootElement, writer);
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (JsonException)
        {
            // Malformed data is refused on import and has no identifiers to preserve. Leave it
            // untouched so the audit sees any credential material it carries.
            return value;
        }
    }

    /// <summary>Masks exactly one UUID-shaped theme identifier, including the <c>custom:</c>
    /// prefix the Settings picker writes. Any other value is not a theme selection and is
    /// audited as written.</summary>
    private static string MaskThemeIdentifier(string value)
    {
        var text = value;
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
        {
            try
            {
                text = JsonSerializer.Deserialize<string>(text) ?? text;
            }
            catch (JsonException)
            {
                return value;
            }
        }

        var identifier = text.StartsWith("custom:", StringComparison.Ordinal)
            ? text["custom:".Length..]
            : text;
        return IsSingleIdentifier(identifier)
            ? value.Replace(identifier, "<id>", StringComparison.Ordinal)
            : value;
    }

    private static void MaskDataIdentifiers(JsonElement element, Utf8JsonWriter writer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    if (property.Value.ValueKind == JsonValueKind.String
                        && IsIdentifierField(property.Name)
                        && IsSingleIdentifier(property.Value.GetString()))
                    {
                        writer.WriteStringValue("<id>");
                    }
                    else
                    {
                        MaskDataIdentifiers(property.Value, writer);
                    }
                }

                writer.WriteEndObject();
                return;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    MaskDataIdentifiers(item, writer);
                }

                writer.WriteEndArray();
                return;
            default:
                element.WriteTo(writer);
                return;
        }
    }

    private static bool IsIdentifierField(string name) =>
        name.Equals("id", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Id", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("_id", StringComparison.OrdinalIgnoreCase);

    private static bool IsSingleIdentifier(string? value) =>
        value is not null
        && IdentifierPattern.IsMatch(value)
        && IdentifierPattern.Replace(value, string.Empty).Length == 0;

    /// <summary>
    /// Validates an archive before touching <paramref name="prefs"/>. Non-transferable keys,
    /// including consent and automation switches, are skipped so the rest still imports.
    /// Transferable keys already present are reset, then the archive is applied; a credential key
    /// or an invalid value leaves the dictionary unchanged. Use
    /// <see cref="ImportWithReport(string, IDictionary{string, string})"/> to receive the keys a
    /// malformed property-list data payload skipped.
    /// </summary>
    public static void Import(string archive, IDictionary<string, string> prefs) =>
        _ = ImportWithReport(archive, prefs);

    /// <summary>
    /// Same as <see cref="Import(string, IDictionary{string, string})"/>, and additionally reports
    /// property-list data keys that were skipped. A malformed data payload never refuses the
    /// archive: the key is left out with a note and every readable key still imports.
    /// </summary>
    public static IReadOnlyList<SettingsImportNote> ImportWithReport(
        string archive, IDictionary<string, string> prefs)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(prefs);

        if (Encoding.UTF8.GetByteCount(archive) > MaximumArchiveBytes)
        {
            throw new InvalidDataException("The settings archive is too large.");
        }

        // The source archives are XML property lists. Windows writes JSON, and reading both
        // keeps an archive from either platform in the same transfer action.
        if (LooksLikePropertyList(archive))
        {
            return ImportPropertyList(archive, prefs);
        }

        ImportJson(archive, prefs);
        return [];
    }

    private static void ImportJson(string archive, IDictionary<string, string> prefs)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(archive);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The settings archive is not valid JSON.", exception);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("The settings archive must be a JSON object.");
            }

            var incoming = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (CredentialKeyDetector.IsCredentialKey(property.Name)
                    || CredentialMigrationGuard.ContainsCredentialMaterial(property.Value))
                {
                    throw new InvalidDataException("The settings archive contains credential material.");
                }

                if (!PreferenceKeys.IsTransferable(property.Name))
                {
                    continue;
                }

                if (!PreferenceKeys.TryNormalizeTransferValue(
                        property.Name, property.Value, out _, out var value))
                {
                    throw new InvalidDataException("The settings archive contains an unsupported value.");
                }

                incoming[property.Name] = property.Name == FeaturesKey ? TransferableFeatures(value) : value;
            }

            ApplyIncoming(prefs, incoming);
        }
    }

    private static void ApplyIncoming(
        IDictionary<string, string> prefs, Dictionary<string, string> incoming)
    {
        foreach (var key in prefs.Keys.Where(PreferenceKeys.IsTransferable).ToArray())
        {
            prefs.Remove(key);
        }

        foreach (var (key, value) in incoming)
        {
            prefs[key] = MigrateThemeIdentifier(key, value);
        }

        MigrateVehicleThemes(prefs);
    }

    private static bool LooksLikePropertyList(string archive)
    {
        var trimmed = archive.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return trimmed.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("<plist", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("bplist00", StringComparison.Ordinal);
    }

    /// <summary>
    /// Reads the XML property list a Mac exports. Binary property lists are refused with a
    /// clear reason rather than misread as JSON; every other archive rule matches the JSON path.
    /// A <c>&lt;data&gt;</c> payload for a collection key is decoded on its own, so one malformed
    /// payload becomes a note instead of refusing every readable setting in the archive.
    /// </summary>
    private static IReadOnlyList<SettingsImportNote> ImportPropertyList(
        string archive, IDictionary<string, string> prefs)
    {
        if (archive.TrimStart().StartsWith("bplist00", StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "Binary property lists are not supported. Export the settings as XML.");
        }

        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(archive), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null
            });
            document = XDocument.Load(reader);
        }
        catch (XmlException exception)
        {
            throw new InvalidDataException("The settings archive is not valid XML.", exception);
        }

        if (document.Root is not { Name.LocalName: "plist" } root)
        {
            throw new InvalidDataException("The settings archive must be a property list.");
        }

        var dictionary = root.Elements().FirstOrDefault(element => element.Name.LocalName == "dict");
        if (dictionary is null)
        {
            throw new InvalidDataException("The settings archive must be a property-list dictionary.");
        }

        var children = dictionary.Elements().ToArray();
        if (children.Length % 2 != 0)
        {
            throw new InvalidDataException("The settings archive has an unmatched property-list key.");
        }

        var incoming = new Dictionary<string, string>(StringComparer.Ordinal);
        var notes = new List<SettingsImportNote>();
        for (var index = 0; index < children.Length; index += 2)
        {
            var keyElement = children[index];
            var valueElement = children[index + 1];
            if (keyElement.Name.LocalName != "key")
            {
                throw new InvalidDataException("The settings archive has a value without a key.");
            }

            var name = keyElement.Value;
            using var guarded = JsonDocument.Parse(JsonSerializer.Serialize(ToPlainObject(valueElement)));
            if (CredentialKeyDetector.IsCredentialKey(name)
                || CredentialMigrationGuard.ContainsCredentialMaterial(guarded.RootElement))
            {
                throw new InvalidDataException("The settings archive contains credential material.");
            }

            if (!PreferenceKeys.IsTransferable(name))
            {
                continue;
            }

            if (valueElement.Name.LocalName == "data")
            {
                if (!TryReadPropertyListData(name, valueElement.Value, out var data, out var reason))
                {
                    notes.Add(new SettingsImportNote(name, reason));
                    continue;
                }

                using var dataGuard = JsonDocument.Parse(data);
                if (CredentialMigrationGuard.ContainsCredentialMaterial(dataGuard.RootElement))
                {
                    throw new InvalidDataException("The settings archive contains credential material.");
                }

                incoming[name] = name == FeaturesKey ? TransferableFeatures(data) : data;
                continue;
            }

            if (!TryPropertyListValue(valueElement, out var value))
            {
                throw new InvalidDataException("The settings archive contains an unsupported value.");
            }

            value = WindowsValue(name, value);
            incoming[name] = name == FeaturesKey ? TransferableFeatures(value) : value;
        }

        ApplyIncoming(prefs, incoming);
        return notes;
    }

    private static bool IsDataKey(string key) =>
        key is CustomThemesKey or TabCompositionKey or OverstayRulesKey;

    private static JsonValueKind ExpectedDataKind(string key) =>
        key == TabCompositionKey ? JsonValueKind.Object : JsonValueKind.Array;

    private static bool TryReadPropertyListData(
        string key, string base64, out string json, out string reason)
    {
        json = string.Empty;
        if (!IsDataKey(key))
        {
            reason = "This key does not accept a property-list data value.";
            return false;
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            reason = "The property-list data is not valid base64.";
            return false;
        }

        string text;
        try
        {
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(bytes)
                .TrimStart('\uFEFF')
                .Trim();
        }
        catch (DecoderFallbackException)
        {
            reason = "The property-list data is not valid UTF-8.";
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var expected = ExpectedDataKind(key);
            if (document.RootElement.ValueKind != expected)
            {
                reason = expected == JsonValueKind.Array
                    ? "The property-list data is not a JSON array."
                    : "The property-list data is not a JSON object.";
                return false;
            }

            json = document.RootElement.GetRawText();
            reason = string.Empty;
            return true;
        }
        catch (JsonException)
        {
            reason = "The property-list data is not valid JSON.";
            return false;
        }
    }

    private static bool TryPropertyListValue(XElement element, out string value)
    {
        switch (element.Name.LocalName)
        {
            case "string":
                value = element.Value;
                return true;
            case "integer":
                if (long.TryParse(element.Value.Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var integer))
                {
                    value = integer.ToString(CultureInfo.InvariantCulture);
                    return true;
                }

                break;
            case "real":
                if (double.TryParse(element.Value.Trim(), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var real) && double.IsFinite(real))
                {
                    value = real.ToString("R", CultureInfo.InvariantCulture);
                    return true;
                }

                break;
            case "true":
                value = "true";
                return true;
            case "false":
                value = "false";
                return true;
            case "array":
            case "dict":
                // The reader's control list, theme map and page sizes are structured values.
                // They travel as JSON text, the same shape Windows stores for those keys.
                value = JsonSerializer.Serialize(ToPlainObject(element));
                return true;
        }

        value = string.Empty;
        return false;
    }

    private static object? ToPlainObject(XElement element)
    {
        switch (element.Name.LocalName)
        {
            case "string":
                return element.Value;
            case "integer":
                return long.TryParse(element.Value.Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var integer) ? integer : null;
            case "real":
                return double.TryParse(element.Value.Trim(), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var real) ? real : null;
            case "true":
                return true;
            case "false":
                return false;
            case "array":
                return element.Elements().Select(ToPlainObject).ToArray();
            case "dict":
                var children = element.Elements().ToArray();
                var result = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (var index = 0; index + 1 < children.Length; index += 2)
                {
                    result[children[index].Value] = ToPlainObject(children[index + 1]);
                }

                return result;
            default:
                return null;
        }
    }

    private static XElement ToPropertyListValue(string key, string raw)
    {
        if (IsDataKey(key))
        {
            var data = CanonicalDataJson(key, raw);
            return new XElement("data", Convert.ToBase64String(Encoding.UTF8.GetBytes(data)));
        }

        raw = MacOsValue(key, raw);
        var json = NormalizeTransferJson(raw);
        using var document = JsonDocument.Parse(json);
        return ToPropertyListValue(document.RootElement);
    }

    /// <summary>The macOS importer stores language, pressure and update-interval values by source
    /// name, not by the Windows canonical tag. Convert the values whose vocabularies differ and
    /// drop the Windows-only manual interval, which macOS would silently read as daily.</summary>
    private static string MacOsValue(string key, string raw)
    {
        string text = raw;
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
        {
            try
            {
                text = JsonSerializer.Deserialize<string>(raw) ?? raw;
            }
            catch (JsonException)
            {
                return raw;
            }
        }

        if (key == "interface_language")
        {
            var name = text switch
            {
                "sv" => "swedish",
                "en-US" => "english",
                "da" => "danish",
                "de" => "german",
                "es" => "spanish",
                "fi" => "finnish",
                "fr" => "french",
                "it" => "italian",
                "ko" => "korean",
                "nb" => "norwegian",
                "nn" => "norwegian",
                "nl" => "dutch",
                "pl" => "polish",
                "pt" => "portuguese",
                "zh-Hans" => "chinese",
                _ => text
            };
            return name == text ? raw : JsonSerializer.Serialize(name);
        }

        if (key == "pressure_unit")
        {
            var unit = text switch
            {
                "kpa" => "kilopascals",
                "bar" => "kilopascals",
                "psi" => "psi",
                _ => text
            };
            return unit == text ? raw : JsonSerializer.Serialize(unit);
        }

        if (key == "wide_card_layout")
        {
            var layout = text switch
            {
                "full-width" => "fullWidth",
                "two-columns" => "twoColumns",
                _ => text
            };
            return layout == text ? raw : JsonSerializer.Serialize(layout);
        }

        if (key == "update_check_interval" && text == "manual")
        {
            return JsonSerializer.Serialize("daily");
        }

        return raw;
    }

    /// <summary>The inverse of <see cref="MacOsValue"/> for a property list the Mac wrote.
    /// Language and pressure are already coerced by their descriptors when read; canonicalizing
    /// here keeps the imported dictionary consistent with the JSON path and maps the card-layout
    /// names the Mac stores.</summary>
    private static string WindowsValue(string key, string value)
    {
        if (key == "wide_card_layout")
        {
            return value switch
            {
                "fullWidth" => "full-width",
                "twoColumns" => "two-columns",
                _ => value
            };
        }

        return value;
    }

    /// <summary>
    /// Unwraps the one JSON-string layer a stored preference may carry and exposes JSON arrays
    /// and objects as structure. A plain value becomes a JSON string.
    /// </summary>
    private static string NormalizeTransferJson(string raw)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.String)
            {
                return document.RootElement.GetRawText();
            }

            var inner = document.RootElement.GetString() ?? string.Empty;
            return TryParseStructuredJson(inner, out var structured)
                ? structured
                : JsonSerializer.Serialize(inner);
        }
        catch (JsonException)
        {
            return JsonSerializer.Serialize(raw);
        }
    }

    private static bool TryParseStructuredJson(string text, out string raw)
    {
        raw = string.Empty;
        var trimmed = text.TrimStart();
        if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '['))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            {
                return false;
            }

            raw = document.RootElement.GetRawText();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static XElement ToPropertyListValue(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var dictionary = new XElement("dict");
                foreach (var property in element.EnumerateObject())
                {
                    dictionary.Add(new XElement("key", property.Name));
                    dictionary.Add(ToPropertyListValue(property.Value));
                }

                return dictionary;
            case JsonValueKind.Array:
                return new XElement("array", element.EnumerateArray().Select(ToPropertyListValue));
            case JsonValueKind.String:
                return new XElement("string", element.GetString() ?? string.Empty);
            case JsonValueKind.Number:
                return NumberElement(element);
            case JsonValueKind.True:
                return new XElement("true");
            case JsonValueKind.False:
                return new XElement("false");
            default:
                return new XElement("string", string.Empty);
        }
    }

    private static XElement NumberElement(JsonElement element)
    {
        if (element.TryGetInt64(out var integer))
        {
            return new XElement("integer", integer.ToString(CultureInfo.InvariantCulture));
        }

        var number = element.GetDouble();
        return double.IsFinite(number)
            ? new XElement("real", number.ToString("R", CultureInfo.InvariantCulture))
            : new XElement("string", element.GetRawText());
    }

    /// <summary>
    /// Reads the stored collection and writes the camelCase JSON its macOS Codable definition
    /// expects. A value that is not the expected JSON is copied as it stands; the import side
    /// skips one unreadable payload without refusing the archive.
    /// </summary>
    private static string CanonicalDataJson(string key, string raw)
    {
        var text = UnwrapStoredText(raw);
        try
        {
            using var document = JsonDocument.Parse(text);
            return key switch
            {
                CustomThemesKey when document.RootElement.ValueKind == JsonValueKind.Array =>
                    CanonicalObjects(document.RootElement, CustomThemeFields, NormalizeThemeField),
                OverstayRulesKey when document.RootElement.ValueKind == JsonValueKind.Array =>
                    CanonicalObjects(document.RootElement, OverstayRuleFields, NormalizeOverstayField),
                _ => document.RootElement.GetRawText()
            };
        }
        catch (JsonException)
        {
            return text;
        }
    }

    private static string UnwrapStoredText(string raw)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            return document.RootElement.ValueKind == JsonValueKind.String
                ? document.RootElement.GetString() ?? string.Empty
                : document.RootElement.GetRawText();
        }
        catch (JsonException)
        {
            return raw;
        }
    }

    private static string CanonicalObjects(
        JsonElement root,
        IReadOnlyList<string> fields,
        Func<string, string?, string?> normalize)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (var item in root.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || fields.Any(field => !TryGetPropertyIgnoreCase(item, field, out _)))
                {
                    item.WriteTo(writer);
                    continue;
                }

                writer.WriteStartObject();
                foreach (var field in fields)
                {
                    TryGetPropertyIgnoreCase(item, field, out var value);
                    writer.WritePropertyName(field);
                    if (value.ValueKind == JsonValueKind.String
                        && normalize(field, value.GetString()) is { } normalized)
                    {
                        writer.WriteStringValue(normalized);
                    }
                    else
                    {
                        value.WriteTo(writer);
                    }
                }

                foreach (var property in item.EnumerateObject())
                {
                    if (!fields.Contains(property.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        property.WriteTo(writer);
                    }
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string? NormalizeThemeField(string field, string? value) => null;

    private static string? NormalizeOverstayField(string field, string? value) => field switch
    {
        "scope" when value is not null => value.Trim().ToLowerInvariant() switch
        {
            "charger" => "charger",
            "location" => "location",
            _ => null
        },
        "unit" when value is not null => value.Trim()
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant() switch
        {
            "perhour" => "per_hour",
            "perminute" => "per_minute",
            _ => null
        },
        _ => null
    };

    private static bool TryGetPropertyIgnoreCase(
        JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>Imports into a fresh dictionary, for callers without an in-memory store.</summary>
    public static IReadOnlyDictionary<string, string> Import(string archive) =>
        ImportWithReport(archive).Values;

    /// <summary>
    /// Imports into a fresh dictionary and reports the data keys it skipped. The dictionary is
    /// empty of a skipped key, just as if that key had been absent from the archive.
    /// </summary>
    public static SettingsImportResult ImportWithReport(string archive)
    {
        var prefs = new Dictionary<string, string>(StringComparer.Ordinal);
        var notes = ImportWithReport(archive, prefs);
        return new SettingsImportResult(prefs, notes);
    }

    private static string TransferableFeatures(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                var safe = document.RootElement.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()!)
                    .Where(SafeFeatures.Contains)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(feature => feature, StringComparer.Ordinal)
                    .ToArray();
                return JsonSerializer.Serialize(safe);
            }

            if (document.RootElement.ValueKind == JsonValueKind.String)
            {
                var feature = document.RootElement.GetString()!;
                return SafeFeatures.Contains(feature) ? JsonSerializer.Serialize(feature) : "[]";
            }
        }
        catch (JsonException)
        {
            // A malformed feature grant must never carry a remote command into the archive.
            return "[]";
        }

        return "[]";
    }

    private static string MigrateThemeIdentifier(string key, string value)
    {
        if (key != AppThemeKey && !key.StartsWith(ThemePrefix, StringComparison.Ordinal))
        {
            return value;
        }

        var encoded = TryDecode(value, out var decoded);
        if (!RenamedThemes.TryGetValue(decoded, out var renamed))
        {
            return value;
        }

        return encoded ? JsonSerializer.Serialize(renamed) : renamed;
    }

    private static void MigrateVehicleThemes(IDictionary<string, string> prefs)
    {
        if (!prefs.TryGetValue(VehicleThemesKey, out var raw))
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            var themes = new Dictionary<string, string>(StringComparer.Ordinal);
            var changed = false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                {
                    themes[property.Name] = property.Value.GetRawText();
                    continue;
                }

                var value = property.Value.GetString()!;
                var encoded = TryDecode(value, out var decoded);
                if (RenamedThemes.TryGetValue(decoded, out var renamed))
                {
                    themes[property.Name] = encoded ? JsonSerializer.Serialize(renamed) : renamed;
                    changed = true;
                }
                else
                {
                    themes[property.Name] = value;
                }
            }

            if (changed)
            {
                prefs[VehicleThemesKey] = JsonSerializer.Serialize(themes);
            }
        }
        catch (JsonException)
        {
            // A corrupt theme map is left for its own descriptor to coerce.
        }
    }

    private static bool TryDecode(string raw, out string value)
    {
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
        {
            try
            {
                value = JsonSerializer.Deserialize<string>(raw) ?? raw;
                return true;
            }
            catch (JsonException)
            {
                value = raw;
                return false;
            }
        }

        value = raw;
        return false;
    }
}

/// <summary>One key whose property-list data was skipped; the rest of the archive still imported.</summary>
public sealed record SettingsImportNote(string Key, string Reason);

/// <summary>The preferences an import produced and the data keys it skipped.</summary>
public sealed record SettingsImportResult(
    IReadOnlyDictionary<string, string> Values,
    IReadOnlyList<SettingsImportNote> Notes)
{
    public bool HasNotes => Notes.Count > 0;
}

/// <summary>Options for validating a macOS history backup before a Windows migration.</summary>
public sealed record HistoryBackupValidationOptions
{
    /// <summary>
    /// Precise coordinates and place names are opt-in, mirroring the source backup export.
    /// </summary>
    public bool AllowLocation { get; init; }

    public int MaximumBytes { get; init; } = HistoryBackupValidator.MaximumBackupBytes;
}

/// <summary>The outcome of a backup check. Every reason is a refusal, not a warning.</summary>
public sealed record HistoryBackupValidationResult(
    IReadOnlyList<string> Errors,
    string Provenance,
    bool IncludesCoordinates,
    IReadOnlyList<string> Collections)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// Read-only gate for the full-history <c>hisingen-backup-v1</c> document. The source format has
/// no import; before a Windows migration this checks the schema, its 13 collections, consent and
/// provenance. A successful result carries the provenance a migration must stamp on every row.
/// </summary>
public static class HistoryBackupValidator
{
    public const string Schema = "hisingen-backup-v1";
    public const int SupportedVersion = 1;
    public const int MaximumBackupBytes = 50_000_000;
    public const string MacOsProvenance = "macOS";
    public const string MigrationProvenance = "macos-to-windows";

    private const string SchemaPrefix = "hisingen-backup-v";

    /// <summary>The 13 collections of VehicleDatabase+Backup.swift, in source order.</summary>
    public static readonly IReadOnlyList<string> Collections =
    [
        "chargingSessions", "telemetry", "chargingSamples", "batteryHealth", "airQuality",
        "tyrePressure", "warningEvents", "remoteCommands", "connectivity", "cabinClimate",
        "fuelEntries", "maintenanceEntries", "ownership"
    ];

    private static readonly HashSet<string> MetadataFields = new(
        ["schema", "exportedAt", "includesCoordinates", "provenance"], StringComparer.Ordinal);

    private static readonly HashSet<string> CollectionNames =
        new(Collections, StringComparer.Ordinal);

    private static readonly HashSet<string> CredentialFields = new(
        ["password", "secret", "api_key", "apikey", "token", "credential", "email"],
        StringComparer.Ordinal);

    private static readonly HashSet<string> LocationFields = new(
    [
        "latitude", "longitude", "startLatitude", "startLongitude", "endLatitude", "endLongitude",
        "locationName", "address"
    ], StringComparer.Ordinal);

    public static HistoryBackupValidationResult Validate(
        string json, HistoryBackupValidationOptions? options = null)
    {
        options ??= new HistoryBackupValidationOptions();
        var errors = new List<string>();
        if (json is null)
        {
            errors.Add("The backup is missing.");
            return Failure(errors);
        }

        if (Encoding.UTF8.GetByteCount(json) > options.MaximumBytes)
        {
            errors.Add("The backup is too large.");
            return Failure(errors);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            errors.Add("The backup is not valid JSON: " + exception.Message);
            return Failure(errors);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errors.Add("The backup root must be a JSON object.");
                return Failure(errors);
            }

            ValidateSchema(root, errors);
            var includesCoordinates = ReadIncludesCoordinates(root, errors);
            ValidateTimestamp(root, errors);
            var provenance = ReadProvenance(root, errors);
            ValidateFields(root, errors);
            ValidateCollections(root, includesCoordinates, options.AllowLocation, errors);

            return new HistoryBackupValidationResult(
                [.. errors], provenance, includesCoordinates,
                [.. Collections.Where(name => root.TryGetProperty(name, out _))]);
        }
    }

    private static void ValidateSchema(JsonElement root, List<string> errors)
    {
        if (!root.TryGetProperty("schema", out var element)
            || element.ValueKind != JsonValueKind.String)
        {
            errors.Add("The backup has no schema identifier.");
            return;
        }

        var schema = element.GetString()!;
        if (!schema.StartsWith(SchemaPrefix, StringComparison.Ordinal)
            || !int.TryParse(schema.AsSpan(SchemaPrefix.Length), NumberStyles.None,
                CultureInfo.InvariantCulture, out var version))
        {
            errors.Add("The backup schema is not a Hisingen backup schema.");
        }
        else if (version > SupportedVersion)
        {
            errors.Add("The backup uses a newer schema version that this build cannot read.");
        }
        else if (version < SupportedVersion)
        {
            errors.Add("The backup uses an unsupported older schema version.");
        }
    }

    private static bool ReadIncludesCoordinates(JsonElement root, List<string> errors)
    {
        if (!root.TryGetProperty("includesCoordinates", out var element)
            || element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            errors.Add("The backup must state whether it includes coordinates.");
            return false;
        }

        return element.GetBoolean();
    }

    private static void ValidateTimestamp(JsonElement root, List<string> errors)
    {
        if (!root.TryGetProperty("exportedAt", out var element)
            || element.ValueKind != JsonValueKind.String
            || !DateTimeOffset.TryParse(element.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out _))
        {
            errors.Add("The backup has no valid exportedAt timestamp.");
        }
    }

    private static string ReadProvenance(JsonElement root, List<string> errors)
    {
        // The source format predates the field: its own schema already identifies macOS origin.
        if (!root.TryGetProperty("provenance", out var element))
        {
            return MacOsProvenance;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            errors.Add("The backup provenance must be a string.");
            return MacOsProvenance;
        }

        var value = element.GetString()!;
        if (string.Equals(value, MacOsProvenance, StringComparison.OrdinalIgnoreCase))
        {
            return MacOsProvenance;
        }

        if (string.Equals(value, MigrationProvenance, StringComparison.OrdinalIgnoreCase))
        {
            return MigrationProvenance;
        }

        errors.Add("The backup provenance does not identify a macOS migration.");
        return MacOsProvenance;
    }

    private static void ValidateFields(JsonElement root, List<string> errors)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (!MetadataFields.Contains(property.Name) && !CollectionNames.Contains(property.Name))
            {
                errors.Add("The backup contains an unexpected field: " + property.Name);
            }
        }
    }

    private static void ValidateCollections(
        JsonElement root, bool includesCoordinates, bool allowLocation, List<string> errors)
    {
        foreach (var name in Collections)
        {
            if (!root.TryGetProperty(name, out var collection)
                || collection.ValueKind != JsonValueKind.Array)
            {
                errors.Add("The backup is missing the " + name + " collection.");
                continue;
            }

            if (HasCredentialField(collection))
            {
                errors.Add("The " + name + " collection carries credential material.");
            }

            if (!HasField(collection, LocationFields))
            {
                continue;
            }

            if (!includesCoordinates)
            {
                errors.Add("The " + name + " collection carries location data without an export consent flag.");
            }

            if (!allowLocation)
            {
                errors.Add("The " + name + " collection needs explicit location consent to migrate.");
            }
        }
    }

    private static bool HasCredentialField(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (IsCredentialFieldName(property.Name) && !IsEmpty(property.Value))
                    {
                        return true;
                    }

                    if (HasCredentialField(property.Value))
                    {
                        return true;
                    }
                }

                return false;
            case JsonValueKind.Array:
                return element.EnumerateArray().Any(HasCredentialField);
            default:
                return false;
        }
    }

    private static bool IsCredentialFieldName(string name)
    {
        var folded = new string([.. name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
        return CredentialFields.Any(field => folded.Contains(field, StringComparison.Ordinal));
    }

    private static bool HasField(JsonElement element, HashSet<string> names)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (names.Contains(property.Name) && !IsEmpty(property.Value))
                    {
                        return true;
                    }

                    if (HasField(property.Value, names))
                    {
                        return true;
                    }
                }

                return false;
            case JsonValueKind.Array:
                return element.EnumerateArray().Any(item => HasField(item, names));
            default:
                return false;
        }
    }

    private static bool IsEmpty(JsonElement element) =>
        element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
        || (element.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(element.GetString()));

    private static HistoryBackupValidationResult Failure(IReadOnlyList<string> errors) =>
        new(errors, MacOsProvenance, false, []);
}
