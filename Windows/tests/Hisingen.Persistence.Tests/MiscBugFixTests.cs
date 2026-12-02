using System.IO;
using Hisingen.Persistence.Export;
using Hisingen.Persistence.Preferences;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class MiscBugFixTests
{
    private const string FakeVin = "YV1FAKE0000000001";
    private static readonly PreferenceDescriptor<string> CustomThemes =
        new("custom_themes_v1", "[]", value => value, transferable: true);

    private string filePath = null!;

    [TestInitialize]
    public void SetUp()
    {
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-misc-test-{Guid.NewGuid():N}.sqlite3");
    }

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    [TestMethod]
    public void CsvExportNeutralizesFormulaPrefixesAndKeepsNegativeNumbers()
    {
        var exporter = new HistoryExporter(new HistoryExportRequest(
            HistoryExportScope.FullHistory, null, includePreciseLocation: false, HistoryExportFormat.Csv));
        var row = new HistoryExportRow(
            "=1+1", FakeVin, DateTimeOffset.Parse("2026-01-02T03:04:05+00:00",
                System.Globalization.CultureInfo.InvariantCulture),
            provenance: "@cmd", ambientTemperatureCelsius: -5.0);

        var csv = exporter.Csv([row]);
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.IsTrue(lines[1].StartsWith("'=1+1,", StringComparison.Ordinal), lines[1]);
        Assert.IsTrue(lines[1].Contains(",'@cmd,", StringComparison.Ordinal), lines[1]);
        Assert.IsTrue(lines[1].Contains(",-5.0,", StringComparison.Ordinal), lines[1]);
    }

    [TestMethod]
    public void ResetRemovesEveryKeyTheSettingsAllowlistTransfers()
    {
        var store = OpenStore();
        store.Set(CustomThemes, "{\"a\":1}");
        store.Set(PreferenceKeys.TimeFormat, "12h");

        Assert.IsTrue(store.ResetTransferable() >= 2);
        Assert.IsFalse(store.Keys(PreferenceScope.Global).Contains("custom_themes_v1"));
        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));
    }

    [TestMethod]
    public void ExportThenImportRoundTripsStructuredTransferableValues()
    {
        var store = OpenStore();
        store.Set(CustomThemes, "{\"a\":1}");
        var archive = store.ExportTransferable();

        store.ResetTransferable();
        store.ImportTransferable(archive);

        Assert.AreEqual("{\"a\":1}", store.Get(CustomThemes));
    }

    [TestMethod]
    public void ImportSkipsUnknownKeysAndStillAppliesKnownOnes()
    {
        var store = OpenStore();

        store.ImportTransferable("{\"time_format\":\"\\\"12h\\\"\",\"future_setting_from_newer_build\":[1,2],\"other\":{\"x\":true}}");

        Assert.AreEqual("12h", store.Get(PreferenceKeys.TimeFormat));
    }

    [TestMethod]
    public void ImportIgnoresProtectedKeysAndChangesNothing()
    {
        var store = OpenStore();
        store.Set(PreferenceKeys.TimeFormat, "12h");

        // Consent and automation switches never travel. A foreign archive naming one is skipped,
        // so a macOS settings transfer still applies its safe preferences without adopting consent.
        store.ImportTransferable("{\"time_format\":\"24h\",\"automation_enabled\":true}");
        Assert.AreEqual("24h", store.Get(PreferenceKeys.TimeFormat));
        Assert.IsFalse(store.Get(PreferenceKeys.AutomationEnabled));
    }

    private PreferencesStore OpenStore() => new(filePath);
}
