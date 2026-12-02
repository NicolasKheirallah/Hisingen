using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Checks the one material decision both Windows surfaces use.</summary>
[TestClass]
public sealed class BackdropPolicyTests
{
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, true, true)]
    [DataRow(true, false, true)]
    [DataRow(true, true, true)]
    public void SolidIsUsedOnlyForContrastOrBatterySaver(
        bool highContrast, bool batterySaver, bool expected)
    {
        Assert.AreEqual(expected, BackdropPolicy.UseSolid(highContrast, batterySaver));
    }
}
