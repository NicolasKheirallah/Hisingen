using System.Globalization;
using Hisingen.App.Views;
using Hisingen.App.Views.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

[TestClass]
public sealed class SettingsAndLogTextRegressionTests
{
    [TestMethod]
    public void TryDecimalReadsDotAsDecimalInDotGroupingCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.IsTrue(SettingsUi.TryDecimal("1.5", out var dot));
            Assert.AreEqual(1.5, dot, 1e-9);
            Assert.IsTrue(SettingsUi.TryDecimal("1,5", out var comma));
            Assert.AreEqual(1.5, comma, 1e-9);
            Assert.IsTrue(SettingsUi.TryDecimal("1.234,5", out var grouped));
            Assert.AreEqual(1234.5, grouped, 1e-9);
            Assert.IsFalse(SettingsUi.TryDecimal("", out _));
            Assert.IsFalse(SettingsUi.TryDecimal("abc", out _));
            Assert.IsFalse(SettingsUi.TryDecimal("Infinity", out _));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestMethod]
    [DataRow("de-DE", "1.200", 1200.0)]
    [DataRow("de-DE", "1.000", 1000.0)]
    [DataRow("de-DE", "12.345.678,5", 12345678.5)]
    [DataRow("de-DE", "0.125", 0.125)]
    [DataRow("da-DK", "1.200", 1200.0)]
    [DataRow("nl-NL", "1.200", 1200.0)]
    [DataRow("en-US", "1,200", 1200.0)]
    [DataRow("en-US", "1,5", 1.5)]
    [DataRow("en-US", "1.200", 1.2)]
    [DataRow("sv-SE", "1.5", 1.5)]
    public void TryDecimalTellsThousandsFromDecimals(string cultureName, string text, double expected)
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(cultureName);
            Assert.IsTrue(SettingsUi.TryDecimal(text, out var value));
            Assert.AreEqual(expected, value, 1e-9);
            Assert.IsFalse(SettingsUi.TryDecimal("1,2.3,4", out _));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [TestMethod]
    public void UnknownPanelCloseBehaviorFallsBackToKeepOpen()
    {
        Assert.AreEqual("keep-open", SettingsPreferences.PanelCloseBehavior.Coerce("garbage"));
    }

    [TestMethod]
    public void TripsTextSingularizesOne()
    {
        Assert.AreNotEqual(LogPage.TripsText(1), LogPage.TripsText(2));
        StringAssert.Contains(LogPage.TripsText(1), "1");
        StringAssert.Contains(LogPage.TripsText(5), "5");
    }
}