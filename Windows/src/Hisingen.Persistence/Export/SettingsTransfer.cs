using System.Globalization;
using System.Text;
using System.Text.Json;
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
/// is how PreferencesStore already stores a coerced preference.
/// </summary>
public static class SettingsTransfer
{
    public const int MaximumArchiveBytes = 1_000_000;

    private const string FeaturesKey = "enabled_features_v2";
    private const string AppThemeKey = "app_theme";
    private const string ThemePrefix = "theme_for_";
    private const string VehicleThemesKey = "vehicle_themes_v1";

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

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in prefs)
        {
            if (!PreferenceKeys.IsTransferable(key))
            {
                continue;
            }

            values[key] = key == FeaturesKey ? TransferableFeatures(value) : value;
        }

        var archive = JsonSerializer.Serialize(values);
        // The last step before the file picker writes: a transferable key whose value smuggled a
        // raw VIN, a coordinate or a token is refused whole.
        ExportAudit.InspectOrThrow("settings.json", archive, context: "settings");
        return archive;
    }

    /// <summary>
    /// Validates an archive before touching <paramref name="prefs"/>. Non-transferable keys,
    /// including consent and automation switches, are skipped so the rest still imports.
    /// Transferable keys already present are reset, then the archive is applied; a credential key
    /// or an invalid value leaves the dictionary unchanged.
    /// </summary>
    public static void Import(string archive, IDictionary<string, string> prefs)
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
            ImportPropertyList(archive, prefs);
            return;
        }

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
    /// </summary>
    private static void ImportPropertyList(string archive, IDictionary<string, string> prefs)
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

            if (!TryPropertyListValue(valueElement, out var value))
            {
                throw new InvalidDataException("The settings archive contains an unsupported value.");
            }

            incoming[name] = name == FeaturesKey ? TransferableFeatures(value) : value;
        }

        ApplyIncoming(prefs, incoming);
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

    /// <summary>Imports into a fresh dictionary, for callers without an in-memory store.</summary>
    public static IReadOnlyDictionary<string, string> Import(string archive)
    {
        var prefs = new Dictionary<string, string>(StringComparer.Ordinal);
        Import(archive, prefs);
        return prefs;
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
