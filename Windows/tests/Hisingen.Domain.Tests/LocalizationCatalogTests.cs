using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Checks locale coverage, resource keys, deterministic formats and accessibility ids.</summary>
[TestClass]
public sealed class LocalizationCatalogTests
{
    private static readonly string[] SourceCodes =
        ["da", "de", "en", "es", "fi", "fr", "it", "ko", "nb", "nl", "nn", "pl", "pt", "sv", "zh"];

    private static readonly string[] Qualifiers =
        ["da", "de", "en-US", "es", "fi", "fr", "it", "ko", "nb", "nl", "nn", "pl", "pt", "sv", "zh-Hans"];

    private static readonly string[] ShellKeys =
        ["NoVehicleSelected.Text", "OpenMainWindow", "QuitHisingen", "TrayTooltip"];

    [TestMethod]
    public void AllLocalesMirrorTheFifteenSourceLocales()
    {
        Assert.AreEqual(15, LocaleCatalog.All.Count);
        CollectionAssert.AreEqual(SourceCodes, LocaleCatalog.All.Select(locale => locale.SourceCode).ToArray());
        CollectionAssert.AreEqual(Qualifiers, LocaleCatalog.All.Select(locale => locale.WindowsQualifier).ToArray());
        CollectionAssert.AreEqual(
            Qualifiers, LocaleCatalog.ByQualifier.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray());
    }

    [TestMethod]
    public void EnglishAndChineseSourceCodesMapToTheirWindowsQualifiers()
    {
        Assert.AreEqual("en-US", LocaleCatalog.Resolve("en").WindowsQualifier);
        Assert.AreEqual("zh-Hans", LocaleCatalog.Resolve("zh").WindowsQualifier);
        Assert.AreEqual("zh-Hans", LocaleCatalog.Resolve("zh-Hans").WindowsQualifier);
        Assert.AreEqual("sv", LocaleCatalog.Resolve("sv").WindowsQualifier);

        Assert.AreEqual('.', LocaleCatalog.Resolve("en-US").DecimalSeparator);
        Assert.AreEqual('.', LocaleCatalog.Resolve("ko").DecimalSeparator);
        Assert.AreEqual('.', LocaleCatalog.Resolve("zh-Hans").DecimalSeparator);
        Assert.AreEqual(',', LocaleCatalog.Resolve("sv").DecimalSeparator);
    }

    [TestMethod]
    public void ResolveFallsBackFromRegionToBaseLanguageThenToEnglish()
    {
        Assert.AreEqual("sv", LocaleCatalog.Resolve("sv-FI").SourceCode);
        Assert.AreEqual("en-US", LocaleCatalog.Resolve("en-GB").WindowsQualifier);
        Assert.AreEqual("zh-Hans", LocaleCatalog.Resolve("zh-CN").WindowsQualifier);
        Assert.AreEqual("zh-Hans", LocaleCatalog.Resolve("zh-Hans").WindowsQualifier);
        Assert.AreEqual("da", LocaleCatalog.Resolve("da_DK").SourceCode);
        Assert.AreEqual("pt", LocaleCatalog.Resolve("PT-br").SourceCode);
        Assert.AreEqual("en-US", LocaleCatalog.Resolve("xx-YY").WindowsQualifier);
        Assert.AreEqual("en-US", LocaleCatalog.Resolve(null).WindowsQualifier);
        Assert.AreEqual("en-US", LocaleCatalog.Resolve("  ").WindowsQualifier);
        Assert.AreEqual("en-US", LocaleCatalog.Fallback.WindowsQualifier);
    }

    [TestMethod]
    public void TraditionalChineseDoesNotCollapseToSimplifiedOrEnglish()
    {
        foreach (var tag in new[] { "zh-Hant", "zh-Hant-TW", "zh-TW", "zh-HK", "zh-MO" })
        {
            var locale = LocaleCatalog.Resolve(tag);
            Assert.AreEqual("zh-Hant", locale.WindowsQualifier, tag);
            Assert.AreEqual("zh", locale.BaseLanguage, tag);
            Assert.AreEqual('.', locale.DecimalSeparator, tag);
            Assert.AreNotEqual(LocaleCatalog.Resolve("zh-Hans").WindowsQualifier, locale.WindowsQualifier, tag);
        }

        Assert.AreEqual("zh-Hans", LocaleCatalog.Resolve("zh-Hant-Hans").WindowsQualifier);
        Assert.IsFalse(LocaleCatalog.ByQualifier.ContainsKey("zh-Hant"));
    }

    [TestMethod]
    public void BareNorwegianTagResolvesToBokmal()
    {
        Assert.AreEqual("nb", LocaleCatalog.Resolve("no").SourceCode);
        Assert.AreEqual("nb", LocaleCatalog.Resolve("NO").SourceCode);
        Assert.AreEqual("nb", LocaleCatalog.Resolve("no-NO").SourceCode);
        Assert.AreEqual("nb", LocaleCatalog.Resolve("no_NO").WindowsQualifier);
        // Nynorsk keeps its own source code instead of being absorbed by the macrolanguage.
        Assert.AreEqual("nn", LocaleCatalog.Resolve("nn").SourceCode);
    }

    [TestMethod]
    public void RequiredKeysCoverShellSettingsTabsSectionsAndEveryShippedCard()
    {
        foreach (var key in ShellKeys)
        {
            Assert.IsTrue(LocaleCatalog.RequiredResourceKeys.Contains(key), key);
        }

        Assert.AreEqual(12 + 29 * 2 + 10 * 2 + 5 * 2 + 72 * 3, LocaleCatalog.RequiredResourceKeys.Count);
        Assert.IsTrue(LocaleCatalog.RequiredResourceKeys.Contains("Settings.account.Label"));
        Assert.IsTrue(LocaleCatalog.RequiredResourceKeys.Contains("Settings.updates.Label"));
        Assert.IsTrue(LocaleCatalog.RequiredResourceKeys.Contains("Settings.tabLayout.AutomationProperties.Name"));
        Assert.IsTrue(LocaleCatalog.RequiredResourceKeys.Contains("Settings.Section.tabsAndCards"));
        Assert.IsTrue(LocaleCatalog.RequiredResourceKeys.Contains("Settings.Section.AllName"));
        Assert.IsTrue(LocaleCatalog.RequiredResourceKeys.Contains("Tab.Now.Header"));
        Assert.IsTrue(LocaleCatalog.RequiredResourceKeys.Contains("Tab.Settings.AutomationProperties.Name"));
        Assert.IsTrue(LocaleCatalog.RequiredResourceKeys.Contains("Card.vehicle-hero.AccessibleName"));
        Assert.IsTrue(LocaleCatalog.RequiredResourceKeys.Contains("Card.vehicle-hero.HighContrast"));
        Assert.IsTrue(LocaleCatalog.RequiredResourceKeys.Contains("Card.vehicle-hero.AutomationProperties.Name"));
        CollectionAssert.AreEqual(
            LocaleCatalog.RequiredResourceKeys.ToArray(),
            LocaleCatalog.RequiredResourceKeys.Distinct(StringComparer.Ordinal).ToArray());
    }

    [TestMethod]
    public void KeyBuildersUseStableIdsAndSurfaceSuffixes()
    {
        Assert.AreEqual("Settings.account.Label", LocalizationKeys.SettingLabel("account"));
        Assert.AreEqual("Settings.account.AutomationProperties.Name", LocalizationKeys.SettingAutomationName("account"));
        Assert.AreEqual("Settings.Section.privacyData", LocalizationKeys.SectionLabel("privacyData"));
        Assert.AreEqual("Settings.Section.privacyDataName", LocalizationKeys.SectionAutomationName("privacyData"));
        Assert.AreEqual("Tab.Now.Header", LocalizationKeys.TabHeader("Now"));
        Assert.AreEqual("Tab.Now.AutomationProperties.Name", LocalizationKeys.TabAutomationName("Now"));
        Assert.AreEqual("Card.vehicle-hero.AccessibleName", LocalizationKeys.CardName("vehicle-hero"));
        Assert.AreEqual("Card.vehicle-hero.HighContrast", LocalizationKeys.CardHighContrast("vehicle-hero"));
        Assert.AreEqual("Card.vehicle-hero.AutomationProperties.Name", LocalizationKeys.CardAutomationName("vehicle-hero"));

        CollectionAssert.AreEqual(
            new[] { "All", "accounts", "appearance", "general", "electricity", "tabsAndCards", "features", "notifications", "privacyData", "updates" },
            LocaleCatalog.SettingsSectionIds.ToArray());
        CollectionAssert.AreEqual(new[] { "Now", "Plan", "Log", "Car", "Settings" }, LocaleCatalog.TabTokens.ToArray());
    }

    [TestMethod]
    public void MissingRequiredKeysReportsOnlyAbsentKeys()
    {
        var shellOnly = LocaleCatalog.MissingRequiredKeys(ShellKeys);
        Assert.AreEqual(LocaleCatalog.RequiredResourceKeys.Count - 4, shellOnly.Count);
        Assert.IsFalse(shellOnly.Contains("TrayTooltip"));
        Assert.IsTrue(shellOnly.Contains("Settings.updates.Label"));
        Assert.IsTrue(shellOnly.Contains("Card.history-trips.AccessibleName"));
        Assert.AreEqual(shellOnly.Count, LocaleCatalog.MissingRequiredKeys(ShellKeys.Concat(["sv"])).Count);
        Assert.AreEqual(0, LocaleCatalog.MissingRequiredKeys(LocaleCatalog.RequiredResourceKeys).Count);
        Assert.IsTrue(LocaleCatalog.HasAllRequiredKeys(LocaleCatalog.RequiredResourceKeys));
    }

    [TestMethod]
    public void CoverageCheckReportsMissingKeysFromASuppliedLoader()
    {
        var loader = new FakeKeyLoader(LocaleCatalog.RequiredResourceKeys.Except(
        [
            "Settings.updates.Label",
            "Tab.Now.AutomationProperties.Name",
            "Card.vehicle-hero.HighContrast"
        ], StringComparer.Ordinal));

        var report = LocaleCatalog.CheckResourceCoverage(loader);
        Assert.AreEqual(LocaleCatalog.RequiredResourceKeys.Count, report.CheckedCount);
        Assert.AreEqual(3, report.MissingCount);
        Assert.IsFalse(report.IsComplete);
        CollectionAssert.AreEqual(
            new[] { "Card.vehicle-hero.HighContrast", "Settings.updates.Label", "Tab.Now.AutomationProperties.Name" },
            report.MissingKeys.ToArray());
    }

    [TestMethod]
    public void CoverageCheckAcceptsANarrowerKeySetAndALookupDelegate()
    {
        var subset = new[] { "TrayTooltip", "Bad%Key", "TrayTooltip", "Settings.account.Label" };
        var report = LocaleCatalog.CheckResourceCoverage(key => key is "TrayTooltip" or "Settings.account.Label", subset);
        Assert.AreEqual(2, report.CheckedCount);
        Assert.AreEqual(0, report.MissingCount);
        Assert.IsTrue(report.IsComplete);

        var empty = LocaleCatalog.CheckResourceCoverage(new FakeKeyLoader([]), subset);
        Assert.AreEqual(2, empty.MissingCount);
        Assert.IsFalse(empty.IsComplete);

        Assert.ThrowsExactly<ArgumentNullException>(() => LocaleCatalog.CheckResourceCoverage((Func<string, bool>)null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => LocaleCatalog.CheckResourceCoverage((LocaleCatalog.IResourceKeyLoader)null!));
    }

    private sealed class FakeKeyLoader(IEnumerable<string> availableKeys) : LocaleCatalog.IResourceKeyLoader
    {
        private readonly HashSet<string> available = new(availableKeys, StringComparer.Ordinal);

        public bool Contains(string key) => available.Contains(key);
    }

    [TestMethod]
    public void ResourceKeyRulesRejectBlankAndMalformedNames()
    {
        foreach (var key in ShellKeys.Concat(LocaleCatalog.RequiredResourceKeys))
        {
            Assert.IsTrue(LocaleCatalog.IsValidResourceKey(key), key);
        }

        foreach (var key in new string?[]
        {
            null, string.Empty, " ", " Settings.account.Label", "Card.vehicle-hero.AccessibleName\n",
            "Bad%Key", "Tabs\r\nCard"
        })
        {
            Assert.IsFalse(LocaleCatalog.IsValidResourceKey(key), key ?? "null");
        }
    }

    [TestMethod]
    public void DistanceFormattingConvertsUnitsAndKeepsLocaleSeparator()
    {
        var metric = new FormatPolicy(LocaleCatalog.Resolve("sv"));
        Assert.AreEqual("100,0 km", metric.FormatDistance(100));
        Assert.AreEqual("12,3 km", metric.FormatDistance(12.25, 1));
        Assert.AreEqual("0,0 km", metric.FormatDistance(-0.01, 1));
        Assert.AreEqual("100 km", metric.FormatDistance(100, 0));

        var imperial = new FormatPolicy(
            LocaleCatalog.Resolve("en-US"), global::Hisingen.Domain.DistanceUnit.Miles);
        Assert.AreEqual("1.0 mi", imperial.FormatDistance(1.609344, 1));
        Assert.AreEqual("12.3 mi", imperial.FormatDistance(19.8, 1));
        Assert.AreEqual("12 mi", imperial.FormatDistance(19.312128, 0));
    }

    [TestMethod]
    public void TemperatureFormattingUsesSourceConversionAtBoundaries()
    {
        Assert.AreEqual("0.0 °C", new FormatPolicy(LocaleCatalog.Resolve("en-US")).FormatTemperature(0));
        Assert.AreEqual("21,5 °C", new FormatPolicy(LocaleCatalog.Resolve("sv")).FormatTemperature(21.5));

        var fahrenheit = new FormatPolicy(
            LocaleCatalog.Resolve("sv"), TemperatureUnit: TemperatureUnitKind.Fahrenheit);
        Assert.AreEqual("32,0 °F", fahrenheit.FormatTemperature(0));
        Assert.AreEqual("-40,0 °F", fahrenheit.FormatTemperature(-40));
        Assert.AreEqual("212.0 °F", new FormatPolicy(
            LocaleCatalog.Resolve("en-US"), TemperatureUnit: TemperatureUnitKind.Fahrenheit)
            .FormatTemperature(100));
    }

    [TestMethod]
    public void EnergyFormattingSwitchesUnitsAtTheThousandKwhBoundary()
    {
        Assert.AreEqual("1.5 kWh", new FormatPolicy(LocaleCatalog.Resolve("en-US")).FormatEnergy(1.5));

        var megawatt = new FormatPolicy(
            LocaleCatalog.Resolve("sv"), EnergyUnit: EnergyUnitKind.MegawattHours);
        Assert.AreEqual("1,0 MWh", megawatt.FormatEnergy(1000));
        Assert.AreEqual("0,5 MWh", megawatt.FormatEnergy(500));
    }

    [TestMethod]
    public void CurrencyFormattingKeepsTheSignAndLocaleSeparator()
    {
        Assert.AreEqual("-12.50 kr", new FormatPolicy(LocaleCatalog.Resolve("en-US")).FormatCurrency(-12.5));
        Assert.AreEqual("-12,50 kr", new FormatPolicy(LocaleCatalog.Resolve("sv")).FormatCurrency(-12.5));
        Assert.AreEqual("12,50 €", new FormatPolicy(
            LocaleCatalog.Resolve("de"), CurrencySymbol: "€").FormatCurrency(12.5));
        Assert.AreEqual("12 kr", new FormatPolicy(LocaleCatalog.Resolve("sv")).FormatCurrency(12.4, 0));
    }

    [TestMethod]
    public void TimeFormattingUsesTheHomeZoneAndASeparateClockOverride()
    {
        var midnight = new DateTimeOffset(2026, 1, 1, 0, 5, 0, TimeSpan.Zero);
        var noon = new DateTimeOffset(2026, 1, 1, 12, 5, 0, TimeSpan.Zero);
        var withOffset = new DateTimeOffset(2026, 1, 1, 2, 5, 0, TimeSpan.FromHours(2));
        var stockholm = GridTariffZones.ZoneFor(GridTariffRegion.Sweden);

        // Stockholm is UTC+1 in January, so 00:05 UTC reads 01:05 on the home clock.
        Assert.AreEqual("01:05", new FormatPolicy(LocaleCatalog.Resolve("sv"), HomeTimeZone: stockholm).FormatTime(midnight));
        Assert.AreEqual("01:05", new FormatPolicy(LocaleCatalog.Resolve("sv"), HomeTimeZone: stockholm).FormatTime(withOffset));
        Assert.AreEqual("12:05 AM", new FormatPolicy(LocaleCatalog.Resolve("en-US"), HomeTimeZone: TimeZoneInfo.Utc).FormatTime(midnight));
        Assert.AreEqual("12:05 PM", new FormatPolicy(LocaleCatalog.Resolve("en-US"), HomeTimeZone: TimeZoneInfo.Utc).FormatTime(noon));

        var twelveHourOverride = new FormatPolicy(
            LocaleCatalog.Resolve("sv"), Clock: ClockCycle.TwelveHour, ClockOverride: true, HomeTimeZone: TimeZoneInfo.Utc);
        Assert.AreEqual("12:05 AM", twelveHourOverride.FormatTime(midnight));

        var twentyFourHourOverride = new FormatPolicy(
            LocaleCatalog.Resolve("en-US"), Clock: ClockCycle.TwentyFourHour, ClockOverride: true, HomeTimeZone: TimeZoneInfo.Utc);
        Assert.AreEqual("00:05", twentyFourHourOverride.FormatTime(midnight));

        Assert.AreEqual(ClockCycle.TwentyFourHour, new FormatPolicy(LocaleCatalog.Resolve("sv")).EffectiveClock);
        Assert.AreEqual(ClockCycle.TwelveHour, new FormatPolicy(LocaleCatalog.Resolve("en-US")).EffectiveClock);
        Assert.AreEqual(ClockCycle.TwelveHour, twelveHourOverride.EffectiveClock);
    }

    [TestMethod]
    public void PlaceholderOrderNormalizesPositionalSpecifiers()
    {
        CollectionAssert.AreEqual(new[] { 'd' }, LocaleCatalog.Placeholders("%d sessions")!.ToArray());
        CollectionAssert.AreEqual(
            new[] { 'd', 'd' }, LocaleCatalog.Placeholders("%1$d of %2$d windows open")!.ToArray());
        CollectionAssert.AreEqual(new[] { 'd', 'd' }, LocaleCatalog.Placeholders("%2$d then %1$d")!.ToArray());
        CollectionAssert.AreEqual(new[] { '@', 'd' }, LocaleCatalog.Placeholders("%@ range: %d%%")!.ToArray());
        Assert.AreEqual(0, LocaleCatalog.Placeholders("50%% off")!.Count);
        Assert.AreEqual(0, LocaleCatalog.Placeholders("Open main window")!.Count);
        Assert.IsNull(LocaleCatalog.Placeholders("%2$d only"));
        Assert.IsNull(LocaleCatalog.Placeholders("%2$d then %d"));
        Assert.IsNull(LocaleCatalog.Placeholders(null));
    }

    [TestMethod]
    public void PlaceholderMismatchAndInvalidTemplatesAreDetected()
    {
        Assert.IsTrue(LocaleCatalog.PlaceholdersMatch("%1$d of %2$d windows open", "%1$d / %2$d 창"));
        Assert.IsTrue(LocaleCatalog.PlaceholdersMatch("%d tyre(s) need attention", "%d개 타이어 확인 필요"));
        Assert.IsTrue(LocaleCatalog.PlaceholdersMatch("%@, %@", "%@, %@"));
        Assert.IsTrue(LocaleCatalog.PlaceholdersMatch("50%% off", "50%% rabatt"));
        Assert.IsFalse(LocaleCatalog.PlaceholdersMatch("%d sessions", "%@ sessions"));
        Assert.IsFalse(LocaleCatalog.PlaceholdersMatch("%@, %@", "%@, %d"));
        Assert.IsFalse(LocaleCatalog.PlaceholdersMatch("%d sessions", "sessions"));
        Assert.IsFalse(LocaleCatalog.PlaceholdersMatch("%2$d only", "%2$d only"));
        Assert.IsFalse(LocaleCatalog.PlaceholdersMatch(null, "Open main window"));
    }

    [TestMethod]
    public void PluralKeysRequireAnIntegerCountPlaceholder()
    {
        Assert.IsTrue(LocaleCatalog.IsPluralKey("%d tyre(s) need attention"));
        Assert.IsTrue(LocaleCatalog.IsPluralKey("%d sessions"));
        Assert.IsFalse(LocaleCatalog.IsPluralKey("Open main window"));

        Assert.IsTrue(LocaleCatalog.HasValidPluralTemplate("%d tyre(s) need attention"));
        Assert.IsTrue(LocaleCatalog.HasValidPluralTemplate("%1$d of %2$d windows open"));
        Assert.IsTrue(LocaleCatalog.HasValidPluralTemplate("Quit Hisingen"));
        Assert.IsFalse(LocaleCatalog.HasValidPluralTemplate("%@ tyre(s) need attention"));
        Assert.IsFalse(LocaleCatalog.HasValidPluralTemplate("tyre(s) need attention"));
        Assert.IsFalse(LocaleCatalog.HasValidPluralTemplate("%d sessions, %@ vehicle"));
    }

    [TestMethod]
    public void AccessibilityCatalogCoversEveryShippedCardAndHeader()
    {
        Assert.AreEqual(TabCatalog.Entries.Count, AccessibilityCatalog.All.Count);
        CollectionAssert.AreEqual(
            TabCatalog.Entries.Select(entry => entry.Id).ToArray(),
            AccessibilityCatalog.All.Select(spec => spec.Item).ToArray());

        Assert.AreEqual(TabCatalog.Entries.Count(entry => entry.IsCard),
            AccessibilityCatalog.All.Count(spec => TabCatalog.IsCard(spec.Item)));
        Assert.AreEqual(TabCatalog.Entries.Count(entry => entry.Kind == TabItemKind.Header),
            AccessibilityCatalog.All.Count(spec => TabCatalog.IsHeader(spec.Item)));

        foreach (var card in TabCatalog.Cards)
        {
            var spec = AccessibilityCatalog.For(card);
            Assert.IsNotNull(spec, TabCatalog.Id(card));
            Assert.AreEqual(AccessibilityCatalog.AutomationId(card), spec!.AutomationId);
            Assert.IsTrue(LocaleCatalog.IsValidResourceKey(spec.AccessibleNameKey));
        }

        Assert.IsNull(AccessibilityCatalog.For(TabItemId.VehicleMore));
        Assert.AreEqual(
            AccessibilityCatalog.For(TabItemId.ControlsChargingPlanner),
            AccessibilityCatalog.For(TabItemId.VehicleChargingPlanner));
    }

    [TestMethod]
    public void ShippedSpecsHaveUniqueIdsKeysAndNonblankNames()
    {
        Assert.AreEqual(0, AccessibilityCatalog.Validate(AccessibilityCatalog.All).Count);
        Assert.IsTrue(AccessibilityCatalog.IsValid(AccessibilityCatalog.All));
        Assert.AreEqual(72, AccessibilityCatalog.All.Select(spec => spec.AutomationId)
            .Distinct(StringComparer.Ordinal).Count());
        Assert.AreEqual(72, AccessibilityCatalog.All.Select(spec => spec.AccessibleNameKey)
            .Distinct(StringComparer.Ordinal).Count());
        Assert.AreEqual(72, AccessibilityCatalog.All.Select(spec => spec.HighContrastKey)
            .Distinct(StringComparer.Ordinal).Count());
        Assert.IsTrue(AccessibilityCatalog.All.All(spec => spec.KeyboardOrder > 0));
        Assert.IsTrue(AccessibilityCatalog.All.All(spec =>
            spec.HighContrastKey.EndsWith(".HighContrast", StringComparison.Ordinal)));

        Assert.IsTrue(AccessibilityCatalog.For(TabItemId.VehicleHero)!.ReducedMotion);
        Assert.IsFalse(AccessibilityCatalog.For(TabItemId.HistoryDistance)!.ReducedMotion);
    }

    [TestMethod]
    public void KeyboardOrderFollowsTheShippedLayoutOfEachTab()
    {
        foreach (var tab in BuiltInTabs.All)
        {
            var specs = AccessibilityCatalog.All.Where(spec => spec.Tab == tab).ToArray();
            // A card owned by another tab can sit in this tab's shipped layout, and an inline
            // card can have a spec without being shipped there. Compare only the cards this
            // tab owns, and put the remaining specs after them in keyboard order.
            var shipped = TabCatalog.DefaultItems(tab)
                .Where(item => specs.Any(spec => spec.Item == item))
                .ToArray();
            var extra = specs.Where(spec => !shipped.Contains(spec.Item))
                .OrderBy(spec => spec.KeyboardOrder).Select(spec => spec.Item).ToArray();
            var expected = shipped.Concat(extra).ToArray();
            var actual = specs.OrderBy(spec => spec.KeyboardOrder).Select(spec => spec.Item).ToArray();
            CollectionAssert.AreEqual(expected, actual, BuiltInTabs.Id(tab));
        }
    }

    [TestMethod]
    public void AccessibilityValidationDetectsDuplicateIdsBlankNamesAndContrastCollisions()
    {
        var good = AccessibilityCatalog.For(TabItemId.VehicleHero)!;
        var duplicateId = good with { Item = TabItemId.HistoryOverview, KeyboardOrder = 500 };
        var duplicateContrast = good with
        {
            Item = TabItemId.InfoOverview,
            AutomationId = "Hisingen.Card.other",
            HighContrastKey = good.HighContrastKey,
            KeyboardOrder = 501
        };
        var blankName = good with
        {
            Item = TabItemId.VehicleTyres,
            AutomationId = "Hisingen.Card.blank",
            AccessibleNameKey = "  ",
            HighContrastKey = "Card.blank.HighContrast",
            KeyboardOrder = 502
        };

        var issues = AccessibilityCatalog.Validate([good, duplicateId, duplicateContrast, blankName]);
        Assert.IsTrue(issues.Any(issue => issue.Contains("duplicate automation id", StringComparison.Ordinal)));
        Assert.IsTrue(issues.Any(issue => issue.Contains("duplicate high contrast key", StringComparison.Ordinal)));
        Assert.IsTrue(issues.Any(issue => issue.Contains("blank accessible name key", StringComparison.Ordinal)));
        Assert.IsFalse(AccessibilityCatalog.IsValid([good, duplicateId, duplicateContrast, blankName]));
    }
}
