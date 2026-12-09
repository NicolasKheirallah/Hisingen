using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Covers the catalog search feed used by the Settings page and the transfer-only reset its
/// reset action is allowed to call. The page's view-model helpers cannot be referenced here
/// because they live in the WinUI app assembly; the contracts they bind to are checked instead.
/// </summary>
[TestClass]
public sealed class SettingsSearchBridgeTests
{
    private string filePath = null!;

    [TestInitialize]
    public void SetUp() =>
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-settings-bridge-{Guid.NewGuid():N}.sqlite3");

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    [TestMethod]
    public void SettingsPageSearchSourceKeepsAllTwentyEightDestinationsInSectionOrder()
    {
        var expected = SettingsCatalog.All.Select(destination => destination.StableId).ToArray();
        CollectionAssert.AreEqual(
            expected, Ids(SettingsSearch.Search(null, SettingsCatalog.All)));
        CollectionAssert.AreEqual(
            expected, Ids(SettingsSearch.Search("   ", SettingsCatalog.All)));

        var headers = new List<string>();
        foreach (var destination in SettingsCatalog.All)
        {
            if (headers.Count == 0 || headers[^1] != destination.Section)
            {
                headers.Add(destination.Section);
            }
        }

        CollectionAssert.AreEqual(
            headers, SettingsCatalog.All.Select(destination => destination.Section).Distinct(StringComparer.Ordinal).ToArray());
        Assert.AreEqual(SettingsCatalog.All.Count, headers.Sum(section =>
            SettingsCatalog.All.Count(destination => destination.Section == section)));
    }

    [TestMethod]
    public void RemoteCommandPermissionsIsAnAccountsDestinationFoundByItsSearchLabel()
    {
        var destination = SettingsCatalog.Find("remoteAuthorization");
        Assert.IsNotNull(destination);
        Assert.AreEqual("accounts", destination!.Section);
        Assert.IsTrue(destination.RequiresSignIn);

        CollectionAssert.AreEqual(
            new[] { "remoteAuthorization" },
            Ids(SettingsSearch.Search("Remote Command Permissions", SettingsCatalog.All)));
    }

    [TestMethod]
    public void SearchFoldsCaseDiacriticsAndEveryQueryTermForKeyboardEntry()
    {
        CollectionAssert.AreEqual(new[] { "garage" }, Ids(SettingsSearch.Search("GARAGE & FLEET", SettingsCatalog.All)));
        CollectionAssert.AreEqual(new[] { "houseMeter" }, Ids(SettingsSearch.Search("HUSHÅLLSMÄTARE", SettingsCatalog.All)));
        CollectionAssert.AreEqual(new[] { "plannerSettings", "plannerAlerts" },
            Ids(SettingsSearch.Search("charging planner", SettingsCatalog.All)));
        Assert.AreEqual(0, SettingsSearch.Search("reset zzxwv", SettingsCatalog.All).Count);
    }

    [TestMethod]
    public void BackupDestinationExposesOnlyTheTransferResetPolicy()
    {
        CollectionAssert.AreEqual(new[] { "backup" },
            Ids(SettingsSearch.Search("reset preferences", SettingsCatalog.All)));
        Assert.AreEqual("backup", SettingsCatalog.Find("backup")?.StableId);

        foreach (var key in new[] { "time_format", "panel_size", "electricity_price_per_kwh" })
        {
            Assert.IsTrue(SettingsResetPolicy.IsTransferable(key), key);
        }

        foreach (var key in new[]
        {
            "persist_location_history", "require_biometrics_for_remote_controls",
            "owner_email", "volvo_session_identity", "history_trips_v1"
        })
        {
            Assert.IsFalse(SettingsResetPolicy.IsTransferable(key), key);
        }
    }

    [TestMethod]
    public void TransferResetRemovesAllowlistedGlobalsAndKeepsConsentIdentityAndScopedValues()
    {
        var store = new PreferencesStore(filePath);
        var account = PreferenceScope.Account("volvo", "account-1");
        var vehicle = PreferenceScope.Vehicle("TEST-VIN");

        store.Set(PreferenceKeys.TimeFormat, "12h");
        store.Set(PreferenceKeys.PrivacyRedactionEnabled, true);
        store.Set(PreferenceKeys.PersistLocationHistory, true);
        store.Set(PreferenceKeys.RequireBiometricsForRemoteControls, true);
        store.Set(PreferenceKeys.VolvoSessionIdentity, "volvoID", account);
        store.Set(PreferenceKeys.AppTheme, "charcoal-gold", vehicle);
        WriteRaw(PreferenceScope.Global, "notify_low_battery", "true");
        WriteRaw(PreferenceScope.Global, "privacy_consent_v1", "true");
        WriteRaw(PreferenceScope.Global, "history_trips_v1", "[]");

        Assert.IsTrue(store.ResetTransferable() >= 3);

        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));
        Assert.IsFalse(store.Get(PreferenceKeys.PrivacyRedactionEnabled));
        Assert.IsTrue(store.Get(PreferenceKeys.PersistLocationHistory));
        Assert.IsTrue(store.Get(PreferenceKeys.RequireBiometricsForRemoteControls));
        Assert.AreEqual("volvoID", store.Get(PreferenceKeys.VolvoSessionIdentity, account));
        Assert.AreEqual("charcoal-gold", store.Get(PreferenceKeys.AppTheme, vehicle));

        var globals = store.Keys(PreferenceScope.Global);
        Assert.IsFalse(globals.Contains("notify_low_battery"));
        Assert.IsTrue(globals.Contains("privacy_consent_v1"));
        Assert.IsTrue(globals.Contains("history_trips_v1"));
    }

    [TestMethod]
    public void TransferResetWithoutTransferableValuesIsANoOp()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.PersistLocationHistory, true);
        WriteRaw(PreferenceScope.Global, "privacy_consent_v1", "true");

        Assert.AreEqual(0, store.ResetTransferable());
        Assert.IsTrue(store.Get(PreferenceKeys.PersistLocationHistory));
        Assert.IsTrue(store.Keys(PreferenceScope.Global).Contains("privacy_consent_v1"));
    }

    private static string[] Ids(IEnumerable<SettingsDestination> destinations) =>
        destinations.Select(destination => destination.StableId).ToArray();

    private void WriteRaw(PreferenceScope scope, string key, string value)
    {
        using var connection = OpenForTest();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO preferences (scope_kind, scope_key, key, value)
            VALUES ($kind, $key, $name, $value)
            ON CONFLICT (scope_kind, scope_key, key) DO UPDATE SET value = excluded.value
            """;
        command.Parameters.AddWithValue("$kind", (int)scope.Kind);
        command.Parameters.AddWithValue("$key", scope.Key ?? string.Empty);
        command.Parameters.AddWithValue("$name", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    private SqliteConnection OpenForTest()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        connection.Open();
        return connection;
    }
}
