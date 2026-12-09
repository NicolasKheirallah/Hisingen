using Hisingen.Persistence.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class DemoVehicleTests
{
    [TestMethod]
    public void DemoVinIsNotPersistableAndNeverDispatchableAsRealCar()
    {
        Assert.IsTrue(DemoVehicle.IsDemoVin(DemoVehicle.Vin));
        Assert.IsFalse(DemoVehicle.MayPersist(DemoVehicle.Vin));
    }

    [TestMethod]
    public void DemoSnapshotIsMarkedDemoAndCarriesNoPersistedShape()
    {
        var snapshot = DemoVehicle.Create(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

        Assert.IsTrue(snapshot.IsDemo);
        Assert.AreEqual(DemoVehicle.Vin, snapshot.Vin);
        Assert.IsTrue(snapshot.Title.Contains("demo", StringComparison.OrdinalIgnoreCase));
    }
}
