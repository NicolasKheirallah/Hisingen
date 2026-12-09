using Hisingen.App.Views.Car;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

[TestClass]
public sealed class CarCardOrderTests
{
    [TestMethod]
    public void CommandCardsAndSectionsShareTheSavedOrder()
    {
        var overview = Section("overview");
        var tyres = Section("tyres");
        var locks = Command("controls-locks");
        var windows = Command("controls-windows");
        var ranks = new Dictionary<string, int>
        {
            ["controls-locks"] = 1,
            ["overview"] = 2,
            ["controls-windows"] = 3,
            ["tyres"] = 4
        };

        var merged = CarCardOrder.Merge(
            new[] { overview, tyres },
            new[] { locks, windows },
            id => ranks.GetValueOrDefault(id, 99));

        CollectionAssert.AreEqual(
            new object[] { locks, overview, windows, tyres },
            merged.ToArray());
    }

    [TestMethod]
    public void UnnamedCardsKeepBuilderOrderAfterNamedOnes()
    {
        var first = Section("first");
        var second = Section("second");
        var command = Command("controls-locks");

        var merged = CarCardOrder.Merge(
            new[] { first, second },
            new[] { command },
            id => id == "controls-locks" ? 1 : 99);

        CollectionAssert.AreEqual(new object[] { command, first, second }, merged.ToArray());
    }

    private static CarInfoSection Section(string anchor) =>
        new(anchor, anchor, "Service", Array.Empty<CarInfoReading>());

    private static CarCommandCard Command(string id) =>
        new(id, id, "Reported", null, Array.Empty<CarCommandAction>());
}
