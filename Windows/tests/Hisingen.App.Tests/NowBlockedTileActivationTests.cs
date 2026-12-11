using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The Now control card's UIA contract, verified at the source the same way the settings sweep
/// reads sources: a blocked tile stays enabled (and therefore focusable and Invoke-pattern
/// activatable) so the page can route it to the settings that unblock it, the range action
/// ignores out-of-range values instead of throwing, and its step is the reader's preference
/// carried on the intent rather than a hard-coded five.
/// </summary>
[TestClass]
public sealed class NowBlockedTileActivationTests
{
    [TestMethod]
    public void BlockedTilesStayActivatableSoThePageCanRouteThem()
    {
        var source = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "Controls", "NowControlCard.xaml.cs");

        StringAssert.Contains(source, "CardButton.IsEnabled = !sending;");
        Assert.IsFalse(source.Contains("CardButton.IsEnabled = hasAction",
            StringComparison.Ordinal));
        // The visual/action distinction survives: no verb, no arrow, reason still announced.
        StringAssert.Contains(source, "hasAction ? string.Empty : reasonText");
        StringAssert.Contains(source, "ArrowText.Visibility = hasAction && !sending");
    }

    [TestMethod]
    public void RangeValueSetValueIgnoresOutOfRangeInsteadOfThrowing()
    {
        var source = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "Controls", "NowControlButton.cs");

        Assert.IsFalse(source.Contains("throw new ArgumentOutOfRangeException",
            StringComparison.Ordinal));
        StringAssert.Contains(source, "NowLimitAutomation.Requested(value");
    }

    [TestMethod]
    public void AdjustmentStepComesFromTheIntentNotAHardCodedFive()
    {
        var card = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "Controls", "NowControlCard.xaml.cs");
        StringAssert.Contains(card, "LimitStepping.Size(range.Value.Upper, step)");
        Assert.IsFalse(card.Contains("Size(range.Value.Upper, LimitStep.Five)",
            StringComparison.Ordinal));

        // The step is read from the preference where the intent is built (App.Now) and carried
        // on the intent (Step) to the page, which hands it to the card.
        var producer = ReadSource("Windows", "src", "Hisingen.App", "App.Now.cs");
        StringAssert.Contains(producer, "intent with { Step = step }");
        var page = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "NowPage.xaml.cs");
        StringAssert.Contains(page, "GetValueOrDefault(control)?.Step ?? LimitStep.Five");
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
