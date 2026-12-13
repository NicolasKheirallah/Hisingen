using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

[TestClass]
public sealed class SettingsNavigationTests
{
    private static IReadOnlySet<string> EveryFeature() =>
        AppFeatures.All.Select(feature => feature.ToString()).ToHashSet(StringComparer.Ordinal);

    [TestMethod]
    public void RemoteCommandPermissionsIsARealAccountsDestination()
    {
        var accounts = SettingsNavigation.Sections.Single(section => section.Id == SettingsPageId.Accounts);
        var rows = SettingsNavigation.Search(
            accounts, "Remote Command Permissions", signedIn: true, features: EveryFeature()).ToArray();

        var match = rows.Single();
        Assert.AreEqual(SettingsPageId.Accounts, match.SectionId);
        Assert.AreEqual("remoteAuthorization", match.TargetId);
    }

    [TestMethod]
    public void SearchUsesAliasesAndStaysInsideTheSelectedSection()
    {
        var electricity = SettingsNavigation.Sections.Single(
            section => section.Id == SettingsPageId.Electricity);
        var rows = SettingsNavigation.Search(
            electricity, "Tibber", signedIn: true, features: EveryFeature()).ToArray();

        Assert.IsTrue(rows.Length > 0);
        Assert.IsTrue(rows.All(row => row.SectionId == SettingsPageId.Electricity));
        Assert.IsTrue(rows.Any(row => row.TargetId == "electricitySupplier"));
    }

    [TestMethod]
    public void AnUnknownQueryReturnsNoRows()
    {
        var general = SettingsNavigation.Sections.Single(section => section.Id == SettingsPageId.General);
        Assert.AreEqual(0, SettingsNavigation.Search(
            general, "zzzz-no-such-setting", signedIn: true, features: EveryFeature()).Count());
    }
}
