using System.Text;
using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;

namespace Hisingen.Persistence.Security;

/// <summary>
/// Where an archive came from, when it was read and whether precise coordinates were consented.
/// Presence of provenance is mandatory; a bare collection of values is never an import.
/// </summary>
public sealed record MigrationProvenance(
    string SourcePlatform,
    string SourceVersion,
    DateTimeOffset ImportedAt,
    bool PreciseLocationConsented);

/// <summary>
/// An untrusted macOS archive. Preference values stay as raw JSON so nested objects can be
/// inspected; history rows remain opaque until their collection passes the manifest.
/// </summary>
public sealed record MigrationArchive(
    MigrationProvenance? Provenance,
    IReadOnlyDictionary<string, JsonElement> Preferences,
    IReadOnlyDictionary<string, IReadOnlyList<JsonElement>> History)
{
    public static MigrationArchive Empty(MigrationProvenance? provenance = null) =>
        new(provenance,
            new Dictionary<string, JsonElement>(StringComparer.Ordinal),
            new Dictionary<string, IReadOnlyList<JsonElement>>(StringComparer.Ordinal));
}

/// <summary>A validated archive: typed preference keys and only allowlisted history collections.</summary>
public sealed record MigrationPlan(
    MigrationProvenance Provenance,
    IReadOnlyDictionary<string, string> Preferences,
    IReadOnlyDictionary<string, IReadOnlyList<JsonElement>> History);

/// <summary>
/// Validates first, mutates second. Every refusal is raised before the destination is touched,
/// so an archive carrying credentials or an unknown collection cannot leave a partial import.
/// </summary>
public static class CredentialMigrationGuard
{
    /// <summary>The 13 backup collections of the macOS export, in export order.</summary>
    public static readonly IReadOnlyList<string> AllowedHistoryCollections =
    [
        "chargingSessions", "telemetry", "chargingSamples", "batteryHealth", "airQuality",
        "tyrePressure", "warningEvents", "remoteCommands", "connectivity", "cabinClimate",
        "fuelEntries", "maintenanceEntries", "ownership"
    ];

    private static readonly string[] ForbiddenFragments =
        ["token", "password", "secret", "apikey", "session", "email"];

    private static readonly string[] KeychainMarkers =
        ["keychain", "credential", "internetpassword", "genericpassword", "accessgroup"];

    public static MigrationProvenance RequireProvenance(MigrationProvenance? provenance)
    {
        if (provenance is null
            || string.IsNullOrWhiteSpace(provenance.SourcePlatform)
            || string.IsNullOrWhiteSpace(provenance.SourceVersion))
        {
            throw new InvalidDataException("A migration archive requires provenance.");
        }

        return provenance;
    }

    /// <summary>Detects credential names in camelCase, snake_case and separator variants.</summary>
    public static bool IsCredentialKey(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }

        var folded = Fold(key);
        return ForbiddenFragments.Any(fragment => folded.Contains(fragment, StringComparison.Ordinal));
    }

    public static MigrationPlan Validate(MigrationArchive archive)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(archive.Preferences);
        ArgumentNullException.ThrowIfNull(archive.History);
        var provenance = RequireProvenance(archive.Provenance);

        // Scan all preference keys and values before mapping any of them. A credential hidden
        // behind an otherwise transferable key must fail the whole archive, not just that key.
        foreach (var (key, value) in archive.Preferences)
        {
            if (IsCredentialKey(key) || ContainsCredentialMaterial(value))
            {
                throw new InvalidDataException("The archive contains a credential-shaped preference.");
            }
        }

        var history = new Dictionary<string, IReadOnlyList<JsonElement>>(StringComparer.Ordinal);
        foreach (var (collection, rows) in archive.History)
        {
            if (!AllowedHistoryCollections.Contains(collection, StringComparer.Ordinal))
            {
                throw new InvalidDataException("The archive contains an unknown history collection.");
            }

            // An admitted collection is still untrusted: credentials smuggled into a row are
            // refused before any of the plan reaches the destination.
            foreach (var row in rows)
            {
                if (ContainsCredentialMaterial(row))
                {
                    throw new InvalidDataException("The archive contains credential-shaped history.");
                }
            }

            history[collection] = rows;
        }

        return new MigrationPlan(provenance, PreferenceMigration.Map(archive.Preferences, provenance), history);
    }

    /// <summary>Applies a validated plan. A refusal leaves the destination unchanged.</summary>
    public static MigrationPlan Apply(MigrationArchive archive, MigrationTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var plan = Validate(archive);
        target.Apply(plan);
        return plan;
    }

    internal static string Fold(string key) =>
        new([.. key.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    /// <summary>
    /// Deep scan used by the production settings import as well as migration validation. A nested
    /// token, Keychain pair or service/account object makes the whole archive untrusted.
    /// </summary>
    public static bool ContainsCredentialMaterial(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in value.EnumerateObject())
                {
                    var name = Fold(property.Name);
                    names.Add(name);
                    if (IsCredentialKey(property.Name)
                        || KeychainMarkers.Any(marker => name.Contains(marker, StringComparison.Ordinal))
                        || ContainsCredentialMaterial(property.Value))
                    {
                        return true;
                    }
                }

                // A generic Keychain item with no explicit marker still has this service/account pair.
                return names.Contains("service") && names.Contains("account");
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    if (ContainsCredentialMaterial(item))
                    {
                        return true;
                    }
                }

                return false;
            default:
                return false;
        }
    }
}

/// <summary>
/// Maps source camelCase raw identifiers onto Windows typed PreferenceKeys. The transfer
/// allowlist from SettingsCatalog and the PreferenceKeys descriptors both gate the result;
/// unknown identifiers are dropped instead of being written under an invented key.
/// </summary>
public static class PreferenceMigration
{
    private static readonly string[] TypedKeys =
    [
        PreferenceKeys.TimeFormat.Key,
        PreferenceKeys.InterfaceLanguage.Key,
        PreferenceKeys.AppearanceMode.Key,
        PreferenceKeys.AppTheme.Key,
        PreferenceKeys.PanelSize.Key,
        PreferenceKeys.ContentDensity.Key,
        PreferenceKeys.DistanceUnit.Key,
        PreferenceKeys.NowLimitStep.Key,
        PreferenceKeys.ElectricityPricePerKwh.Key,
        PreferenceKeys.ElectricityCurrencySymbol.Key,
        PreferenceKeys.ElectricityIncludesVat.Key,
        PreferenceKeys.HistorySampleRetentionDays.Key,
        PreferenceKeys.RemoteClimateTemperature.Key,
        PreferenceKeys.PersistLocationHistory.Key,
        PreferenceKeys.PrivacyRedactionEnabled.Key,
        PreferenceKeys.PrivateNotificationDetails.Key,
        PreferenceKeys.AutomaticallyCheckForUpdates.Key,
        PreferenceKeys.LaunchAtLogin.Key
    ];

    // The source persisted this one key with mixed casing; generic folding cannot recover it.
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["hisAppearanceMode"] = PreferenceKeys.AppearanceMode.Key,
        ["appearanceMode"] = PreferenceKeys.AppearanceMode.Key
    };

    /// <summary>
    /// Values are canonical JSON text, ready for the Windows preferences store. Only primitives
    /// are mapped; objects and arrays have no place in this transfer format.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Map(
        IReadOnlyDictionary<string, JsonElement> source,
        MigrationProvenance provenance)
    {
        ArgumentNullException.ThrowIfNull(source);
        _ = CredentialMigrationGuard.RequireProvenance(provenance);

        var mapped = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (sourceId, value) in source)
        {
            if (CredentialMigrationGuard.IsCredentialKey(sourceId))
            {
                continue;
            }

            var key = CanonicalKey(sourceId);
            var isLocation = string.Equals(key, PreferenceKeys.PersistLocationHistory.Key, StringComparison.Ordinal);
            if (!TypedKeys.Contains(key, StringComparer.Ordinal)
                || (!isLocation && (!SettingsResetPolicy.IsTransferable(key) || !PreferenceKeys.IsTransferable(key))))
            {
                continue;
            }

            if (!TryPrimitive(value, out var raw))
            {
                continue;
            }

            // An archive never grants precise location on its own: no explicit consent, no opt-in.
            if (isLocation && !provenance.PreciseLocationConsented)
            {
                raw = "false";
            }

            if (PreferenceKeys.TryNormalize(key, raw, out var normalized))
            {
                mapped[key] = normalized;
            }
        }

        return mapped;
    }

    private static string CanonicalKey(string sourceId)
    {
        if (Aliases.TryGetValue(sourceId, out var aliased))
        {
            return aliased;
        }

        return TypedKeys.Contains(sourceId, StringComparer.Ordinal) ? sourceId : ToSnakeCase(sourceId);
    }

    private static string ToSnakeCase(string value)
    {
        var builder = new StringBuilder(value.Length + 8);
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (character is '_' or '-')
            {
                if (builder.Length > 0 && builder[^1] != '_')
                {
                    builder.Append('_');
                }

                continue;
            }

            if (char.IsUpper(character))
            {
                var previous = index > 0 ? value[index - 1] : '\0';
                var next = index + 1 < value.Length ? value[index + 1] : '\0';
                if (char.IsLower(previous) || char.IsDigit(previous) || char.IsLower(next))
                {
                    builder.Append('_');
                }
            }

            builder.Append(char.ToLowerInvariant(character));
        }

        return builder.ToString().Trim('_');
    }

    private static bool TryPrimitive(JsonElement value, out string raw)
    {
        raw = string.Empty;
        if (value.ValueKind is JsonValueKind.String or JsonValueKind.Number
            or JsonValueKind.True or JsonValueKind.False)
        {
            raw = value.GetRawText();
            return true;
        }

        return false;
    }
}

/// <summary>
/// Destination of a migration. Overwriting keys and counts makes a replay of the same archive
/// a no-op rather than a second, duplicate import.
/// </summary>
public sealed class MigrationTarget
{
    private readonly Dictionary<string, string> preferences = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> historyRowCounts = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, string> Preferences => preferences;
    public IReadOnlyDictionary<string, int> HistoryRowCounts => historyRowCounts;

    public void Apply(MigrationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        foreach (var (key, value) in plan.Preferences)
        {
            preferences[key] = value;
        }

        foreach (var (collection, rows) in plan.History)
        {
            historyRowCounts[collection] = rows.Count;
        }
    }
}
