using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class VehicleRefreshIntervalTests
{
    [TestMethod]
    [DataRow(false, false, false, 10)]
    [DataRow(true, false, false, 2)]
    [DataRow(false, true, false, 2)]
    [DataRow(true, true, false, 2)]
    [DataRow(false, false, true, 30)]
    [DataRow(true, false, true, 30)]
    public void PollingPacesActiveAndOfflineVehicles(bool charging, bool climate, bool offline, int minutes)
    {
        var result = SessionRefreshResult.NotSelected with
        {
            IsOffline = offline,
            Tray = new TraySignals(IsCharging: charging, ClimateActive: climate)
        };

        Assert.AreEqual(TimeSpan.FromMinutes(minutes), VehicleRefreshInterval.For(result));
    }
}
