using System.Text;
using Hisingen.App.Views;
using Hisingen.App.Views.Car;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 132: seams for the idle-CPU gates. The Car rebuild gate and the Log recompute gate
/// both fingerprint their inputs with <see cref="ContentFingerprint"/> (pages cannot be
/// instantiated in this host), so the gate contract is pinned here: equal content in fresh
/// instances fingerprints identically (the rebuild/recompute is skipped), fetch stamps do
/// not count as content, a changed nested value does, and an over-budget fingerprint
/// refuses instead of colliding. Source pins keep the gates wired in Rebuild/Recompute.
/// </summary>
[TestClass]
public sealed class IdleCostGateTests
{
    private static string FingerprintOf(object? value)
    {
        var builder = new StringBuilder();
        var budget = ContentFingerprint.MaximumNodes;
        Assert.IsTrue(ContentFingerprint.Append(builder, value, 0, ref budget));
        return builder.ToString();
    }

    [TestMethod]
    public void EqualContentInFreshInstancesFingerprintsIdentically()
    {
        var first = new CarInfoDetails { RatedBatteryCapacityKwh = 78, ChargePort = "CCS" };
        var second = new CarInfoDetails { RatedBatteryCapacityKwh = 78, ChargePort = "CCS" };

        Assert.AreEqual(FingerprintOf(first), FingerprintOf(second));
    }

    [TestMethod]
    public void AChangedNestedValueChangesTheFingerprint()
    {
        var first = new CarInfoDetails { RatedBatteryCapacityKwh = 78 };
        var second = new CarInfoDetails { RatedBatteryCapacityKwh = 79 };

        Assert.AreNotEqual(FingerprintOf(first), FingerprintOf(second));
    }

    [TestMethod]
    public void FetchStampsDoNotCountAsContent()
    {
        var earlier = DateTimeOffset.UtcNow.AddMinutes(-5);
        var later = DateTimeOffset.UtcNow;
        var first = new VehicleSpecifications(
            "VIN123", earlier, new Dictionary<SpecificationCategory, SpecificationObservation>());
        var second = new VehicleSpecifications(
            "VIN123", later, new Dictionary<SpecificationCategory, SpecificationObservation>());

        Assert.AreEqual(FingerprintOf(first), FingerprintOf(second));
    }

    [TestMethod]
    public void DictionaryAndSetOrderDoNotCountAsContentButListOrderDoes()
    {
        var dictionaryA = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 };
        var dictionaryB = new Dictionary<string, int> { ["b"] = 2, ["a"] = 1 };
        Assert.AreEqual(FingerprintOf(dictionaryA), FingerprintOf(dictionaryB));

        var setA = new HashSet<int> { 3, 1, 2 };
        var setB = new HashSet<int> { 1, 2, 3 };
        Assert.AreEqual(FingerprintOf(setA), FingerprintOf(setB));

        Assert.AreNotEqual(FingerprintOf(new[] { 1, 2 }), FingerprintOf(new[] { 2, 1 }));
    }

    [TestMethod]
    public void AnOverBudgetFingerprintRefusesInsteadOfColliding()
    {
        var builder = new StringBuilder();
        var budget = 1;
        var details = new CarInfoDetails { RatedBatteryCapacityKwh = 78, ChargePort = "CCS" };

        Assert.IsFalse(ContentFingerprint.Append(builder, details, 0, ref budget));
    }

    [TestMethod]
    public void CarAndLogGatesAreWiredIntoRebuildAndRecompute()
    {
        var car = AppSource("Views/CarPage.xaml.cs");
        StringAssert.Contains(car, "var signature = BuildSignature();");
        StringAssert.Contains(car, "lastBuiltSignature = signature;");
        StringAssert.Contains(car, "ContentFingerprint.Append(builder, value, depth, ref budget)");

        var log = AppSource("Views/LogPage.Data.cs");
        StringAssert.Contains(log, "var signature = BuildRecomputeSignature();");
        StringAssert.Contains(log, "lastRecomputeSignature = signature;");
    }

    private static string AppSource(string relativePath) =>
        File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App",
            relativePath.Replace('/', Path.DirectorySeparatorChar)));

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

        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
