using System;
using System.Collections.Generic;
using System.IO;
using Hisingen.App.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>Regressions from the Now-cards design review: unknown readings and hit targets.</summary>
[TestClass]
public sealed class NowCardsReviewRegressionTests
{
    [TestMethod]
    public void AnEmptyChargingFigureIsADashNeverBlank()
    {
        Assert.AreEqual("—", NowChargingCard.FigureValue(null));
        Assert.AreEqual("—", NowChargingCard.FigureValue("  "));
        Assert.AreEqual("11 kW", NowChargingCard.FigureValue(" 11 kW "));
    }

    [TestMethod]
    public void CurveSamplesWithoutAFiniteChargeAreDroppedNotPlottedAtZero()
    {
        var start = DateTimeOffset.UtcNow;
        var points = new List<NowChargingCurvePoint>
        {
            new(start, 40),
            new(start.AddMinutes(1), double.NaN),
            new(start.AddMinutes(2), 44)
        };

        var kept = NowChargingCard.FiniteCurve(points)!;
        Assert.AreEqual(2, kept.Count);
        Assert.IsTrue(kept.All(point => double.IsFinite(point.BatteryPercentage)));
        Assert.AreSame(kept, NowChargingCard.FiniteCurve(kept));
        Assert.IsNull(NowChargingCard.FiniteCurve(null));
    }

    [TestMethod]
    public void TheProgressTrackNameCarriesTheReading()
    {
        Assert.AreEqual("Charging progress", NowChargingCard.ProgressAutomationName("Charging progress", "", null));
        Assert.AreEqual(
            "Charging progress, 62%, Target 80%",
            NowChargingCard.ProgressAutomationName("Charging progress", "62%", "Target 80%"));
    }

    [TestMethod]
    public void IconOnlyAndTextButtonsInTheNowCardsKeepA32DipTarget()
    {
        var views = ViewsDirectory();
        foreach (var (file, minimum) in new[]
                 {
                     ("CommandReceiptCard.xaml", 2),
                     ("ChargingPlannerCard.xaml", 1)
                 })
        {
            var text = File.ReadAllText(Path.Combine(views, file));
            Assert.IsTrue(
                System.Text.RegularExpressions.Regex.Matches(text, "MinHeight=\"32\"").Count >= minimum,
                file + " lost a 32 DIP target");
        }

        var page = File.ReadAllText(Path.Combine(views, "NowPage.xaml.cs"));
        Assert.IsTrue(
            System.Text.RegularExpressions.Regex.Matches(page, "MinHeight = 32").Count >= 3,
            "Attention, exception and copy rows lost a 32 DIP target");
    }

    [TestMethod]
    public void LiveGlyphsUseTheContrastSafeTextBrush()
    {
        var views = ViewsDirectory();
        foreach (var file in new[] { "NowChargingCard.xaml", "HomeChargerCard.xaml", "FloatingChargingPanel.xaml" })
        {
            var text = File.ReadAllText(Path.Combine(views, file));
            StringAssert.Contains(text, "Foreground=\"{ThemeResource HisingenLiveTextBrush}\"");
            Assert.IsFalse(text.Contains("Foreground=\"{ThemeResource HisingenLiveBrush}\""), file);
        }
    }

    private static string ViewsDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "src", "Hisingen.App", "Views");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Views directory not found");
    }
}
