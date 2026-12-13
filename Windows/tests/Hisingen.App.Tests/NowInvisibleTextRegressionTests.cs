using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 91: in WinUI 3, assigning <c>Foreground = null</c> in a TextBlock initializer
/// renders transparent and overrides the style's ink brush, so the openings verdict,
/// the tyres summary and the tyre-pill statuses were invisible in pixels while UIA
/// still exposed their text. The warning brush must be assigned only in the warning
/// branch, after construction. Source-assertion seam like
/// <see cref="PageConsumptionSmokeTests"/> and <see cref="DiagnosticCallbackWiringTests"/>:
/// no live WinUI host is available in this test host, so there is no pixel assertion.
/// </summary>
[TestClass]
public sealed class NowInvisibleTextRegressionTests
{
    [TestMethod]
    public void NowPageNeverAssignsANullForeground()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "Views", "NowPage.xaml.cs");

        Assert.IsFalse(
            Regex.IsMatch(source, @"Foreground\s*=\s*[^;]*:\s*null\b", RegexOptions.Singleline),
            "NowPage.xaml.cs assigns Foreground null via a ternary again: in WinUI 3 that "
            + "renders transparent and overrides HisBodyTextStyle's ink brush.");
        Assert.IsFalse(
            Regex.IsMatch(source, @"Foreground\s*=\s*null\s*[,;]"),
            "NowPage.xaml.cs assigns Foreground = null again.");

        // The warning appearance is preserved exactly: the same warning brush, assigned
        // as a statement after construction at each of the four former sites.
        Assert.AreEqual(4,
            CountOccurrences(source, ".Foreground = BrushFor(\"HisingenWarningBrush\", Colors.DarkOrange);"),
            "The four warning sites (exception rows, StatusBlock, tyre-pill status and "
            + "tyre-pill warning) must each assign the warning brush conditionally.");
        foreach (var assignment in new[]
        {
            "rowText.Foreground = BrushFor(\"HisingenWarningBrush\", Colors.DarkOrange);",
            "block.Foreground = BrushFor(\"HisingenWarningBrush\", Colors.DarkOrange);",
            "statusBlock.Foreground = BrushFor(\"HisingenWarningBrush\", Colors.DarkOrange);",
            "warningBlock.Foreground = BrushFor(\"HisingenWarningBrush\", Colors.DarkOrange);"
        })
        {
            StringAssert.Contains(source, assignment);
        }
    }

    private static int CountOccurrences(string source, string needle)
    {
        var count = 0;
        var at = 0;
        while ((at = source.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
        {
            count++;
            at += needle.Length;
        }

        return count;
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
