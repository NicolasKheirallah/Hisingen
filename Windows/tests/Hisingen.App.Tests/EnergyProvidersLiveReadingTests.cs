using System.Globalization;
using Hisingen.App.Views.Settings;
using Hisingen.Persistence.Energy;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The Perific live-load phrase and the solar-forecast location options: a live meter line reads
/// import or export from the signed net watts, a silent meter adds nothing, and the car's own
/// position is always the first solar option.
/// </summary>
[TestClass]
public sealed class EnergyProvidersLiveReadingTests
{
    private static PerificLatestReading Reading(params PerificPhase[] phases) => new(
        DateTimeOffset.UtcNow, phases, VoltageAssumed: false,
        ImportedKwh: null, ExportedKwh: null, DayImportedKwh: null, DayExportedKwh: null);

    [TestMethod]
    public void LiveImportingReadingReadsImportedNow()
    {
        // Two 3 A phases at 230 V: 1,380 W into the house.
        var text = App.PerificLivePowerSuffix(
            Reading(new PerificPhase(3, 230), new PerificPhase(3, 230)),
            "{0} kW imported now", "{0} kW exported now", CultureInfo.InvariantCulture);

        Assert.AreEqual("1.38 kW imported now", text);
    }

    [TestMethod]
    public void LiveExportingReadingReadsExportedNow()
    {
        var text = App.PerificLivePowerSuffix(
            Reading(new PerificPhase(-2, 230)),
            "{0} kW imported now", "{0} kW exported now", CultureInfo.InvariantCulture);

        Assert.AreEqual("0.46 kW exported now", text);
    }

    [TestMethod]
    public void ReadingWithoutALivePhasePairAddsNothing()
    {
        var silent = new PerificLatestReading(
            default, [], VoltageAssumed: false,
            ImportedKwh: null, ExportedKwh: null, DayImportedKwh: null, DayExportedKwh: null);

        Assert.AreEqual(string.Empty, App.PerificLivePowerSuffix(
            silent, "{0} kW imported now", "{0} kW exported now", CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void SolarOptionsStartWithTheCarPosition()
    {
        var options = ElectricityRateSection.SolarLocationOptions([], "Car's position");

        Assert.AreEqual(1, options.Count);
        Assert.AreEqual(("Car's position", string.Empty), options[0]);
    }

    [TestMethod]
    public void SolarOptionsListSavedPlacesAfterTheCarPosition()
    {
        var options = ElectricityRateSection.SolarLocationOptions(
            new[]
            {
                new EnergySourceChoice("home", "Home"),
                new EnergySourceChoice("cottage", "Cottage")
            },
            "Car's position");

        Assert.AreEqual(3, options.Count);
        Assert.AreEqual(("Car's position", string.Empty), options[0]);
        Assert.AreEqual(("Home", "home"), options[1]);
        Assert.AreEqual(("Cottage", "cottage"), options[2]);
    }
}
