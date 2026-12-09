using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// Pins the fleet tooltip's ordering, omission and clipping rules. Every input is a plain value,
/// so no vehicle, shell handle or localization catalog is involved.
/// </summary>
[TestClass]
public sealed class TrayFleetTooltipTests
{
    private static TrayFleetEntry Car(
        string name = "EX30",
        bool selected = false,
        bool signInRequired = false,
        string? battery = "78%",
        string? fuel = null,
        string? range = "312 km",
        string? locked = "Locked") =>
        new("id-" + name, name, "1234", selected, signInRequired, battery, fuel, range, locked);

    [TestMethod]
    public void SignInRequiredCarsComeFirstThenTheActiveCar()
    {
        var tooltip = new TrayFleetTooltip("Hisingen",
        [
            Car("C40"),
            Car("EX30", selected: true),
            Car("XC40", signInRequired: true)
        ], []);

        var lines = TrayFleetTooltipComposer.Lines(tooltip);

        CollectionAssert.AreEqual(
            new[]
            {
                "Hisingen",
                "XC40 · 78% · 312 km · Locked",
                "• EX30 · 78% · 312 km · Locked",
                "C40 · 78% · 312 km · Locked"
            },
            lines.ToArray());
    }

    [TestMethod]
    public void MissingFiguresAreOmittedNotShownAsZero()
    {
        var tooltip = new TrayFleetTooltip("Hisingen",
            [Car(battery: null, range: null, locked: null)], []);

        Assert.AreEqual("EX30", TrayFleetTooltipComposer.Lines(tooltip)[1]);
    }

    [TestMethod]
    public void FuelAndLockAppearWhenReported()
    {
        var tooltip = new TrayFleetTooltip("Hisingen",
            [Car(battery: null, fuel: "64% fuel", range: null, locked: "Unlocked")], []);

        Assert.AreEqual("EX30 · 64% fuel · Unlocked", TrayFleetTooltipComposer.Lines(tooltip)[1]);
    }

    [TestMethod]
    public void HeadlineCarriesTheActiveCarsLockAndBattery()
    {
        var tooltip = new TrayFleetTooltip("Alarm triggered",
            [Car(selected: true, battery: "61%"), Car("C40")], []);

        var text = TrayFleetTooltipComposer.Compose(tooltip);

        StringAssert.StartsWith(text, "Alarm triggered · Locked · 61%");
    }

    [TestMethod]
    public void SignInHintIsPrintedAfterTheCars()
    {
        var tooltip = new TrayFleetTooltip("Hisingen",
            [Car("XC40", signInRequired: true)],
            [], "Sign in again: Hisingen cannot refresh");

        var lines = TrayFleetTooltipComposer.Lines(tooltip);

        Assert.AreEqual("Sign in again: Hisingen cannot refresh", lines[^1]);
    }

    [TestMethod]
    public void SwitchLabelCarriesNameVinSuffixAndBattery()
    {
        Assert.AreEqual("EX30 · VIN 1234 · 78%", Car().SwitchLabel);
        Assert.AreEqual("EX30 · 78%", (Car() with { VinSuffix = string.Empty }).SwitchLabel);
    }

    [TestMethod]
    public void ComposeClipsALongFleetWithAnExplicitMoreLine()
    {
        var vehicles = Enumerable.Range(0, 12)
            .Select(index => Car("Vehicle-" + index, selected: index == 0))
            .ToArray();
        var text = TrayFleetTooltipComposer.Compose(new TrayFleetTooltip("Hisingen", vehicles, []));

        Assert.IsLessThanOrEqualTo(TrayFleetTooltipComposer.TipLimit, text.Length);
        StringAssert.Contains(text, "more");
        StringAssert.StartsWith(text, "Hisingen");
    }

    [TestMethod]
    public void ComposeNeverSplitsASurrogatePair()
    {
        var longName = new string('A', 100) + "😀" + new string('B', 100);
        var text = TrayFleetTooltipComposer.Compose(
            new TrayFleetTooltip("Hisingen", [Car(longName, selected: true)], []));

        Assert.IsFalse(text.Any(char.IsSurrogate));
        Assert.IsLessThanOrEqualTo(TrayFleetTooltipComposer.TipLimit, text.Length);
    }
}
