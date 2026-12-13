using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// SET-23 sweep: every catalog destination must resolve to a section, be findable by
/// searching its own catalog label inside that section, and have a build case in the
/// page or panel builder, so a destination can never render as a dead search hit.
/// The feature-consumer scan proves each Vehicle Data permission is read somewhere
/// outside the Settings writer, except any documented cross-file gap.
/// </summary>
[TestClass]
public sealed class SettingsDestinationSweepTests
{
    private static IReadOnlySet<string> EveryFeature() =>
        AppFeatures.All.Select(AppFeatures.Id).ToHashSet(StringComparer.Ordinal);

    [TestMethod]
    public void EveryCatalogDestinationResolvesToExactlyOneSection()
    {
        var sectionIds = SettingsNavigation.Sections
            .SelectMany(section => section.Destinations.Select(destination => destination.Id))
            .ToArray();

        CollectionAssert.AreEquivalent(
            SettingsCatalog.All.Select(destination => destination.StableId).ToArray(), sectionIds);

        foreach (var destination in SettingsCatalog.All)
        {
            var row = SettingsNavigation.Resolve(destination.StableId);
            Assert.IsNotNull(row, destination.StableId);
            Assert.AreEqual(destination.StableId, row!.TargetId, destination.StableId);
        }
    }

    [TestMethod]
    public void EveryDestinationIsReachableBySearchingItsCatalogLabelInItsSection()
    {
        foreach (var destination in SettingsCatalog.All)
        {
            var row = SettingsNavigation.Resolve(destination.StableId)!;
            var section = SettingsNavigation.Sections.Single(candidate => candidate.Id == row.SectionId);
            var rows = SettingsNavigation.Search(
                section, destination.LabelKey, signedIn: true, EveryFeature()).ToArray();
            Assert.IsTrue(
                rows.Any(candidate => candidate.TargetId == destination.StableId),
                $"{destination.StableId} is not findable by its label '{destination.LabelKey}'");
        }
    }

    [TestMethod]
    public void EveryDestinationHasABuildCaseInThePageOrPanelBuilder()
    {
        var sources = new[]
        {
            AppSource("Views/SettingsPage.xaml.cs"),
            AppSource("Views/Settings/SettingsPanelBuilder.cs"),
            AppSource("Views/Settings/ElectricityRateSection.cs")
        };
        var combined = string.Join("\n", sources);

        foreach (var destination in SettingsCatalog.All)
        {
            var constName = destination.StableId switch
            {
                SettingsCatalog.PanelId => nameof(SettingsCatalog.PanelId),
                SettingsCatalog.ChargingLayoutId => nameof(SettingsCatalog.ChargingLayoutId),
                SettingsCatalog.NowControlsId => nameof(SettingsCatalog.NowControlsId),
                SettingsCatalog.VehicleCapabilitiesId => nameof(SettingsCatalog.VehicleCapabilitiesId),
                _ => null
            };
            var hasCase = combined.Contains($"\"{destination.StableId}\"", StringComparison.Ordinal)
                || (constName is not null && combined.Contains(constName, StringComparison.Ordinal));
            Assert.IsTrue(hasCase,
                $"{destination.StableId} has no build case in SettingsPage or SettingsPanelBuilder");
        }
    }

    [TestMethod]
    public void FeatureGatesKeepThePlannerReachableButHideItsAlertsUntilEnabled()
    {
        var planner = SettingsCatalog.Find("plannerSettings")!;
        var alerts = SettingsCatalog.Find("plannerAlerts")!;
        var noFeatures = new HashSet<string>(StringComparer.Ordinal);

        Assert.IsTrue(SettingsNavigation.CanShow(planner, signedIn: true, noFeatures),
            "Charging Planner owns the switch that reveals it, so it cannot be gated on it.");
        Assert.IsFalse(SettingsNavigation.CanShow(alerts, signedIn: true, noFeatures));
        Assert.IsTrue(SettingsNavigation.CanShow(
            alerts, signedIn: true, new HashSet<string> { "smart-charging-planner" }));
    }

    [TestMethod]
    public void SignedOutKeepsAccountReachableAndHidesSignedInDestinations()
    {
        var noFeatures = new HashSet<string>(StringComparer.Ordinal);
        Assert.IsTrue(SettingsNavigation.CanShow(
            SettingsCatalog.Find("account")!, signedIn: false, noFeatures));
        Assert.IsFalse(SettingsNavigation.CanShow(
            SettingsCatalog.Find("garage")!, signedIn: false, EveryFeature()));
        Assert.IsFalse(SettingsNavigation.CanShow(
            SettingsCatalog.Find("remoteAuthorization")!, signedIn: false, EveryFeature()));
    }

    /// <summary>
    /// Features whose only references outside the Domain definitions are the Settings
    /// writer itself. Wiring a consumer belongs to the owning surface (the Now greeting),
    /// so this stays named here until that lands; a new inert feature fails this test
    /// instead of shipping silently. Notifications left this list when
    /// NotificationPreferences.Snapshot started gating on the feature, and OwnerGreeting
    /// left it when the Garage greeting (App.Garage.cs OwnerGreetingOf) started gating
    /// on the feature.
    /// </summary>
    private static readonly AppFeature[] DocumentedConsumerGaps = [];

    [TestMethod]
    public void EveryFeaturePermissionHasAConsumerOutsideTheSettingsWriter()
    {
        // MultipleVehicles has no direct gate site: the vehicle switcher card carries
        // it as its catalog feature, which the composed-tab gate reads generically.
        Assert.IsTrue(
            TabCatalog.Entries.Any(entry => entry.Feature == AppFeature.MultipleVehicles),
            "MultipleVehicles must stay attached to the vehicle switcher card.");

        var root = RepositoryRoot();
        var writerFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(root, "Windows", "src", "Hisingen.Domain", "TabComposition.cs"),
            Path.Combine(root, "Windows", "src", "Hisingen.App", "Views", "SettingsPage.xaml.cs")
        };
        var sources = Directory
            .EnumerateFiles(Path.Combine(root, "Windows", "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !writerFiles.Contains(path))
            .Select(path => File.ReadAllText(path))
            .ToArray();

        foreach (var feature in AppFeatures.All)
        {
            var hasConsumer = sources.Any(source =>
                source.Contains($"AppFeature.{feature}", StringComparison.Ordinal));
            if (DocumentedConsumerGaps.Contains(feature))
            {
                Assert.IsFalse(hasConsumer,
                    $"{feature} gained a consumer; remove it from DocumentedConsumerGaps.");
            }
            else if (feature != AppFeature.MultipleVehicles)
            {
                Assert.IsTrue(hasConsumer,
                    $"{feature} is written by Vehicle Data but read nowhere outside it.");
            }
        }
    }

    [TestMethod]
    public void ResetPromptCountsWithThePredicateTheStoreDeletesBy()
    {
        var source = AppSource("Views/SettingsPage.xaml.cs");
        Assert.IsTrue(
            source.Contains("Count(PreferenceKeys.IsTransferable)", StringComparison.Ordinal),
            "The reset prompt must count with PreferenceKeys.IsTransferable, the exact " +
            "predicate ResetTransferable deletes by, so it can never understate the deletion.");
        Assert.IsFalse(
            source.Contains("Count(SettingsResetScope.IsResettable)", StringComparison.Ordinal),
            "The reset prompt reverted to the narrower Domain-only scope predicate.");
    }

    private static string RepositoryRoot()
    {
        var roots = new List<string?>
        {
            Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"),
            AppContext.BaseDirectory
        };
        foreach (var searchRoot in roots.Where(candidate => !string.IsNullOrWhiteSpace(candidate)))
        {
            for (var directory = new DirectoryInfo(searchRoot!);
                 directory is not null;
                 directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(
                        directory.FullName, "Windows", "src", "Hisingen.App", "Views", "SettingsPage.xaml.cs")))
                {
                    return directory.FullName;
                }
            }
        }

        Assert.Fail("Could not locate the repository root.");
        return string.Empty;
    }

    private static string AppSource(string relativePath) =>
        File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App",
            relativePath.Replace('/', Path.DirectorySeparatorChar)));
}
