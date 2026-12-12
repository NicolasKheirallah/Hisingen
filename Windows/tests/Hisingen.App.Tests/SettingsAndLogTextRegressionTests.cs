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