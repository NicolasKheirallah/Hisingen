using System.Globalization;
using Hisingen.Persistence.Preferences;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class SettingsBindingsTests
{
    private string filePath = null!;

    [TestInitialize]
    public void SetUp()
    {
        filePath = Path.Combine(Path.GetTempPath(), $"hisingen-settings-bindings-{Guid.NewGuid():N}.sqlite3");
    }

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(filePath);
        File.Delete(filePath + "-shm");
        File.Delete(filePath + "-wal");
    }

    [TestMethod]
    public void ImportedMacLanguageNamesNormalizeOnWrite()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.InterfaceLanguage, "swedish");
        Assert.AreEqual("sv", store.Get(PreferenceKeys.InterfaceLanguage));
        store.Set(PreferenceKeys.InterfaceLanguage, "chinese");
        Assert.AreEqual("zh-Hans", store.Get(PreferenceKeys.InterfaceLanguage));
        store.Set(PreferenceKeys.InterfaceLanguage, "sv");
        Assert.AreEqual("sv", store.Get(PreferenceKeys.InterfaceLanguage));
    }

    [TestMethod]
    public void MacPressureUnitSpellingsRoundTrip()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.TyrePressureUnit, "kilopascals");
        Assert.AreEqual("kpa", store.Get(PreferenceKeys.TyrePressureUnit));
        store.Set(PreferenceKeys.TyrePressureUnit, "bars");
        Assert.AreEqual("bar", store.Get(PreferenceKeys.TyrePressureUnit));
        store.Set(PreferenceKeys.TyrePressureUnit, "psi");
        Assert.AreEqual("psi", store.Get(PreferenceKeys.TyrePressureUnit));
    }

    [TestMethod]
    public void DistanceChoiceCascadesTheMacTyreUnit()
    {
        Assert.AreEqual("psi", SettingsBindings.TyrePressureUnitForDistance("miles"));
        Assert.AreEqual("kpa", SettingsBindings.TyrePressureUnitForDistance("kilometers"));
        Assert.AreEqual("kpa", SettingsBindings.TyrePressureUnitForDistance(null));
    }

    [TestMethod]
    public void PriceThresholdsAreKeptPerCurrency()
    {
        var map = SettingsBindings.SetPriceThresholdFor("EUR", 0.30, "{}");
        Assert.AreEqual(0.30, SettingsBindings.PriceThresholdFor("EUR", 1.25, map), 1e-9);
        Assert.AreEqual(1.25, SettingsBindings.PriceThresholdFor("SEK", 1.25, map), 1e-9);
        Assert.AreEqual(0, SettingsBindings.PriceThresholdFor("USD", 1.25, map), 1e-9);

        map = SettingsBindings.SetPriceThresholdFor("€", 0.42, map);
        Assert.AreEqual(0.42, SettingsBindings.PriceThresholdFor("EUR", 1.25, map), 1e-9);

        // SEK is the original scalar preference; setting it leaves the other currencies alone.
        var afterSek = SettingsBindings.SetPriceThresholdFor("kr", 2.0, map);
        Assert.AreEqual(0.42, SettingsBindings.PriceThresholdFor("EUR", 2.0, afterSek), 1e-9);
        Assert.AreEqual("{}", SettingsBindings.NormalizePriceThresholdMap("not json"));
    }

    [TestMethod]
    public void QuietHoursOutOfRangeFallBackToDefaults()
    {
        var store = new PreferencesStore(filePath);
        store.Set(SettingsBindings.QuietHoursStart, 24);
        store.Set(SettingsBindings.QuietHoursEnd, -1);

        Assert.AreEqual(SettingsBindings.DefaultQuietHoursStart, store.Get(SettingsBindings.QuietHoursStart));
        Assert.AreEqual(SettingsBindings.DefaultQuietHoursEnd, store.Get(SettingsBindings.QuietHoursEnd));
        Assert.IsFalse(store.Get(SettingsBindings.QuietHoursEnabled));
    }

    [TestMethod]
    public void QuietHoursRoundTripThroughTheStore()
    {
        var store = new PreferencesStore(filePath);
        store.Set(SettingsBindings.QuietHoursEnabled, true);
        store.Set(SettingsBindings.QuietHoursStart, 23);
        store.Set(SettingsBindings.QuietHoursEnd, 6);

        var reopened = new PreferencesStore(filePath);
        Assert.IsTrue(reopened.Get(SettingsBindings.QuietHoursEnabled));
        Assert.AreEqual(23, reopened.Get(SettingsBindings.QuietHoursStart));
        Assert.AreEqual(6, reopened.Get(SettingsBindings.QuietHoursEnd));
    }

    [TestMethod]
    public void ElectricityPriceAndVatRoundTripThroughTheStore()
    {
        var store = new PreferencesStore(filePath);
        store.Set(PreferenceKeys.ElectricityPricePerKwh, 1.25);
        store.Set(PreferenceKeys.ElectricityIncludesVat, false);
        store.Set(PreferenceKeys.ElectricityCurrencySymbol, "€");

        Assert.AreEqual(1.25, store.Get(PreferenceKeys.ElectricityPricePerKwh));
        Assert.IsFalse(store.Get(PreferenceKeys.ElectricityIncludesVat));
        Assert.AreEqual("€", store.Get(PreferenceKeys.ElectricityCurrencySymbol));
    }

    [TestMethod]
    public void RetentionAndTimeFormatAcceptOnlyKnownValues()
    {
        Assert.AreEqual(90, SettingsBindings.NormalizeRetentionDays(45));
        Assert.AreEqual(180, SettingsBindings.NormalizeRetentionDays(180));
        Assert.AreEqual("system", SettingsBindings.NormalizeAppearanceMode("sepia"));
        Assert.AreEqual("light", SettingsBindings.NormalizeAppearanceMode("light"));
        Assert.AreEqual("system", SettingsBindings.NormalizeLanguage("xx-YY"));
        Assert.AreEqual("sv", SettingsBindings.NormalizeLanguage("sv"));
        Assert.AreEqual("sv", SettingsBindings.NormalizeLanguage("swedish"));
        Assert.AreEqual("zh-Hans", SettingsBindings.NormalizeLanguage("chinese"));
        Assert.AreEqual("00:00", SettingsBindings.HourLabel(-3));
    }

    [TestMethod]
    public void PriceParsingRejectsNonPositiveAndNonFiniteInput()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.IsTrue(SettingsBindings.TryParsePrice("1.25", out var price));
            Assert.AreEqual(1.25, price);
            Assert.IsFalse(SettingsBindings.TryParsePrice("0", out _));
            Assert.IsFalse(SettingsBindings.TryParsePrice("-2", out _));
            Assert.IsFalse(SettingsBindings.TryParsePrice("NaN", out _));
            Assert.IsFalse(SettingsBindings.TryParsePrice("1e400", out _));
            Assert.IsFalse(SettingsBindings.TryParsePrice("101", out _));
            Assert.IsFalse(SettingsBindings.TryParsePrice("  ", out _));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestMethod]
    public void PriceParsingFollowsTheCurrentCultureDecimalSeparator()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("sv-SE");
        try
        {
            Assert.IsTrue(SettingsBindings.TryParsePrice("1,5", out var price));
            Assert.AreEqual(1.5, price);
            Assert.AreEqual("1,5", SettingsBindings.FormatPrice(1.5));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestMethod]
    public void CurrencySymbolRejectsEmptyLongAndMultilineValues()
    {
        Assert.IsTrue(SettingsBindings.TryNormalizeCurrencySymbol(" kr ", out var symbol));
        Assert.AreEqual("kr", symbol);
        Assert.IsFalse(SettingsBindings.TryNormalizeCurrencySymbol("   ", out _));
        Assert.IsFalse(SettingsBindings.TryNormalizeCurrencySymbol("123456789", out _));
        Assert.IsFalse(SettingsBindings.TryNormalizeCurrencySymbol("a\nb", out _));
    }
}
