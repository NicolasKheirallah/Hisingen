using Hisingen.Domain;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The Now charging-estimate gates: cost-to-target, time-to-target/full and the curve are only
/// produced while the car is actively charging on a fresh charging report, and the cost uses
/// the shared price context — automatic pricing with no current slot omits the line instead of
/// inventing the fixed default rate.
/// </summary>
[TestClass]
public sealed class NowChargingGateTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void LiveGateNeedsActiveChargingAndAFreshReport()
    {
        Assert.IsTrue(App.IsLiveCharging(
            DomainChargingState.Charging, At - TimeSpan.FromMinutes(5), At));
        Assert.IsTrue(App.IsLiveCharging(
            DomainChargingState.SmartCharging, At - TimeSpan.FromMinutes(9), At));

        Assert.IsFalse(App.IsLiveCharging(
            DomainChargingState.Charging, At - TimeSpan.FromMinutes(30), At));
        Assert.IsFalse(App.IsLiveCharging(
            DomainChargingState.Charging, null, At));
        Assert.IsFalse(App.IsLiveCharging(
            DomainChargingState.Idle, At - TimeSpan.FromMinutes(1), At));
        Assert.IsFalse(App.IsLiveCharging(
            DomainChargingState.Paused, At - TimeSpan.FromMinutes(1), At));
        Assert.IsFalse(App.IsLiveCharging(
            DomainChargingState.Unknown, At - TimeSpan.FromMinutes(1), At));
    }

    [TestMethod]
    public void CostPriceComesFromTheContextOrNotAtAll()
    {
        Assert.IsNull(App.CostToTargetPrice(null));
        Assert.AreEqual(1.5, App.CostToTargetPrice(
            new ChargingPriceContext(1.2, 1.5, "SEK", "spot")));
        Assert.IsNull(App.CostToTargetPrice(
            new ChargingPriceContext(0, 0, "SEK", "fixed")));
        Assert.IsNull(App.CostToTargetPrice(
            new ChargingPriceContext(double.NaN, double.NaN, "SEK", "spot")));
    }

    [TestMethod]
    public void ProducerGatesCostTimesAndCurveOnTheLiveGate()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "App.Now.cs");

        StringAssert.Contains(source, "CostToTargetPrice(ChargingPriceAt(at))");
        StringAssert.Contains(source, "var curve = liveCharging ? ChargingCurve(latest, historyData) : null;");
        StringAssert.Contains(source, "CurveSessionStartedAt = curve is null ? null : latest?.StartedAt");
        // The fixed-default price read is gone from the cost producer.
        Assert.IsFalse(source.Contains(
            "PreferenceKeys.ElectricityPricePerKwh, PreferenceKeys.ElectricityPricePerKwh.Default",
            StringComparison.Ordinal));
    }

    private static string ReadSource(params string[] parts)
    {
        var path = Path.Combine([RepositoryRoot(), .. parts]);
        Assert.IsTrue(File.Exists(path), $"Expected source file at {path}.");
        return File.ReadAllText(path);
    }

    private static string RepositoryRoot()
    {
        var roots = new List<string?>
        {
            Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"),
            AppContext.BaseDirectory
        };
        foreach (var start in roots)
        {
            var directory = start is null ? null : new DirectoryInfo(start);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(
                        directory.FullName, "Windows", "src", "Hisingen.App")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root not found from the test assembly.");
    }
}
