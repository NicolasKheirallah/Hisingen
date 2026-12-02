using System.Text.Json;
using Hisingen.Persistence.Export;
using Hisingen.Persistence.Preferences;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class SettingsTransferDescriptorTests
{
    private string filePath = null!;

    [TestInitialize]
    public void SetUp()
    {
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-settings-descriptors-{Guid.NewGuid():N}.sqlite3");
    }

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    [TestMethod]
    public void StoreAndDictionaryImportsUseTheSameDescriptorCoercion()
    {
        const string archive = """
            {
              "panel_size":"oversized",
              "history_sample_retention_days":45,
              "notify_quiet_hours_start":99,
              "notify_quiet_hours_end":-1
            }
            """;
        var store = new PreferencesStore(filePath);
        store.ImportTransferable(archive);
        var dictionary = SettingsTransfer.Import(archive);

        Assert.AreEqual("standard", store.Get(PreferenceKeys.PanelSize));
        Assert.AreEqual("standard", dictionary[PreferenceKeys.PanelSize.Key]);
        Assert.AreEqual(90, store.Get(PreferenceKeys.HistorySampleRetentionDays));
        Assert.AreEqual("90", dictionary[PreferenceKeys.HistorySampleRetentionDays.Key]);
        Assert.AreEqual(SettingsBindings.DefaultQuietHoursStart,
            store.Get(SettingsBindings.QuietHoursStart));
        Assert.AreEqual(SettingsBindings.DefaultQuietHoursStart.ToString(),
            dictionary[SettingsBindings.QuietHoursStart.Key]);
        Assert.AreEqual(SettingsBindings.DefaultQuietHoursEnd,
            store.Get(SettingsBindings.QuietHoursEnd));
        Assert.AreEqual(SettingsBindings.DefaultQuietHoursEnd.ToString(),
            dictionary[SettingsBindings.QuietHoursEnd.Key]);
    }

    [TestMethod]
    public void EncodedAndPlainDescriptorValuesNormalizeToTheSameStorageValue()
    {
        var store = new PreferencesStore(filePath);
        store.ImportTransferable("""{"time_format":"12h"}""");
        var plain = store.ExportTransferable();
        store.ImportTransferable("""{"time_format":"\"12h\""}""");
        var encoded = store.ExportTransferable();

        using var first = JsonDocument.Parse(plain);
        using var second = JsonDocument.Parse(encoded);
        Assert.AreEqual(
            first.RootElement.GetProperty(PreferenceKeys.TimeFormat.Key).GetString(),
            second.RootElement.GetProperty(PreferenceKeys.TimeFormat.Key).GetString());
    }
}
