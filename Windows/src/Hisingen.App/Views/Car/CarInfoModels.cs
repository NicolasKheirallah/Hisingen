using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Commands;

namespace Hisingen.App.Views.Car;

/// <summary>The display filters. Group or section membership, not a numeric range, decides what is shown.</summary>
public enum CarInfoSegment
{
    All,
    Access,
    Tyres,
    Battery,
    Software
}

/// <summary>Stable labels for the wording the reader sees when a reading is absent.</summary>
public static class CarInfoText
{
    public static string NotReported =>
        CarPage.Text("Car.Info.NotReported", "Not reported by this vehicle");

    public static string Unavailable =>
        CarPage.Text("Car.Info.Unavailable", "Unavailable");

    public static string NoImage =>
        CarPage.Text("Car.Info.NoImage",
            "Studio imagery unavailable — no vehicle images were supplied");

    public static string NoInteriorImage =>
        CarPage.Text("Car.Info.NoInteriorImage",
            "The car service did not supply an interior picture for this car");

    public static string Redacted =>
        CarPage.Text("Car.Info.Redacted", "VIN withheld — privacy redaction is on");

    /// <summary>The four workflow groups, in the order the macOS Info tab uses.</summary>
    public static readonly IReadOnlyList<string> Groups =
        (string[])["Specifications", "Access", "Service", "Battery"];

    public static bool IsKnownGroup(string? group) =>
        group is not null && Groups.Any(candidate => string.Equals(candidate, group, StringComparison.Ordinal));

    /// <summary>Workflow position used to keep each group heading to a single run.</summary>
    public static int GroupIndex(string? group)
    {
        for (var index = 0; index < Groups.Count; index++)
        {
            if (string.Equals(Groups[index], group, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return Groups.Count;
    }
}

/// <summary>
/// One displayed reading. A missing value is never a zero or a date: the reason says why it is
/// absent, and the source and age are carried beside it when the provider supplied them.
/// </summary>
public sealed record CarInfoReading
{
    public CarInfoReading(
        string label,
        string? value = null,
        string? source = null,
        DateTimeOffset? reportedAt = null,
        string? reason = null,
        bool isPrivate = false,
        bool valueMissingMeansNotReported = true,
        string? key = null)
    {
        Label = string.IsNullOrWhiteSpace(label)
            ? CarPage.Text("Car.Info.Reading", "Reading")
            : label.Trim();
        Value = string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
        Source = string.IsNullOrWhiteSpace(source) ? null : source!.Trim();
        ReportedAt = reportedAt;
        Reason = string.IsNullOrWhiteSpace(reason) ? null : reason!.Trim();
        IsPrivate = isPrivate;
        ValueMissingMeansNotReported = valueMissingMeansNotReported;
        Key = string.IsNullOrWhiteSpace(key) ? null : key!.Trim();
    }

    public string Label { get; }
    public string? Value { get; }
    public string? Source { get; }
    public DateTimeOffset? ReportedAt { get; }
    public string? Reason { get; }
    public bool IsPrivate { get; }
    public bool ValueMissingMeansNotReported { get; }

    /// <summary>A stable wire key for rows that drive a drawing, such as an opening panel.</summary>
    public string? Key { get; }

    public bool HasValue => Value is not null;

    public string ValueText => Value ?? (ValueMissingMeansNotReported ? CarInfoText.NotReported : CarInfoText.Unavailable);

    /// <summary>Source and age for a value, or the explicit reason for an absent one.</summary>
    public string DetailText(DateTimeOffset now, Func<DateTimeOffset, DateTimeOffset, string> age)
    {
        if (!HasValue)
        {
            return string.IsNullOrEmpty(Reason)
                ? CarPage.Text(
                    "Car.Info.ReadingReasonMissing",
                    "Reason: the provider did not report this reading")
                : CarPage.Text("Car.Info.ReadingReason", "Reason: {0}", Reason);
        }

        var parts = new List<string>();
        if (!string.IsNullOrEmpty(Source))
        {
            parts.Add(CarPage.Text("Car.Info.ReadingSource", "Source: {0}", Source));
        }

        parts.Add(ReportedAt is { } at
            ? CarPage.Text("Car.Info.ReadingReported", "Reported {0}", age(at, now))
            : CarPage.Text("Car.Info.ReportTimeMissing", "Report time not supplied"));
        return string.Join(" · ", parts);
    }

    /// <summary>Filled by the page after the clock and locale are known; never stored as a reading.</summary>
    public string? Detail { get; set; }

    public string DetailTextValue =>
        Detail ?? (HasValue
            ? CarPage.Text("Car.Info.ReportTimeMissing", "Report time not supplied")
            : Reason is null
                ? CarPage.Text(
                    "Car.Info.ReadingReasonMissing",
                    "Reason: the provider did not report this reading")
                : CarPage.Text("Car.Info.ReadingReason", "Reason: {0}", Reason));

    /// <summary>
    /// A tyre the car reports as low. The word comes from the reported value text ("Low pressure",
    /// "Very low pressure"), so no threshold is applied here.
    /// </summary>
    public bool IsLow => HasValue && Value!.Contains("low", StringComparison.OrdinalIgnoreCase);

    /// <summary>The pressure alone for a tyre corner: the first part of the value that carries a figure.</summary>
    public string CornerValueText =>
        HasValue
            ? Value!.Split(" · ").FirstOrDefault(part => part.Any(character => char.IsDigit(character))) ?? ValueText
            : ValueText;

    /// <summary>The corner label, with the page's "low" word appended for a low tyre. Set by the page.</summary>
    public string CornerLabel { get; set; } = string.Empty;

    public Microsoft.UI.Xaml.Visibility LowVisibility =>
        IsLow ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility NotLowVisibility =>
        IsLow ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    public string AutomationNameValue => $"{Label}: {ValueText}. {DetailTextValue}";

    public string AutomationHelpText => HasValue
        ? CarPage.Text(
            "Car.Info.ReadingHelp",
            "Vehicle-reported reading with its source and age")
        : CarPage.Text(
            "Car.Info.ReadingMissingHelp",
            "Absent reading with the reason it cannot be shown");
}

/// <summary>Where a set of supplied readings came from, so every row can name it.</summary>
public sealed record CarInfoProvenance(string Source, DateTimeOffset? ReportedAt = null)
{
    public static CarInfoProvenance None =>
        new(CarPage.Text(
            "Car.Info.ProvenanceMissing",
            "Provider did not supply a source"));
}

/// <summary>
/// A card supplied by the host. The page never derives a reading from nothing: every row here is a
/// value the host already obtained from a provider, store or domain calculation.
/// </summary>
public sealed record CarInfoCard
{
    public CarInfoCard(
        string id,
        string title,
        string group,
        IReadOnlyList<CarInfoReading> rows,
        CarInfoProvenance? provenance = null,
        Uri? link = null,
        CarInfoState state = CarInfoState.Ready,
        string? reason = null)
    {
        Id = string.IsNullOrWhiteSpace(id) ? "card" : id.Trim();
        Title = string.IsNullOrWhiteSpace(title)
            ? CarPage.Text("Car.Info.Details", "Details")
            : title.Trim();
        Group = CarInfoText.IsKnownGroup(group) ? group : "Service";
        Rows = rows ?? [];
        Provenance = provenance ?? CarInfoProvenance.None;
        Link = link;
        State = state;
        Reason = reason;
    }

    public string Id { get; }
    public string Title { get; }
    public string Group { get; }
    public IReadOnlyList<CarInfoReading> Rows { get; }
    public CarInfoProvenance Provenance { get; }
    public Uri? Link { get; }
    public CarInfoState State { get; }
    public string? Reason { get; }
}

/// <summary>The four terminal states an activity-style card can be in.</summary>
public enum CarInfoState
{
    Ready,
    Loading,
    Unreadable,
    Empty,
    NotSupplied
}

/// <summary>
/// Optional detail the Car page can render. Every field is a projection of data a host already
/// owns; nothing is inferred here. A null field becomes an explicit unavailable row, not a guess.
/// </summary>
public sealed record CarInfoDetails
{
    public double? RatedBatteryCapacityKwh { get; init; }
    public double? ConfiguredUsableBatteryCapacityKwh { get; init; }
    public Warranty? Warranty { get; init; }
    public Service? Service { get; init; }
    public IReadOnlyList<ServiceOdometerSample>? ServiceSamples { get; init; }
    public BatteryHealthEstimate? BatteryHealth { get; init; }
    public VehicleHealthState? HealthState { get; init; }
    public IReadOnlyList<BatteryHealthRecord>? BatteryHistory { get; init; }

    /// <summary>Extra cards keyed by a stable id such as connectivity, fluids, awards or scope.</summary>
    public IReadOnlyList<CarInfoCard>? Cards { get; init; }

    /// <summary>
    /// The shared command authority's answer for the commands the Car surface offers. The host
    /// supplies the authority report; the page never guesses that a car can be locked or updated.
    /// </summary>
    public CarCommandContext? Commands { get; init; }

    /// <summary>
    /// What the provider says the vehicle can do. This is the provider's own advertised answer,
    /// not a list of categories that happened to arrive in the last reading.
    /// </summary>
    public IReadOnlyDictionary<VehicleCapability, bool>? AdvertisedCapabilities { get; init; }

    public CarInfoProvenance Provenance { get; init; } = CarInfoProvenance.None;

    /// <summary>
    /// Plain release notes for the installed software. The Polestar software read carries them in
    /// CarSoftwareInfo field 2 sub-field 3, but the Windows provider does not decode that field yet,
    /// so the page shows the row as unavailable rather than reusing the update title.
    /// </summary>
    public string? ReleaseNotes { get; init; }
    public bool? LocationConsent { get; init; }
    public CarInfoState ActivityState { get; init; } = CarInfoState.NotSupplied;

    /// <summary>Absolute URIs of supplied studio images, by view name. No assets are bundled here.</summary>
    public IReadOnlyDictionary<string, Uri>? StudioImages { get; init; }

    /// <summary>Recorded charging sessions the handover folder may write; location names are ignored.</summary>
    public IReadOnlyList<CarHandoverSession>? HandoverSessions { get; init; }

    /// <summary>Recorded trips the handover folder may write; coordinates are ignored.</summary>
    public IReadOnlyList<DetectedTrip>? HandoverTrips { get; init; }

    public double? OdometerKm { get; init; }
    public DateTimeOffset? LastReadingAt { get; init; }

    public CarInfoCard? Card(string id) =>
        Cards?.FirstOrDefault(card => string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One rendered section. Group headings are emitted by the first section of each group.</summary>
public sealed class CarInfoSection
{
    public CarInfoSection(string anchorId, string title, string group, IReadOnlyList<CarInfoReading> rows)
    {
        AnchorId = anchorId;
        Title = title;
        Group = CarInfoText.IsKnownGroup(group) ? group : "Service";
        Rows = rows;
    }

    public string AnchorId { get; }
    public string Title { get; }
    public string Group { get; }
    public IReadOnlyList<CarInfoReading> Rows { get; private set; }

    /// <summary>Drops private readings before they can be bound, copied or exported.</summary>
    public void ApplyRedaction(bool redact)
    {
        if (!redact || !Rows.Any(row => row.IsPrivate))
        {
            return;
        }

        var kept = Rows.Where(row => !row.IsPrivate).ToArray();
        Rows = kept.Length > 0 ? kept :
            [new CarInfoReading(Title, null, reason: CarPage.Text(
                    "Car.Info.RedactionWithheld", "Withheld — privacy redaction is on"),
                valueMissingMeansNotReported: false)];
    }

    public bool ShowsGroupHeading { get; set; }

    public Microsoft.UI.Xaml.Visibility GroupHeadingVisibility =>
        ShowsGroupHeading ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>A maps handoff, only ever supplied when the reader consented to location use.</summary>
    public Uri? Link { get; set; }

    public bool HasLink => Link is not null;

    /// <summary>The parking section shows its maps row even without a link, so the row can read as unavailable.</summary>
    public bool AlwaysShowLink { get; set; }

    public Microsoft.UI.Xaml.Visibility LinkVisibility =>
        HasLink || AlwaysShowLink ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public string LinkLabel { get; set; } =
        CarPage.Text("Car.Info.OpenMaps", "Open in Maps");

    public string LinkAutomationName =>
        CarPage.Text("Car.Info.OpenMapsFor", "Open maps for {0}", Title);

    public string AutomationName => $"{HeadingText}, {Group}";

    public string AutomationHelpText =>
        CarPage.Text(
            "Car.Info.SectionHelp",
            "Jump to this specification section.");

    public ViewSurface? NavigationDestination { get; set; }

    public string? SettingsDestination { get; set; }

    public string NavigationLabel { get; set; } = string.Empty;

    public bool HasNavigation => NavigationDestination is not null || SettingsDestination is not null;

    public Microsoft.UI.Xaml.Visibility NavigationVisibility =>
        HasNavigation
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    public string NavigationAutomationName =>
        string.IsNullOrWhiteSpace(NavigationLabel)
            ? AutomationName
            : NavigationLabel;

    /// <summary>The heading the page draws. Exports and the jump menu keep using the catalogue title.</summary>
    public string? TitleOverride { get; set; }

    public string HeadingText => TitleOverride ?? Title;

    /// <summary>Explanation behind the section's info button. Empty when the section has none.</summary>
    public string InfoText { get; set; } = string.Empty;

    public Microsoft.UI.Xaml.Visibility InfoVisibility =>
        InfoText.Length > 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>A single sentence above the rows: an all-clear, an open-item count or a pressure state.</summary>
    public string SummaryText { get; set; } = string.Empty;

    public Microsoft.UI.Xaml.Visibility SummaryVisibility =>
        SummaryText.Length > 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>A reported opening for the side-profile drawing, if this section carries one.</summary>
    public CarInfoReading? Opening(string key) =>
        string.Equals(AnchorId, "openings", StringComparison.Ordinal)
            ? Rows.FirstOrDefault(row => string.Equals(row.Key, key, StringComparison.Ordinal))
            : null;

    private bool IsOpen(string key) =>
        Opening(key)?.Value is { } value
        && (value.StartsWith("Open", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("Ajar", StringComparison.OrdinalIgnoreCase));

    public Microsoft.UI.Xaml.Visibility DoorsSchematicVisibility =>
        string.Equals(AnchorId, "openings", StringComparison.Ordinal)
        && Rows.Any(row => row.Key is not null)
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility FrontLeftDoorOpenVisibility => VisibleWhen(IsOpen("frontLeftDoor"));

    public Microsoft.UI.Xaml.Visibility FrontRightDoorOpenVisibility => VisibleWhen(IsOpen("frontRightDoor"));

    public Microsoft.UI.Xaml.Visibility RearLeftDoorOpenVisibility => VisibleWhen(IsOpen("rearLeftDoor"));

    public Microsoft.UI.Xaml.Visibility RearRightDoorOpenVisibility => VisibleWhen(IsOpen("rearRightDoor"));

    public Microsoft.UI.Xaml.Visibility HoodOpenVisibility => VisibleWhen(IsOpen("hood"));

    public Microsoft.UI.Xaml.Visibility TailgateOpenVisibility => VisibleWhen(IsOpen("tailgate"));

    public Microsoft.UI.Xaml.Visibility SunroofOpenVisibility => VisibleWhen(IsOpen("sunroof"));

    private static Microsoft.UI.Xaml.Visibility VisibleWhen(bool visible) =>
        visible ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>Tyres with left and right corners are drawn as a schematic around a top-view outline.</summary>
    public IReadOnlyList<CarInfoReading> LeftTyres =>
        string.Equals(AnchorId, "tyres", StringComparison.Ordinal)
            ? Rows.Where(row => row.Label.Contains("left", StringComparison.OrdinalIgnoreCase)).ToArray()
            : Array.Empty<CarInfoReading>();

    public IReadOnlyList<CarInfoReading> RightTyres =>
        string.Equals(AnchorId, "tyres", StringComparison.Ordinal)
            ? Rows.Where(row => row.Label.Contains("right", StringComparison.OrdinalIgnoreCase)).ToArray()
            : Array.Empty<CarInfoReading>();

    public Microsoft.UI.Xaml.Visibility TyreSchematicVisibility =>
        LeftTyres.Count > 0 && RightTyres.Count > 0
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>One corner of the tyre schematic: the reading whose label names that wheel, if any.</summary>
    private IReadOnlyList<CarInfoReading> TyreCorner(string axle, string side) =>
        string.Equals(AnchorId, "tyres", StringComparison.Ordinal)
            ? Rows.Where(row => row.Label.Contains(axle, StringComparison.OrdinalIgnoreCase)
                                && row.Label.Contains(side, StringComparison.OrdinalIgnoreCase))
                .Take(1).ToArray()
            : Array.Empty<CarInfoReading>();

    public IReadOnlyList<CarInfoReading> FrontLeftTyres => TyreCorner("front", "left");

    public IReadOnlyList<CarInfoReading> RearLeftTyres => TyreCorner("rear", "left");

    public IReadOnlyList<CarInfoReading> FrontRightTyres => TyreCorner("front", "right");

    public IReadOnlyList<CarInfoReading> RearRightTyres => TyreCorner("rear", "right");

    /// <summary>The wheel marks in the schematic take the warning colour only where the car reports a low tyre.</summary>
    public Microsoft.UI.Xaml.Visibility FrontLeftLowVisibility => LowWheel(FrontLeftTyres);

    public Microsoft.UI.Xaml.Visibility RearLeftLowVisibility => LowWheel(RearLeftTyres);

    public Microsoft.UI.Xaml.Visibility FrontRightLowVisibility => LowWheel(FrontRightTyres);

    public Microsoft.UI.Xaml.Visibility RearRightLowVisibility => LowWheel(RearRightTyres);

    private static Microsoft.UI.Xaml.Visibility LowWheel(IReadOnlyList<CarInfoReading> corner) =>
        corner.Any(row => row.IsLow) ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>The warning mark on the heading shows only when a tyre is reported low.</summary>
    public Microsoft.UI.Xaml.Visibility TyreWarningVisibility =>
        string.Equals(AnchorId, "tyres", StringComparison.Ordinal) && Rows.Any(row => row.IsLow)
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility ReadingRowsVisibility =>
        TyreSchematicVisibility == Microsoft.UI.Xaml.Visibility.Visible
            ? Microsoft.UI.Xaml.Visibility.Collapsed
            : Microsoft.UI.Xaml.Visibility.Visible;
}

/// <summary>
/// One command's answer from the shared authority. <see cref="CapabilitySupported"/> is the
/// provider capability claim; <see cref="Available"/> additionally accounts for the remote
/// opt-in, account scope, cooldown and any other authority block. Nothing here is inferred from
/// the presence of a reading.
/// </summary>
public sealed record CarCommandAvailability(
    CommandCase Command,
    bool CapabilitySupported,
    bool Available,
    string? Reason);

/// <summary>
/// Everything the Car control cards need from the host: the authority's per-command answers,
/// the reading that names the current lock/window/software state, and the feature switches.
/// A null command context means no command path, never a permissive default.
/// </summary>
public sealed record CarCommandContext
{
    public bool SignedIn { get; init; }

    /// <summary>True only when the shell attached its router, verifier and provider sink.</summary>
    public bool HostAvailable { get; init; }

    /// <summary>The authority's global remote-control opt-in, not one of the per-section switches.</summary>
    public bool RemoteControlsOptedIn { get; init; }

    /// <summary>Volvo reports the reduced-guard lock; other providers do not.</summary>
    public bool VehicleIsVolvo { get; init; }

    public IReadOnlySet<AppFeature> EnabledFeatures { get; init; } = new HashSet<AppFeature>();

    public IReadOnlyDictionary<CommandCase, CarCommandAvailability> Commands { get; init; } =
        new Dictionary<CommandCase, CarCommandAvailability>();

    public bool? IsLocked { get; init; }

    public bool? TailgateOpen { get; init; }

    /// <summary>True when a side window is open or ajar, false when every side window is closed.</summary>
    public bool? WindowsOpen { get; init; }

    public string? SoftwareState { get; init; }

    public string? SoftwareVersion { get; init; }

    public DateTimeOffset? SoftwareScheduledAt { get; init; }
}

/// <summary>One button in a Car control card. Disabled actions always carry a readable reason.</summary>
public sealed record CarCommandAction
{
    public CarCommandAction(
        CommandCase command,
        string label,
        bool isEnabled,
        string? reason,
        IReadOnlyDictionary<string, string> parameters)
    {
        Command = command;
        Label = label;
        IsEnabled = isEnabled;
        Reason = reason;
        Parameters = parameters;
    }

    public CommandCase Command { get; }
    public string Label { get; }
    public bool IsEnabled { get; }
    public string? Reason { get; }
    public IReadOnlyDictionary<string, string> Parameters { get; }

    public string HelpText => string.IsNullOrWhiteSpace(Reason) ? Label : Reason!;

    public Microsoft.UI.Xaml.Visibility ReasonVisibility =>
        string.IsNullOrWhiteSpace(Reason)
            ? Microsoft.UI.Xaml.Visibility.Collapsed
            : Microsoft.UI.Xaml.Visibility.Visible;
}

/// <summary>A grouped control card on Car: a lock/security, windows/locate or software card.</summary>
public sealed record CarCommandCard
{
    public CarCommandCard(
        string id,
        string title,
        string status,
        string? note,
        IReadOnlyList<CarCommandAction> actions)
    {
        Id = id;
        Title = title;
        Status = status;
        Note = note;
        Actions = actions;
    }

    public string Id { get; }
    public string Title { get; }
    public string Status { get; }
    public string? Note { get; }
    public IReadOnlyList<CarCommandAction> Actions { get; }

    public string AutomationName => $"{Title}, {Status}";

    public Microsoft.UI.Xaml.Visibility NoteVisibility =>
        string.IsNullOrWhiteSpace(Note)
            ? Microsoft.UI.Xaml.Visibility.Collapsed
            : Microsoft.UI.Xaml.Visibility.Visible;
}
