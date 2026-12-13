using Hisingen.App.Platform;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

[TestClass]
public sealed class AppDisplayPreferencesTests
{
    [TestMethod]
    public void EverySavedUnitPreferenceReachesTheReadoutPolicy()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hisingen-display-{Guid.NewGuid():N}.sqlite3");
        try
        {
            var store = new PreferencesStore(path);
            store.Set(PreferenceKeys.DistanceUnit, "miles");
            store.Set(PreferenceKeys.TemperatureUnit, "fahrenheit");
            store.Set(PreferenceKeys.TimeFormat, "12h");
            store.Set(PreferenceKeys.TyrePressureUnit, "psi");
            store.Set(PreferenceKeys.FuelVolumeUnit, "gallons");
            store.Set(PreferenceKeys.FuelEconomyUnit, "mpg_us");
            store.Set(PreferenceKeys.EnergyConsumptionUnit, "mi_per_kwh");

            var policy = AppDisplayPreferences.CreateFormatPolicy(store, LocaleCatalog.Resolve("en-US"));
            Assert.AreEqual(DistanceUnit.Miles, policy.DistanceUnit);
            Assert.AreEqual(TemperatureUnitKind.Fahrenheit, policy.TemperatureUnit);
            Assert.AreEqual(ClockCycle.TwelveHour, policy.EffectiveClock);
            Assert.AreEqual(PressureUnit.Psi, policy.Pressure);
            Assert.AreEqual(FuelVolumeUnit.GallonsUs, policy.FuelVolume);
            Assert.AreEqual(FuelEconomyUnit.MilesPerGallonUs, policy.FuelEconomy);
            Assert.AreEqual(EnergyConsumptionUnit.MilesPerKwh, policy.Consumption);
            StringAssert.EndsWith(policy.FormatSpeed(100), "mph");
            StringAssert.EndsWith(policy.FormatPressure(240), "psi");
            StringAssert.EndsWith(policy.FormatConsumption(20), "mi/kWh");
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + "-shm");
            File.Delete(path + "-wal");
        }
    }
}
