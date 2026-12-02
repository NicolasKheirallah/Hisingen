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

        var figures = Separator + Clean(inputs.BatteryText) + Separator + Clean(inputs.RangeText);
        var name = Clean(inputs.CarName);
        var room = TooltipLimit - title.Length - 1 - figures.Length - tail.Length;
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
            ? Clean(inputs.BatteryText) + Separator + Clean(inputs.RangeText)
            : name + figures;
        return Cap(title + "\n" + line2 + tail);
    }

    private static string Summary(TrayMenuInputs inputs) =>
        string.Join(Separator, Clean(inputs.CarName), Clean(inputs.BatteryText), Clean(inputs.RangeText));

    private static string? StatusRow(TrayMenuInputs inputs, TrayMenuText text, DateTimeOffset now)
    {
        if (inputs.IsOffline)
        {
            return inputs.CheckedAt is null ? null : text.LastKnownReadings;
        }

        var parts = new List<string>(2);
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
