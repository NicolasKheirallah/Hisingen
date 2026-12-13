using Hisingen.App.Views;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 44: per-page consumption smoke tests for the regressions agent 24 found shipped
/// green because no test instantiated NowPage/CarPage/LogPage/PlanPage. Full page
/// instantiation is not possible in this test host today (no test creates an
/// Application/DispatcherQueue; the csproj sets WindowsAppSdkAutoInitialize=false and
/// these pages dereference Application.Current in their constructors), so each test pins
/// the exact seam the page actually consumes: the projection feeding it, the pure rules
/// it renders through, and the named XAML elements/handlers its wiring depends on.
/// Every assertion names the element, readout, handler or verdict the regression removed,
/// so reintroducing the defect fails here instead of shipping.
/// Harness follow-up (BLOCKED-CROSSFILE, needs a WinUI test host): an STA thread with
/// DispatcherQueueController.CreateOnCurrentThread(), one `new Hisingen.App.App()` per
/// process under [DoNotParallelize], dispatcher pumping for Apply* calls, then
/// FindName assertions on the live visual trees of each page.
/// </summary>
[TestClass]
public sealed class PageConsumptionSmokeTests
{
    // ------------------------------------------------------------------ Now

    private static readonly NowQuickControl[] CatalogOrder =
    [
        NowQuickControl.Locks, NowQuickControl.Climate, NowQuickControl.Charging,
        NowQuickControl.ChargeLimit, NowQuickControl.CurrentLimit, NowQuickControl.AirCleaning,
        NowQuickControl.Windows, NowQuickControl.Locate, NowQuickControl.Tailgate
    ];

    [TestMethod]
    public void NowCatalogDrawsNineQuickTilesInCanonicalOrder()
    {
        // The catalog the Now page renders from must hold all nine tiles, in order, even
        // when every feature and capability is on: a tile dropped from the catalog must
        // not silently vanish from the page.
        var catalog = NowQuickControls.Catalog(
            NowQuickControls.All,
            Enum.GetValues<NowFeatureFlag>().ToHashSet(),
            hasElectricRange: true,
            Enum.GetValues<NowCapability>().ToHashSet(),
            supportsTrunkControl: true);

        Assert.AreEqual(9, catalog.Count);
        CollectionAssert.AreEqual(CatalogOrder, catalog.Select(entry => entry.Control).ToArray());
        Assert.IsTrue(catalog.All(entry => entry.Availability == NowQuickControlAvailability.Available));

        // Blocked tiles still draw (with a reason) instead of disappearing.
        var blocked = NowQuickControls.Catalog(
            NowQuickControls.All,
            new HashSet<NowFeatureFlag>(),
            hasElectricRange: false,
            new HashSet<NowCapability>(),
            supportsTrunkControl: false);
        Assert.AreEqual(9, blocked.Count);
        CollectionAssert.AreEqual(CatalogOrder, blocked.Select(entry => entry.Control).ToArray());
    }

    [TestMethod]
    public void NowPageRegistersEveryCataloguedTileOnANamedCard()
    {
        var xaml = AppSource("Views/NowPage.xaml");
        var code = AppSource("Views/NowPage.xaml.cs");

        StringAssert.Contains(xaml, "x:Name=\"ControlsGrid\"");
        foreach (var (control, card) in new[]
        {
            (NowQuickControl.Locks, "LocksCard"),
            (NowQuickControl.Climate, "ClimateCard"),
            (NowQuickControl.Charging, "ChargingCard"),
            (NowQuickControl.ChargeLimit, "ChargeLimitCard"),
            (NowQuickControl.CurrentLimit, "CurrentLimitCard"),
            (NowQuickControl.AirCleaning, "AirCleaningCard"),
            (NowQuickControl.Windows, "WindowsCard"),
            (NowQuickControl.Locate, "LocateCard"),
            (NowQuickControl.Tailgate, "TailgateCard")
        })
        {
            Assert.IsTrue(xaml.Contains($"x:Name=\"{card}\"", StringComparison.Ordinal),
                $"{card} is missing from NowPage.xaml: the {control} tile has no named card to draw on.");
            Assert.IsTrue(code.Contains($"Register(NowQuickControl.{control}, {card}", StringComparison.Ordinal),
                $"NowPage.WireControls never registers {control} on {card}: the tile would never be shown.");
        }

        Assert.AreEqual(9, CountOccurrences(code, "Register(NowQuickControl."),
            "NowPage must register exactly the nine catalogued quick controls.");
    }

    [TestMethod]
    public void NowDefaultLayoutDrawsTheTyresCardBetweenOpeningsAndLocation()
    {
        // The list the projection publishes as the snapshot Layout (App.Projection) is
        // VisibleItems, which injects Tyres into its designed slot. A default layout
        // must therefore draw Tyres exactly once, after Openings, before Location.
        var composition = TabComposition.Default;
        var visible = composition.VisibleItems(TabRef.Vehicle);

        Assert.AreEqual(1, visible.Count(item => item == TabItemId.VehicleTyres),
            "The default Now layout must draw the tyres card exactly once.");
        var tyresAt = visible.ToList().IndexOf(TabItemId.VehicleTyres);
        Assert.AreEqual(TabItemId.VehicleOpenings, visible[tyresAt - 1]);
        Assert.AreEqual(TabItemId.VehicleLocation, visible[tyresAt + 1]);
        CollectionAssert.Contains(composition.VisibleCards(TabRef.Vehicle).ToArray(), TabItemId.VehicleTyres);
        // Injection shapes only the drawn list; the stored shipped list stays Tyres-free.
        CollectionAssert.DoesNotContain(composition.Items(TabRef.Vehicle).ToArray(), TabItemId.VehicleTyres);

        // Producer -> page plumbing: Projection feeds VisibleItems as Layout, the page
        // orders mounted cards by that Layout, and the tyres branch builds the card.
        var projection = AppSource("App.Projection.cs");
        StringAssert.Contains(projection, "var nowItems = composition.VisibleItems(TabRef.Vehicle);");
        StringAssert.Contains(projection, "Layout: nowItems,");

        var page = AppSource("Views/NowPage.xaml.cs");
        StringAssert.Contains(page, "foreach (var item in current.Layout");
        StringAssert.Contains(page, "AddTyresCard(panel, tyres, summary)");

        var producer = AppSource("App.Now.cs");
        StringAssert.Contains(producer, "Add(NowCardKind.Tyres,");
        StringAssert.Contains(producer, "tyreData: tyreDetail");
    }

    [TestMethod]
    public void NowOpeningsPartialDataReadsPartialNotAllClosed()
    {
        // The exact detail record AddOpeningsCard consumes: two panels reported closed,
        // one never reported, car locked. Unknown must keep the verdict partial.
        var partial = new NowOpeningsDetail(
            new[]
            {
                new NowOpeningReading("frontLeftDoor", "Front left door", DomainOpeningState.Closed, false),
                new NowOpeningReading("rearLeftDoor", "Rear left door", DomainOpeningState.Closed, false),
                new NowOpeningReading("sunroof", "Sunroof", DomainOpeningState.Unknown, false)
            },
            Locked: true,
            TailgateLocked: null);

        var summary = NowOpeningsPresentation.Summarize(
            partial.Readings.Select(reading => reading.State), partial.Locked);
        Assert.AreEqual(NowOpeningsVerdict.PartiallyReported, summary.Verdict);
        Assert.AreEqual(2, summary.ClosedCount);
        Assert.AreEqual(1, summary.UnknownCount);
        Assert.AreEqual(2, partial.ReportedCount);
        Assert.AreEqual(3, partial.TotalCount);

        // The false-verdict regression claimed "all closed" on partial data. The honest
        // extremes stay available only under their full conditions:
        var allClosedLocked = NowOpeningsPresentation.Summarize(
            new[] { DomainOpeningState.Closed, DomainOpeningState.Closed }, locked: true);
        Assert.AreEqual(NowOpeningsVerdict.AllClosedLocked, allClosedLocked.Verdict);

        var noneReported = NowOpeningsPresentation.Summarize(
            new[] { DomainOpeningState.Unknown, DomainOpeningState.Unknown }, locked: true);
        Assert.AreEqual(NowOpeningsVerdict.NotReported, noneReported.Verdict);

        // The page arm for partial data formats the closed count with the partial key,
        // never the all-closed/all-locked strings.
        var card = Slice(
            AppSource("Views/NowPage.xaml.cs"),
            "private void AddOpeningsCard(StackPanel panel, NowOpeningsDetail detail, bool summary)",
            "private UIElement OpeningsSchematic");
        var partialArm = Between(card, "NowOpeningsVerdict.PartiallyReported", "NowOpeningsVerdict.AllClosedLocked");
        StringAssert.Contains(partialArm, "NowOpeningsPartial");
        StringAssert.Contains(partialArm, "summaryInfo.ClosedCount");
        Assert.IsFalse(partialArm.Contains("NowOpeningsAllClosed", StringComparison.Ordinal));
        Assert.IsFalse(partialArm.Contains("NowOpeningsAllLocked", StringComparison.Ordinal));
        StringAssert.Contains(card, "NowOpeningsAllLocked");

        // The producer must hand every panel (reported or not) to the card, or the
        // unknown count can never reach the verdict.
        var producer = AppSource("App.Now.cs");
        StringAssert.Contains(producer, "var openings = NowTelemetry.Openings.Select(key =>");
        StringAssert.Contains(producer, "openingData: openingsDetail");
    }

    // ------------------------------------------------------------------ Log

    [TestMethod]
    public void LogPeriodAndGroupRadiosBindTypedTagsToCheckedHandlers()
    {
        // The dead-radio regression: radios checked visually but page state never
        // changed because the choice travelled in DataContext, which the Click handler
        // never received. The fix binds the typed enum in Tag and reads it in Checked.
        var xaml = AppSource("Views/LogPage.xaml");
        StringAssert.Contains(xaml, "GroupName=\"LogPeriod\"");
        StringAssert.Contains(xaml, "GroupName=\"LogGroup\"");
        StringAssert.Contains(xaml, "Checked=\"OnPeriodChoiceChecked\"");
        StringAssert.Contains(xaml, "Checked=\"OnGroupChoiceChecked\"");
        Assert.AreEqual(2, CountOccurrences(xaml, "Tag=\"{x:Bind Value, Mode=OneTime}\""),
            "Exactly the period and group radios must carry their typed choice in Tag.");
        Assert.IsTrue(CountOccurrences(xaml, "IsChecked=\"{x:Bind IsSelected, Mode=OneWay}\"") >= 2,
            "The period/group radios must bind IsChecked to the page-owned selection.");

        var navigation = AppSource("Views/LogPage.Navigation.cs");
        StringAssert.Contains(navigation, "{ Tag: HistoryPeriod selected }");
        StringAssert.Contains(navigation, "{ Tag: HistoryGroup selected }");
        StringAssert.Contains(navigation, "SelectPeriod(selected);");
        StringAssert.Contains(navigation, "SelectGroup(selected);");

        // Round-trip: the page writes its selection back into the same models, so a
        // programmatic re-check is a no-op and a user check moves page state exactly once.
        var data = AppSource("Views/LogPage.Data.cs");
        StringAssert.Contains(data, "choice.SetSelected((HistoryPeriod)choice.Value == period);");
        StringAssert.Contains(data, "choice.SetSelected((HistoryGroup)choice.Value == group);");
    }

    [TestMethod]
    public void LogFilterChipRadiosKeepTheirCheckedHandlersWired()
    {
        var xaml = AppSource("Views/LogPage.xaml");
        var interactions = AppSource("Views/LogPage.Interactions.cs");

        foreach (var (handler, filter) in new[]
        {
            ("OnSessionPlaceChipChecked", "placeFilter"),
            ("OnSessionMonthChipChecked", "monthFilter"),
            ("OnSessionTimeChipChecked", "timeFilter"),
            ("OnSessionPeakChipChecked", "peakFilter")
        })
        {
            Assert.IsTrue(xaml.Contains($"Checked=\"{handler}\"", StringComparison.Ordinal),
                $"{handler} is no longer wired in LogPage.xaml: the {filter} chips would be dead.");
            Assert.IsTrue(interactions.Contains($"SelectChip(sender, ref {filter})", StringComparison.Ordinal),
                $"{handler} no longer writes {filter} through SelectChip.");
        }

        StringAssert.Contains(xaml, "Checked=\"OnTripPurposeChecked\"");
        StringAssert.Contains(interactions, "private void OnTripPurposeChecked(object sender, RoutedEventArgs e)");
    }

    [TestMethod]
    public void LogChoiceModelCarriesTheTypedValueTheCheckedHandlersPatternMatch()
    {
        var period = new LogChoice("Month", HistoryPeriod.ThirtyDays);
        var group = new LogChoice("Charging", HistoryGroup.Charging);

        Assert.IsTrue(period.Value is HistoryPeriod.ThirtyDays);
        Assert.IsTrue(group.Value is HistoryGroup.Charging);
        Assert.AreEqual("Month", period.Title);

        // SyncChoices re-checks the current choice on every refresh. SetSelected must
        // always notify IsSelected (even when unchanged) so a radio the reader just
        // checked is put back to the page state the handlers decided.
        var notifications = 0;
        period.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(LogChoice.IsSelected))
            {
                notifications++;
            }
        };

        period.SetSelected(false);
        period.SetSelected(true);
        Assert.AreEqual(2, notifications);
        Assert.IsTrue(period.IsSelected);
    }

    // ------------------------------------------------------------------ Car

    [TestMethod]
    public void CarHeroFiguresOmitUnreportedFiguresInsteadOfUnavailableTiles()
    {
        // The hero regression drew "Unavailable" tiles for figures the car never
        // reported. RebuildSpecFigures must add a figure only behind its own
        // not-reported guard, and must never fabricate an Unavailable tile.
        var figures = Slice(
            AppSource("Views/CarPage.xaml.cs"),
            "private void RebuildSpecFigures()",
            "private static string? NonBlank");

        StringAssert.Contains(figures, "specFigures.Clear();");
        Assert.AreEqual(6, CountOccurrences(figures, "specFigures.Add(new CarSpecFigure("),
            "Registration, battery, power, odometer, exterior and drive are the six hero figures.");
        foreach (var guard in new[]
        {
            "if (registration is not null)",
            "if (battery is not null)",
            "if (power is not null)",
            "if (odometer is not null)",
            "if (exterior is not null)",
            "if (drive is not null)"
        })
        {
            Assert.IsTrue(figures.Contains(guard, StringComparison.Ordinal),
                $"Missing hero-figure guard {guard}: an unreported figure would draw instead of being omitted.");
        }

        Assert.IsFalse(figures.Contains("Unavailable", StringComparison.Ordinal),
            "RebuildSpecFigures fabricated an Unavailable tile again.");
        // The one deliberate non-value: a redacted registration reads Withheld.
        StringAssert.Contains(figures, "\"Withheld\"");

        // With no figures the whole strip collapses rather than drawing empty tiles.
        StringAssert.Contains(AppSource("Views/CarPage.xaml.cs"), "specFigures.Count > 0");
    }

    // ------------------------------------------------------------------ Plan

    [TestMethod]
    public void PlanClimateShowsNothingWhenNobodyReportedATemperature()
    {
        // The fabricated-temp regression dressed the steppers' 21-degree starting
        // point up as a reading. The display rule the card renders through must return
        // null when neither the saved preference nor the car reported a temperature.
        Assert.IsNull(PlanClimateDisplayRules.TemperatureToShow(saved: null, requested: null));
        Assert.AreEqual(21d, PlanClimateDisplayRules.TemperatureToShow(saved: 21d, requested: null));
        Assert.AreEqual(19.5d, PlanClimateDisplayRules.TemperatureToShow(saved: null, requested: 19.5d));
        Assert.AreEqual(22d, PlanClimateDisplayRules.TemperatureToShow(saved: 22d, requested: 19.5d),
            "A saved next-start temperature is the reported choice and wins over the car's last requested value.");

        // Likewise "Climate off" may only be claimed when a reading actually arrived.
        Assert.IsFalse(PlanClimateDisplayRules.StatusReported(new PlanClimateState()));
        Assert.IsTrue(PlanClimateDisplayRules.StatusReported(new PlanClimateState { CabinCelsius = 18d }));
        Assert.IsTrue(PlanClimateDisplayRules.StatusReported(new PlanClimateState { MinutesRemaining = 5 }));
    }

    [TestMethod]
    public void PlanClimateCardRendersTheReportedValueOrDashNotTheStepperDefault()
    {
        var card = Slice(
            AppSource("Views/PlanPage.xaml.cs"),
            "private void RefreshClimateCard()",
            "private void RefreshClimateAvailability()");

        // The figure is written from TemperatureToShow's result (null -> the SetReading
        // dash), never from the stepper target that falls back to 21 degrees.
        var shown = card.IndexOf("var shownTemperature = PlanClimateDisplayRules.TemperatureToShow(",
            StringComparison.Ordinal);
        var reading = card.IndexOf("SetReading(", StringComparison.Ordinal);
        var value = card.IndexOf("ClimateTemperatureValue,", StringComparison.Ordinal);
        var shownArg = card.IndexOf("shownTemperature is { } reportedTemperature", StringComparison.Ordinal);
        Assert.IsTrue(shown >= 0 && reading > shown && value > reading && shownArg > value,
            "ClimateTemperatureValue must render shownTemperature (reported-or-dash), in that order.");
        Assert.IsFalse(card.Contains("SetReading(\n            ClimateTemperatureValue,\n            format.FormatTemperature(Math.Clamp(target,",
                StringComparison.Ordinal),
            "The climate figure rendered the stepper target again.");

        // Producer side: cabin/requested temperatures come straight from telemetry
        // numbers (null when the car did not report them), with no fabricated default.
        var producer = AppSource("App.PlanParity.cs");
        StringAssert.Contains(producer,
            "CabinCelsius: NowTelemetry.Number(reading, \"interiorTemperatureCelsius\"),");
        StringAssert.Contains(producer,
            "RequestedCelsius: NowTelemetry.Number(reading, NowTelemetry.ClimateRequestedTemperature),");
    }

    // ------------------------------------------------------------------ R2-B (agent 59)

    [TestMethod]
    public void HomeChargerCardSuppressesFakeFiguresForTibberLiveOnly()
    {
        // Source-assertion seam (no WinUI host — see class header): the full Plan card
        // must not draw estimated wall power/session energy or an empty Charger state
        // under its label for the Tibber-live-only model, while the Tibber line stays
        // and the Now summary's paired charger state still draws.
        var xaml = AppSource("Views/HomeChargerCard.xaml");
        var code = AppSource("Views/HomeChargerCard.xaml.cs");

        // Figures grid and both charger rules are full-only AND not live-only.
        Assert.AreEqual(4, CountOccurrences(xaml,
            "FullVisible(IsSummary, ViewModel.IsTibberLiveOnly)"),
            "Figures grid, charger label and both charger hairlines must hide for the Tibber-live-only card.");
        // Charger value (drawn in both presentations for a paired charger) and its
        // stack hide only for live-only, so the paired Now summary is unaffected.
        Assert.AreEqual(2, CountOccurrences(xaml, "Not(ViewModel.IsTibberLiveOnly)"),
            "Charger value and stack must hide for the Tibber-live-only card only.");
        // The Tibber live line keeps its own visibility, untouched by the suppression.
        StringAssert.Contains(xaml, "Text=\"{x:Bind ViewModel.TibberLiveText, Mode=OneWay}\"");
        StringAssert.Contains(xaml, "Visible(ViewModel.HasTibberLive)");
        // The helper is the full-card rule plus the live-only exclusion.
        StringAssert.Contains(code, "private Visibility FullVisible(bool summary, bool tibberLiveOnly)");
        StringAssert.Contains(code, "Visible(!summary && !tibberLiveOnly)");
        // Paired summary state still draws: its font-size/value bindings are unchanged
        // in shape (value keyed only on the live-only flag, never on IsSummary).
        StringAssert.Contains(xaml, "FontSize=\"{x:Bind StateFontSize(IsSummary), Mode=OneWay}\"");
    }

    [TestMethod]
    public void PlanAvailabilityBannerNamesAPlacedCard()
    {
        var card = Slice(
            AppSource("Views/PlanPage.xaml.cs"),
            "private void RefreshAvailability()",
            "private static bool IsDrawable(PlacementMode mode)");

        StringAssert.Contains(card, "var mode = chargingPlaced ? ChargingMode : PlannerMode;");
        Assert.IsFalse(card.Contains("!IsDrawable(ChargingMode) ? ChargingMode : PlannerMode",
            StringComparison.Ordinal),
            "An unplaced charging card must not lend its mode to the banner.");
    }

    [TestMethod]
    public void PlanClimatePresetChecksOnlyAReportedTemperature()
    {
        var card = Slice(
            AppSource("Views/PlanPage.xaml.cs"),
            "private void RefreshClimateCard()",
            "private void RefreshClimateAvailability()");

        StringAssert.Contains(card,
            "IsChecked = shownTemperature is { } shown && Math.Abs(shown - preset) < 0.25,");
        Assert.IsFalse(card.Contains("IsChecked = Math.Abs(target - preset) < 0.25,",
            StringComparison.Ordinal),
            "The fabricated 21-degree stepper target pre-checked a preset again.");
    }

    [TestMethod]
    public void PlanWeatherLinesSplitTheConditionBlockWithoutDuplicatingTemperature()
    {
        var placement = new NowPlacementContext(
            new NowVehicleContext(true, VehiclePowertrain.BatteryElectric),
            new NowCardTelemetry());
        var snapshot = new NowVehicleSnapshot(
            placement,
            WeatherTemperatureText: "21°",
            WeatherConditionText: "21°\nClear sky\nCalm",
            WeatherObservedText: "Observed 10:00");

        var weatherLines = typeof(PlanPage).GetMethod(
            "WeatherLines", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.IsNotNull(weatherLines, "PlanPage.WeatherLines must stay a static seam.");
        var lines = (IReadOnlyList<string>)weatherLines!.Invoke(null, new object[] { snapshot })!;

        CollectionAssert.AreEqual(new[] { "21°", "Clear sky", "Calm", "Observed 10:00" }, lines.ToArray());
        Assert.AreEqual(1, lines.Count(line => line == "21°"),
            "The temperature line must appear exactly once, from the condition block.");
    }

    [TestMethod]
    public void PlanLiveBandGatesCarPowerOnFreshnessAndLabelsItsSource()
    {
        // Source-assertion seam for the producer gate (no host instance in this host);
        // the source-word helper below is exercised directly.
        var producer = AppSource("App.PlanParity.cs");
        StringAssert.Contains(producer,
            "VehicleFreshness.IsFresh(chargingReportedAt, false, now)");
        StringAssert.Contains(producer,
            "ReadingTime(carResult.Reading?.Snapshot, NowTelemetry.ChargingReportedAt)");
        StringAssert.Contains(producer,
            "VehicleFreshness.IsFresh(charger.ObservedAt, false, now)");
        Assert.IsFalse(producer.Contains("var charging = readouts.ChargingState.IsActivelyCharging();",
            StringComparison.Ordinal),
            "Car charging state bypassed the freshness gate again.");

        var parity = AppSource("Views/PlanPage.Parity.cs");
        StringAssert.Contains(parity, "LiveBandPowerSource(live)");
        StringAssert.Contains(parity, "Localized(\"PlanLiveBandCarSource\", \"Car\")");
        StringAssert.Contains(parity, "Localized(\"PlanLiveBandWallboxSource\", \"Wallbox\")");

        // Car power is unstamped by the producer; wallbox power carries its report time.
        Assert.AreEqual("Car", PlanPage.LiveBandPowerSource(
            new PlanLiveCharging(PowerKw: 11)));
        Assert.AreEqual("Wallbox", PlanPage.LiveBandPowerSource(
            new PlanLiveCharging(PowerKw: 11, PowerReportedAt: DateTimeOffset.UtcNow)));
    }

    [TestMethod]
    public void PlannerProjectionMapsTheFormattedTomorrowTimeOntoTheCard()
    {
        var projection = AppSource("App.PlannerProjection.cs");
        StringAssert.Contains(projection,
            "figures?.Notice == PlanPlannerNotice.PricesArriveLater");
        StringAssert.Contains(projection,
            "TomorrowPublicationTimeText = tomorrowPublicationTime,");
        var card = AppSource("Views/ChargingPlannerCard.xaml.cs");
        StringAssert.Contains(card,
            "ChargingPlannerViewModel.TomorrowStatusText(ViewModel.TomorrowPublicationTimeText)");
        Assert.IsFalse(card.Contains("arrive after 14:15", StringComparison.Ordinal),
            "The card still hardcodes the publication time.");
    }

    // ------------------------------------------------------------------ helpers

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

    private static string Slice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Start marker not found: {startMarker}");
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"End marker not found after {startMarker}: {endMarker}");
        return source[start..end];
    }

    private static string Between(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Start marker not found: {startMarker}");
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"End marker not found after {startMarker}: {endMarker}");
        return source[start..end];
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

        throw new InvalidOperationException("Repository root not found from the test assembly.");
    }
}
