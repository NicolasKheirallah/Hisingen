using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Hisingen.App.Views.Car;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Car page design and UX review. The page has no live WinUI host in the unit run, so each fix
/// is pinned at the pure model seam or, for XAML and code-behind wiring, at the source the
/// compiler turns into the control tree.
/// </summary>
[TestClass]
public sealed class CarPageDesignReviewTests
{
    // ---------------------------------------------------------------- Keyboard and focus

    [TestMethod]
    public void HeroPictureIsAFocusableButtonNotAGrid()
    {
        var xaml = AppSource("Views/CarPage.xaml");
        var host = Slice(xaml, "x:Name=\"HeroPictureHost\"", "<artwork:CarArtwork x:Name=\"CarPicture\"");
        // A Grid takes no keyboard focus, so Enter and Space on the picture never fired. The
        // button owns focus, Click covers pointer, Enter and Space, and a drawing is disabled.
        Assert.IsTrue(
            System.Text.RegularExpressions.Regex.IsMatch(xaml, "<Button\\s+x:Name=\"HeroPictureHost\""),
            "HeroPictureHost must be a Button.");
        StringAssert.Contains(host, "Click=\"HeroPictureClick\"");
        StringAssert.Contains(host, "IsEnabled=\"{x:Bind HasHeroPhoto, Mode=OneTime}\"");
        Assert.IsFalse(host.Contains("Tapped=", StringComparison.Ordinal), "Tapped is pointer-only.");
        Assert.IsFalse(host.Contains("KeyDown=", StringComparison.Ordinal), "Click already covers the keys.");

        var code = AppSource("Views/CarPage.xaml.cs");
        StringAssert.Contains(code, "private void HeroPictureClick(object sender, RoutedEventArgs e)");
        Assert.IsFalse(code.Contains("HeroPictureKeyDown", StringComparison.Ordinal));
        Assert.IsFalse(code.Contains("HeroPictureTapped", StringComparison.Ordinal));
    }

    [TestMethod]
    public void HeroPictureButtonStyleDrawsNoChromeAndKeepsAFocusVisual()
    {
        var xaml = AppSource("Views/CarPage.xaml");
        var style = Slice(xaml, "x:Key=\"CarHeroPictureButtonStyle\"", "x:Key=\"CarKvValueStyle\"");
        StringAssert.Contains(style, "UseSystemFocusVisuals");
        StringAssert.Contains(style, "<ContentPresenter");
        // Only theme resources and transparency: no colour literal in the style.
        Assert.IsFalse(
            System.Text.RegularExpressions.Regex.IsMatch(style, "#[0-9A-Fa-f]{6,8}\\b"),
            "The hero button style must not carry a colour literal.");
    }

    [TestMethod]
    public void ChoosingAnAngleWithinTheExteriorViewKeepsTheFocusedRadioButton()
    {
        var code = AppSource("Views/CarPage.xaml.cs");
        var click = Slice(code, "private void HeroAngleClick(", "private IReadOnlyList<CarRender> GalleryRenders()");
        // Rebuilding the angle collection replaced the focused RadioButton and dropped the
        // keyboard out of the list; the group already shows the choice, so only a return from
        // the interior view redraws it.
        StringAssert.Contains(click, "var wasExterior = heroView == \"exterior\";");
        StringAssert.Contains(click, "if (!wasExterior)");
        var rebuild = click.IndexOf("RebuildHeroAngles();", StringComparison.Ordinal);
        var guard = click.IndexOf("if (!wasExterior)", StringComparison.Ordinal);
        Assert.IsTrue(rebuild > guard, "RebuildHeroAngles must sit inside the wasExterior guard.");
        Assert.AreEqual(1, CountOccurrences(click, "RebuildHeroAngles();"));
    }

    [TestMethod]
    public void RenderlessCarsHeroIsNamedByModelNotCalledAStudioRender()
    {
        var code = AppSource("Views/CarPage.xaml.cs");
        var name = Slice(code, "public string HeroPictureAutomationName =>", "public string HeroPictureHelpText");
        StringAssert.Contains(name, "HasHeroPhoto");
        StringAssert.Contains(name, ": ModelNameText;");
    }

    // ---------------------------------------------------------------- Localisation

    [TestMethod]
    public void GroupHeadingsAreLocalisedWhileTheGroupKeyStaysStable()
    {
        var xaml = AppSource("Views/CarPage.xaml");
        StringAssert.Contains(xaml, "Text=\"{x:Bind GroupHeadingText}\"");
        Assert.IsFalse(xaml.Contains("{Binding Group}", StringComparison.Ordinal),
            "The raw English group key must not be bound to the screen.");

        foreach (var group in CarInfoText.Groups)
        {
            // The text is the localisable heading for the stable key; without resources it
            // falls back to the key itself.
            Assert.AreEqual(group, CarInfoText.GroupHeading(group));
        }

        Assert.AreEqual("Custom", CarInfoText.GroupHeading("Custom"));
        Assert.AreEqual(string.Empty, CarInfoText.GroupHeading(null));

        var section = new CarInfoSection("tyres", "Tyres", "Access", Array.Empty<CarInfoReading>());
        Assert.AreEqual("Access", section.Group);
        Assert.AreEqual("Access", section.GroupHeadingText);

        var keys = ReadStringTable("car_page_strings.json");
        foreach (var key in new[]
                 {
                     "Car.Info.Group.Specifications", "Car.Info.Group.Access",
                     "Car.Info.Group.Service", "Car.Info.Group.Battery",
                     "Car.Filter.Specs", "Car.Filter.Access", "Car.Filter.Service",
                     "Car.Info.Segment.Specs", "Car.Info.Segment.Access", "Car.Info.Segment.Service",
                     "Car.Info.AboutSection", "Car.Info.ServiceDue"
                 })
        {
            Assert.IsTrue(keys.ContainsKey(key), $"Missing shell string {key}.");
        }
    }

    [TestMethod]
    public void HandoverMaintenanceLabelsComeFromResourcesNotEnglishLiterals()
    {
        var code = AppSource("Views/CarPage.xaml.cs");
        var rows = Slice(code, "private static IReadOnlyList<CarHandoverMaintenance> MaintenanceRows(", "private void ExportPassportClick(");
        foreach (var literal in new[] { "\"Service due\"", "\"Preferred workshop\"", "\"In-service date\"" })
        {
            // Only as the English fallback of a Text(...) lookup, never as the label itself.
            Assert.IsFalse(
                rows.Contains("CarHandoverMaintenance(" + literal, StringComparison.Ordinal)
                || rows.Contains("?? " + literal, StringComparison.Ordinal),
                $"{literal} is a bare literal in the handover rows.");
        }
    }

    // ---------------------------------------------------------------- Accessible names

    [TestMethod]
    public void InfoButtonIsNamedByItsSectionAndCarriesTheNoteAsHelp()
    {
        var section = new CarInfoSection(
            "timestamp-details", "Reading times", "Service", Array.Empty<CarInfoReading>())
        {
            InfoText = "Readings come from the car service. A missing reading is shown as not reported, never as zero."
        };
        var name = section.InfoButtonAutomationName;
        StringAssert.Contains(name, "Reading times");
        Assert.AreNotEqual(section.InfoText, name);
        Assert.IsTrue(name.Length < 60, "The button name is a label, not the note.");

        var xaml = AppSource("Views/CarPage.xaml");
        var button = Slice(xaml, "ToolTipService.ToolTip=\"{x:Bind InfoButtonAutomationName}\"", "<FontIcon Glyph=\"&#xE946;\" FontSize=\"16\" />");
        StringAssert.Contains(button, "AutomationProperties.Name=\"{x:Bind InfoButtonAutomationName}\"");
        StringAssert.Contains(button, "AutomationProperties.HelpText=\"{x:Bind InfoText}\"");
    }

    [TestMethod]
    public void SignalHistoryIsOneNamedDrawingNotTwentyAccessibleBars()
    {
        var now = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
        var section = new CarInfoSection("connectivity", "Connectivity", "Access", Array.Empty<CarInfoReading>())
        {
            ConnectivitySamples = new List<CarConnectivitySample>
            {
                new CarConnectivitySample(now.AddMinutes(-10), 2, null),
                new CarConnectivitySample(now, 4, null)
            }
        };
        StringAssert.Contains(section.SignalChartAutomationName, "Signal history");
        StringAssert.Contains(section.SignalChartAutomationName, "4/4");
        StringAssert.Contains(
            new CarInfoSection("connectivity", "Connectivity", "Access", Array.Empty<CarInfoReading>())
                .SignalChartAutomationName,
            "Signal history");

        var xaml = AppSource("Views/CarPage.xaml");
        var chart = Slice(xaml, "AutomationProperties.Name=\"{x:Bind SignalChartAutomationName}\"", "<!-- The side profile is the macOS silhouette");
        StringAssert.Contains(chart, "AutomationProperties.AccessibilityView=\"Raw\"");
        Assert.IsFalse(chart.Contains("AutomationProperties.Name=\"{x:Bind AutomationName}\"", StringComparison.Ordinal),
            "Each bar was its own accessible stop.");
    }

    [TestMethod]
    public void ActionOutcomeLinesAreLiveRegions()
    {
        var xaml = AppSource("Views/CarPage.xaml");
        var report = Slice(xaml, "x:Name=\"ReportNotice\"", "<!-- Freshness is named");
        StringAssert.Contains(report, "AutomationProperties.LiveSetting=\"Polite\"");
        var feedback = Slice(xaml, "x:Name=\"CommandFeedback\"", "<!-- Sections in the order");
        StringAssert.Contains(feedback, "AutomationProperties.LiveSetting=\"Polite\"");
        var loading = Slice(xaml, "<ProgressRing", "/>");
        StringAssert.Contains(loading, "AutomationProperties.AccessibilityView=\"Raw\"");
    }

    // ---------------------------------------------------------------- Transient state

    [TestMethod]
    public void ActionOutcomeClearsItselfAfterItsLifetime()
    {
        var code = AppSource("Views/CarPage.xaml.cs");
        var lifetime = System.Text.RegularExpressions.Regex.Match(
            code, @"NoticeLifetimeSeconds = (\d+);");
        Assert.IsTrue(lifetime.Success, "NoticeLifetimeSeconds is missing.");
        var seconds = int.Parse(lifetime.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.IsTrue(seconds is >= 6 and <= 30,
            "Long enough to read and to hear, short enough not to outlive the action.");
        var refresh = Slice(code, "private void Refresh()", "private void OnCardContentLoaded(");
        StringAssert.Contains(refresh, "ArmNoticeExpiry();");
        var expiry = Slice(code, "private void ArmNoticeExpiry()", "private void OnCardContentLoaded(");
        StringAssert.Contains(expiry, "reportNoticeText = string.Empty;");
        StringAssert.Contains(expiry, "noticeTimer.Stop();");
        StringAssert.Contains(code, "Unloaded += (_, _) => noticeTimer?.Stop();");
    }

    // ---------------------------------------------------------------- Theme

    [TestMethod]
    public void HeroOutlineInkIsAThemeResourceNotASnapshotBrush()
    {
        var artwork = AppSource("Views/Controls/CarArtwork.cs");
        Assert.IsFalse(
            artwork.Contains("Application.Current.Resources[\"HisingenMutedBrush\"]", StringComparison.Ordinal),
            "A brush read once goes stale at the first theme change and is null before the palette is applied.");
        StringAssert.Contains(artwork, "{ThemeResource HisingenMutedBrush}");
        StringAssert.Contains(artwork, "ThemeFallbackColors.Brush(\"HisingenMutedBrush\")");
        var draw = Slice(artwork, "private void DrawOutline()", "private static readonly string OutlineShapeMarkup");
        StringAssert.Contains(draw, "OutlineShape(geometry)");
    }

    // ---------------------------------------------------------------- Empty states

    [TestMethod]
    public void AnEmptyPageNamesSignedOutFetchFailedLoadingAndNoVehicleApart()
    {
        // Content present: no empty state at all.
        Assert.AreEqual(CarEmptyKind.None,
            CarEmptyStates.Classify(true, false, false, true, true, null));
        Assert.AreEqual(CarEmptyKind.None,
            CarEmptyStates.Classify(false, true, false, true, false, "boom"));
        Assert.AreEqual(CarEmptyKind.Loading,
            CarEmptyStates.Classify(false, false, true, true, false, "boom"));
        Assert.AreEqual(CarEmptyKind.SignedOut,
            CarEmptyStates.Classify(false, false, false, true, false, null));
        // A signed-out reader is asked to sign in, not shown a stale failure.
        Assert.AreEqual(CarEmptyKind.SignedOut,
            CarEmptyStates.Classify(false, false, false, true, false, "boom"));
        Assert.AreEqual(CarEmptyKind.FetchFailed,
            CarEmptyStates.Classify(false, false, false, true, true, "The car service did not answer"));
        Assert.AreEqual(CarEmptyKind.NoVehicle,
            CarEmptyStates.Classify(false, false, false, true, true, "  "));
        // Before the shell has spoken the page cannot tell, and says the neutral thing.
        Assert.AreEqual(CarEmptyKind.NoVehicle,
            CarEmptyStates.Classify(false, false, false, false, false, null));
    }

    [TestMethod]
    public void EmptyStateCopyAndActionsAreLocalisedAndWiredThroughTheShell()
    {
        var keys = ReadStringTable("car_page_strings.json");
        foreach (var key in new[]
                 {
                     "Car.Empty.SignedOut", "Car.Empty.FetchFailed", "Car.Empty.NoVehicle",
                     "Car.Empty.SignIn", "Car.Empty.Retry"
                 })
        {
            Assert.IsTrue(keys.ContainsKey(key), $"Missing shell string {key}.");
        }

        var xaml = AppSource("Views/CarPage.xaml");
        var panel = Slice(xaml, "x:Name=\"NoVehiclePanel\"", "x:Name=\"GateNoticePanel\"");
        StringAssert.Contains(panel, "Click=\"EmptyStateActionClick\"");
        StringAssert.Contains(panel, "EmptyStateTextValue");

        var code = AppSource("Views/CarPage.xaml.cs");
        StringAssert.Contains(code, "SettingsRequested?.Invoke(this, \"account\");");
        StringAssert.Contains(code, "RetryRequested?.Invoke(this, EventArgs.Empty);");
        StringAssert.Contains(code, "\"fetchState:\"");

        StringAssert.Contains(AppSource("MainWindow.Presentation.cs"),
            "car.ApplyFetchState(snapshot.Now.IsLoading, snapshot.Now.ErrorText);");
        StringAssert.Contains(AppSource("MainWindow.Pages.cs"),
            "car.RetryRequested += (_, _) => RefreshRequested?.Invoke();");
    }

    // ---------------------------------------------------------------- Unknown is never zero

    [TestMethod]
    public void AnUnknownSignalSampleIsNotDrawnAsZeroBars()
    {
        var at = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
        var zero = new CarConnectivitySample(at, 0, null);
        var unknown = new CarConnectivitySample(at, null, null);
        var outOfRange = new CarConnectivitySample(at, 9, null);

        Assert.IsTrue(zero.IsKnown);
        Assert.IsFalse(unknown.IsKnown);
        Assert.IsFalse(outOfRange.IsKnown);
        Assert.AreNotEqual(zero.BarHeight, unknown.BarHeight);
        Assert.IsTrue(unknown.BarOpacity < zero.BarOpacity);
        Assert.AreEqual(unknown.BarHeight, outOfRange.BarHeight);
        Assert.IsTrue(zero.BarHeight < new CarConnectivitySample(at, 1, null).BarHeight);
        Assert.IsFalse(outOfRange.AutomationName.Contains("9/4", StringComparison.Ordinal));
        StringAssert.Contains(zero.AutomationName, "0/4");

        StringAssert.Contains(AppSource("Views/CarPage.xaml"), "Opacity=\"{x:Bind BarOpacity}\"");
    }

    // ---------------------------------------------------------------- Outcome next to the action

    [TestMethod]
    public void ACardActionReportsOnItsOwnCard()
    {
        var section = new CarInfoSection("parking", "Parking", "Access", Array.Empty<CarInfoReading>());
        var changed = new System.Collections.Generic.List<string?>();
        section.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Collapsed, section.ActionResultVisibility);

        section.ActionResultText = "Coordinates copied to clipboard";
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Visible, section.ActionResultVisibility);
        CollectionAssert.Contains(changed, nameof(CarInfoSection.ActionResultText));
        CollectionAssert.Contains(changed, nameof(CarInfoSection.ActionResultVisibility));

        changed.Clear();
        section.ActionResultText = "Coordinates copied to clipboard";
        Assert.AreEqual(0, changed.Count, "An unchanged result must not raise.");
        section.ActionResultText = string.Empty;
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Collapsed, section.ActionResultVisibility);

        var xaml = AppSource("Views/CarPage.xaml");
        var card = Slice(xaml, "Text=\"{x:Bind ActionResultText, Mode=OneWay}\"", "Style=\"{StaticResource HisNavigationRowStyle}\"");
        StringAssert.Contains(card, "ActionResultVisibility");
        StringAssert.Contains(card, "AutomationProperties.LiveSetting=\"Polite\"");

        var code = AppSource("Views/CarPage.xaml.cs");
        var maps = Slice(code, "private void OpenAppleMapsClick(", "private void CopyReportClick(");
        StringAssert.Contains(maps, "Launch(uri, section.AnchorId)");
        StringAssert.Contains(maps, "section.AnchorId);");
        StringAssert.Contains(maps, "ShowSectionResult(anchor,");
        Assert.IsFalse(maps.Contains("reportNoticeText =", StringComparison.Ordinal),
            "A map action must not write the page-level outcome line.");
        // The result survives a rebuild of the sections and expires with the notice.
        StringAssert.Contains(code, "section.ActionResultText = string.Equals(section.AnchorId, sectionResultAnchor");
        StringAssert.Contains(Slice(code, "private void ArmNoticeExpiry()", "private void ShowSectionResult("),
            "ClearSectionResult();");
    }

    // ---------------------------------------------------------------- Domain state, not text

    [TestMethod]
    public void TyreAndOpeningStateComeFromDomainStateNeverFromLocalisedText()
    {
        var lowWord = new CarInfoReading("Front left", "Low pressure");
        Assert.IsFalse(lowWord.IsLow, "English text must not decide the state.");
        var domainLow = new CarInfoReading("Vänster fram", "Lågt tryck", tyreWarning: CarTyreWarning.Low);
        Assert.IsTrue(domainLow.IsLow);
        Assert.IsFalse(new CarInfoReading("Front left", "Low", tyreWarning: CarTyreWarning.None).IsLow);

        var openings = new CarInfoSection("openings", "Doors", "Access", new[]
        {
            new CarInfoReading("Front left door", "Open", key: "frontLeftDoor"),
            new CarInfoReading("Tailgate", "Ajar", key: "tailgate"),
            new CarInfoReading("Sunroof", "Öppen", key: "sunroof", openingState: DomainOpeningState.Open)
        });
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Collapsed, openings.FrontLeftDoorOpenVisibility);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Collapsed, openings.TailgateOpenVisibility);
        Assert.AreEqual(Microsoft.UI.Xaml.Visibility.Visible, openings.SunroofOpenVisibility);

        foreach (var file in new[] { "Views/Car/CarInfoModels.cs", "Views/Car/CarInfoBuilder.cs" })
        {
            var source = AppSource(file);
            Assert.IsFalse(source.Contains("StartsWith(\"Open\"", StringComparison.Ordinal), file);
            Assert.IsFalse(source.Contains("StartsWith(\"Ajar\"", StringComparison.Ordinal), file);
            Assert.IsFalse(source.Contains("Contains(\"low\"", StringComparison.Ordinal), file);
        }
    }

    [TestMethod]
    public void AnUnreportedPanelIsNamedByItsLabelNotItsWireKey()
    {
        var openings = new CarInfoSection("openings", "Doors", "Access", new[]
        {
            new CarInfoReading("Tailgate", "Closed", key: "tailgate", openingState: DomainOpeningState.Closed)
        });
        var name = openings.OpeningAutomationName("frontLeftDoor");
        Assert.AreEqual("Front left door: not reported", name);
        Assert.IsFalse(name.Contains("frontLeftDoor", StringComparison.Ordinal));
        Assert.AreEqual("Fuel or charge flap: not reported", openings.OpeningAutomationName("tankLid"));
        // A key the page has no name for stays readable rather than blank.
        Assert.AreEqual("newPanel: not reported", openings.OpeningAutomationName("newPanel"));

        var keys = ReadStringTable("car_page_strings.json");
        foreach (var panel in new[]
                 {
                     "frontLeftDoor", "frontRightDoor", "rearLeftDoor", "rearRightDoor",
                     "frontLeftWindow", "frontRightWindow", "rearLeftWindow", "rearRightWindow",
                     "hood", "tailgate", "tankLid", "chargeLid", "sunroof"
                 })
        {
            Assert.IsTrue(keys.ContainsKey("Car.Info.Panel." + panel), $"Missing panel label {panel}.");
        }

        Assert.IsTrue(keys.ContainsKey("Car.Info.OpeningNotReported"));
    }

    // ---------------------------------------------------------------- Copy

    [TestMethod]
    public void CarCopyHasNoEmDashesAndTheAngleNamesAgree()
    {
        foreach (var file in new[]
                 {
                     "Views/CarPage.xaml.cs", "Views/Car/CarInfoModels.cs", "Views/Car/CarInfoBuilder.cs",
                     "Views/Car/CarInfoExporter.cs", "Views/Controls/CarGallery.cs"
                 })
        {
            foreach (var line in AppSource(file).Split('\n'))
            {
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal) || !trimmed.Contains('"'))
                {
                    continue;
                }

                Assert.IsFalse(trimmed.Contains('\u2014'), $"{file}: em dash in copy: {trimmed}");
            }
        }

        foreach (var table in new[] { "car_page_strings.json", "runtime_strings.json" })
        {
            foreach (var (key, value) in ReadStringTable(table))
            {
                if (key.StartsWith("Car.", StringComparison.Ordinal))
                {
                    Assert.IsFalse(value.Contains('\u2014'), $"{table}: {key} carries an em dash.");
                }
            }
        }

        var page = AppSource("Views/CarPage.xaml.cs");
        var gallery = AppSource("Views/Controls/CarGallery.cs");
        foreach (var fallback in new[]
                 {
                     "\"Side profile\"", "\"Front three-quarter\"", "\"Front direct\"",
                     "\"Rear three-quarter\"", "\"Rear profile\"", "\"Overhead\""
                 })
        {
            StringAssert.Contains(page, fallback);
            StringAssert.Contains(gallery, fallback);
        }
    }

    // ---------------------------------------------------------------- Provenance and filters

    [TestMethod]
    public void StaleOrOfflineProvenanceUsesTheNoticeStyle()
    {
        var xaml = AppSource("Views/CarPage.xaml");
        var panel = Slice(xaml, "x:Name=\"ProvenancePanel\"", "x:Name=\"RedactionNote\"");
        StringAssert.Contains(panel, "Style=\"{StaticResource HisNoticeStyle}\"");
        StringAssert.Contains(panel, "HisBodyTextStyle");
        Assert.IsFalse(panel.Contains("CarMutedBodyStyle", StringComparison.Ordinal));
    }

    [TestMethod]
    public void FiltersFollowTheMacWorkflowOrder()
    {
        CollectionAssert.AreEqual(
            new[]
            {
                CarInfoSegment.All, CarInfoSegment.Specs, CarInfoSegment.Access,
                CarInfoSegment.Service, CarInfoSegment.Battery
            },
            Enum.GetValues<CarInfoSegment>());

        var xaml = AppSource("Views/CarPage.xaml");
        var order = new[] { "AllSegmentButton", "SpecsSegmentButton", "AccessSegmentButton", "ServiceSegmentButton", "BatterySegmentButton" }
            .Select(name => xaml.IndexOf($"x:Name=\"{name}\"", StringComparison.Ordinal)).ToArray();
        Assert.IsTrue(order.All(index => index >= 0), "A filter button is missing.");
        CollectionAssert.AreEqual(order.OrderBy(index => index).ToArray(), order);

        // The filters follow the group headings: every section the page files under a group
        // answers to the filter of the same name.
        var groups = CarInfoText.Groups;
        CollectionAssert.AreEqual(new[] { "Specifications", "Access", "Service", "Battery" }, groups.ToArray());
        Assert.IsFalse(AppSource("Views/CarPage.xaml.cs").Contains("StatusSegmentButton", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- Helpers

    private static System.Collections.Generic.Dictionary<string, string> ReadStringTable(string name)
    {
        var path = Path.Combine(RepositoryRoot(), "Windows", "scripts", "shell-strings", name);
        return JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, string>>(
                   File.ReadAllText(path))
               ?? [];
    }

    private static int CountOccurrences(string source, string marker)
    {
        var count = 0;
        var index = 0;
        while ((index = source.IndexOf(marker, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += marker.Length;
        }

        return count;
    }

    private static string Slice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Missing source marker: {startMarker}");
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"Missing source marker: {endMarker}");
        return source[start..end];
    }

    private static string AppSource(string relativePath) =>
        File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App",
            relativePath.Replace('/', Path.DirectorySeparatorChar)))
        .Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string RepositoryRoot()
    {
        var roots = new System.Collections.Generic.List<string?>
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
