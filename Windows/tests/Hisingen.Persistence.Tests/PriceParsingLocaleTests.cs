using System.Globalization;
using Hisingen.Persistence.Preferences;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class PriceParsingLocaleTests
{
    [TestMethod]
    public void PriceParsingUsesTheCurrentCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("sv-SE");
            Assert.IsTrue(SettingsBindings.TryParsePrice("1,25", out var comma));
            Assert.AreEqual(1.25, comma, 0.0001);
            Assert.IsFalse(SettingsBindings.TryParsePrice("-1,25", out _));

            CultureInfo.CurrentCulture = new CultureInfo("en-US");
            Assert.IsTrue(SettingsBindings.TryParsePrice("1.25", out var dot));
            Assert.AreEqual(1.25, dot, 0.0001);
            Assert.IsFalse(SettingsBindings.TryParsePrice("not a price", out _));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
