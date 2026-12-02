namespace Hisingen.Domain;

/// <summary>What a grid company charges on top of the electricity price. Mirrors the macOS
/// GridTariff.Kind so a stored tariff keeps its meaning across the two ports.</summary>
public enum GridTariffKind
{
    None = 0,
    Flat = 1,
    VattenfallSingle = 2,
    VattenfallTime = 3,
    ElviaNorway = 4,
    Custom = 5
}

/// <summary>The market whose calendar, currency and grid operator apply to a tariff.</summary>
public enum GridTariffRegion
{
    Sweden = 0,
    Norway = 1,
    Denmark = 2,
    Germany = 3,
    Netherlands = 4
}

/// <summary>
/// The reader's resolved home clock, shared by App-owned production callers and the persistence
/// scheduling/notification contracts. It is explicit rather than inferred from a provider's
/// electricity-market time zone.
/// </summary>
public sealed record ResolvedHomeTimeZone
{
    public ResolvedHomeTimeZone(TimeZoneInfo zone)
    {
        Zone = zone ?? throw new ArgumentNullException(nameof(zone));
    }

    public TimeZoneInfo Zone { get; }

    public static ResolvedHomeTimeZone Local => new(TimeZoneInfo.Local);

    public static ResolvedHomeTimeZone From(TimeZoneInfo? zone) =>
        zone is null ? Local : new ResolvedHomeTimeZone(zone);

    public static ResolvedHomeTimeZone FromId(string? timeZoneIdentifier)
    {
        if (string.IsNullOrWhiteSpace(timeZoneIdentifier))
        {
            return Local;
        }

        return GridTariffZones.TryZoneFor(timeZoneIdentifier, out var zone)
            ? new ResolvedHomeTimeZone(zone)
            : throw new TimeZoneNotFoundException(
                $"The home time zone '{timeZoneIdentifier}' is not available on this platform.");
    }
}

/// <summary>Region metadata that used to live in GridTariffRegion.swift. Only Sweden and Norway
/// carry published fees in this build; every other market still offers a flat/custom tariff.</summary>
public static class GridTariffRegions
{
    public static string TimeZoneId(this GridTariffRegion region) => region switch
    {
        GridTariffRegion.Sweden => "Europe/Stockholm",
        GridTariffRegion.Norway => "Europe/Oslo",
        GridTariffRegion.Denmark => "Europe/Copenhagen",
        GridTariffRegion.Germany => "Europe/Berlin",
        GridTariffRegion.Netherlands => "Europe/Amsterdam",
        _ => "UTC"
    };

    /// <summary>The hundredth of a currency unit the rate is printed in on the invoice.</summary>
    public static string FeeUnitWord(this GridTariffRegion region) => region switch
    {
        GridTariffRegion.Germany or GridTariffRegion.Netherlands => "ct",
        GridTariffRegion.Denmark => "øre",
        GridTariffRegion.Norway => "øre",
        _ => "öre"
    };

    public static string CurrencySymbol(this GridTariffRegion region) =>
        region is GridTariffRegion.Germany or GridTariffRegion.Netherlands ? "€" : "kr";

    public static bool HasPublishedRates(this GridTariffRegion region) => region == GridTariffRegion.Sweden;

    /// <summary>The market named by a home's time-zone identifier, when this build knows it.</summary>
    public static GridTariffRegion? Matching(string? timeZoneIdentifier)
    {
        if (string.IsNullOrWhiteSpace(timeZoneIdentifier))
        {
            return null;
        }

        foreach (GridTariffRegion region in Enum.GetValues<GridTariffRegion>())
        {
            if (string.Equals(region.TimeZoneId(), timeZoneIdentifier, StringComparison.OrdinalIgnoreCase))
            {
                return region;
            }
        }

        return null;
    }
}

/// <summary>One resolved absolute hour, including the clock the grid company reads it against.
/// A repeated autumn hour resolves to its first occurrence; a skipped spring hour is moved to
/// the first real hour after the gap, the same rule the planner uses for fixed series.</summary>
public readonly record struct ResolvedGridHour(
    DateTimeOffset Start,
    DateTimeOffset End,
    int Hour,
    TimeSpan Offset,
    bool IsAmbiguous);

/// <summary>
/// Time helpers shared by the tariff and by providers reading local timestamps. These are the
/// same rules as the private Stockholm helpers in <see cref="ChargingPlannerSupport"/>, kept here
/// as pure domain functions so an adapter can resolve a zone without reaching for the platform.
/// </summary>
public static class GridTariffZones
{
    private static readonly IReadOnlyDictionary<string, string[]> WindowsIds =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Europe/Stockholm"] = ["Europe/Stockholm", "W. Europe Standard Time"],
            ["Europe/Oslo"] = ["Europe/Oslo", "W. Europe Standard Time"],
            ["Europe/Copenhagen"] = ["Europe/Copenhagen", "Romance Standard Time"],
            ["Europe/Berlin"] = ["Europe/Berlin", "W. Europe Standard Time"],
            ["Europe/Amsterdam"] = ["Europe/Amsterdam", "W. Europe Standard Time"]
        };

    /// <summary>The grid market's zone. Europe/Stockholm is also found under its Windows name.</summary>
    public static TimeZoneInfo ZoneFor(GridTariffRegion region) => ZoneFor(region.TimeZoneId());

    public static TimeZoneInfo ZoneFor(string? timeZoneIdentifier)
    {
        if (TryZoneFor(timeZoneIdentifier, out var zone))
        {
            return zone;
        }

        return TryZoneFor(GridTariffRegion.Sweden.TimeZoneId(), out var fallback)
            ? fallback
            : TimeZoneInfo.Utc;
    }

    public static bool TryZoneFor(string? timeZoneIdentifier, out TimeZoneInfo zone)
    {
        var candidates = string.IsNullOrWhiteSpace(timeZoneIdentifier)
            ? []
            : WindowsIds.TryGetValue(timeZoneIdentifier.Trim(), out var aliases)
                ? aliases.Prepend(timeZoneIdentifier.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : [timeZoneIdentifier.Trim()];
        foreach (var id in candidates)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            try
            {
                zone = TimeZoneInfo.FindSystemTimeZoneById(id);
                return true;
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        zone = TimeZoneInfo.Utc;
        return false;
    }

    /// <summary>A Tibber price area (<c>SE3</c>) read as the planner's existing zone type.</summary>
    public static PlannerZone? PriceZoneFor(string? priceAreaCode)
    {
        if (string.IsNullOrWhiteSpace(priceAreaCode))
        {
            return null;
        }

        return priceAreaCode.Trim().ToUpperInvariant() switch
        {
            "SE1" => PlannerZone.Se1,
            "SE2" => PlannerZone.Se2,
            "SE3" => PlannerZone.Se3,
            "SE4" => PlannerZone.Se4,
            _ => null
        };
    }

    /// <summary>The latitude suggestion stays the planner's, so settings and adapter agree.</summary>
    public static PlannerZone SuggestedPriceZone(double latitude) =>
        ChargingPlannerSupport.SuggestedZone(latitude);

    /// <summary>The absolute hour containing an instant. The instant's own offset decides which
    /// side of a repeated local hour it belongs to, so no hour is counted twice or skipped.</summary>
    public static ResolvedGridHour ResolveHour(DateTimeOffset instant, TimeZoneInfo? zone = null)
    {
        var timeZone = zone ?? ZoneFor(GridTariffRegion.Sweden);
        var local = TimeZoneInfo.ConvertTime(instant, timeZone);
        var hour = new DateTime(local.Year, local.Month, local.Day, local.Hour, 0, 0, DateTimeKind.Unspecified);
        var start = new DateTimeOffset(hour, local.Offset);
        return new ResolvedGridHour(start, start.AddHours(1), hour.Hour, local.Offset,
            timeZone.IsAmbiguousTime(hour));
    }

    /// <summary>Resolves a wall-clock hour label with no offset, as Perific and Home Assistant
    /// publish them. An ambiguous label takes its first occurrence; a missing one moves forward.</summary>
    public static ResolvedGridHour ResolveHour(DateTime wallClockHour, TimeZoneInfo? zone = null)
    {
        var timeZone = zone ?? ZoneFor(GridTariffRegion.Sweden);
        var hour = new DateTime(wallClockHour.Year, wallClockHour.Month, wallClockHour.Day,
            wallClockHour.Hour, 0, 0, DateTimeKind.Unspecified);
        var ambiguous = timeZone.IsAmbiguousTime(hour);
        var start = ResolveWallTime(hour, timeZone);
        var local = TimeZoneInfo.ConvertTime(start, timeZone);
        return new ResolvedGridHour(start, start.AddHours(1), local.Hour, local.Offset, ambiguous);
    }

    /// <summary>
    /// Resolves a provider's wall-clock label without inventing an offset. A skipped spring label
    /// moves to the first valid minute after the gap; a repeated autumn label uses the first
    /// occurrence, matching the tariff's existing convention.
    /// </summary>
    public static DateTimeOffset ResolveWallTime(DateTime wallClock, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var wall = DateTime.SpecifyKind(wallClock, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(wall))
        {
            wall = wall.AddMinutes(1);
        }

        var offset = zone.IsAmbiguousTime(wall)
            ? zone.GetAmbiguousTimeOffsets(wall).Max()
            : zone.GetUtcOffset(wall);
        return new DateTimeOffset(wall, offset);
    }
}

/// <summary>
/// A grid fee. Rates are hundredths of the market's currency per kWh as printed on the invoice,
/// VAT included; the fixed yearly fee is display only and never enters a per-kWh figure. The
/// window is read in the market's own zone, so a travelling reader still gets the operator's clock.
/// </summary>
public sealed record GridTariff
{
    public const int VattenfallPriceYear = 2026;
    public const int ElviaPriceYear = 2026;

    private static readonly HashSet<int> WinterMonthsSet = [1, 2, 3, 11, 12];
    private static readonly HashSet<int> AllMonthsSet = Enumerable.Range(1, 12).ToHashSet();

    private static readonly Dictionary<int, double> VattenfallFixedFee2026 = new()
    {
        [16] = 5_775,
        [20] = 8_085,
        [25] = 10_125,
        [35] = 13_890,
        [50] = 19_945,
        [63] = 26_875
    };

    public GridTariffRegion Region { get; init; } = GridTariffRegion.Sweden;
    public GridTariffKind Kind { get; init; }
    public double PeakOrePerKwh { get; init; }
    public double OffPeakOrePerKwh { get; init; }
    public IReadOnlySet<int> PeakMonths { get; init; } = new HashSet<int>();
    public int PeakStartHour { get; init; } = 6;
    public int PeakEndHour { get; init; } = 22;
    public bool PeakWeekdaysOnly { get; init; } = true;
    public int? FuseAmps { get; init; }
    public double? FixedKrPerYear { get; init; }
    public int? PriceYear { get; init; }

    /// <summary>Swedish VAT on electricity, applied to the whole retail price. Grid rates are
    /// already VAT-inclusive, so this belongs to spot/markup pricing, not to a second fee.</summary>
    public const double VatMultiplier = 1.25;

    public static IReadOnlySet<int> WinterMonths => new HashSet<int>(WinterMonthsSet);
    public static IReadOnlySet<int> AllMonths => new HashSet<int>(AllMonthsSet);
    public static IReadOnlyList<int> VattenfallFuseSizes => VattenfallFixedFee2026.Keys.OrderBy(size => size).ToArray();

    public static GridTariff None => new()
    {
        Kind = GridTariffKind.None,
        PeakMonths = new HashSet<int>()
    };

    /// <summary>A flat rate. A non-positive or non-finite rate is no tariff, not a negative fee.</summary>
    public static GridTariff Flat(double orePerKwh)
    {
        var rate = double.IsFinite(orePerKwh) ? Math.Max(0, orePerKwh) : 0;
        return new GridTariff
        {
            Kind = rate > 0 ? GridTariffKind.Flat : GridTariffKind.None,
            PeakOrePerKwh = rate,
            OffPeakOrePerKwh = rate,
            PeakMonths = new HashSet<int>()
        };
    }

    /// <summary>Vattenfall Eldistribution's 2026 private tariffs: E4 single and T4 time.</summary>
    public static GridTariff Vattenfall(GridTariffKind kind, int fuseAmps = 25)
    {
        var fixedFee = VattenfallFixedFee2026.GetValueOrDefault(fuseAmps, VattenfallFixedFee2026[25]);
        if (kind == GridTariffKind.VattenfallTime)
        {
            return new GridTariff
            {
                Region = GridTariffRegion.Sweden,
                Kind = GridTariffKind.VattenfallTime,
                PeakOrePerKwh = 76.5,
                OffPeakOrePerKwh = 30.5,
                PeakMonths = WinterMonths,
                PeakStartHour = 6,
                PeakEndHour = 22,
                PeakWeekdaysOnly = true,
                FuseAmps = fuseAmps,
                FixedKrPerYear = fixedFee,
                PriceYear = VattenfallPriceYear
            };
        }

        return new GridTariff
        {
            Region = GridTariffRegion.Sweden,
            Kind = GridTariffKind.VattenfallSingle,
            PeakOrePerKwh = 44.5,
            OffPeakOrePerKwh = 44.5,
            PeakMonths = new HashSet<int>(),
            PeakStartHour = 6,
            PeakEndHour = 22,
            PeakWeekdaysOnly = true,
            FuseAmps = fuseAmps,
            FixedKrPerYear = fixedFee,
            PriceYear = VattenfallPriceYear
        };
    }

    /// <summary>Elvia's Norwegian day/night rate. The day rate runs all year: an empty month list
    /// would leave the night rate on at noon, so the preset lists every month.</summary>
    public static GridTariff Elvia() => new()
    {
        Region = GridTariffRegion.Norway,
        Kind = GridTariffKind.ElviaNorway,
        PeakOrePerKwh = 46.40,
        OffPeakOrePerKwh = 31.40,
        PeakMonths = AllMonths,
        PeakStartHour = 6,
        PeakEndHour = 22,
        PeakWeekdaysOnly = true,
        PriceYear = ElviaPriceYear
    };

    public bool IsPreset => Kind switch
    {
        GridTariffKind.VattenfallSingle or GridTariffKind.VattenfallTime => Region == GridTariffRegion.Sweden,
        GridTariffKind.ElviaNorway => Region == GridTariffRegion.Norway,
        _ => false
    };

    public string? PresetOperatorName => IsPreset switch
    {
        true when Kind is GridTariffKind.VattenfallSingle or GridTariffKind.VattenfallTime =>
            "Vattenfall Eldistribution AB",
        true when Kind == GridTariffKind.ElviaNorway => "Elvia AS",
        _ => null
    };

    public bool HasFee => PeakOrePerKwh > 0 || OffPeakOrePerKwh > 0;

    /// <summary>A window with no months, no hours or the same rate in both is flat whatever it is called.</summary>
    public bool IsTimeVarying => PeakOrePerKwh != OffPeakOrePerKwh
        && PeakMonths.Count > 0 && PeakStartHour < PeakEndHour;

    public string Currency => Region.CurrencySymbol();
    public string FeeUnit => Region.FeeUnitWord();
    public TimeZoneInfo Zone => GridTariffZones.ZoneFor(Region);

    /// <summary>A preset in a market without its published rates becomes the reader's own figures.</summary>
    public GridTariff NormalizedForMarket
    {
        get
        {
            if (IsPreset || Kind is not (GridTariffKind.VattenfallSingle or GridTariffKind.VattenfallTime
                or GridTariffKind.ElviaNorway))
            {
                return this;
            }

            return this with
            {
                Kind = GridTariffKind.Custom,
                PriceYear = null,
                PeakOrePerKwh = 0,
                OffPeakOrePerKwh = 0,
                FixedKrPerYear = null
            };
        }
    }

    /// <summary>A missing grid company is not evidence of a mismatch.</summary>
    public bool BelongsToGridCompany(string? company)
    {
        var name = PresetOperatorName;
        if (name is null || string.IsNullOrWhiteSpace(company))
        {
            return true;
        }

        var brand = name.Split(' ', 2)[0];
        return company!.Contains(brand, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Keeps the window and weekday rule, clears rates written in another market's money.</summary>
    public GridTariff MovedTo(GridTariffRegion target)
    {
        if (target == Region)
        {
            return this;
        }

        var moved = this with
        {
            Region = target,
            PeakOrePerKwh = 0,
            OffPeakOrePerKwh = 0,
            FixedKrPerYear = null
        };
        if (Kind is GridTariffKind.VattenfallSingle or GridTariffKind.VattenfallTime)
        {
            moved = moved with { Kind = GridTariffKind.Custom, PriceYear = null };
        }

        return moved;
    }

    public bool IsPeakAt(DateTimeOffset at)
    {
        if (!IsTimeVarying)
        {
            return false;
        }

        var local = TimeZoneInfo.ConvertTime(at, Zone);
        if (!PeakMonths.Contains(local.Month) || local.Hour < PeakStartHour || local.Hour >= PeakEndHour)
        {
            return false;
        }

        if (!PeakWeekdaysOnly)
        {
            return true;
        }

        // Swift's Calendar weekday runs Sunday = 1 ... Saturday = 7; .NET runs Sunday = 0.
        var isoWeekday = (int)local.DayOfWeek;
        if (isoWeekday is < 1 or > 5)
        {
            return false;
        }

        return Region != GridTariffRegion.Sweden
            || !SwedishHolidays.IsNamedHoliday(local.Year, local.Month, local.Day);
    }

    public double FeePerKwhAt(DateTimeOffset at) =>
        (IsPeakAt(at) ? PeakOrePerKwh : OffPeakOrePerKwh) / 100;

    /// <summary>Market currency per kWh averaged over [from, to), split at each whole hour because
    /// the window's edges are whole hours. An instant takes the fee at that instant.</summary>
    public double AverageFeePerKwh(DateTimeOffset from, DateTimeOffset to)
    {
        if (!IsTimeVarying)
        {
            return OffPeakOrePerKwh / 100;
        }

        if (to <= from)
        {
            return FeePerKwhAt(from);
        }

        var timeZone = Zone;
        double weighted = 0;
        var cursor = from;
        while (cursor < to)
        {
            var hourEnd = GridTariffZones.ResolveHour(cursor, timeZone).End;
            var floor = cursor.AddSeconds(1);
            var segmentEnd = hourEnd > floor ? hourEnd : floor;
            if (segmentEnd > to)
            {
                segmentEnd = to;
            }

            weighted += (segmentEnd - cursor).TotalSeconds * FeePerKwhAt(cursor);
            cursor = segmentEnd;
        }

        return weighted / (to - from).TotalSeconds;
    }

    /// <summary>The next instant the rate changes within two weeks, or null when it does not.</summary>
    public DateTimeOffset? NextChangeAfter(DateTimeOffset at)
    {
        if (!IsTimeVarying)
        {
            return null;
        }

        var timeZone = Zone;
        var current = IsPeakAt(at);
        var cursor = GridTariffZones.ResolveHour(at, timeZone).End;
        var limit = at.AddDays(14);
        while (cursor < limit)
        {
            if (IsPeakAt(cursor) != current)
            {
                return cursor;
            }

            cursor = GridTariffZones.ResolveHour(cursor, timeZone).End;
        }

        return null;
    }

    public bool IsStaleAt(DateTimeOffset at) =>
        PriceYear is { } year && TimeZoneInfo.ConvertTime(at, Zone).Year > year;

    /// <summary>kWh-weighted transfer fee over metered hours. Hours without a reading contribute
    /// nothing rather than being filled with an estimate.</summary>
    public static double WeightedCost(
        IEnumerable<(DateTimeOffset Start, DateTimeOffset End, double Kwh)> hours, GridTariff tariff)
    {
        ArgumentNullException.ThrowIfNull(hours);
        ArgumentNullException.ThrowIfNull(tariff);
        var total = 0.0;
        foreach (var (start, end, kwh) in hours)
        {
            if (double.IsFinite(kwh) && kwh > 0 && end > start)
            {
                total += kwh * tariff.AverageFeePerKwh(start, end);
            }
        }

        return total;
    }
}

/// <summary>VAT on electricity. The tariff's own rates are VAT-inclusive as printed on the grid
/// invoice; this helper is for building a retail price from a VAT-exclusive spot price.</summary>
public static class GridTariffVat
{
    public const double Multiplier = GridTariff.VatMultiplier;

    public static double RetailPrice(
        double spotSekPerKwh,
        double gridFeeSekPerKwh = 0,
        double markupSekPerKwh = 0,
        bool includesVat = true) =>
        (spotSekPerKwh + gridFeeSekPerKwh + markupSekPerKwh) * (includesVat ? Multiplier : 1);
}

/// <summary>The public holidays Swedish grid companies leave out of high-load time.</summary>
public static class SwedishHolidays
{
    public static bool IsNamedHoliday(int year, int month, int day)
    {
        switch (month, day)
        {
            case (1, 1):
            case (1, 6):
            case (12, 24):
            case (12, 25):
            case (12, 26):
            case (12, 31):
                return true;
        }

        if (EasterSunday(year) is not { } easter)
        {
            return false;
        }

        // Good Friday is two days before Easter Sunday and Easter Monday the day after.
        foreach (var offset in new[] { -2, 1 })
        {
            var holiday = easter.AddDays(offset);
            if (holiday.Month == month && holiday.Day == day)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Gregorian Easter Sunday, the anonymous algorithm. Kept as a date rather than a
    /// platform calendar so a weekday check needs no locale and no IO.</summary>
    public static DateOnly? EasterSunday(int year)
    {
        if (year <= 1582)
        {
            return null;
        }

        var a = year % 19;
        var b = year / 100;
        var c = year % 100;
        var d = b / 4;
        var e = b % 4;
        var f = (b + 8) / 25;
        var g = (b - f + 1) / 3;
        var h = (19 * a + b - d - g + 15) % 30;
        var i = c / 4;
        var k = c % 4;
        var l = (32 + 2 * e + 2 * i - h - k) % 7;
        var m = (a + 11 * h + 22 * l) / 451;
        var month = (h + l - 7 * m + 114) / 31;
        var day = (h + l - 7 * m + 114) % 31 + 1;
        return new DateOnly(year, month, day);
    }
}

/// <summary>Transfer fees only, for exactly the metered hours given.</summary>
public readonly record struct TariffComparison(
    int Days,
    double Kwh,
    double HighLoadShare,
    double SingleSek,
    double TimeSek)
{
    public bool TimeTariffIsCheaper => TimeSek < SingleSek;
    public double DifferenceSek => Math.Abs(SingleSek - TimeSek);
}

public static class GridTariffAdvisor
{
    /// <summary>Compares two tariffs over the hours they were actually metered. A short window
    /// stays a look at those days; hours without a reading are not counted as cheap ones.</summary>
    public static TariffComparison? Compare(
        IEnumerable<(DateTimeOffset Start, DateTimeOffset End, double Kwh)> hours,
        GridTariff single,
        GridTariff time)
    {
        ArgumentNullException.ThrowIfNull(hours);
        ArgumentNullException.ThrowIfNull(single);
        ArgumentNullException.ThrowIfNull(time);
        var metered = hours
            .Where(hour => hour.End > hour.Start && double.IsFinite(hour.Kwh) && hour.Kwh > 0)
            .ToArray();
        if (metered.Length == 0)
        {
            return null;
        }

        var zone = GridTariffZones.ZoneFor(GridTariffRegion.Sweden);
        var kwh = 0.0;
        var peakKwh = 0.0;
        var singleSek = 0.0;
        var timeSek = 0.0;
        var days = new HashSet<DateOnly>();
        foreach (var hour in metered)
        {
            kwh += hour.Kwh;
            singleSek += hour.Kwh * single.AverageFeePerKwh(hour.Start, hour.End);
            timeSek += hour.Kwh * time.AverageFeePerKwh(hour.Start, hour.End);
            if (time.IsPeakAt(hour.Start))
            {
                peakKwh += hour.Kwh;
            }

            days.Add(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(hour.Start, zone).DateTime));
        }

        return new TariffComparison(days.Count, kwh, kwh > 0 ? peakKwh / kwh : 0, singleSek, timeSek);
    }
}
