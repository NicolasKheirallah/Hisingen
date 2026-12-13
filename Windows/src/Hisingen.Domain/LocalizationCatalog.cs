using System.Globalization;

namespace Hisingen.Domain;

/// <summary>One of the 15 source locales and the Windows resource qualifier it ships under.</summary>
public sealed record LocaleInfo(string SourceCode, string WindowsQualifier)
{
    public string BaseLanguage => SourceCode is "zh-Hant" ? "zh" : SourceCode;

    // A fixed separator keeps a domain-formatting result from depending on the host ICU/NLS data.
    public char DecimalSeparator => SourceCode is "en" or "ko" or "zh" or "zh-Hant" ? '.' : ',';

    // The hour cycle implied by the locale when no clock preference has been stored.
    public bool UsesTwelveHourClockByDefault => SourceCode == "en";
}

/// <summary>
/// Deterministic locale resolution, resource-key coverage and placeholder rules for the 15
/// shipped locales. The catalog reads no files and calls no platform API: the app supplies the
/// resource keys it actually loaded, and this class reports what a complete locale must contain.
/// Traditional Chinese is a distinct regional locale; it is not a Simplified alias.
/// </summary>
public static class LocaleCatalog
{
    private static readonly LocaleInfo English = new("en", "en-US");

    /// <summary>
    /// Windows and older tools send Traditional tags that have no shipped .resw folder. The
    /// identity is kept separate so a caller cannot silently render Simplified wording; the
    /// resource loader still decides its own fallback for the qualifier.
    /// </summary>
    private static readonly LocaleInfo TraditionalChinese = new("zh-Hant", "zh-Hant");

    public static readonly IReadOnlyList<LocaleInfo> All =
    [
        new LocaleInfo("da", "da"),
        new LocaleInfo("de", "de"),
        new LocaleInfo("en", "en-US"),
        new LocaleInfo("es", "es"),
        new LocaleInfo("fi", "fi"),
        new LocaleInfo("fr", "fr"),
        new LocaleInfo("it", "it"),
        new LocaleInfo("ko", "ko"),
        new LocaleInfo("nb", "nb"),
        new LocaleInfo("nl", "nl"),
        new LocaleInfo("nn", "nn"),
        new LocaleInfo("pl", "pl"),
        new LocaleInfo("pt", "pt"),
        new LocaleInfo("sv", "sv"),
        new LocaleInfo("zh", "zh-Hans")
    ];

    public static readonly IReadOnlyDictionary<string, LocaleInfo> ByQualifier =
        All.ToDictionary(locale => locale.WindowsQualifier, StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, LocaleInfo> BySourceCode =
        All.ToDictionary(locale => locale.SourceCode, StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlySet<string> ShellKeys = new HashSet<string>(
        [
            "NoVehicleSelected.Text", "OpenMainWindow", "QuitHisingen", "TrayTooltip",
            .. new[]
            {
                TrayTooltipKey.Normal, TrayTooltipKey.Connected, TrayTooltipKey.Climate,
                TrayTooltipKey.Charging, TrayTooltipKey.ChargingComplete,
                TrayTooltipKey.RemoteOperation, TrayTooltipKey.Warning, TrayTooltipKey.Offline
            }
        ],
        StringComparer.Ordinal);

    /// <summary>The All row plus the nine sections the 28 destinations belong to.</summary>
    public static readonly IReadOnlyList<string> SettingsSectionIds =
        ["All", .. SettingsCatalog.All.Select(destination => destination.Section).Distinct(StringComparer.Ordinal)];

    /// <summary>Header tokens in the shipped bar order; the same tokens name tab automation.</summary>
    public static readonly IReadOnlyList<string> TabTokens =
        [.. BuiltInTabs.All.Select(BuiltInTabs.Title)];

    /// <summary>
    /// Shell strings, both Settings and section surfaces, both tab surfaces and the three
    /// accessibility names for each shipped card. Kept here so diagnostics can compare a loaded
    /// resource map with the catalog without reading files in the domain layer.
    /// </summary>
    public static readonly IReadOnlyList<string> RequiredResourceKeys = BuildRequiredKeys();

    public static LocaleInfo Fallback => English;

    /// <summary>
    /// Resolves a Windows qualifier, a source code or a regional tag. A region the app does not
    /// ship falls back to its base language; an unknown language falls back to English.
    /// </summary>
    public static LocaleInfo Resolve(string? requested)
    {
        if (string.IsNullOrWhiteSpace(requested))
        {
            return English;
        }

        var tag = requested.Trim().Replace('_', '-');
        if (ByQualifier.TryGetValue(tag, out var qualified))
        {
            return qualified;
        }

        if (BySourceCode.TryGetValue(tag, out var source))
        {
            return source;
        }

        var segments = tag.Split('-');
        var baseLanguage = segments[0];
        if (baseLanguage.Equals("zh", StringComparison.OrdinalIgnoreCase) && IsTraditionalChinese(segments))
        {
            return TraditionalChinese;
        }

        // The macrolanguage "no" is written by Windows and older tools for Norwegian Bokmål.
        if (baseLanguage.Equals("no", StringComparison.OrdinalIgnoreCase))
        {
            baseLanguage = "nb";
        }

        return BySourceCode.TryGetValue(baseLanguage, out var fallback) ? fallback : English;
    }

    /// <summary>A Chinese tag is Traditional when it names the Hant script, or a Traditional-script region and no Hans script.</summary>
    private static bool IsTraditionalChinese(IReadOnlyList<string> segments)
    {
        if (segments.Any(segment => segment.Equals("Hans", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return segments.Skip(1).Any(segment =>
            segment.Equals("Hant", StringComparison.OrdinalIgnoreCase)
            || segment.Equals("TW", StringComparison.OrdinalIgnoreCase)
            || segment.Equals("HK", StringComparison.OrdinalIgnoreCase)
            || segment.Equals("MO", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Resource names are exact, single-line identifiers; format specifiers belong in values.</summary>
    public static bool IsValidResourceKey(string? key) =>
        !string.IsNullOrWhiteSpace(key)
        && key == key.Trim()
        && !key.Any(character => char.IsWhiteSpace(character) || char.IsControl(character) || character == '%');

    /// <summary>Keys a locale did not provide, in the stable order of the required list.</summary>
    public static IReadOnlyList<string> MissingRequiredKeys(IEnumerable<string> availableKeys)
    {
        ArgumentNullException.ThrowIfNull(availableKeys);

        var available = new HashSet<string>(availableKeys.Where(key => IsValidResourceKey(key)), StringComparer.Ordinal);
        return [.. RequiredResourceKeys.Where(key => !available.Contains(key))];
    }

    public static bool HasAllRequiredKeys(IEnumerable<string> availableKeys) =>
        MissingRequiredKeys(availableKeys).Count == 0;

    /// <summary>
    /// A resource loader that can answer whether an exact key is present. The app adapts its
    /// ResourceLoader to this contract; the domain never loads resources itself.
    /// </summary>
    public interface IResourceKeyLoader
    {
        bool Contains(string key);
    }

    /// <summary>The result of a diagnostic key-coverage pass; it never gates startup.</summary>
    public sealed record ResourceCoverageReport(
        IReadOnlyList<string> CheckedKeys,
        IReadOnlyList<string> MissingKeys)
    {
        public int CheckedCount => CheckedKeys.Count;

        public int MissingCount => MissingKeys.Count;

        public bool IsComplete => MissingKeys.Count == 0;
    }

    /// <summary>
    /// Checks a required-key set against a supplied loader and reports what is absent. Pass a
    /// narrower set to check one surface; malformed names are ignored so a bad key cannot be
    /// mistaken for a missing translation.
    /// </summary>
    public static ResourceCoverageReport CheckResourceCoverage(
        IResourceKeyLoader loader, IEnumerable<string>? requiredKeys = null)
    {
        ArgumentNullException.ThrowIfNull(loader);

        IEnumerable<string> requested = requiredKeys is null
            ? RequiredResourceKeys
            : requiredKeys.Where(IsValidResourceKey);
        var keys = requested.Distinct(StringComparer.Ordinal).ToArray();
        var missing = keys.Where(key => !loader.Contains(key)).ToArray();
        return new ResourceCoverageReport(keys, missing);
    }

    /// <summary>Bridges a lookup delegate to the loader contract for diagnostics and tests.</summary>
    public static ResourceCoverageReport CheckResourceCoverage(
        Func<string, bool> contains, IEnumerable<string>? requiredKeys = null)
    {
        ArgumentNullException.ThrowIfNull(contains);
        return CheckResourceCoverage(new DelegateKeyLoader(contains), requiredKeys);
    }

    private sealed class DelegateKeyLoader : IResourceKeyLoader
    {
        private readonly Func<string, bool> contains;

        public DelegateKeyLoader(Func<string, bool> contains) => this.contains = contains;

        public bool Contains(string key) => contains(key);
    }

    /// <summary>
    /// Normalized placeholder types in appearance order. Positional specifiers are reordered by
    /// their index; a missing index or a mix of positional and sequential specifiers is invalid.
    /// Escaped %% and stray percent signs are not placeholders.
    /// </summary>
    public static IReadOnlyList<char>? Placeholders(string? template)
    {
        if (template is null)
        {
            return null;
        }

        var found = new List<(int Position, char Type)>();
        for (var index = 0; index < template.Length; index++)
        {
            if (template[index] != '%')
            {
                continue;
            }

            if (index + 1 < template.Length && template[index + 1] == '%')
            {
                index++;
                continue;
            }

            var cursor = index + 1;
            var position = 0;
            while (cursor < template.Length && char.IsAsciiDigit(template[cursor]))
            {
                position = position * 10 + (template[cursor] - '0');
                cursor++;
            }

            if (cursor < template.Length && template[cursor] == '$')
            {
                cursor++;
            }
            else
            {
                position = 0;
            }

            if (cursor >= template.Length
                || template[cursor] is not ('d' or '@' or 'f' or 'i' or 'l' or 'x'))
            {
                continue;
            }

            found.Add((position, template[cursor]));
            index = cursor;
        }

        if (found.Any(placeholder => placeholder.Position > 0))
        {
            if (found.Any(placeholder => placeholder.Position == 0))
            {
                return null;
            }

            var ordered = found.OrderBy(placeholder => placeholder.Position).ToArray();
            for (var rank = 0; rank < ordered.Length; rank++)
            {
                if (ordered[rank].Position != rank + 1)
                {
                    return null;
                }
            }

            return ordered.Select(placeholder => placeholder.Type).ToList();
        }

        return found.Select(placeholder => placeholder.Type).ToList();
    }

    public static bool PlaceholdersMatch(string? source, string? translation)
    {
        var expected = Placeholders(source);
        var actual = Placeholders(translation);
        return expected is not null && actual is not null && expected.SequenceEqual(actual);
    }

    /// <summary>Source keys use a count placeholder or an (s) marker for plural surfaces.</summary>
    public static bool IsPluralKey(string? key) =>
        !string.IsNullOrEmpty(key)
        && (key.Contains("(s)", StringComparison.Ordinal) || key.Contains("%d", StringComparison.Ordinal));

    /// <summary>A plural surface must carry at least one integer count and no object placeholders.</summary>
    public static bool HasValidPluralTemplate(string? template)
    {
        if (!IsPluralKey(template))
        {
            return true;
        }

        var placeholders = Placeholders(template);
        return placeholders is { Count: > 0 } && placeholders.All(type => type == 'd');
    }

    private static IReadOnlyList<string> BuildRequiredKeys()
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        keys.UnionWith(ShellKeys);
        foreach (var destination in SettingsCatalog.All)
        {
            keys.Add(LocalizationKeys.SettingLabel(destination.StableId));
            keys.Add(LocalizationKeys.SettingAutomationName(destination.StableId));
        }

        foreach (var section in SettingsSectionIds)
        {
            keys.Add(LocalizationKeys.SectionLabel(section));
            keys.Add(LocalizationKeys.SectionAutomationName(section));
        }

        foreach (var token in TabTokens)
        {
            keys.Add(LocalizationKeys.TabHeader(token));
            keys.Add(LocalizationKeys.TabAutomationName(token));
        }

        foreach (var entry in TabCatalog.Entries)
        {
            var rawId = TabCatalog.Id(entry.Id);
            keys.Add(LocalizationKeys.CardName(rawId));
            keys.Add(LocalizationKeys.CardHighContrast(rawId));
            keys.Add(LocalizationKeys.CardAutomationName(rawId));
        }

        return [.. keys];
    }
}

/// <summary>The naming contract shared by the resw generator and runtime diagnostics.</summary>
public static class LocalizationKeys
{
    public static string SettingLabel(string stableId) => "Settings." + stableId + ".Label";

    public static string SettingAutomationName(string stableId) =>
        "Settings." + stableId + ".AutomationProperties.Name";

    public static string SectionLabel(string section) => "Settings.Section." + section;

    // A dotted child here would make the parent section a resource and a scope at once, which the
    // PRI generator refuses. The generator emits a flat suffix instead.
    public static string SectionAutomationName(string section) =>
        "Settings.Section." + section + "Name";

    public static string TabHeader(string token) => "Tab." + token + ".Header";

    public static string TabAutomationName(string token) =>
        "Tab." + token + ".AutomationProperties.Name";

    public static string CardName(string rawId) => "Card." + rawId + ".AccessibleName";

    public static string CardHighContrast(string rawId) => "Card." + rawId + ".HighContrast";

    public static string CardAutomationName(string rawId) =>
        "Card." + rawId + ".AutomationProperties.Name";
}

public enum TemperatureUnitKind
{
    Celsius,
    Fahrenheit
}

public enum EnergyUnitKind
{
    KilowattHours,
    MegawattHours
}

public enum ClockCycle
{
    TwentyFourHour,
    TwelveHour
}

public static class TemperatureUnitKindExtensions
{
    public static double ToDisplay(this TemperatureUnitKind unit, double celsius) =>
        unit == TemperatureUnitKind.Fahrenheit ? celsius * 9 / 5 + 32 : celsius;

    public static string Suffix(this TemperatureUnitKind unit) =>
        unit == TemperatureUnitKind.Fahrenheit ? "°F" : "°C";
}

public static class EnergyUnitKindExtensions
{
    public static double ToDisplay(this EnergyUnitKind unit, double kwh) =>
        unit == EnergyUnitKind.MegawattHours ? kwh / 1000 : kwh;

    public static string Suffix(this EnergyUnitKind unit) =>
        unit == EnergyUnitKind.MegawattHours ? "MWh" : "kWh";
}

internal static class ClockCycleExtensions
{
    public static string Pattern(this ClockCycle cycle) =>
        cycle == ClockCycle.TwelveHour ? "hh:mm tt" : "HH:mm";
}

/// <summary>
/// Home-zone time rules. Instants are stored in UTC; every wall-clock reading or schedule is
/// taken in the reader's home zone, so a daylight saving change moves the instant, not the clock.
/// A null zone means the machine's zone when the call runs.
/// </summary>
internal static class HomeClock
{
    public static TimeZoneInfo Resolve(TimeZoneInfo? zone) => zone ?? TimeZoneInfo.Local;

    public static DateTimeOffset ToHome(DateTimeOffset instant, TimeZoneInfo? zone) =>
        TimeZoneInfo.ConvertTime(instant, Resolve(zone));

    /// <summary>
    /// The instant at which the home clock reads <paramref name="hour"/>:<paramref name="minute"/>
    /// on <paramref name="date"/>. A time skipped by a spring-forward jump resolves to the first
    /// instant after the jump, and a repeated time resolves to its first occurrence.
    /// </summary>
    public static DateTimeOffset AtWallClock(DateOnly date, int hour, int minute, TimeZoneInfo? zone)
    {
        var home = Resolve(zone);
        var wall = new DateTime(date.Year, date.Month, date.Day, hour, minute, 0, DateTimeKind.Unspecified);
        if (home.IsInvalidTime(wall))
        {
            wall = wall.AddHours(1);
        }

        var offset = home.IsAmbiguousTime(wall)
            ? home.GetAmbiguousTimeOffsets(wall).Max()
            : home.GetUtcOffset(wall);
        return new DateTimeOffset(wall, offset);
    }
}

/// <summary>
/// One policy for every user-facing readout. Numbers use the locale's decimal separator but a
/// fixed rounding rule. Times are shown on the clock of <c>HomeTimeZone</c> (the machine's zone
/// when unset) with an explicit hour cycle. <c>ClockOverride</c> is separate: it says a stored
/// preference exists, rather than letting the machine's region decide which cycle to use.
/// </summary>
public sealed record FormatPolicy(
    LocaleInfo Locale,
    DistanceUnit DistanceUnit = global::Hisingen.Domain.DistanceUnit.Kilometers,
    TemperatureUnitKind TemperatureUnit = TemperatureUnitKind.Celsius,
    EnergyUnitKind EnergyUnit = EnergyUnitKind.KilowattHours,
    string CurrencySymbol = "kr",
    ClockCycle Clock = ClockCycle.TwentyFourHour,
    bool ClockOverride = false,
    TimeZoneInfo? HomeTimeZone = null,
    FuelVolumeUnit FuelVolume = FuelVolumeUnit.Liters,
    FuelEconomyUnit FuelEconomy = FuelEconomyUnit.LitersPer100Km,
    EnergyConsumptionUnit Consumption = EnergyConsumptionUnit.KwhPer100Km,
    PressureUnit Pressure = PressureUnit.Kilopascals)
{
    public ClockCycle EffectiveClock => ClockOverride
        ? Clock
        : Locale.UsesTwelveHourClockByDefault ? ClockCycle.TwelveHour : ClockCycle.TwentyFourHour;

    /// <summary>The zone whose clock <see cref="FormatTime"/> prints.</summary>
    public TimeZoneInfo HomeZone => HomeClock.Resolve(HomeTimeZone);

    public string FormatDistance(double km, int decimals = 1) =>
        $"{Number(DistanceUnit.ConvertedKm(km), decimals)} {DistanceUnit.Suffix()}";

    public string FormatTemperature(double celsius, int decimals = 1) =>
        $"{Number(TemperatureUnit.ToDisplay(celsius), decimals)} {TemperatureUnit.Suffix()}";

    /// <summary>Formats a value already converted into the display temperature scale.</summary>
    public string FormatTemperatureFromDisplay(double value, int decimals = 1) =>
        $"{Number(value, decimals)} {TemperatureUnit.Suffix()}";

    /// <summary>Formats a temperature difference, which has no 32-degree offset.</summary>
    public string FormatTemperatureDelta(double celsiusDelta, int decimals = 0) =>
        $"{Number(
            TemperatureUnit == TemperatureUnitKind.Fahrenheit ? celsiusDelta * 9d / 5d : celsiusDelta,
            decimals)} {TemperatureUnit.Suffix()}";

    /// <summary>Formats a low–high span with one unit, such as <c>5–15 °C</c>.</summary>
    public string FormatTemperatureRange(double lowCelsius, double highCelsius, int decimals = 0) =>
        $"{Number(TemperatureUnit.ToDisplay(lowCelsius), decimals)}–" +
        $"{Number(TemperatureUnit.ToDisplay(highCelsius), decimals)} {TemperatureUnit.Suffix()}";

    /// <summary>The stored kilopascal reading converted into the reader's pressure unit.</summary>
    public string FormatPressure(double kilopascals) =>
        double.IsFinite(kilopascals) && kilopascals >= 0
            ? $"{Number(Pressure.FromKilopascals(kilopascals), Pressure.DisplayDecimals())} {Pressure.Suffix()}"
            : "–";

    public string FormatPressureValue(double kilopascals) =>
        Number(Pressure.FromKilopascals(kilopascals), Pressure.DisplayDecimals());

    /// <summary>Formats a value that is already in the display unit, such as a plotted axis.</summary>
    public string FormatPressureFromDisplay(double value) =>
        $"{Number(value, Pressure.DisplayDecimals())} {Pressure.Suffix()}";

    public string PressureSuffix => Pressure.Suffix();

    /// <summary>Speed converts with the same distance preference as every other length.</summary>
    public string FormatSpeed(double kmh, int decimals = 0)
    {
        if (!double.IsFinite(kmh) || kmh < 0)
        {
            return "–";
        }

        var value = DistanceUnit == DistanceUnit.Miles ? kmh / 1.609344 : kmh;
        return $"{Number(value, decimals)} {(DistanceUnit == DistanceUnit.Miles ? "mph" : "km/h")}";
    }

    public string FormatEnergy(double kwh, int decimals = 1) =>
        $"{Number(EnergyUnit.ToDisplay(kwh), decimals)} {EnergyUnit.Suffix()}";

    public string FormatFuelVolume(double liters) => liters >= 0 && double.IsFinite(liters)
        ? $"{Number(liters / FuelVolume.LitersPerUnit(), 1)} {FuelVolume.Suffix()}" : "–";

    public string FormatFuelPrice(double pricePerLiter) => pricePerLiter > 0 && double.IsFinite(pricePerLiter)
        ? $"{FormatCurrency(pricePerLiter * FuelVolume.LitersPerUnit())}/{FuelVolume.Suffix()}" : "–";

    public string FormatFuelEconomy(double litersPer100Km)
    {
        if (!(litersPer100Km > 0) || !double.IsFinite(litersPer100Km))
        {
            return "–";
        }

        var (value, suffix) = FuelEconomy.Convert(litersPer100Km);
        return $"{Number(value, 1)} {suffix}";
    }

    public string FormatConsumption(double kwhPer100Km) => kwhPer100Km > 0 && double.IsFinite(kwhPer100Km)
        ? FormatConsumptionValue(Consumption.Convert(kwhPer100Km)) : "–";

    public string FormatConsumptionValue(double value) =>
        $"{Number(value, Consumption == EnergyConsumptionUnit.MilesPerKwh ? 2 : 1)} {Consumption.Suffix()}";

    public string FormatCurrency(double amount, int decimals = 2) =>
        $"{Number(amount, decimals)} {(string.IsNullOrWhiteSpace(CurrencySymbol) ? "kr" : CurrencySymbol)}";

    public string FormatTime(DateTimeOffset value) =>
        HomeClock.ToHome(value, HomeZone).ToString(EffectiveClock.Pattern(), CultureInfo.InvariantCulture);

    private string Number(double value, int decimals)
    {
        if (!double.IsFinite(value))
        {
            return "–";
        }

        var places = Math.Clamp(decimals, 0, 6);
        var rounded = Math.Round(value, places, MidpointRounding.AwayFromZero);
        if (rounded == 0)
        {
            rounded = 0; // Discard a negative zero produced by rounding a small negative value.
        }

        var invariant = rounded.ToString(
            "F" + places.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return Locale.DecimalSeparator == '.'
            ? invariant
            : invariant.Replace('.', Locale.DecimalSeparator);
    }
}

/// <summary>The accessibility contract of one shipped card or header.</summary>
public sealed record AccessibilitySpec(
    TabItemId Item,
    BuiltInTab Tab,
    string AutomationId,
    string AccessibleNameKey,
    string HighContrastKey,
    int KeyboardOrder,
    bool ReducedMotion);

/// <summary>
/// Derives one UI Automation identity, name key, high-contrast key and tab-relative keyboard
/// position for each entry the shipped tabs render. Aliases and retired ids have no spec.
/// </summary>
public static class AccessibilityCatalog
{
    private static readonly IReadOnlySet<TabItemId> MotionSensitive = new HashSet<TabItemId>
    {
        TabItemId.VehicleHero, TabItemId.VehicleReceipts, TabItemId.VehicleAttention,
        TabItemId.VehicleExceptions, TabItemId.VehicleCharging, TabItemId.VehicleHomeCharger,
        TabItemId.VehicleReadiness, TabItemId.ControlsBanners, TabItemId.ControlsCharging,
        TabItemId.ControlsChargingPlanner, TabItemId.ControlsClimate, TabItemId.ControlsEngine,
        TabItemId.ControlsOta, TabItemId.ControlsRoutines, TabItemId.InfoSoftware,
        TabItemId.InfoFreshness, TabItemId.HistoryChargingCurve, TabItemId.HistoryWarnings
    };

    private static readonly IReadOnlyDictionary<(BuiltInTab Tab, TabItemId Item), int> KeyboardRanks =
        BuildKeyboardRanks();

    public static readonly IReadOnlyList<AccessibilitySpec> All =
    [
        .. TabCatalog.Entries.Select(entry =>
        {
            var rawId = TabCatalog.Id(entry.Id);
            return new AccessibilitySpec(
                entry.Id,
                entry.SourceTab,
                AutomationId(entry.Id),
                LocalizationKeys.CardName(rawId),
                LocalizationKeys.CardHighContrast(rawId),
                KeyboardOrder(entry.SourceTab, entry.Id),
                MotionSensitive.Contains(entry.Id));
        })
    ];

    public static string AutomationId(TabItemId item) => "Hisingen.Card." + TabCatalog.Id(item);

    public static AccessibilitySpec? For(TabItemId item) =>
        All.FirstOrDefault(spec => spec.Item == TabCatalog.Canonical(item));

    /// <summary>Reports duplicate identities, blank names and invalid keyboard order.</summary>
    public static IReadOnlyList<string> Validate(IEnumerable<AccessibilitySpec> specs)
    {
        ArgumentNullException.ThrowIfNull(specs);

        var issues = new List<string>();
        var ids = new Dictionary<string, TabItemId>(StringComparer.Ordinal);
        var contrastKeys = new Dictionary<string, TabItemId>(StringComparer.Ordinal);
        var orders = new HashSet<(BuiltInTab Tab, int Order)>();
        foreach (var spec in specs)
        {
            if (string.IsNullOrWhiteSpace(spec.AutomationId))
            {
                issues.Add($"{spec.Item}: blank automation id");
            }

            if (string.IsNullOrWhiteSpace(spec.AccessibleNameKey))
            {
                issues.Add($"{spec.Item}: blank accessible name key");
            }

            if (string.IsNullOrWhiteSpace(spec.HighContrastKey))
            {
                issues.Add($"{spec.Item}: blank high contrast key");
            }

            if (spec.KeyboardOrder <= 0)
            {
                issues.Add($"{spec.Item}: keyboard order must be positive");
            }

            if (!ids.TryAdd(spec.AutomationId, spec.Item))
            {
                issues.Add($"{spec.Item}: duplicate automation id {spec.AutomationId}");
            }

            if (!contrastKeys.TryAdd(spec.HighContrastKey, spec.Item))
            {
                issues.Add($"{spec.Item}: duplicate high contrast key {spec.HighContrastKey}");
            }

            if (!orders.Add((spec.Tab, spec.KeyboardOrder)))
            {
                issues.Add($"{spec.Item}: duplicate keyboard order in {spec.Tab}");
            }
        }

        return issues;
    }

    public static bool IsValid(IEnumerable<AccessibilitySpec> specs) => Validate(specs).Count == 0;

    private static int KeyboardOrder(BuiltInTab tab, TabItemId item) =>
        KeyboardRanks.TryGetValue((tab, item), out var order) ? order : int.MaxValue;

    private static IReadOnlyDictionary<(BuiltInTab Tab, TabItemId Item), int> BuildKeyboardRanks()
    {
        var ranks = new Dictionary<(BuiltInTab Tab, TabItemId Item), int>();
        foreach (var tab in BuiltInTabs.All)
        {
            var order = 1;
            foreach (var item in TabCatalog.DefaultItems(tab))
            {
                ranks[(tab, item)] = order++;
            }

            foreach (var entry in TabCatalog.Entries.Where(entry => entry.SourceTab == tab))
            {
                ranks.TryAdd((tab, entry.Id), order++);
            }
        }

        return ranks;
    }
}
