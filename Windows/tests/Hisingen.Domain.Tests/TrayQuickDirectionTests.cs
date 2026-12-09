using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Pins the one direction each paired tray control takes from the reported state.</summary>
[TestClass]
public sealed class TrayQuickDirectionTests
{
    [TestMethod]
    public void LockChoosesTheOppositeReportedState()
    {
        Assert.AreEqual(TrayQuickDirection.Unlock, TrayQuickDirections.Lock(true));
        Assert.AreEqual(TrayQuickDirection.Lock, TrayQuickDirections.Lock(false));
        Assert.AreEqual(TrayQuickDirection.Lock, TrayQuickDirections.Lock(null));
    }

    [TestMethod]
    public void ActivityPairsChooseOnlyOneDirection()
    {
        Assert.AreEqual(TrayQuickDirection.StopClimate, TrayQuickDirections.Climate(true));
        Assert.AreEqual(TrayQuickDirection.StartClimate, TrayQuickDirections.Climate(false));
        Assert.AreEqual(TrayQuickDirection.StopAirCleaning, TrayQuickDirections.AirCleaning(true));
        Assert.AreEqual(TrayQuickDirection.StartAirCleaning, TrayQuickDirections.AirCleaning(false));
        Assert.AreEqual(TrayQuickDirection.StopCharging, TrayQuickDirections.Charging(true));
        Assert.AreEqual(TrayQuickDirection.ChargeNow, TrayQuickDirections.Charging(false));
    }

    [TestMethod]
    public void WindowsCloseWhenAnyOpensAndVentOnlyWhenAllAreClosed()
    {
        Assert.AreEqual(TrayQuickDirection.CloseWindows, TrayQuickDirections.Windows(true, false));
        Assert.AreEqual(TrayQuickDirection.CloseWindows, TrayQuickDirections.Windows(false, false));
        Assert.AreEqual(TrayQuickDirection.VentWindows, TrayQuickDirections.Windows(false, true));
    }

    [TestMethod]
    public void TailgatePrefersCloseThenOpenThenTrunkUnlock()
    {
        Assert.AreEqual(TrayQuickDirection.CloseTailgate,
            TrayQuickDirections.Tailgate(true, true, true));
        Assert.AreEqual(TrayQuickDirection.OpenTailgate,
            TrayQuickDirections.Tailgate(false, true, true));
        Assert.AreEqual(TrayQuickDirection.UnlockTrunk,
            TrayQuickDirections.Tailgate(false, false, true));
    }
}
