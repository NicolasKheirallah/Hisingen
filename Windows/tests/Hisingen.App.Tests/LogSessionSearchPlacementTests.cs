using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The session search and filter panel belongs with the session table it narrows: directly
/// under the Charging sessions heading, above both the rows and every chart. Exiled below
/// the charts section it was invisible to a full page inventory that stopped at the table.
/// </summary>
[TestClass]
public sealed class LogSessionSearchPlacementTests
{
    [TestMethod]
    public void SessionFilterPanelSitsBetweenSessionsHeadingAndChartsSection()
    {
        var xaml = ReadSource("Windows", "src", "Hisingen.App", "Views", "LogPage.xaml");

        var heading = xaml.IndexOf("LogChargingSessionsHeading", StringComparison.Ordinal);
        var filterPanel = xaml.IndexOf("SessionFilterPanel", StringComparison.Ordinal);
        var sessionItems = xaml.IndexOf("SessionItems", StringComparison.Ordinal);
        var charts = xaml.IndexOf("ChartsSection", StringComparison.Ordinal);

        Assert.IsTrue(heading >= 0 && filterPanel > heading,
            "The filter panel must follow the Charging sessions heading.");
        Assert.IsTrue(sessionItems > filterPanel,
            "The filter panel must precede the session rows it filters.");
        Assert.IsTrue(charts > filterPanel,
            "The filter panel must not sit below the charts section.");
        StringAssert.Contains(xaml,
            "<StackPanel x:Name=\"SessionFilterPanel\" Spacing=\"8\" Visibility=\"Collapsed\" local:AdaptiveColumns.FullSpan=\"True\">");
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
