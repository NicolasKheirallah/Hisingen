using System.Text.Json;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class CredentialMigrationTests
{
    private static readonly DateTimeOffset ImportedAt = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private static MigrationProvenance Provenance(bool preciseLocation = false) =>
        new("macOS", "15.3", ImportedAt, preciseLocation);

    private static JsonElement Value(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static IReadOnlyList<JsonElement> Rows(int count)
    {
        var rows = new List<JsonElement>(count);
        for (var index = 0; index < count; index++)
        {
            rows.Add(Value("{}"));
        }

        return rows;
    }

    private static MigrationArchive Archive(
        MigrationProvenance? provenance = null,
        IReadOnlyDictionary<string, JsonElement>? preferences = null,
        IReadOnlyDictionary<string, IReadOnlyList<JsonElement>>? history = null) =>
        new(provenance ?? Provenance(),
            preferences ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal),
            history ?? new Dictionary<string, IReadOnlyList<JsonElement>>(StringComparer.Ordinal));

    private static string Snapshot(MigrationTarget target)
    {
        var preferences = target.Preferences
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => $"{entry.Key}={entry.Value}");
        var history = target.HistoryRowCounts
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => $"{entry.Key}:{entry.Value}");
        return string.Join("|", preferences) + "#" + string.Join("|", history);
    }

    [TestMethod]
    public void ProvenanceIsRequiredBeforeAnythingIsImported()
    {
        var target = new MigrationTarget();

        Assert.ThrowsExactly<InvalidDataException>(() => CredentialMigrationGuard.Apply(
            new MigrationArchive(null,
                new Dictionary<string, JsonElement>(StringComparer.Ordinal),
                new Dictionary<string, IReadOnlyList<JsonElement>>(StringComparer.Ordinal)),
            target));
        Assert.ThrowsExactly<InvalidDataException>(() => CredentialMigrationGuard.Apply(
            Archive(provenance: new MigrationProvenance("macOS", " ", ImportedAt, false)), target));

        Assert.AreEqual(0, target.Preferences.Count);
        Assert.AreEqual(0, target.HistoryRowCounts.Count);
    }

    [TestMethod]
    public void CredentialKeysAreRefusedBeforeAnyMutation()
    {
        var target = new MigrationTarget();
        string[] forbiddenKeys =
        [
            "accessToken", "api_key", "password", "userEmail", "sessionToken", "clientSecret"
        ];

        foreach (var key in forbiddenKeys)
        {
            var preferences = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["timeFormat"] = Value("\"12h\""),
                [key] = Value("\"must-not-travel\"")
            };
            var archive = Archive(preferences: preferences);

            Assert.ThrowsExactly<InvalidDataException>(() => CredentialMigrationGuard.Apply(archive, target));
            Assert.AreEqual(0, target.Preferences.Count, $"{key} must refuse the whole archive");
        }

        Assert.AreEqual(0, target.HistoryRowCounts.Count);
    }

    [TestMethod]
    public void KeychainShapedObjectsAreRefusedBeforeAnyMutation()
    {
        var target = new MigrationTarget();
        string[] keychainValues =
        [
            """{"keychainItem":{"service":"hisingen","account":"user"}}""",
            """{"service":"hisingen","account":"user"}"""
        ];

        foreach (var json in keychainValues)
        {
            var preferences = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["timeFormat"] = Value("\"12h\""),
                ["theme_for_dark"] = Value(json)
            };
            var archive = Archive(preferences: preferences);

            Assert.ThrowsExactly<InvalidDataException>(() => CredentialMigrationGuard.Apply(archive, target));
            Assert.AreEqual(0, target.Preferences.Count);
        }
    }

    [TestMethod]
    public void CredentialKeysInsideHistoryRowsAreRefusedBeforeAnyMutation()
    {
        var history = new Dictionary<string, IReadOnlyList<JsonElement>>(StringComparer.Ordinal)
        {
            ["chargingSessions"] = [Value("""{"apiKey":"must-not-travel"}""")]
        };
        var target = new MigrationTarget();

        Assert.ThrowsExactly<InvalidDataException>(() =>
            CredentialMigrationGuard.Apply(Archive(history: history), target));
        Assert.AreEqual(0, target.HistoryRowCounts.Count);
        Assert.AreEqual(0, target.Preferences.Count);
    }

    [TestMethod]
    public void UnknownHistoryCollectionIsRefused()
    {
        var accepted = new Dictionary<string, IReadOnlyList<JsonElement>>(StringComparer.Ordinal)
        {
            ["chargingSessions"] = Rows(3),
            ["telemetry"] = Rows(2)
        };
        var plan = CredentialMigrationGuard.Validate(Archive(history: accepted));
        Assert.AreEqual(3, plan.History["chargingSessions"].Count);

        var unknown = new Dictionary<string, IReadOnlyList<JsonElement>>(StringComparer.Ordinal)
        {
            ["chargingSessions"] = Rows(3),
            ["keychainBackups"] = Rows(1)
        };
        var target = new MigrationTarget();
        Assert.ThrowsExactly<InvalidDataException>(() =>
            CredentialMigrationGuard.Apply(Archive(history: unknown), target));
        Assert.AreEqual(0, target.HistoryRowCounts.Count);
        Assert.AreEqual(0, target.Preferences.Count);
    }

    [TestMethod]
    public void PreferencesMapFromCamelCaseRawIdsToTypedKeys()
    {
        var source = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["timeFormat"] = Value("\"12h\""),
            ["hisAppearanceMode"] = Value("\"dark\""),
            ["distanceUnit"] = Value("\"miles\""),
            ["privacyRedactionEnabled"] = Value("false"),
            ["historySampleRetentionDays"] = Value("180"),
            ["accessToken"] = Value("\"must-not-travel\""),
            ["notARealPreference"] = Value("\"value\""),
            ["tabComposition"] = Value("{}")
        };

        var mapped = PreferenceMigration.Map(source, Provenance());

        Assert.AreEqual(5, mapped.Count);
        Assert.AreEqual("\"12h\"", mapped[PreferenceKeys.TimeFormat.Key]);
        Assert.AreEqual("\"dark\"", mapped[PreferenceKeys.AppearanceMode.Key]);
        Assert.AreEqual("\"miles\"", mapped[PreferenceKeys.DistanceUnit.Key]);
        Assert.AreEqual("false", mapped[PreferenceKeys.PrivacyRedactionEnabled.Key]);
        Assert.AreEqual("180", mapped[PreferenceKeys.HistorySampleRetentionDays.Key]);
        Assert.IsFalse(mapped.ContainsKey("accessToken"));
        Assert.IsFalse(mapped.ContainsKey("notARealPreference"));
    }

    [TestMethod]
    public void LocationHistoryRequiresExplicitConsent()
    {
        var optedIn = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["persistLocationHistory"] = Value("true")
        };

        var withoutConsent = PreferenceMigration.Map(optedIn, Provenance(preciseLocation: false));
        Assert.AreEqual("false", withoutConsent[PreferenceKeys.PersistLocationHistory.Key]);

        var withConsent = PreferenceMigration.Map(optedIn, Provenance(preciseLocation: true));
        Assert.AreEqual("true", withConsent[PreferenceKeys.PersistLocationHistory.Key]);

        var plan = CredentialMigrationGuard.Validate(Archive(
            provenance: Provenance(preciseLocation: false), preferences: optedIn));
        Assert.AreEqual("false", plan.Preferences[PreferenceKeys.PersistLocationHistory.Key]);

        var optedOut = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["persistLocationHistory"] = Value("false")
        };
        var keptOff = PreferenceMigration.Map(optedOut, Provenance(preciseLocation: true));
        Assert.AreEqual("false", keptOff[PreferenceKeys.PersistLocationHistory.Key]);
    }

    [TestMethod]
    public void ReimportingTheSameArchiveIsIdempotent()
    {
        var preferences = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["timeFormat"] = Value("\"12h\""),
            ["panelSize"] = Value("\"compact\""),
            ["persistLocationHistory"] = Value("true")
        };
        var history = new Dictionary<string, IReadOnlyList<JsonElement>>(StringComparer.Ordinal)
        {
            ["chargingSessions"] = Rows(2),
            ["ownership"] = Rows(1)
        };
        var archive = Archive(preferences: preferences, history: history);
        var target = new MigrationTarget();

        CredentialMigrationGuard.Apply(archive, target);
        var afterFirst = Snapshot(target);

        CredentialMigrationGuard.Apply(archive, target);

        Assert.AreEqual(afterFirst, Snapshot(target));
        Assert.AreEqual(3, target.Preferences.Count);
        Assert.AreEqual(2, target.HistoryRowCounts.Count);
        Assert.AreEqual(2, target.HistoryRowCounts["chargingSessions"]);
    }
}
