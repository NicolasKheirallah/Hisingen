using System.Globalization;

namespace Hisingen.Domain;

/// <summary>Localized format strings the tray composer needs. The domain never owns a sentence.</summary>
public sealed record TrayMenuText(
    string Locked,
    string Unlocked,
    string CheckedFormat,
    string LastKnownReadings,
    string JustNow,
    string MinutesAgoFormat,
    string HoursAgoFormat,
    string DaysAgoFormat,
    string ChargingFinishFormat);

/// <summary>One car in the fleet. <see cref="Id"/> is opaque to the domain.</summary>
public readonly record struct TrayCarInput(string Id, string Name, bool Selected);

/// <summary>A quick control the host could offer, with its already-localized label.</summary>
public readonly record struct TrayQuickControlInput(NowQuickControl Control, string Label);

/// <summary>
/// Plain values for one tray refresh. A null reading is "not reported" and is never shown as a
/// zero. The gate data is the same data the Now tab hands <see cref="NowQuickControls.Applicable"/>.
/// </summary>
public sealed record TrayMenuInputs
{
    public static TrayMenuInputs Empty { get; } = new();

    /// <summary>False when signed out or no car is selected: the summary rows and controls are left out.</summary>
    public bool HasCar { get; init; }

    public string? CarName { get; init; }

    public string? BatteryText { get; init; }

    public string? RangeText { get; init; }

    public bool IsOffline { get; init; }

    /// <summary>An already-localized alarm or charging-fault label, or null when neither is set.</summary>
    public string? CriticalText { get; init; }

    /// <summary>Null when the car did not report a lock state.</summary>
    public bool? IsLocked { get; init; }

    public DateTimeOffset? CheckedAt { get; init; }

    /// <summary>The estimated charge finish, or null when none was reported.</summary>
    public DateTimeOffset? ChargeFinishAt { get; init; }

    /// <summary>The reader's clock cycle for the finish time in the tooltip.</summary>
    public ClockCycle Clock { get; init; } = ClockCycle.TwentyFourHour;

    public IReadOnlyList<TrayCarInput> Cars { get; init; } = [];

    public IReadOnlyList<TrayQuickControlInput> QuickControlCandidates { get; init; } = [];

    public IReadOnlySet<NowFeatureFlag> EnabledFeatures { get; init; } = new HashSet<NowFeatureFlag>();

    public IReadOnlySet<NowCapability> Capabilities { get; init; } = new HashSet<NowCapability>();

    public bool HasElectricRange { get; init; }

    public bool SupportsTrunkControl { get; init; }
}

public readonly record struct TrayQuickControlItem(NowQuickControl Control, string Label);

public readonly record struct TrayCarItem(string Id, string Name, bool Selected);

/// <summary>What the right-click menu draws. A null row is left out.</summary>
public sealed record TrayMenuModel(
    string? SummaryRow,
    string? StatusRow,
    IReadOnlyList<TrayQuickControlItem> QuickControls,
    IReadOnlyList<TrayCarItem> Cars,
    string? SelectedCarId = null)
{
    public static TrayMenuModel Empty { get; } = new(null, null, [], []);

    /// <summary>The Switch car submenu exists only for a fleet of more than one car.</summary>
    public bool ShowsSwitchCar => Cars.Count > 1;
}

/// <summary>Pure composition of the tray menu rows and tooltip.</summary>
public static class TrayMenuComposer
{
    public const string Missing = "--";
    public const int TooltipLimit = 127;
    private const string Separator = " · ";
    private const string Ellipsis = "…";

    public static TrayMenuModel Compose(
        TrayMenuInputs inputs,
        TrayMenuText text,
        Func<NowQuickControl, bool> sendsDirectly,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(sendsDirectly);
        if (!inputs.HasCar)
        {
            return TrayMenuModel.Empty;
        }

        var cars = inputs.Cars.Count > 1
            ? inputs.Cars.Select(car => new TrayCarItem(car.Id, car.Name, car.Selected)).ToArray()
            : [];
        return new TrayMenuModel(Summary(inputs), StatusRow(inputs, text, now),
            QuickControls(inputs, sendsDirectly), cars, inputs.Cars.FirstOrDefault(car => car.Selected).Id);
    }

    /// <summary>
    /// Line 1 "Hisingen", line 2 the summary, line 3 the state text. Charging with a reported
    /// finish reads "Charging, finish HH:mm". The result never exceeds 127 characters.
    /// </summary>
    public static string ComposeTooltip(
        TrayMenuInputs inputs,
        TrayMenuText text,
        TrayState state,
        string stateText,
        string title,
        TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(text);
        var line3 = state == TrayState.Charging && inputs.ChargeFinishAt is { } finish
            ? string.Format(
                CultureInfo.CurrentCulture, text.ChargingFinishFormat,
                TimeZoneInfo.ConvertTime(finish, zone ?? TimeZoneInfo.Local)
                    .ToString(inputs.Clock.Pattern(), CultureInfo.InvariantCulture))
            : stateText;
        var tail = string.IsNullOrWhiteSpace(line3) || string.Equals(line3, title, StringComparison.Ordinal)
            ? string.Empty
            : "\n" + line3;
        if (!inputs.HasCar)
        {
            return Cap(title + tail);
        }

        var figures = string.Join(Separator, new[] { inputs.BatteryText, inputs.RangeText }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => Clean(value)));
        var figureTail = figures.Length > 0 ? Separator + figures : string.Empty;
        var name = Clean(inputs.CarName);
        var room = TooltipLimit - title.Length - 1 - figureTail.Length - tail.Length;
        if (name.Length > room)
        {
            var end = room - 1;
            if (end > 0 && char.IsHighSurrogate(name[end - 1]))
            {
                end--;
            }

            name = room >= 2 ? name[..end] + Ellipsis : string.Empty;
        }

        var line2 = name.Length == 0 && room < 2
            ? figures
            : name + figureTail;
        return Cap(title + "\n" + line2 + tail);
    }

    private static string? Summary(TrayMenuInputs inputs)
    {
        var parts = new[] { inputs.CarName, inputs.BatteryText, inputs.RangeText }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => Clean(value))
            .ToArray();
        return parts.Length == 0 ? null : string.Join(Separator, parts);
    }

    private static string? StatusRow(TrayMenuInputs inputs, TrayMenuText text, DateTimeOffset now)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(inputs.CriticalText))
        {
            parts.Add(inputs.CriticalText.Trim());
        }

        if (inputs.IsOffline)
        {
            if (inputs.CheckedAt is not null)
            {
                parts.Add(text.LastKnownReadings);
            }

            return parts.Count == 0 ? null : string.Join(Separator, parts);
        }

        if (inputs.IsLocked is { } locked)
        {
            parts.Add(locked ? text.Locked : text.Unlocked);
        }

        if (inputs.CheckedAt is { } checkedAt)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, text.CheckedFormat, Age(checkedAt, now, text)));
        }

        return parts.Count == 0 ? null : string.Join(Separator, parts);
    }

    private static string Age(DateTimeOffset at, DateTimeOffset now, TrayMenuText text)
    {
        var age = now - at;
        if (age < TimeSpan.FromMinutes(1))
        {
            return text.JustNow;
        }

        if (age < TimeSpan.FromHours(1))
        {
            return string.Format(CultureInfo.CurrentCulture, text.MinutesAgoFormat, (int)age.TotalMinutes);
        }

        return age < TimeSpan.FromDays(1)
            ? string.Format(CultureInfo.CurrentCulture, text.HoursAgoFormat, (int)age.TotalHours)
            : string.Format(CultureInfo.CurrentCulture, text.DaysAgoFormat, (int)age.TotalDays);
    }

    /// <summary>Only controls that send with no chosen value, and only through the shared Now gate.</summary>
    private static TrayQuickControlItem[] QuickControls(TrayMenuInputs inputs, Func<NowQuickControl, bool> sendsDirectly)
    {
        var offered = NowQuickControls.Applicable(
            inputs.QuickControlCandidates.Select(candidate => candidate.Control),
            inputs.EnabledFeatures,
            inputs.HasElectricRange,
            inputs.Capabilities,
            inputs.SupportsTrunkControl).ToHashSet();
        return
        [
            .. inputs.QuickControlCandidates
                .Where(candidate => sendsDirectly(candidate.Control)
                    && offered.Contains(candidate.Control)
                    && inputs.EnabledFeatures.Contains(candidate.Control.Feature())
                    && !string.IsNullOrWhiteSpace(candidate.Label))
                .Select(candidate => new TrayQuickControlItem(candidate.Control, candidate.Label))
        ];
    }

    private static string Clean(string? value) => string.IsNullOrWhiteSpace(value) ? Missing : value.Trim();

    private static string Cap(string value)
    {
        if (value.Length <= TooltipLimit)
        {
            return value;
        }

        var end = char.IsHighSurrogate(value[TooltipLimit - 1]) ? TooltipLimit - 1 : TooltipLimit;
        return value[..end];
    }
}

/// <summary>
/// One car in the fleet tooltip. Every figure is an already-localized string from the host;
/// a null figure means "not reported" and is never shown as zero or filled in.
/// </summary>
public sealed record TrayFleetEntry(
    string Id,
    string Name,
    string VinSuffix,
    bool Selected,
    bool SignInRequired,
    string? BatteryText = null,
    string? FuelText = null,
    string? RangeText = null,
    string? LockText = null)
{
    /// <summary>Figures available for this car, in the source order: battery, fuel, range, lock.</summary>
    public IReadOnlyList<string> Figures
    {
        get
        {
            var figures = new List<string>(4);
            if (!string.IsNullOrWhiteSpace(BatteryText))
            {
                figures.Add(BatteryText.Trim());
            }

            if (!string.IsNullOrWhiteSpace(FuelText))
            {
                figures.Add(FuelText.Trim());
            }

            if (!string.IsNullOrWhiteSpace(RangeText))
            {
                figures.Add(RangeText.Trim());
            }

            if (!string.IsNullOrWhiteSpace(LockText))
            {
                figures.Add(LockText.Trim());
            }

            return figures;
        }
    }

    /// <summary>Compact Switch Vehicle label: name, VIN suffix and reported battery only.</summary>
    public string SwitchLabel
    {
        get
        {
            var parts = new List<string>(3) { string.IsNullOrWhiteSpace(Name) ? VinSuffix : Name.Trim() };
            if (!string.IsNullOrWhiteSpace(VinSuffix))
            {
                parts.Add("VIN " + VinSuffix.Trim());
            }

            if (!string.IsNullOrWhiteSpace(BatteryText))
            {
                parts.Add(BatteryText.Trim());
            }

            return string.Join(" · ", parts);
        }
    }
}

/// <summary>A brand with no signed-in car: it gets a Switch Vehicle row that asks for sign-in.</summary>
public sealed record TrayDormantBrand(string Id, string Name);

/// <summary>The fleet tooltip payload. The title is host-supplied and may already carry state text.</summary>
public sealed record TrayFleetTooltip(
    string Title,
    IReadOnlyList<TrayFleetEntry> Vehicles,
    IReadOnlyList<TrayDormantBrand> DormantBrands,
    string? SignInHint = null);

/// <summary>
/// Pure fleet tooltip composition. Sign-in-required cars come first, then the active car, then
/// the rest. Only strings the host supplied are printed; an absent figure is omitted. The result
/// is clipped to the Shell_NotifyIcon tip limit without splitting a surrogate pair.
/// </summary>
public static class TrayFleetTooltipComposer
{
    public const int TipLimit = 127;
    private const string Separator = " · ";
    private const string Ellipsis = "…";
    private const string ActiveMarker = "• ";

    public static IReadOnlyList<string> Lines(TrayFleetTooltip tooltip)
    {
        ArgumentNullException.ThrowIfNull(tooltip);
        var lines = new List<string> { tooltip.Title ?? string.Empty };
        foreach (var car in Order(tooltip.Vehicles))
        {
            var marker = car.Selected ? ActiveMarker : string.Empty;
            var figures = car.Figures;
            var line = figures.Count == 0
                ? marker + car.Name
                : marker + car.Name + Separator + string.Join(Separator, figures);
            lines.Add(line);
        }

        if (!string.IsNullOrWhiteSpace(tooltip.SignInHint))
        {
            lines.Add(tooltip.SignInHint.Trim());
        }

        return lines;
    }

    /// <summary>
    /// The inline title line carries the active car's lock and battery, followed by the fleet
    /// lines that fit. A long fleet is truncated with an explicit "+N more" line rather than
    /// silently dropped cars.
    /// </summary>
    public static string Compose(TrayFleetTooltip tooltip, int limit = TipLimit)
    {
        var lines = new List<string>(Lines(tooltip));
        var active = tooltip.Vehicles.FirstOrDefault(car => car.Selected && !car.SignInRequired);
        var headline = tooltip.Title ?? string.Empty;
        if (active is not null)
        {
            var inline = new List<string>(2);
            if (!string.IsNullOrWhiteSpace(active.LockText))
            {
                inline.Add(active.LockText.Trim());
            }

            if (!string.IsNullOrWhiteSpace(active.BatteryText))
            {
                inline.Add(active.BatteryText.Trim());
            }

            if (inline.Count > 0)
            {
                headline += Separator + string.Join(Separator, inline);
            }
        }

        lines[0] = headline;
        var joined = string.Join("\n", lines);
        if (joined.Length <= limit)
        {
            return joined;
        }

        var taken = new List<string> { lines[0] };
        var length = lines[0].Length;
        for (var index = 1; index < lines.Count; index++)
        {
            var cost = 1 + lines[index].Length;
            if (length + cost > limit)
            {
                break;
            }

            taken.Add(lines[index]);
            length += cost;
        }

        // Reserve room for the explicit count. Dropping a car without saying so was the old
        // failure mode: take one fewer line until the "+N more" fits, then fall back to an
        // ellipsis if even that cannot share the limit.
        while (taken.Count < lines.Count)
        {
            var more = string.Format(
                CultureInfo.CurrentCulture, "+{0} more", lines.Count - taken.Count);
            if (length + 1 + more.Length <= limit)
            {
                taken.Add(more);
                break;
            }

            if (taken.Count == 1)
            {
                if (length + 2 <= limit)
                {
                    taken.Add(Ellipsis);
                }

                break;
            }

            length -= 1 + taken[^1].Length;
            taken.RemoveAt(taken.Count - 1);
        }

        var result = string.Join("\n", taken);
        return result.Length <= limit ? result : Clip(result, limit);
    }

    private static IEnumerable<TrayFleetEntry> Order(IReadOnlyList<TrayFleetEntry> vehicles) =>
        vehicles
            .OrderBy(car => car.SignInRequired ? 0 : 1)
            .ThenBy(car => car.Selected ? 0 : 1);

    private static string Clip(string value, int limit)
    {
        if (value.Length <= limit)
        {
            return value;
        }

        var end = char.IsHighSurrogate(value[limit - 1]) ? limit - 1 : limit;
        return value[..end];
    }
}

/// <summary>The one direction a mutually exclusive tray control can take.</summary>
public enum TrayQuickDirection
{
    Lock,
    Unlock,
    StartClimate,
    StopClimate,
    StartAirCleaning,
    StopAirCleaning,
    ChargeNow,
    StopCharging,
    CloseWindows,
    VentWindows,
    OpenTailgate,
    CloseTailgate,
    UnlockTrunk
}

/// <summary>
/// Resolves a paired tray control to the one action the reported state makes useful. An unknown
/// reading takes the conservative default (lock, start, or the action the car can accept), and a
/// caller can still hide a row whose state is unknown.
/// </summary>
public static class TrayQuickDirections
{
    public static TrayQuickDirection Lock(bool? isLocked) =>
        isLocked == true ? TrayQuickDirection.Unlock : TrayQuickDirection.Lock;

    public static TrayQuickDirection Climate(bool active) =>
        active ? TrayQuickDirection.StopClimate : TrayQuickDirection.StartClimate;

    public static TrayQuickDirection AirCleaning(bool active) =>
        active ? TrayQuickDirection.StopAirCleaning : TrayQuickDirection.StartAirCleaning;

    public static TrayQuickDirection Charging(bool overrideActive) =>
        overrideActive ? TrayQuickDirection.StopCharging : TrayQuickDirection.ChargeNow;

    public static TrayQuickDirection Windows(bool anyOpen, bool allClosed) =>
        anyOpen || !allClosed ? TrayQuickDirection.CloseWindows : TrayQuickDirection.VentWindows;

    public static TrayQuickDirection Tailgate(
        bool open, bool supportsOpenTailgate, bool supportsUnlockTrunk)
    {
        if (open)
        {
            return TrayQuickDirection.CloseTailgate;
        }

        return supportsOpenTailgate ? TrayQuickDirection.OpenTailgate
            : supportsUnlockTrunk ? TrayQuickDirection.UnlockTrunk
            : TrayQuickDirection.OpenTailgate;
    }
}
