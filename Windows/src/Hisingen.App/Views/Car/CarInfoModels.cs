using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Hisingen.Domain;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Commands;

namespace Hisingen.App.Views.Car;

/// <summary>
/// The Car filters, in the macOS workflow order: Specifications, Access, Service, Battery, plus
/// All. Section membership, not a numeric range, decides what is shown, and each filter keeps
/// the sections the page files under the group heading of the same name.
/// </summary>
public enum CarInfoSegment
{
    All,
    Specs,
    Access,
    Service,
    Battery
}

/// <summary>
/// The macOS freshness rules for a vehicle reading. A resting car's reading is old after one
/// hour, an actively charging car's after fifteen minutes, and a check only turns stale after
/// two minutes without a poll. A provider availability answer of unavailable means the car is
/// asleep even while its last reading is still recent.
/// </summary>
public static class CarFreshness
{
    public static readonly TimeSpan RestingMaximumAge = TimeSpan.FromHours(1);
    public static readonly TimeSpan ChargingMaximumAge = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan StalePollGrace = TimeSpan.FromMinutes(2);

    /// <summary>Whether the reading itself is older than the car's current state allows.</summary>
    public static bool HasOldData(DateTimeOffset? reportedAt, DateTimeOffset now, bool isCharging)
    {
        if (reportedAt is not { } date)
        {
            return false;
        }

        var maximum = isCharging ? ChargingMaximumAge : RestingMaximumAge;
        return now - date > maximum;
    }

    /// <summary>
    /// A stale check needs both an old reading and at least two minutes since the last poll, so
    /// the normal polling window is never mistaken for a broken connection.
    /// </summary>
    public static bool IsStale(
        DateTimeOffset? reportedAt, DateTimeOffset? fetchedAt, DateTimeOffset now, bool isCharging)
    {
        if (fetchedAt is not { } fetched)
        {
            return false;
        }

        return now - fetched >= StalePollGrace
            && HasOldData(reportedAt ?? fetched, now, isCharging);
    }

    /// <summary>
    /// A sleeping car is either reported unavailable by the provider or resting on a reading
    /// older than its freshness window. Charging always keeps the shorter window and is never
    /// labelled asleep.
    /// </summary>
    public static bool IsSleeping(
        DateTimeOffset? reportedAt,
        DateTimeOffset? fetchedAt,
        DateTimeOffset now,
        bool isCharging,
        bool? vehicleAvailable)
    {
        if (isCharging)
        {
            return false;
        }

        return vehicleAvailable == false
            || HasOldData(reportedAt ?? fetchedAt, now, isCharging);
    }

    /// <summary>The single provenance label the Car page should draw for one snapshot.</summary>
    public static CarReadingProvenance Classify(
        bool isCached,
        DateTimeOffset? reportedAt,
        DateTimeOffset fetchedAt,
        DateTimeOffset now,
        bool isCharging,
        bool vehicleSleeping)
    {
        if (isCached)
        {
            return CarReadingProvenance.OfflineCopy;
        }

        if (IsStale(reportedAt, fetchedAt, now, isCharging))
        {
            return CarReadingProvenance.Stale;
        }

        var sleeping = (vehicleSleeping && !isCharging)
            || HasOldData(reportedAt ?? fetchedAt, now, isCharging);
        return sleeping ? CarReadingProvenance.Sleeping : CarReadingProvenance.Current;
    }
}

public enum CarReadingProvenance
{
    Current,
    Sleeping,
    Stale,
    OfflineCopy
}

/// <summary>
/// What a row is, not how it is coloured: an ordinary reading, a note the reader should act on,
/// a warning, or a raw backend field kept for diagnostics. The page draws the same value for
/// each kind but gives warnings and notes their own glyph and accessible state.
/// </summary>
public enum CarReadingKind
{
    Reading,
    Info,
    Warning,
    Raw
}

/// <summary>Whether a tyre value is a measured pressure or a warning level inferred by iTPMS.</summary>
public enum CarTyreSensor
{
    Unknown,
    Measured,
    Inferred
}

/// <summary>The provider's per-wheel warning levels, independent of the localized value text.</summary>
public enum CarTyreWarning
{
    Unknown,
    None,
    Low,
    VeryLow,
    High,
    SensorFault
}

/// <summary>The VIN rules shared by the page and its clipboard action.</summary>
public static class CarIdentityRules
{
    /// <summary>A VIN can be copied only when privacy allows it and one was reported.</summary>
    public static string? CopyableVin(bool canExposeIdentity, bool redact, string? vin) =>
        canExposeIdentity && !redact && !string.IsNullOrWhiteSpace(vin) ? vin.Trim() : null;
}

/// <summary>
/// Composes the studio images the hero can show from the cached render and any provider-supplied
/// HTTPS pictures. A missing view is left out so the page keeps its explicit placeholder.
/// </summary>
public static class CarStudioImages
{
    public static IReadOnlyDictionary<string, Uri>? Compose(
        Uri? cachedExterior, Uri? providerExterior, Uri? providerInterior)
    {
        var images = new Dictionary<string, Uri>(StringComparer.Ordinal);
        if (providerInterior is not null)
        {
            images["interior"] = providerInterior;
        }

        if ((cachedExterior ?? providerExterior) is { } exterior)
        {
            images["exterior"] = exterior;
        }

        return images.Count > 0 ? images : null;
    }
}

/// <summary>The providers' usage-mode words, kept distinct from availability.</summary>
public static class CarConnectivityText
{
    public static string? UsageMode(string? raw, Func<string, string, string> text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var token = raw.Trim().ToUpperInvariant();
        if (token.StartsWith("USAGE_MODE_", StringComparison.Ordinal))
        {
            token = token["USAGE_MODE_".Length..];
        }

        switch (token)
        {
            case "" or "0" or "UNSPECIFIED":
                return null;
            case "ABANDONED":
                return text("Car.Data.ModeAbandoned", "Abandoned");
            case "INACTIVE":
                return text("Car.Data.ModeInactive", "Inactive");
            case "CONVENIENCE":
                return text("Car.Data.ModeConvenience", "Convenience");
            case "ACTIVE":
                return text("Car.Data.ModeActive", "Active");
            case "DRIVING":
                return text("Car.Data.ModeDriving", "Driving");
            case "ENGINE_ON":
                return text("Car.Data.ModeEngineOn", "Engine running");
            case "ENGINE_OFF":
                return text("Car.Data.ModeEngineOff", "Engine stopped");
            default:
                var template = text("Car.Data.ModeUnrecognised", "Unrecognised state: {0}");
                return template.Contains("{0}", StringComparison.Ordinal)
                    ? string.Format(
                        System.Globalization.CultureInfo.CurrentCulture, template,
                        token.Replace('_', ' ').ToLowerInvariant())
                    : token;
        }
    }
}

/// <summary>
/// Combines a provider/host warranty record with the reader's in-service date and the latest
/// odometer. A field the source did not supply stays absent; a null date never becomes the epoch.
/// </summary>
public static class CarWarranty
{
    public static Warranty? Merge(
        Warranty? supplied, DateTimeOffset? inServiceDate, double? odometer)
    {
        if (supplied is null && inServiceDate is null)
        {
            return null;
        }

        var warranty = supplied ?? new Warranty();
        return warranty with
        {
            InServiceDate = inServiceDate ?? warranty.InServiceDate,
            OdometerKm = odometer ?? warranty.OdometerKm
        };
    }
}

/// <summary>The composition item each page anchor belongs to.</summary>
public static class CarSectionComposition
{
    /// <summary>
    /// Anchors with no shipped Info card map to the nearest catalogue item, so hiding that card
    /// never leaves its section behind.
    /// </summary>
    public static TabItemId? ItemFor(string anchorId) => anchorId switch
    {
        "identity" => TabItemId.InfoFactoryBuild,
        "factory-passport" => TabItemId.InfoFactoryBuild,
        "award-passport" or "awards" => TabItemId.InfoFactoryBuild,
        "parking" => TabItemId.InfoLocation,
        "openings" => TabItemId.InfoDoors,
        "tyres" => TabItemId.InfoTyres,
        "fluids" => TabItemId.InfoFluids,
        "lighting" => TabItemId.InfoFluids,
        "brakes" => TabItemId.InfoFluids,
        "interior" => TabItemId.InfoInterior,
        "climate" => TabItemId.InfoInterior,
        "exterior" => TabItemId.InfoExterior,
        "powertrain" => TabItemId.InfoPowertrain,
        "trip-computer" => TabItemId.InfoTrip,
        "connectivity" => TabItemId.InfoConnectivity,
        "weather" => TabItemId.InfoWeather,
        "air-quality" => TabItemId.InfoAirQuality,
        "service" => TabItemId.InfoService,
        "warranty" => TabItemId.InfoWarranty,
        "ota" => TabItemId.InfoSoftware,
        "battery-health" => TabItemId.InfoBatteryHealth,
        "battery-diagnostics" => TabItemId.InfoBatteryDiagnostics,
        "activity" or "activity-history" => TabItemId.InfoActivity,
        "timestamp-details" => TabItemId.InfoFreshness,
        "capabilities" => TabItemId.InfoCapabilities,
        "saved-charge-locations" => TabItemId.InfoChargeLocations,
        "controls-access" => TabItemId.ControlsAccess,
        "controls-windows-locate" => TabItemId.ControlsWindowsLocate,
        "controls-ota" => TabItemId.ControlsOta,
        _ => TabCatalog.Resolve("info-" + anchorId)
    };

    /// <summary>Whether the active filter draws a section or command card with this anchor.</summary>
    public static bool Matches(CarInfoSegment segment, string anchorId) => segment switch
    {
        CarInfoSegment.Specs => anchorId is
            "overview" or "identity" or "factory-passport" or "award-passport" or "powertrain"
            or "exterior" or "interior" or "climate" or "trip-computer" or "fluids" or "lighting"
            or "brakes",
        CarInfoSegment.Access => anchorId is
            "parking" or "openings" or "tyres" or "weather" or "connectivity" or "air-quality"
            or "capabilities" or "controls-access" or "controls-windows-locate",
        CarInfoSegment.Service => anchorId is
            "service" or "warranty" or "ota" or "activity" or "activity-history"
            or "timestamp-details" or "controls-ota",
        CarInfoSegment.Battery => anchorId is
            "powertrain" or "battery-health" or "battery-diagnostics" or "saved-charge-locations",
        _ => true
    };
}

/// <summary>One exterior angle choice in the hero switcher.</summary>
public sealed class CarHeroAngle
{
    public CarHeroAngle(int code, string label, bool isSelected)
    {
        Code = code;
        Label = string.IsNullOrWhiteSpace(label) ? code.ToString(CultureInfo.InvariantCulture) : label;
        IsSelected = isSelected;
    }

    public int Code { get; }
    public string Label { get; }
    public bool IsSelected { get; }
    public string AutomationName => Label;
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
            "Studio imagery unavailable. No vehicle images were supplied.");

    public static string NoInteriorImage =>
        CarPage.Text("Car.Info.NoInteriorImage",
            "The car service did not supply an interior picture for this car");

    public static string Redacted =>
        CarPage.Text("Car.Info.Redacted", "VIN withheld because privacy redaction is on");

    /// <summary>A value the reader may not see, never a zero or a "not reported" claim.</summary>
    public static string Withheld =>
        CarPage.Text("Car.Info.Withheld", "Withheld");

    public static string RedactionWithheld =>
        CarPage.Text("Car.Info.RedactionWithheld", "Withheld because privacy redaction is on");

    /// <summary>The four workflow groups, in the order the macOS Info tab uses.</summary>
    public static readonly IReadOnlyList<string> Groups =
        (string[])["Specifications", "Access", "Service", "Battery"];

    /// <summary>The on-screen heading for one workflow group; an unknown group keeps its own name.</summary>
    public static string GroupHeading(string? group) => group switch
    {
        "Specifications" => CarPage.Text("Car.Info.Group.Specifications", "Specifications"),
        "Access" => CarPage.Text("Car.Info.Group.Access", "Access"),
        "Service" => CarPage.Text("Car.Info.Group.Service", "Service"),
        "Battery" => CarPage.Text("Car.Info.Group.Battery", "Battery"),
        _ => group ?? string.Empty
    };

    /// <summary>
    /// The reader's name for one reported panel key ("frontLeftDoor"). An unknown key keeps its
    /// own text so a new panel is still named rather than blank.
    /// </summary>
    public static string PanelLabel(string? key) => key switch
    {
        "frontLeftDoor" => CarPage.Text("Car.Info.Panel.frontLeftDoor", "Front left door"),
        "frontRightDoor" => CarPage.Text("Car.Info.Panel.frontRightDoor", "Front right door"),
        "rearLeftDoor" => CarPage.Text("Car.Info.Panel.rearLeftDoor", "Rear left door"),
        "rearRightDoor" => CarPage.Text("Car.Info.Panel.rearRightDoor", "Rear right door"),
        "frontLeftWindow" => CarPage.Text("Car.Info.Panel.frontLeftWindow", "Front left window"),
        "frontRightWindow" => CarPage.Text("Car.Info.Panel.frontRightWindow", "Front right window"),
        "rearLeftWindow" => CarPage.Text("Car.Info.Panel.rearLeftWindow", "Rear left window"),
        "rearRightWindow" => CarPage.Text("Car.Info.Panel.rearRightWindow", "Rear right window"),
        "hood" => CarPage.Text("Car.Info.Panel.hood", "Hood"),
        "tailgate" => CarPage.Text("Car.Info.Panel.tailgate", "Tailgate"),
        "tankLid" => CarPage.Text("Car.Info.Panel.tankLid", "Fuel or charge flap"),
        "chargeLid" => CarPage.Text("Car.Info.Panel.chargeLid", "Charge flap"),
        "sunroof" => CarPage.Text("Car.Info.Panel.sunroof", "Sunroof"),
        _ => key ?? string.Empty
    };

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
        string? key = null,
        bool isWarning = false,
        bool isInfo = false,
        bool isRaw = false,
        DomainOpeningState openingState = DomainOpeningState.Unknown,
        TyrePosition? tyrePosition = null,
        CarTyreWarning tyreWarning = CarTyreWarning.Unknown,
        CarTyreSensor tyreSensor = CarTyreSensor.Unknown,
        string? eventId = null,
        bool? locked = null)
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
        IsWarning = isWarning && !isRaw;
        IsInfo = isInfo && !isWarning && !isRaw;
        IsRaw = isRaw;
        OpeningState = openingState;
        TyrePosition = tyrePosition;
        TyreWarningState = tyreWarning;
        TyreSensor = tyreSensor;
        EventId = string.IsNullOrWhiteSpace(eventId) ? null : eventId!.Trim();
        LockedState = locked;
    }

    public string Label { get; }
    public string? Value { get; }
    public string? Source { get; }
    public DateTimeOffset? ReportedAt { get; }
    public string? Reason { get; }
    public bool IsPrivate { get; }
    public bool ValueMissingMeansNotReported { get; }

    /// <summary>An informational row the reader may want to act on, such as a forecast basis.</summary>
    public bool IsInfo { get; }

    /// <summary>A raw backend field. It is present for inspection, not as a decoded reading.</summary>
    public bool IsRaw { get; }

    public CarReadingKind Kind =>
        IsRaw ? CarReadingKind.Raw
        : IsWarning ? CarReadingKind.Warning
        : IsInfo ? CarReadingKind.Info
        : CarReadingKind.Reading;

    /// <summary>A stable provider event id, when the reading carries one.</summary>
    public string? EventId { get; }

    /// <summary>The opening state from the domain enum, never parsed from an English word.</summary>
    public DomainOpeningState OpeningState { get; }

    public TyrePosition? TyrePosition { get; }

    public CarTyreWarning TyreWarningState { get; }

    public CarTyreSensor TyreSensor { get; }

    /// <summary>The central-lock state attached to a door or tailgate row, independent of its text.</summary>
    public bool? LockedState { get; }

    public bool HasWarningMetadata => TyreWarningState is
        CarTyreWarning.Low or CarTyreWarning.VeryLow or CarTyreWarning.High or CarTyreWarning.SensorFault;

    public bool HasKnownTyreState =>
        TyrePosition is not null
        && (TyreWarningState != CarTyreWarning.Unknown || HasValue);

    public string RowGlyph => Kind switch
    {
        CarReadingKind.Warning => "\uE7BA",
        CarReadingKind.Info => "\uE946",
        CarReadingKind.Raw => "\uE943",
        _ => string.Empty
    };

    public Microsoft.UI.Xaml.Visibility RowGlyphVisibility =>
        Kind == CarReadingKind.Reading
            ? Microsoft.UI.Xaml.Visibility.Collapsed
            : Microsoft.UI.Xaml.Visibility.Visible;

    public Microsoft.UI.Xaml.Visibility RowWarningGlyphVisibility =>
        Kind == CarReadingKind.Warning
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility RowInfoGlyphVisibility =>
        Kind == CarReadingKind.Info
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility RowRawGlyphVisibility =>
        Kind == CarReadingKind.Raw
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    public string ReadingStateText => Kind switch
    {
        CarReadingKind.Warning => CarPage.Text("Car.Info.RowWarning", "needs attention"),
        CarReadingKind.Info => CarPage.Text("Car.Info.RowInfo", "information"),
        CarReadingKind.Raw => CarPage.Text("Car.Info.RowRaw", "raw backend field"),
        _ => string.Empty
    };

    /// <summary>A reading the reader should look at, such as expired cover or a poor AQI.</summary>
    public bool IsWarning { get; }

    public Microsoft.UI.Xaml.Visibility WarningVisibility =>
        IsWarning ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility NormalVisibility =>
        IsWarning ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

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
        if (EventId is { } eventId)
        {
            parts.Add(CarPage.Text("Car.Info.EventId", "Event {0}", eventId));
        }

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
    /// A tyre the car reports as low, from the domain warning level only. The value text is
    /// localized copy and never decides the state.
    /// </summary>
    public bool IsLow => TyreWarningState switch
    {
        CarTyreWarning.Low or CarTyreWarning.VeryLow => true,
        _ => false
    };

    public bool NeedsTyreAttention => TyreWarningState is
        CarTyreWarning.Low or CarTyreWarning.VeryLow or CarTyreWarning.High or CarTyreWarning.SensorFault;


    /// <summary>The pressure alone for a tyre corner: the first part of the value that carries a figure.</summary>
    public string CornerValueText =>
        HasValue
            ? Value!.Split(" · ").FirstOrDefault(part => part.Any(character => char.IsDigit(character))) ?? ValueText
            : ValueText;

    /// <summary>The corner label, with the page's "low" word appended for a low tyre. Set by the page.</summary>
    public string CornerLabel { get; set; } = string.Empty;

    public Microsoft.UI.Xaml.Visibility LowVisibility =>
        NeedsTyreAttention ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility NotLowVisibility =>
        NeedsTyreAttention ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    public string AutomationNameValue =>
        string.IsNullOrEmpty(ReadingStateText)
            ? $"{Label}: {ValueText}. {DetailTextValue}"
            : $"{Label}: {ValueText}. {ReadingStateText}. {DetailTextValue}";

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

    /// <summary>
    /// The reported position, when the host supplies one. It is only placed on a card the host
    /// already admitted; the page still gates every map action on location consent.
    /// </summary>
    public double? Latitude { get; init; }

    public double? Longitude { get; init; }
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

/// <summary>One stored connectivity observation for the Car history summary.</summary>
public sealed record CarConnectivitySample(
    DateTimeOffset At,
    int? SignalBars,
    string? WakeReason,
    string? Network = null)
{
    /// <summary>A sample the car reported as 0 to 4 bars. Anything else is unknown, never zero.</summary>
    public bool IsKnown => SignalBars is >= 0 and <= 4;

    /// <summary>Zero bars is a short solid bar; an unknown sample is a shorter, faint one.</summary>
    public double BarHeight => SignalBars is >= 0 and <= 4 and { } bars ? 4 + bars * 5 : 2;

    public double BarOpacity => IsKnown ? 1 : 0.35;

    public string AutomationName => SignalBars is >= 0 and <= 4 and { } bars
        ? $"{At.ToLocalTime():g}: {bars}/4"
        : string.Format(CultureInfo.CurrentCulture,
            CarPage.Text("Parity.NoSignalAt", "{0:g}: no signal"), At.ToLocalTime());
}

/// <summary>One stored air-quality observation used for the filter-life estimate.</summary>
public sealed record CarAirQualitySample(
    DateTimeOffset At,
    int? FilterPercent,
    int? Index = null);

/// <summary>One remote command receipt projected for the Car activity card.</summary>
public sealed record CarActivityCommand(
    Hisingen.Persistence.Commands.CommandCase Command,
    DateTimeOffset IssuedAt,
    string Outcome,
    bool OutcomeUncertain);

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

    /// <summary>The reader's VIN-specific capacity and WLTP references, when entered.</summary>
    public VehicleSpecificationOverride? BatteryOverride { get; init; }

    /// <summary>Reference/equipment fields the provider reported alongside the reading.</summary>
    public string? ChargePort { get; init; }
    public IReadOnlyList<string>? ContentCodes { get; init; }
    public string? FuelType { get; init; }
    public double? FuelLevelPercent { get; init; }
    public double? AverageFuelConsumptionLPer100Km { get; init; }
    public double? AutomaticFuelConsumptionLPer100Km { get; init; }

    /// <summary>Recent stored connectivity and air-quality observations.</summary>
    public IReadOnlyList<CarConnectivitySample>? ConnectivityHistory { get; init; }
    public IReadOnlyList<CarAirQualitySample>? AirQualityHistory { get; init; }

    /// <summary>Backend fields the current decode does not understand, shown raw when supplied.</summary>
    public IReadOnlyList<string>? BatteryRawFields { get; init; }
    public IReadOnlyList<string>? AirQualityRawFields { get; init; }
    public IReadOnlyList<string>? SoftwareRawFields { get; init; }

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

    /// <summary>
    /// Whether the car reported active charging. The host derives this from the provider's
    /// charging state; the page uses it only to choose the freshness window.
    /// </summary>
    public bool IsCharging { get; init; }

    public CarInfoState ActivityState { get; init; } = CarInfoState.NotSupplied;

    /// <summary>Absolute URIs of supplied studio images, by view name. No assets are bundled here.</summary>
    public IReadOnlyDictionary<string, Uri>? StudioImages { get; init; }

    /// <summary>Recorded charging sessions the handover folder may write; location names are ignored.</summary>
    public IReadOnlyList<CarHandoverSession>? HandoverSessions { get; init; }

    /// <summary>Recorded trips the handover folder may write; coordinates are ignored.</summary>
    public IReadOnlyList<DetectedTrip>? HandoverTrips { get; init; }

    public double? OdometerKm { get; init; }
    public DateTimeOffset? LastReadingAt { get; init; }

    /// <summary>The current energy readouts the report summary names; null stays absent.</summary>
    public double? BatteryPercent { get; init; }

    public double? RangeKm { get; init; }
    public int? ChargeTargetPercent { get; init; }
    public string? ChargingStateName { get; init; }
    public string? ParkingAddress { get; init; }

    /// <summary>The provider's equipment rows, with their source, for the passport and handover pack.</summary>
    public IReadOnlyList<CarHandoverField>? EquipmentDetails { get; init; }

    public string? BatterySerial { get; init; }

    public CarInfoCard? Card(string id) =>
        Cards?.FirstOrDefault(card => string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One rendered section. Group headings are emitted by the first section of each group.</summary>
public sealed class CarInfoSection : System.ComponentModel.INotifyPropertyChanged
{
    private string actionResultText = string.Empty;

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

    public void AddRows(IEnumerable<CarInfoReading> extra)
    {
        ArgumentNullException.ThrowIfNull(extra);
        Rows = Rows.Concat(extra).ToArray();
    }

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
                    "Car.Info.RedactionWithheld", "Withheld because privacy redaction is on"),
                valueMissingMeansNotReported: false)];
    }

    public bool ShowsGroupHeading { get; set; }

    public Microsoft.UI.Xaml.Visibility GroupHeadingVisibility =>
        ShowsGroupHeading ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>
    /// The group heading in the reader's language. <see cref="Group"/> stays the stable English
    /// workflow key the ordering and exports compare against; only this text reaches the screen.
    /// </summary>
    public string GroupHeadingText => CarInfoText.GroupHeading(Group);

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// The outcome of the last action taken on this card ("Coordinates copied"), shown on the
    /// card itself so it is seen where the reader acted, not at the top of the page.
    /// </summary>
    public string ActionResultText
    {
        get => actionResultText;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(actionResultText, next, StringComparison.Ordinal))
            {
                return;
            }

            actionResultText = next;
            PropertyChanged?.Invoke(this, new(nameof(ActionResultText)));
            PropertyChanged?.Invoke(this, new(nameof(ActionResultVisibility)));
        }
    }

    public Microsoft.UI.Xaml.Visibility ActionResultVisibility =>
        actionResultText.Length > 0
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>A maps handoff, only ever supplied when the reader consented to location use.</summary>
    public Uri? Link { get; set; }

    public bool HasLink => Link is not null;

    /// <summary>
    /// The reported position for the map menu. The page only sets it when location consent is
    /// on and privacy redaction is off, so a withheld position never reaches an action.
    /// </summary>
    public double? Latitude { get; set; }

    public double? Longitude { get; set; }

    public bool HasCoordinates => Latitude is not null && Longitude is not null;

    public bool HasMapActions => HasLink || HasCoordinates;

    public string CoordinatesText => HasCoordinates
        ? string.Format(CultureInfo.InvariantCulture, "{0:0.00000}, {1:0.00000}", Latitude, Longitude)
        : string.Empty;

    /// <summary>The parking section shows its maps row even without a link, so the row can read as unavailable.</summary>
    public bool AlwaysShowLink { get; set; }

    public Microsoft.UI.Xaml.Visibility LinkVisibility =>
        HasLink || AlwaysShowLink ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public string LinkLabel { get; set; } =
        CarPage.Text("Car.Info.OpenMaps", "Open in Maps");

    public string LinkAutomationName =>
        CarPage.Text("Car.Info.OpenMapsFor", "Open maps for {0}", Title);

    public string AppleMapsLabel =>
        CarPage.Text("Car.Info.OpenAppleMaps", "Open in Apple Maps");

    public string GoogleMapsLabel =>
        CarPage.Text("Car.Info.OpenGoogleMaps", "Open in Google Maps");

    public string CopyCoordinatesLabel =>
        CarPage.Text("Car.Info.CopyCoordinates", "Copy coordinates");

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

    /// <summary>A second destination, used for the battery/air-quality history links.</summary>
    public ViewSurface? SecondaryNavigationDestination { get; set; }

    public string SecondaryNavigationLabel { get; set; } = string.Empty;

    public Microsoft.UI.Xaml.Visibility SecondaryNavigationVisibility =>
        SecondaryNavigationDestination is not null
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    public string SecondaryNavigationAutomationName =>
        string.IsNullOrWhiteSpace(SecondaryNavigationLabel)
            ? AutomationName
            : SecondaryNavigationLabel;

    /// <summary>An optional progress track, such as the HEPA filter or state of health.</summary>
    public double? ProgressValue { get; set; }

    public double ProgressBarValue => ProgressValue ?? 0d;

    public double ProgressMaximum { get; set; } = 100d;

    public string ProgressLabel { get; set; } = string.Empty;

    public Microsoft.UI.Xaml.Visibility ProgressVisibility =>
        ProgressValue is not null
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>Recent connectivity samples drawn as a small signal bar chart.</summary>
    public IReadOnlyList<CarConnectivitySample> ConnectivitySamples { get; set; } =
        Array.Empty<CarConnectivitySample>();

    /// <summary>
    /// One name for the whole signal history: its heading and the latest sample. The bars are
    /// a drawing, so they stay out of the accessibility tree instead of reading twenty stops.
    /// </summary>
    public string SignalChartAutomationName
    {
        get
        {
            var heading = CarPage.Text("ParityXaml.SignalHistory.Text", "Signal history");
            return ConnectivitySamples.Count == 0
                ? heading
                : heading + ": " + ConnectivitySamples[^1].AutomationName;
        }
    }

    public Microsoft.UI.Xaml.Visibility SignalChartVisibility =>
        ConnectivitySamples.Count >= 2
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>The heading the page draws. Exports and the jump menu keep using the catalogue title.</summary>
    public string? TitleOverride { get; set; }

    public string HeadingText => TitleOverride ?? Title;

    /// <summary>Explanation behind the section's info button. Empty when the section has none.</summary>
    public string InfoText { get; set; } = string.Empty;

    /// <summary>
    /// The info button's short accessible name. The explanation itself is the help text and the
    /// flyout, so a screen reader does not read the whole note as the button's name.
    /// </summary>
    public string InfoButtonAutomationName =>
        CarPage.Text("Car.Info.AboutSection", "About {0}", HeadingText);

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

    private bool IsOpen(string key) => Opening(key) switch
    {
        { OpeningState: DomainOpeningState.Open or DomainOpeningState.Ajar } => true,
        _ => false
    };

    /// <summary>Whether any of the keys was reported; an unreported panel never draws as closed.</summary>
    private bool ReportedAny(params string[] keys) => keys.Any(key => Opening(key) is not null);

    /// <summary>Whether any of the keys is open or ajar.</summary>
    private bool OpenAny(params string[] keys) => keys.Any(IsOpen);

    /// <summary>The accessible state for one reported panel, used by the silhouette.</summary>
    public string OpeningAutomationName(string key) => Opening(key) switch
    {
        { } row => $"{row.Label}: {row.ValueText}",
        _ => CarPage.Text("Car.Info.OpeningNotReported", "{0}: not reported", CarInfoText.PanelLabel(key))
    };

    public string DoorsSchematicAutomationName => string.Join("; ",
        Rows.Where(row => row.Key is not null)
            .Select(row => $"{row.Label}: {row.ValueText}"));

    public Microsoft.UI.Xaml.Visibility DoorsSchematicVisibility =>
        string.Equals(AnchorId, "openings", StringComparison.Ordinal)
        && Rows.Any(row => row.Key is not null)
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>
    /// The car's reported model name, set by the builder from the factory build record. The
    /// doors schematic chooses its silhouette spec from it exactly as macOS
    /// <c>VehicleOutlineSpec.spec(for:)</c> does: Polestar 3/4 own specs, everything else —
    /// including an absent name — the Polestar 2 fallback.
    /// </summary>
    public string? ModelName { get; set; }

    /// <summary>The silhouette spec this section's schematic draws for <see cref="ModelName"/>.</summary>
    internal OpeningsSchematicSpec SchematicSpec => OpeningsSchematicSpecs.ForModel(ModelName);

    /// <summary>Whether the Polestar 2 fallback drawing is this section's schematic.</summary>
    public Microsoft.UI.Xaml.Visibility Polestar2SchematicVisibility =>
        DoorsSchematicVisibility == Microsoft.UI.Xaml.Visibility.Visible
        && SchematicSpec == OpeningsSchematicSpec.Polestar2
        && !Controls.CarArtwork.IsUtilityBody(ModelName)
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>Whether the upright-tailed Volvo drawing is this section's schematic.</summary>
    public Microsoft.UI.Xaml.Visibility UtilitySchematicVisibility =>
        VisibleWhen(DoorsSchematicVisibility == Microsoft.UI.Xaml.Visibility.Visible
            && Controls.CarArtwork.IsUtilityBody(ModelName));

    /// <summary>Whether the Polestar 3 drawing is this section's schematic.</summary>
    public Microsoft.UI.Xaml.Visibility Polestar3SchematicVisibility =>
        DoorsSchematicVisibility == Microsoft.UI.Xaml.Visibility.Visible
        && SchematicSpec == OpeningsSchematicSpec.Polestar3
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>Whether the Polestar 4 drawing is this section's schematic.</summary>
    public Microsoft.UI.Xaml.Visibility Polestar4SchematicVisibility =>
        DoorsSchematicVisibility == Microsoft.UI.Xaml.Visibility.Visible
        && SchematicSpec == OpeningsSchematicSpec.Polestar4
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility FrontLeftDoorOpenVisibility => VisibleWhen(IsOpen("frontLeftDoor"));

    public Microsoft.UI.Xaml.Visibility FrontRightDoorOpenVisibility => VisibleWhen(IsOpen("frontRightDoor"));

    public Microsoft.UI.Xaml.Visibility RearLeftDoorOpenVisibility => VisibleWhen(IsOpen("rearLeftDoor"));

    public Microsoft.UI.Xaml.Visibility RearRightDoorOpenVisibility => VisibleWhen(IsOpen("rearRightDoor"));

    public Microsoft.UI.Xaml.Visibility HoodOpenVisibility => VisibleWhen(IsOpen("hood"));

    public Microsoft.UI.Xaml.Visibility TailgateOpenVisibility => VisibleWhen(IsOpen("tailgate"));

    public Microsoft.UI.Xaml.Visibility SunroofOpenVisibility => VisibleWhen(IsOpen("sunroof"));

    public Microsoft.UI.Xaml.Visibility FuelFlapOpenVisibility => VisibleWhen(IsOpen("tankLid"));

    public Microsoft.UI.Xaml.Visibility ChargeLidOpenVisibility => VisibleWhen(IsOpen("chargeLid"));

    // Zone bindings for the side-profile drawing: one profile answers for both sides of the
    // car (the macOS zone grouping), so a door or window zone draws when either side was
    // reported and takes the warning fill when either side is open. The per-key bindings
    // above stay for the rows and their tests. Windows reports no separate charge-lid key,
    // so the flap zone answers to tankLid through the fuel-flap bindings.
    public Microsoft.UI.Xaml.Visibility FrontDoorOpenVisibility =>
        VisibleWhen(OpenAny("frontLeftDoor", "frontRightDoor"));

    public Microsoft.UI.Xaml.Visibility FrontDoorReportedVisibility =>
        VisibleWhen(ReportedAny("frontLeftDoor", "frontRightDoor"));

    public Microsoft.UI.Xaml.Visibility RearDoorOpenVisibility =>
        VisibleWhen(OpenAny("rearLeftDoor", "rearRightDoor"));

    public Microsoft.UI.Xaml.Visibility RearDoorReportedVisibility =>
        VisibleWhen(ReportedAny("rearLeftDoor", "rearRightDoor"));

    public Microsoft.UI.Xaml.Visibility FrontWindowOpenVisibility =>
        VisibleWhen(OpenAny("frontLeftWindow", "frontRightWindow"));

    public Microsoft.UI.Xaml.Visibility FrontWindowReportedVisibility =>
        VisibleWhen(ReportedAny("frontLeftWindow", "frontRightWindow"));

    public Microsoft.UI.Xaml.Visibility RearWindowOpenVisibility =>
        VisibleWhen(OpenAny("rearLeftWindow", "rearRightWindow"));

    public Microsoft.UI.Xaml.Visibility RearWindowReportedVisibility =>
        VisibleWhen(ReportedAny("rearLeftWindow", "rearRightWindow"));

    public Microsoft.UI.Xaml.Visibility HoodReportedVisibility => VisibleWhen(ReportedAny("hood"));

    public Microsoft.UI.Xaml.Visibility TailgateReportedVisibility => VisibleWhen(ReportedAny("tailgate"));

    public Microsoft.UI.Xaml.Visibility SunroofReportedVisibility => VisibleWhen(ReportedAny("sunroof"));

    public Microsoft.UI.Xaml.Visibility FuelFlapReportedVisibility => VisibleWhen(ReportedAny("tankLid"));


    private static Microsoft.UI.Xaml.Visibility VisibleWhen(bool visible) =>
        visible ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>Tyres with left and right corners are drawn as a schematic around a top-view outline.</summary>
    public IReadOnlyList<CarInfoReading> LeftTyres =>
        string.Equals(AnchorId, "tyres", StringComparison.Ordinal)
            ? Rows.Where(row => row.TyrePosition is TyrePosition.FrontLeft or TyrePosition.RearLeft
                || (row.TyrePosition is null
                    && row.Label.Contains("left", StringComparison.OrdinalIgnoreCase))).ToArray()
            : Array.Empty<CarInfoReading>();

    public IReadOnlyList<CarInfoReading> RightTyres =>
        string.Equals(AnchorId, "tyres", StringComparison.Ordinal)
            ? Rows.Where(row => row.TyrePosition is TyrePosition.FrontRight or TyrePosition.RearRight
                || (row.TyrePosition is null
                    && row.Label.Contains("right", StringComparison.OrdinalIgnoreCase))).ToArray()
            : Array.Empty<CarInfoReading>();

    public Microsoft.UI.Xaml.Visibility TyreSchematicVisibility =>
        LeftTyres.Count > 0 && RightTyres.Count > 0
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>
    /// True when the car reports warning levels but no numeric pressure. The page then names the
    /// card as indirect TPMS and explains that an unflagged tyre is not a measured all-clear.
    /// </summary>
    public bool TyreUsesInferredWarnings =>
        string.Equals(AnchorId, "tyres", StringComparison.Ordinal)
        && Rows.Any(row => row.TyreSensor == CarTyreSensor.Inferred)
        && !Rows.Any(row => row.TyreSensor == CarTyreSensor.Measured);

    public string TyreSensorNote => TyreUsesInferredWarnings
        ? CarPage.Text(
            "Car.Info.TyreItpmsNote",
            "This vehicle's indirect TPMS reports a warning level per tyre, not an exact pressure. An unflagged tyre means no issue was detected at the last check.")
        : string.Empty;

    public Microsoft.UI.Xaml.Visibility TyreSensorNoteVisibility =>
        TyreUsesInferredWarnings
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>One corner of the tyre schematic: the reading whose domain position names that wheel, if any.</summary>
    private IReadOnlyList<CarInfoReading> TyreCorner(TyrePosition position) =>
        string.Equals(AnchorId, "tyres", StringComparison.Ordinal)
            ? Rows.Where(row => row.TyrePosition == position
                || (row.TyrePosition is null && row.Label.Contains(PositionWord(position), StringComparison.OrdinalIgnoreCase)))
                .Take(1).ToArray()
            : Array.Empty<CarInfoReading>();

    public IReadOnlyList<CarInfoReading> FrontLeftTyres => TyreCorner(TyrePosition.FrontLeft);

    public IReadOnlyList<CarInfoReading> RearLeftTyres => TyreCorner(TyrePosition.RearLeft);

    public IReadOnlyList<CarInfoReading> FrontRightTyres => TyreCorner(TyrePosition.FrontRight);

    public IReadOnlyList<CarInfoReading> RearRightTyres => TyreCorner(TyrePosition.RearRight);

    public string TyreCornerAutomationName(TyrePosition position) =>
        TyreCorner(position).FirstOrDefault() is { } row
            ? $"{row.Label}: {row.ValueText}"
            : CarPage.Text("Car.Info.TyreNotReported", "{0}: not reported", PositionWord(position));

    public string TyreSchematicAutomationName => string.Join("; ",
        new[] { TyrePosition.FrontLeft, TyrePosition.FrontRight, TyrePosition.RearLeft, TyrePosition.RearRight }
            .Select(TyreCornerAutomationName));

    public string FrontLeftAutomationName => TyreCornerAutomationName(TyrePosition.FrontLeft);

    public string FrontRightAutomationName => TyreCornerAutomationName(TyrePosition.FrontRight);

    public string RearLeftAutomationName => TyreCornerAutomationName(TyrePosition.RearLeft);

    public string RearRightAutomationName => TyreCornerAutomationName(TyrePosition.RearRight);

    private static string PositionWord(TyrePosition position) => position switch
    {
        TyrePosition.FrontLeft => "front left",
        TyrePosition.FrontRight => "front right",
        TyrePosition.RearLeft => "rear left",
        _ => "rear right"
    };

    /// <summary>The wheel marks in the schematic take the warning colour only where the car reports a tyre warning.</summary>
    public Microsoft.UI.Xaml.Visibility FrontLeftLowVisibility => LowWheel(FrontLeftTyres);

    public Microsoft.UI.Xaml.Visibility RearLeftLowVisibility => LowWheel(RearLeftTyres);

    public Microsoft.UI.Xaml.Visibility FrontRightLowVisibility => LowWheel(FrontRightTyres);

    public Microsoft.UI.Xaml.Visibility RearRightLowVisibility => LowWheel(RearRightTyres);

    private static Microsoft.UI.Xaml.Visibility LowWheel(IReadOnlyList<CarInfoReading> corner) =>
        corner.Any(row => row.NeedsTyreAttention) ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>The warning mark on the heading shows only when a tyre is reported low or faulted.</summary>
    public Microsoft.UI.Xaml.Visibility TyreWarningVisibility =>
        string.Equals(AnchorId, "tyres", StringComparison.Ordinal)
        && Rows.Any(row => row.NeedsTyreAttention)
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
