using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class PreferencesStoreTests
{
    private string filePath = null!;

    [TestInitialize]
    public void SetUp()
    {
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-preferences-test-{Guid.NewGuid():N}.sqlite3");
    }

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
        for (var index = 0; index < 3; index++)
        {
            File.Delete(filePath + ".bak" + (index == 0 ? string.Empty : "." + index));
        }
    }

    [TestMethod]
    public void DefaultsAreStableAndStoredValuesAreCoerced()
    {
        var clock = new FakeStampClock();
        var store = new PreferencesStore(filePath, clock.Tick);
        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));
        Assert.AreEqual(90, store.Get(PreferenceKeys.HistorySampleRetentionDays));
        Assert.AreEqual(2.0, store.Get(PreferenceKeys.ElectricityPricePerKwh));
        Assert.IsTrue(store.Get(PreferenceKeys.ElectricityIncludesVat));
        Assert.IsTrue(store.Get(PreferenceKeys.PrivateNotificationDetails));
        Assert.IsFalse(store.Get(PreferenceKeys.PersistLocationHistory));
        Assert.IsFalse(store.Get(PreferenceKeys.ShareVehicleLocationForWeather));
        Assert.IsFalse(PreferenceKeys.IsTransferable(PreferenceKeys.ShareVehicleLocationForWeather.Key));

        WriteRaw("time_format", "\"unknown\"");
        WriteRaw("history_sample_retention_days", "12");
        WriteRaw("electricity_price_per_kwh", "0");
        WriteRaw("now_limit_step", "7");
        WriteRaw("remote_climate_temperature_v2", "29.3");
        // External (non-store) writes are picked up at stamp-lease expiry, not before.
        clock.Advance(PreferencesStore.StampLeaseMilliseconds);
        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));
        Assert.AreEqual(90, store.Get(PreferenceKeys.HistorySampleRetentionDays));
        Assert.AreEqual(2.0, store.Get(PreferenceKeys.ElectricityPricePerKwh));
        Assert.AreEqual(5, store.Get(PreferenceKeys.NowLimitStep));
        Assert.AreEqual(29.5, store.Get(PreferenceKeys.RemoteClimateTemperature));

        store.Set(PreferenceKeys.HistorySampleRetentionDays, 365);
        store.Set(PreferenceKeys.RemoteClimateTemperature, 40);
        Assert.AreEqual(365, store.Get(PreferenceKeys.HistorySampleRetentionDays));
        Assert.AreEqual(30.0, store.Get(PreferenceKeys.RemoteClimateTemperature));
    }

    [TestMethod]
    public void ACorruptValueFallsBackToTheDocumentedDefault()
    {
        var store = new PreferencesStore(filePath);
        WriteRaw("time_format", "{not json");
        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));
    }

    [TestMethod]
    public void ACorruptLowBatteryThresholdFallsBackToTwenty()
    {
        // Mirrors SettingsPreferences.LowBatteryThreshold; the App descriptor lives outside this
        // test project, so the persistence contract is checked with an equivalent descriptor.
        var threshold = new PreferenceDescriptor<int>(
            "low_battery_threshold", 20, value => value is >= 5 and <= 50 ? value : 20);
        var clock = new FakeStampClock();
        var store = new PreferencesStore(filePath, clock.Tick);
        Assert.AreEqual(20, store.Get(threshold));

        WriteRaw("low_battery_threshold", "{not json");
        clock.Advance(PreferencesStore.StampLeaseMilliseconds);
        Assert.AreEqual(20, store.Get(threshold));

        WriteRaw("low_battery_threshold", "99");
        clock.Advance(PreferencesStore.StampLeaseMilliseconds);
        Assert.AreEqual(20, store.Get(threshold));

        WriteRaw("low_battery_threshold", "35");
        clock.Advance(PreferencesStore.StampLeaseMilliseconds);
        Assert.AreEqual(35, store.Get(threshold));
    }

    [TestMethod]
    public void GlobalAccountAndVehicleScopesAreIsolated()
    {
        var store = new PreferencesStore(filePath);
        var volvo = PreferenceScope.Account("volvo", "account-1");
        var polestar = PreferenceScope.Account("polestar", "account-1");
        var firstCar = PreferenceScope.Vehicle(" test-vin ");
        var secondCar = PreferenceScope.Vehicle("other-vin");

        store.Set(PreferenceKeys.TimeFormat, "12h");
        store.Set(PreferenceKeys.PolestarConnectionMode, "dataPortal", volvo);
        store.Set(PreferenceKeys.PolestarConnectionMode, "augmented", polestar);
        store.Set(PreferenceKeys.AppTheme, "nordic-night", firstCar);

        Assert.AreEqual("12h", store.Get(PreferenceKeys.TimeFormat));
        Assert.AreEqual("dataPortal", store.Get(PreferenceKeys.PolestarConnectionMode, volvo));
        Assert.AreEqual("augmented", store.Get(PreferenceKeys.PolestarConnectionMode, polestar));
        Assert.AreEqual("polestarID", store.Get(PreferenceKeys.PolestarConnectionMode));
        Assert.AreEqual("nordic-night", store.Get(PreferenceKeys.AppTheme, PreferenceScope.Vehicle("test-vin")));
        Assert.AreEqual("hisingen", store.Get(PreferenceKeys.AppTheme, secondCar));

        Assert.AreEqual(1, store.Reset(firstCar));
        Assert.AreEqual("hisingen", store.Get(PreferenceKeys.AppTheme, firstCar));
        Assert.AreEqual("dataPortal", store.Get(PreferenceKeys.PolestarConnectionMode, volvo));
        Assert.AreEqual("12h", store.Get(PreferenceKeys.TimeFormat));
    }

    [TestMethod]
    public void VersionOneMigratesGlobalsAndAForeignDatabaseIsRefused()
    {
        using (var connection = OpenForTest())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE preferences (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                INSERT INTO preferences (key, value) VALUES ('time_format', '"12h"');
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
        }

        var migrated = new PreferencesStore(filePath);
        Assert.AreEqual("12h", migrated.Get(PreferenceKeys.TimeFormat));
        Assert.AreEqual(2L, Scalar("PRAGMA user_version"));
        Assert.AreEqual(1213419602L, Scalar("PRAGMA application_id"));
        Assert.AreEqual(1L, Scalar("SELECT COUNT(*) FROM preferences WHERE scope_kind = 0"));

        var foreignPath = filePath + "-foreign";
        try
        {
            var options = new SqliteConnectionStringBuilder
            {
                DataSource = foreignPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            };
            using (var connection = new SqliteConnection(options.ToString()))
            using (var command = connection.CreateCommand())
            {
                connection.Open();
                command.CommandText = "PRAGMA application_id = 7; CREATE TABLE t (x);";
                command.ExecuteNonQuery();
            }

            Assert.ThrowsExactly<InvalidDataException>(() => new PreferencesStore(foreignPath));
        }
        finally
        {
            File.Delete(foreignPath);
        }
    }

    [TestMethod]
    public void TransferResetKeepsPrivacyConsent()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.TimeFormat, "12h");
        store.Set(PreferenceKeys.PersistLocationHistory, true);
        store.Set(PreferenceKeys.PrivacyRedactionEnabled, true);

        Assert.IsTrue(store.ResetTransferable() > 0);
        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));
        Assert.IsTrue(store.Get(PreferenceKeys.PersistLocationHistory));
        // Redaction and private notification details travel in the source transfer format,
        // so a transfer reset returns them to defaults. Location consent never does.
        Assert.IsFalse(store.Get(PreferenceKeys.PrivacyRedactionEnabled));
    }

    [TestMethod]
    public void TransferArchiveRoundTripsAndRejectsUnsafeKeys()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.TimeFormat, "12h");
        store.Set(PreferenceKeys.ElectricityPricePerKwh, 3.5);
        store.Set(PreferenceKeys.PersistLocationHistory, true);
        var archive = store.ExportTransferable();
        Assert.IsFalse(archive.Contains("persist_location_history", StringComparison.Ordinal));

        store.ResetTransferable();
        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));
        store.ImportTransferable(archive);
        Assert.AreEqual("12h", store.Get(PreferenceKeys.TimeFormat));
        Assert.AreEqual(3.5, store.Get(PreferenceKeys.ElectricityPricePerKwh));
        Assert.IsTrue(store.Get(PreferenceKeys.PersistLocationHistory));

        // Consent is non-transferable: an archive naming it is ignored, not refused whole.
        store.ImportTransferable("{\"persist_location_history\":false}");
        Assert.IsTrue(store.Get(PreferenceKeys.PersistLocationHistory));
        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));

        store.ImportTransferable(archive);
        Assert.AreEqual("12h", store.Get(PreferenceKeys.TimeFormat));

        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.ImportTransferable("{\"polestar-email\":\"someone@example.com\"}"));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.ImportTransferable("{\"time_format\":[1,2]}"));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.ImportTransferable("{\"time_format\":\"" + new string('x', 1_000_100) + "\"}"));
        Assert.AreEqual("12h", store.Get(PreferenceKeys.TimeFormat));
    }

    [TestMethod]
    public void OnboardingCompleteDefaultsToFalseAndCanBeSet()
    {
        var store = new PreferencesStore(filePath);
        Assert.IsFalse(store.Get(PreferenceKeys.OnboardingComplete));

        store.Set(PreferenceKeys.OnboardingComplete, true);
        Assert.IsTrue(store.Get(PreferenceKeys.OnboardingComplete));
    }

    [TestMethod]
    public void OnboardingCompleteSurvivesAStoreReopen()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.OnboardingComplete, true);

        Assert.IsTrue(new PreferencesStore(filePath).Get(PreferenceKeys.OnboardingComplete));
    }

    [TestMethod]
    public void WritesThroughOneInstanceAreVisibleThroughAnotherOnTheSameFile()
    {
        // The app keeps one store, but erase/restore flows open second instances on the same
        // file; the shared raw-value cache must stay coherent across them.
        var reader = new PreferencesStore(filePath);
        Assert.AreEqual("24h", reader.Get(PreferenceKeys.TimeFormat));

        var writer = new PreferencesStore(filePath);
        writer.Set(PreferenceKeys.TimeFormat, "12h");

        Assert.AreEqual("12h", reader.Get(PreferenceKeys.TimeFormat));
    }

    [TestMethod]
    public void ResetAndEraseAllVehiclesInvalidateCachedValues()
    {
        var store = new PreferencesStore(filePath);
        var car = PreferenceScope.Vehicle("cache-vin");
        store.Set(PreferenceKeys.AppTheme, "nordic-night", car);
        Assert.AreEqual("nordic-night", store.Get(PreferenceKeys.AppTheme, car));

        Assert.AreEqual(1, store.Reset(car));
        Assert.AreEqual("hisingen", store.Get(PreferenceKeys.AppTheme, car));

        store.Set(PreferenceKeys.AppTheme, "nordic-light", car);
        Assert.AreEqual("nordic-light", store.Get(PreferenceKeys.AppTheme, car));

        store.EraseAllVehicles();
        Assert.AreEqual("hisingen", store.Get(PreferenceKeys.AppTheme, car));
    }

    [TestMethod]
    public void AnExternalWriteIsPickedUpAfterTheStampLeaseExpires()
    {
        // Lease semantics intentionally change the agent-132 pin: a write landing outside
        // the store (another process, or a raw connection here) is no longer visible on
        // the very next read. It stays invisible for the rest of the lease window — the
        // accepted single-instance tradeoff — and is picked up by the first read after
        // expiry revalidates the stamp.
        var clock = new FakeStampClock();
        var store = new PreferencesStore(filePath, clock.Tick);
        Assert.AreEqual(5, store.Get(PreferenceKeys.NowLimitStep));

        WriteRaw("now_limit_step", "10");

        Assert.AreEqual(5, store.Get(PreferenceKeys.NowLimitStep));
        clock.Advance(PreferencesStore.StampLeaseMilliseconds);
        Assert.AreEqual(10, store.Get(PreferenceKeys.NowLimitStep));
    }

    [TestMethod]
    public void ASecondReadWithinTheStampLeaseDoesNotRehashTheDatabase()
    {
        Assert.AreEqual(500L, PreferencesStore.StampLeaseMilliseconds);
        var clock = new FakeStampClock();
        var store = new PreferencesStore(filePath, clock.Tick);
        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));

        var hashesAfterPrime = store.StampComputationCount;

        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));
        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));
        Assert.AreEqual(hashesAfterPrime, store.StampComputationCount);
    }

    [TestMethod]
    public void TheStampIsRevalidatedOnceTheLeaseExpiresAndTheLeaseRenews()
    {
        var clock = new FakeStampClock();
        var store = new PreferencesStore(filePath, clock.Tick);
        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));
        var hashesAfterPrime = store.StampComputationCount;

        // One tick before expiry the lease still holds.
        clock.Advance(PreferencesStore.StampLeaseMilliseconds - 1);
        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));
        Assert.AreEqual(hashesAfterPrime, store.StampComputationCount);

        // At expiry the next read re-hashes exactly once, finds the stamp unchanged, and
        // the renewed lease covers the read after that without another hash.
        clock.Advance(1);
        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));
        Assert.AreEqual(hashesAfterPrime + 1, store.StampComputationCount);
        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));
        Assert.AreEqual(hashesAfterPrime + 1, store.StampComputationCount);
    }

    [TestMethod]
    public void InProcessMutatorsForceRefreshWithinAStampLease()
    {
        var clock = new FakeStampClock();
        var store = new PreferencesStore(filePath, clock.Tick);
        var car = PreferenceScope.Vehicle("lease-vin");
        store.Set(PreferenceKeys.AppTheme, "nordic-night", car);
        Assert.AreEqual("nordic-night", store.Get(PreferenceKeys.AppTheme, car));
        var hashesAfterSet = store.StampComputationCount;

        // No clock advance: a Set re-hashes and republishes immediately despite the lease.
        store.Set(PreferenceKeys.AppTheme, "nordic-light", car);
        Assert.AreEqual(hashesAfterSet + 1, store.StampComputationCount);
        Assert.AreEqual("nordic-light", store.Get(PreferenceKeys.AppTheme, car));
        Assert.AreEqual(hashesAfterSet + 1, store.StampComputationCount);

        // The same holds for Reset: the cleared scope reads its default at once.
        Assert.AreEqual(1, store.Reset(car));
        Assert.AreEqual("hisingen", store.Get(PreferenceKeys.AppTheme, car));
    }

    [TestMethod]
    public void WritesThroughAnotherInstanceRemainVisibleWithinAndAfterTheLease()
    {
        var clock = new FakeStampClock();
        var reader = new PreferencesStore(filePath, clock.Tick);
        Assert.AreEqual("24h", reader.Get(PreferenceKeys.TimeFormat));

        var writer = new PreferencesStore(filePath, clock.Tick);
        writer.Set(PreferenceKeys.TimeFormat, "12h");

        // The shared per-file cache plus the mutator force-refresh make the write visible
        // to the other instance immediately...
        Assert.AreEqual("12h", reader.Get(PreferenceKeys.TimeFormat));

        // ...and it stays coherent after the lease expires and the stamp revalidates.
        clock.Advance(PreferencesStore.StampLeaseMilliseconds);
        Assert.AreEqual("12h", reader.Get(PreferenceKeys.TimeFormat));

        writer.Set(PreferenceKeys.TimeFormat, "24h");
        clock.Advance(PreferencesStore.StampLeaseMilliseconds);
        Assert.AreEqual("24h", reader.Get(PreferenceKeys.TimeFormat));
    }

    [TestMethod]
    public void OnboardingCompleteIsExcludedFromTransferAndSurvivesIt()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.OnboardingComplete, true);
        store.Set(PreferenceKeys.TimeFormat, "12h");

        Assert.IsFalse(PreferenceKeys.IsTransferable(PreferenceKeys.OnboardingComplete.Key));
        var archive = store.ExportTransferable();
        Assert.IsFalse(archive.Contains("onboarding_complete", StringComparison.Ordinal));
        StringAssert.Contains(archive, "time_format");

        store.ResetTransferable();
        Assert.IsTrue(store.Get(PreferenceKeys.OnboardingComplete));
        store.ImportTransferable(archive);
        Assert.IsTrue(store.Get(PreferenceKeys.OnboardingComplete));
    }

    [TestMethod]
    public void AnArchiveContainingOnboardingCompleteIsIgnored()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.OnboardingComplete, true);

        store.ImportTransferable("{\"onboarding_complete\":false,\"time_format\":\"12h\"}");

        Assert.IsTrue(store.Get(PreferenceKeys.OnboardingComplete));
        Assert.AreEqual("12h", store.Get(PreferenceKeys.TimeFormat));
    }

    [TestMethod]
    public void ResetExportAndImportAgreeOnTheTransferableKeyCount()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.TimeFormat, "12h");
        store.Set(PreferenceKeys.ElectricityPricePerKwh, 3.5);
        store.Set(PreferenceKeys.PrivacyRedactionEnabled, true);
        store.Set(PreferenceKeys.PersistLocationHistory, true);
        store.Set(PreferenceKeys.OnboardingComplete, true);
        WriteRaw("notify_charge_complete", "true");

        var archive = store.ExportTransferable();
        using var document = JsonDocument.Parse(archive);
        var exported = document.RootElement.EnumerateObject().Count();
        Assert.AreEqual(4, exported);

        Assert.AreEqual(exported, store.ResetTransferable());
        Assert.AreEqual(2, store.Keys(PreferenceScope.Global).Count);

        store.ImportTransferable(archive);
        var keys = store.Keys(PreferenceScope.Global);
        Assert.AreEqual(exported, keys.Count(key => PreferenceKeys.IsTransferable(key)));
        Assert.AreEqual(2, keys.Count - exported);
        Assert.AreEqual("12h", store.Get(PreferenceKeys.TimeFormat));
    }

    [TestMethod]
    public void ResetPromptCountEqualsActualDeletedCount()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.TimeFormat, "12h");
        WriteRaw("notify_charge_complete", "true");
        // Transferable by the store's remote_ prefix union, but carrying "consent", so the
        // narrower Domain-only prompt scope used to understate this deletion.
        WriteRaw("remote_consent_probe", "true");
        store.Set(PreferenceKeys.PersistLocationHistory, true);

        Assert.IsTrue(PreferenceKeys.IsTransferable("remote_consent_probe"));
        Assert.IsTrue(SettingsResetPolicy.IsTransferable("remote_consent_probe"));

        // The exact expression the reset prompt in SettingsPage.xaml.cs now uses.
        var promptCount = store.Keys(PreferenceScope.Global)
            .Count(key => PreferenceKeys.IsTransferable(key));
        Assert.AreEqual(3, promptCount);

        Assert.AreEqual(promptCount, store.ResetTransferable());
        var remaining = store.Keys(PreferenceScope.Global);
        Assert.AreEqual(1, remaining.Count);
        Assert.AreEqual(PreferenceKeys.PersistLocationHistory.Key, remaining[0]);
    }

    [TestMethod]
    public void AMacOsArchiveWithConsentAndAutomationKeysImportsWithoutAdoptingThem()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.PersistLocationHistory, false);
        store.Set(PreferenceKeys.OnboardingComplete, false);
        store.Set(PreferenceKeys.AutomationEnabled, false);
        store.Set(PreferenceKeys.RequireBiometricsForRemoteControls, false);

        const string archive = """
            {"time_format":"12h","onboarding_complete":true,"automation_enabled":true,
             "persist_location_history":true,"require_biometrics_for_remote_controls":true,
             "polestar_connection_mode":"dataPortal","explicit_sign_out":true}
            """;

        store.ImportTransferable(archive);

        Assert.AreEqual("12h", store.Get(PreferenceKeys.TimeFormat));
        Assert.IsFalse(store.Get(PreferenceKeys.PersistLocationHistory));
        Assert.IsFalse(store.Get(PreferenceKeys.OnboardingComplete));
        Assert.IsFalse(store.Get(PreferenceKeys.AutomationEnabled));
        Assert.IsFalse(store.Get(PreferenceKeys.RequireBiometricsForRemoteControls));
        Assert.AreEqual("polestarID", store.Get(PreferenceKeys.PolestarConnectionMode));
        Assert.IsFalse(store.Keys(PreferenceScope.Global).Contains("explicit_sign_out"));
    }

    [TestMethod]
    public void ExportNeverCarriesConsentAutomationOrIdentityKeys()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.OnboardingComplete, true);
        store.Set(PreferenceKeys.AutomationEnabled, true);
        store.Set(PreferenceKeys.PersistLocationHistory, true);
        store.Set(PreferenceKeys.RequireBiometricsForRemoteControls, true);
        store.Set(PreferenceKeys.PolestarConnectionMode, "dataPortal");
        store.Set(PreferenceKeys.TimeFormat, "12h");

        var archive = store.ExportTransferable();
        foreach (var key in new[]
        {
            "onboarding_complete", "automation_enabled", "persist_location_history",
            "require_biometrics_for_remote_controls", "polestar_connection_mode"
        })
        {
            Assert.IsFalse(archive.Contains(key, StringComparison.Ordinal), key);
        }

        StringAssert.Contains(archive, "time_format");
    }

    [TestMethod]
    public void AMixedArchiveLeavesItsOwnValuesAndTheConsentValuesUnchanged()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.PersistLocationHistory, true);
        const string archive = """
            {"time_format":"12h","onboarding_complete":false,"persist_location_history":false}
            """;

        store.ImportTransferable(archive);

        using var document = JsonDocument.Parse(archive);
        Assert.IsFalse(document.RootElement.GetProperty("persist_location_history").GetBoolean());
        Assert.IsFalse(document.RootElement.GetProperty("onboarding_complete").GetBoolean());
        Assert.AreEqual("12h", document.RootElement.GetProperty("time_format").GetString());
        Assert.IsTrue(store.Get(PreferenceKeys.PersistLocationHistory));
        Assert.AreEqual("12h", store.Get(PreferenceKeys.TimeFormat));
    }

    [TestMethod]
    public void OnboardingCompleteDescriptorRejectsWrongWireType()
    {
        Assert.IsTrue(PreferenceKeys.TryNormalize("onboarding_complete", "false", out var normalized));
        Assert.AreEqual("false", normalized);
        Assert.IsFalse(PreferenceKeys.TryNormalize("onboarding_complete", "\"yes\"", out _));
    }

    [TestMethod]
    public void OnboardingCompleteSurvivesVehicleEraseAndReset()
    {
        var store = new PreferencesStore(filePath);
        var vin = PreferenceScope.Vehicle("test-vin");
        store.Set(PreferenceKeys.OnboardingComplete, true);
        store.Set(PreferenceKeys.AppTheme, "nordic-night", vin);

        Assert.AreEqual(1, store.EraseVehicle(" test-vin "));
        Assert.IsEmpty(store.Keys(vin));
        Assert.IsTrue(store.Get(PreferenceKeys.OnboardingComplete));

        store.Set(PreferenceKeys.AppTheme, "charcoal-gold", vin);
        Assert.AreEqual(1, store.Reset(vin));
        Assert.IsTrue(store.Get(PreferenceKeys.OnboardingComplete));
    }

    [TestMethod]
    public void ErasingAVehicleRemovesItsDerivedStateFirstAndKeepsOtherVins()
    {
        var store = new PreferencesStore(filePath);
        var first = PreferenceScope.Vehicle("vin-a");
        var second = PreferenceScope.Vehicle("vin-b");
        foreach (var scope in new[] { first, second })
        {
            store.Set(PreferenceKeys.AppTheme, "charcoal-gold", scope);
            WriteRaw(scope, "history_hidden_trips_v1", "[\"trip-1\"]");
            WriteRaw(scope, "command_receipts_v1", "{}");
        }

        Assert.AreEqual(1, store.EraseVehicle("vin-a", derivedOnly: true));
        Assert.IsFalse(store.Keys(first).Contains("command_receipts_v1"));
        Assert.IsTrue(store.Keys(first).Contains("history_hidden_trips_v1"));
        Assert.AreEqual(2, store.Keys(first).Count);
        Assert.AreEqual(3, store.Keys(second).Count);
        Assert.AreEqual(2, store.EraseVehicle(" vin-a "));
        Assert.IsEmpty(store.Keys(first));
        Assert.AreEqual(3, store.EraseVehicle("vin-b"));
        Assert.IsEmpty(store.Keys(second));
    }

    [TestMethod]
    public void ErasingEveryVehiclePreferenceKeepsGlobalAndAccountSettings()
    {
        var store = new PreferencesStore(filePath);
        var first = PreferenceScope.Vehicle("vin-a");
        var second = PreferenceScope.Vehicle("vin-b");
        var account = PreferenceScope.Account("volvo", "account-1");
        store.Set(PreferenceKeys.OnboardingComplete, true);
        store.Set(PreferenceKeys.TimeFormat, "24h", account);
        store.Set(PreferenceKeys.AppTheme, "charcoal-gold", first);
        store.Set(PreferenceKeys.AppTheme, "nordic-night", second);
        WriteRaw(first, "reader_chosen_name_v9", "\"Kalle\"");

        Assert.AreEqual(3, store.EraseAllVehicles());
        Assert.IsEmpty(store.Keys(first));
        Assert.IsEmpty(store.Keys(second));
        Assert.IsTrue(store.Get(PreferenceKeys.OnboardingComplete));
        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat, account));
    }

    [TestMethod]
    public void CredentialKeysAreRejectedByDescriptorsAndTheDetector()
    {
        Assert.ThrowsExactly<ArgumentException>(() =>
            new PreferenceDescriptor<string>("polestar-refresh-token", string.Empty, value => value));
        Assert.IsTrue(CredentialKeyDetector.IsCredentialKey("HOME_ASSISTANT_TOKEN"));
        Assert.IsFalse(CredentialKeyDetector.IsCredentialKey("time_format"));
    }

    [TestMethod]
    public void AConsentChangeReachesTheRecorderAndASettingsResetCannotGrantIt()
    {
        var preferences = new PreferencesStore(filePath);
        var tripPath = filePath + "-trips";
        try
        {
            var recorder = new TripHistoryStore(tripPath);
            var scope = new TripHistoryScope("example", "account-1", "TEST-VIN");
            preferences.Set(PreferenceKeys.PersistLocationHistory, false);
            recorder.SetLocationHistory(scope, enabled: true);
            var queued = recorder.BeginRefresh(scope)!;

            Assert.IsTrue(RecorderPrivacyBridge.Apply(preferences, recorder, scope));
            Assert.IsFalse(recorder.GetPrivacy(scope).PersistLocation);
            Assert.IsFalse(recorder.Record(queued,
                new TripSample(DateTimeOffset.UtcNow, OdometerKm: 1_000, Latitude: 45, Longitude: 25)));

            preferences.ResetTransferable();
            Assert.IsFalse(preferences.Get(PreferenceKeys.PersistLocationHistory));
            Assert.IsFalse(recorder.GetPrivacy(scope).PersistLocation);

            preferences.Set(PreferenceKeys.PersistLocationHistory, true);
            Assert.IsTrue(RecorderPrivacyBridge.Apply(preferences, recorder, scope));
            Assert.IsTrue(recorder.GetPrivacy(scope).PersistLocation);
            preferences.ResetTransferable();
            Assert.IsTrue(preferences.Get(PreferenceKeys.PersistLocationHistory));
            Assert.IsTrue(recorder.GetPrivacy(scope).PersistLocation);

            preferences.Set(PreferenceKeys.PersistLocationHistory, false);
            Assert.IsTrue(RecorderPrivacyBridge.Apply(preferences, recorder, scope));
            Assert.IsFalse(recorder.GetPrivacy(scope).PersistLocation);
        }
        finally
        {
            File.Delete(tripPath);
            File.Delete(tripPath + "-shm");
            File.Delete(tripPath + "-wal");
        }
    }

    [TestMethod]
    public void ABridgeDoesNotWidenConsentWhileAnEraseIsPending()
    {
        var preferences = new PreferencesStore(filePath);
        var tripPath = filePath + "-pending";
        try
        {
            var recorder = new TripHistoryStore(tripPath);
            var scope = new TripHistoryScope("example", "account-1", "TEST-VIN");
            preferences.Set(PreferenceKeys.PersistLocationHistory, true);
            recorder.SetLocationHistory(scope, enabled: true);
            Assert.IsTrue(recorder.Record(recorder.BeginRefresh(scope)!,
                new TripSample(DateTimeOffset.UtcNow, OdometerKm: 1_000, Latitude: 45, Longitude: 25)));
            using (var connection = OpenForTest(tripPath))
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    CREATE TRIGGER reject_scrub BEFORE DELETE ON trip_samples
                    BEGIN SELECT RAISE(ABORT, 'test scrub failure'); END;
                    """;
                command.ExecuteNonQuery();
            }

            Assert.ThrowsExactly<SqliteException>(() => recorder.Erase(scope));
            Assert.IsFalse(RecorderPrivacyBridge.Apply(preferences, recorder, scope));
            Assert.IsTrue(recorder.GetPrivacy(scope).ErasePending);
        }
        finally
        {
            File.Delete(tripPath);
            File.Delete(tripPath + "-shm");
            File.Delete(tripPath + "-wal");
        }
    }

    [TestMethod]
    public void AnEmptyArchiveClearsTransferableKeysOnly()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.TimeFormat, "12h");
        store.Set(PreferenceKeys.PersistLocationHistory, true);
        store.ImportTransferable("{}");

        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));
        Assert.IsTrue(store.Get(PreferenceKeys.PersistLocationHistory));
    }

    [TestMethod]
    public void UnsupportedVersionsAndForeignTablesAreRefused()
    {
        var futurePath = filePath + "-future";
        var foreignPath = filePath + "-foreign-tables";
        try
        {
            CreateDatabase(futurePath, "PRAGMA user_version = 900;");
            Assert.ThrowsExactly<InvalidDataException>(() => new PreferencesStore(futurePath));

            CreateDatabase(foreignPath, "CREATE TABLE unrelated (x);");
            Assert.ThrowsExactly<InvalidDataException>(() => new PreferencesStore(foreignPath));
        }
        finally
        {
            File.Delete(futurePath);
            File.Delete(foreignPath);
        }
    }

    [TestMethod]
    public void ArchiveRejectionCoversNullUnknownPrefixAndWrongWireType()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.TimeFormat, "12h");
        Assert.ThrowsExactly<InvalidDataException>(() => store.ImportTransferable("{\"time_format\":null}"));
        Assert.ThrowsExactly<InvalidDataException>(() => store.ImportTransferable("{\"theme_for_vin\":\"x\"}"));
        Assert.ThrowsExactly<InvalidDataException>(() => store.ImportTransferable("{\"time_format\":42}"));
        Assert.AreEqual("12h", store.Get(PreferenceKeys.TimeFormat));
    }

    [TestMethod]
    public void TransferablePrivacyFlagsAndSourcePresetsRoundTrip()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.PrivacyRedactionEnabled, true);
        store.Set(PreferenceKeys.PrivateNotificationDetails, false);
        store.Set(PreferenceKeys.PanelSize, "grand");
        store.Set(PreferenceKeys.ContentDensity, "relaxed");
        var archive = store.ExportTransferable();
        StringAssert.Contains(archive, "privacy_redaction_enabled");
        StringAssert.Contains(archive, "private_notification_details");

        store.ResetTransferable();
        Assert.IsFalse(store.Get(PreferenceKeys.PrivacyRedactionEnabled));
        store.ImportTransferable(archive);
        Assert.IsTrue(store.Get(PreferenceKeys.PrivacyRedactionEnabled));
        Assert.IsFalse(store.Get(PreferenceKeys.PrivateNotificationDetails));
        Assert.AreEqual("grand", store.Get(PreferenceKeys.PanelSize));
        Assert.AreEqual("relaxed", store.Get(PreferenceKeys.ContentDensity));
    }

    [TestMethod]
    public void ConcurrentWritersFromTwoInstancesKeepBothValues()
    {
        var first = new PreferencesStore(filePath);
        var second = new PreferencesStore(filePath);
        Parallel.Invoke(
            () => first.Set(PreferenceKeys.TimeFormat, "12h"),
            () => second.Set(PreferenceKeys.DistanceUnit, "miles"));

        Assert.AreEqual("12h", new PreferencesStore(filePath).Get(PreferenceKeys.TimeFormat));
        Assert.AreEqual("miles", new PreferencesStore(filePath).Get(PreferenceKeys.DistanceUnit));
    }

    [TestMethod]
    public void RemoteCommandFamiliesStartOffAndNeverTravel()
    {
        var store = new PreferencesStore(filePath);
        var defaults = store.Get(PreferenceKeys.EnabledRemoteFeatures);
        Assert.IsEmpty(defaults,
            "A fresh install must not opt into any remote family; the reader enables each one.");

        store.Set(PreferenceKeys.EnabledRemoteFeatures,
            new[] { "remote-locks", "remote-climate", "unknown-command" });
        CollectionAssert.AreEquivalent(
            new[] { "remote-locks", "remote-climate" },
            store.Get(PreferenceKeys.EnabledRemoteFeatures));

        var archive = store.ExportTransferable();
        Assert.IsFalse(archive.Contains("enabled_remote_features_v1", StringComparison.Ordinal));
    }

    /// <summary>
    /// Monotonic fake tick source for the stamp lease, starting at 0 and advancing only
    /// when a test says so. Thread-safe so the store's gated lease checks can sample it
    /// from any thread.
    /// </summary>
    private sealed class FakeStampClock
    {
        private long now;

        public long Tick() => Interlocked.Read(ref now);

        public void Advance(long milliseconds) => Interlocked.Add(ref now, milliseconds);
    }

    private long Scalar(string sql)
    {
        using var connection = OpenForTest();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    private static void CreateDatabase(string path, string statements)
    {
        var options = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        };
        using var connection = new SqliteConnection(options.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = statements;
        command.ExecuteNonQuery();
    }

    private void WriteRaw(string key, string value) => WriteRaw(PreferenceScope.Global, key, value);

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
        command.Parameters.AddWithValue("$key", scope.Key);
        command.Parameters.AddWithValue("$name", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    private SqliteConnection OpenForTest() => OpenForTest(filePath);

    private static SqliteConnection OpenForTest(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        connection.Open();
        return connection;
    }
}
