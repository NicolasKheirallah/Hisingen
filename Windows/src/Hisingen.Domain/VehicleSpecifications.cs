using System.Globalization;

namespace Hisingen.Domain;

/// <summary>
/// The specification groups of the Car tab. Values are explicit so adding a group cannot
/// renumber the ones already persisted; display order lives in <see cref="SpecificationCategories"/>.
/// </summary>
public enum SpecificationCategory
{
    Identity = 1,
    Parking = 2,
    Openings = 3,
    Tyres = 4,
    Fluids = 5,
    Lighting = 6,
    Powertrain = 7,
    Exterior = 8,
    Interior = 9,
    Connectivity = 10,
    Service = 11,
    Warranty = 12,
    Ota = 13,
    Capabilities = 14,
    TimestampDetails = 15
}

/// <summary>The one display order shared by the filter, the jump menu and the render loop.</summary>
public static class SpecificationCategories
{
    private static readonly SpecificationCategory[] Ordered =
    [
        SpecificationCategory.Identity,
        SpecificationCategory.Parking,
        SpecificationCategory.Openings,
        SpecificationCategory.Tyres,
        SpecificationCategory.Fluids,
        SpecificationCategory.Lighting,
        SpecificationCategory.Powertrain,
        SpecificationCategory.Exterior,
        SpecificationCategory.Interior,
        SpecificationCategory.Connectivity,
        SpecificationCategory.Service,
        SpecificationCategory.Warranty,
        SpecificationCategory.Ota,
        SpecificationCategory.Capabilities,
        SpecificationCategory.TimestampDetails
    ];

    public static IReadOnlyList<SpecificationCategory> InDisplayOrder => Ordered;

    /// <summary>-1 for a category that is not in the catalog; never a rendered position.</summary>
    public static int DisplayIndex(this SpecificationCategory category) => Array.IndexOf(Ordered, category);

    public static bool IsKnown(this SpecificationCategory category) => category.DisplayIndex() >= 0;
}

/// <summary>
/// One entry in the section-jump menu. <paramref name="AnchorId"/> is the scroll target;
/// <paramref name="CompositionItemId"/> ties it to the upstream tab-card identity.
/// </summary>
public readonly record struct SpecificationSection(
    SpecificationCategory Category,
    string AnchorId,
    string Title,
    string CompositionItemId);

/// <summary>Section inventory and the stable anchors the native jump menu scrolls to.</summary>
public static class SpecificationCatalog
{
    private static readonly SpecificationSection[] Entries =
    [
        new(SpecificationCategory.Identity, "identity", "Factory Build & Identity", "info-factory-build"),
        new(SpecificationCategory.Parking, "parking", "Parking Location", "info-location"),
        new(SpecificationCategory.Openings, "openings", "Doors & Openings", "info-doors"),
        new(SpecificationCategory.Tyres, "tyres", "Tyres", "info-tyres"),
        new(SpecificationCategory.Fluids, "fluids", "Fluids", "info-fluids"),
        new(SpecificationCategory.Lighting, "lighting", "Lighting", "info-fluids"),
        new(SpecificationCategory.Powertrain, "powertrain", "Powertrain & Specs", "info-powertrain"),
        new(SpecificationCategory.Exterior, "exterior", "Exterior & Styling", "info-exterior"),
        new(SpecificationCategory.Interior, "interior", "Interior & Cabin", "info-interior"),
        new(SpecificationCategory.Connectivity, "connectivity", "Connectivity & Wake", "info-connectivity"),
        new(SpecificationCategory.Service, "service", "Service Schedule", "info-service"),
        new(SpecificationCategory.Warranty, "warranty", "Warranty & Protection", "info-warranty"),
        new(SpecificationCategory.Ota, "ota", "Software & Updates", "info-software"),
        new(SpecificationCategory.Capabilities, "capabilities", "Vehicle Capabilities", "info-capabilities"),
        new(SpecificationCategory.TimestampDetails, "timestamp-details", "Reading Freshness", "info-freshness")
    ];

    /// <summary>Sections in the same order as <see cref="SpecificationCategories.InDisplayOrder"/>.</summary>
    public static IReadOnlyList<SpecificationSection> Sections => Entries;

    public static SpecificationSection? For(SpecificationCategory category)
    {
        foreach (var section in Entries)
        {
            if (section.Category == category)
            {
                return section;
            }
        }

        return null;
    }

    public static SpecificationSection? ForAnchor(string? anchorId)
    {
        if (string.IsNullOrEmpty(anchorId))
        {
            return null;
        }

        foreach (var section in Entries)
        {
            if (string.Equals(section.AnchorId, anchorId, StringComparison.Ordinal))
            {
                return section;
            }
        }

        return null;
    }
}

/// <summary>
/// Stable gate outcomes. Values start at one so an uninitialised default is never a valid
/// verdict, and no outcome is a numeric stand-in for a missing reading.
/// </summary>
public enum SpecificationAvailabilityCode
{
    Available = 1,
    Cached = 2,
    NotReported = 3,
    SwitchedOff = 4,
    NotSignedIn = 5,
    NotSupported = 6
}

public static class SpecificationAvailabilityCodes
{
    /// <summary>Locale-independent token for logging and persisted diagnostics.</summary>
    public static string Text(this SpecificationAvailabilityCode code) => code switch
    {
        SpecificationAvailabilityCode.Available => "available",
        SpecificationAvailabilityCode.Cached => "cached",
        SpecificationAvailabilityCode.NotReported => "not-reported",
        SpecificationAvailabilityCode.SwitchedOff => "switched-off",
        SpecificationAvailabilityCode.NotSignedIn => "not-signed-in",
        SpecificationAvailabilityCode.NotSupported => "not-supported",
        _ => "not-reported"
    };
}

/// <summary>A category together with the verdict that explains why it can or cannot be drawn.</summary>
public readonly record struct SpecificationAvailabilityVerdict(
    SpecificationCategory Category,
    SpecificationAvailabilityCode Code)
{
    /// <summary>Only a reported or clearly labelled cached observation may carry a value.</summary>
    public bool IsRenderable => Code is SpecificationAvailabilityCode.Available or SpecificationAvailabilityCode.Cached;

    public bool IsUnavailable => !IsRenderable;

    public string CodeText => Code.Text();
}

/// <summary>
/// Gate evaluation for specification rows. The most restrictive gate wins, in the order
/// sign-in, feature, capability, cached observation, then the provider's own report.
/// </summary>
public static class SpecificationAvailability
{
    public static SpecificationAvailabilityCode Evaluate(
        SpecificationCategory category,
        bool featureEnabled,
        bool providerReported,
        bool cached,
        bool signedIn)
        => Evaluate(category, featureEnabled, providerReported, cached, signedIn, true);

    /// <summary>
    /// The extra <paramref name="supported"/> gate represents an explicit provider capability
    /// answer. A category outside the catalog is unsupported even when every flag is permissive.
    /// </summary>
    public static SpecificationAvailabilityCode Evaluate(
        SpecificationCategory category,
        bool featureEnabled,
        bool providerReported,
        bool cached,
        bool signedIn,
        bool supported)
    {
        if (!signedIn)
        {
            return SpecificationAvailabilityCode.NotSignedIn;
        }

        if (!featureEnabled)
        {
            return SpecificationAvailabilityCode.SwitchedOff;
        }

        // An unknown category or an explicit capability refusal is reported before any
        // observation is considered, so neither can turn into a zero or a false reading.
        if (!category.IsKnown() || !supported)
        {
            return SpecificationAvailabilityCode.NotSupported;
        }

        if (cached)
        {
            return SpecificationAvailabilityCode.Cached;
        }

        return providerReported ? SpecificationAvailabilityCode.Available : SpecificationAvailabilityCode.NotReported;
    }

    public static SpecificationAvailabilityVerdict EvaluateVerdict(
        SpecificationCategory category,
        bool featureEnabled,
        bool providerReported,
        bool cached,
        bool signedIn)
        => new(category, Evaluate(category, featureEnabled, providerReported, cached, signedIn));
}

/// <summary>Which service answered a reading, named as the reader sees it.</summary>
public enum SpecificationSource
{
    Unknown = 0,
    PolestarGraphQL = 1,
    PolestarCloud = 2,
    PolestarPortal = 3,
    LiveStream = 4,
    WeatherService = 5,
    VolvoCloud = 6
}

public static class SpecificationSources
{
    public static string DisplayName(this SpecificationSource source) => source switch
    {
        SpecificationSource.PolestarGraphQL => "Polestar GraphQL",
        SpecificationSource.PolestarCloud => "Polestar cloud",
        SpecificationSource.PolestarPortal => "Polestar portal",
        SpecificationSource.LiveStream => "Live stream",
        SpecificationSource.WeatherService => "Weather service",
        SpecificationSource.VolvoCloud => "Volvo cloud",
        _ => "Unknown"
    };

    /// <summary>Short word for a freshness row; unknown transport stays silent.</summary>
    public static string? ReadoutWord(this SpecificationSource source) => source switch
    {
        SpecificationSource.PolestarGraphQL => "App",
        SpecificationSource.PolestarCloud => "gRPC",
        SpecificationSource.PolestarPortal => "Portal",
        SpecificationSource.LiveStream => "Live",
        SpecificationSource.WeatherService => "Weather",
        SpecificationSource.VolvoCloud => "Volvo",
        _ => null
    };
}

/// <summary>How a specification value was obtained. Absence is unknown, never a value.</summary>
public enum SpecificationProvenance
{
    Unknown = 0,
    Raw = 1,
    Cached = 2
}

public static class SpecificationProvenances
{
    public static string Label(this SpecificationProvenance provenance) => provenance switch
    {
        SpecificationProvenance.Raw => "Reported",
        SpecificationProvenance.Cached => "Offline copy",
        _ => "Unknown"
    };
}

/// <summary>One reading's age, queue time and provenance, resolved at a fixed instant.</summary>
public readonly record struct SpecificationTimestampDetails(
    DateTimeOffset ReportedAt,
    TimeSpan Age,
    int? IngestLagMinutes,
    string? SourceWord,
    string ProvenanceLabel,
    string? EventId = null)
{
    /// <summary>Whole minutes of age with a floor at zero, so clock skew cannot read negative.</summary>
    public string RelativeAgeText => $"{Math.Max(0, (int)Age.TotalMinutes)}m ago";

    /// <summary>The clock time the car reported, formatted with the reader's culture.</summary>
    public string ReportedClockText =>
        ReportedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    /// <summary>Relative age and the exact clock time, never one without the other.</summary>
    public string AgeText => $"{RelativeAgeText} · {ReportedClockText}";
}

/// <summary>A single observation: when the car reported it, when it arrived, and from where.</summary>
public readonly record struct SpecificationObservation(
    DateTimeOffset ReportedAt,
    DateTimeOffset? ReceivedAt = null,
    SpecificationSource Source = SpecificationSource.Unknown,
    bool IsCached = false,
    string? EventId = null)
{
    private static readonly TimeSpan IngestVisibility = TimeSpan.FromSeconds(60);

    public SpecificationProvenance Provenance =>
        IsCached ? SpecificationProvenance.Cached
        : Source == SpecificationSource.Unknown ? SpecificationProvenance.Unknown
        : SpecificationProvenance.Raw;

    /// <summary>Portal queue time in whole minutes, only when it is large enough to explain a lag.</summary>
    public int? IngestLagMinutes
    {
        get
        {
            if (ReceivedAt is not { } received)
            {
                return null;
            }

            var delay = received - ReportedAt;
            return delay >= IngestVisibility ? Math.Max(1, (int)delay.TotalMinutes) : null;
        }
    }

    public SpecificationTimestampDetails Details(DateTimeOffset now)
    {
        // The default transport and an unknown one stay silent rather than repeating on every row.
        var source = Source is SpecificationSource.Unknown or SpecificationSource.PolestarGraphQL
            ? null
            : Source.ReadoutWord();
        return new SpecificationTimestampDetails(ReportedAt, now - ReportedAt, IngestLagMinutes,
            source, Provenance.Label(), EventId);
    }
}

/// <summary>
/// A snapshot of the raw and cached observations behind the specification cards. Missing
/// timestamps are left out entirely; a missing date is not a zero-valued date.
/// </summary>
public sealed record VehicleSpecifications(
    string Vin,
    DateTimeOffset FetchedAt,
    IReadOnlyDictionary<SpecificationCategory, SpecificationObservation> Observations,
    DateTimeOffset? VehicleReportedAt = null,
    bool IsCached = false,
    bool ServedByFallback = false,
    IReadOnlyList<string>? DataWarnings = null)
{
    public bool HasReportedDates => Observations.Count > 0;

    public SpecificationObservation? Observation(SpecificationCategory category) =>
        Observations.TryGetValue(category, out var observation) ? observation : null;

    public DateTimeOffset? ReportedAt(SpecificationCategory category) => Observation(category)?.ReportedAt;

    public SpecificationSource SourceFor(SpecificationCategory category) =>
        Observation(category)?.Source ?? SpecificationSource.Unknown;

    /// <summary>A snapshot-level offline copy labels even an observation without its own flag.</summary>
    public SpecificationProvenance Provenance(SpecificationCategory category) =>
        Observation(category)?.Provenance ?? (IsCached ? SpecificationProvenance.Cached : SpecificationProvenance.Unknown);

    public string ProvenanceLabel(SpecificationCategory category) => Provenance(category).Label();

    public SpecificationTimestampDetails? TimestampDetails(SpecificationCategory category, DateTimeOffset now) =>
        Observation(category)?.Details(now);
}

/// <summary>Factory identity, with the build week and age derived only from a reported date.</summary>
public sealed record FactoryBuild(
    string Vin,
    string? ModelName = null,
    string? ModelYear = null,
    string? RegistrationNumber = null,
    string? InternalVehicleIdentifier = null,
    string? FactorySpecificationCode = null,
    string? StructureWeek = null,
    DateTimeOffset? BuildDate = null,
    string? Market = null,
    string? ExteriorColour = null,
    string? Upholstery = null,
    int? NumberOfSeats = null,
    string? DriveType = null,
    double? EnginePowerKw = null,
    string? Gearbox = null,
    double? GrossWeightKg = null,
    string? SoftwareVersion = null,
    string? FuelType = null,
    string? SteeringOrientation = null)
{
    /// <summary>ISO week from the dated build record; otherwise the raw structure week, if any.</summary>
    public string? BuildWeekLabel => BuildDate is { } date
        ? $"{ISOWeek.GetYear(date.UtcDateTime):D4}-W{ISOWeek.GetWeekOfYear(date.UtcDateTime):D2}"
        : StructureWeek;

    /// <summary>Whole days since the build date. Null when no build date was reported.</summary>
    public int? AgeDaysAt(DateTimeOffset now) =>
        BuildDate is { } date ? (int)Math.Floor((now - date).TotalDays) : null;

    public bool HasIdentity => !string.IsNullOrWhiteSpace(Vin) || !string.IsNullOrWhiteSpace(ModelName);
}

/// <summary>Warranty coverage states. Unknown is distinct from expired and from covered.</summary>
public enum WarrantyCoverage
{
    Unknown = 1,
    Covered = 2,
    Expired = 3
}

public static class WarrantyCoverages
{
    /// <summary>A missing end date is unknown coverage, never an expired or covered claim.</summary>
    public static WarrantyCoverage From(DateTimeOffset? validUntil, DateTimeOffset at) =>
        validUntil is not { } date ? WarrantyCoverage.Unknown
        : at <= date ? WarrantyCoverage.Covered
        : WarrantyCoverage.Expired;

    /// <summary>Two independent limits cover only when both do, and stay unknown if either is.</summary>
    public static WarrantyCoverage Combine(WarrantyCoverage date, WarrantyCoverage distance)
    {
        if (date == WarrantyCoverage.Unknown || distance == WarrantyCoverage.Unknown)
        {
            return WarrantyCoverage.Unknown;
        }

        return date == WarrantyCoverage.Covered && distance == WarrantyCoverage.Covered
            ? WarrantyCoverage.Covered
            : WarrantyCoverage.Expired;
    }
}

/// <summary>Warranty dates and distance limits, with the arithmetic used by the coverage rows.</summary>
public sealed record Warranty(
    string? PlanName = null,
    string? Status = null,
    DateTimeOffset? FactoryValidUntil = null,
    DateTimeOffset? BatteryValidUntil = null,
    int? BatteryLimitKm = null,
    DateTimeOffset? RoadsideValidUntil = null,
    bool? IncludedMaintenance = null,
    DateTimeOffset? CorrosionValidUntil = null,
    DateTimeOffset? DigitalServicesValidUntil = null,
    string? AssistanceContact = null,
    DateTimeOffset? InServiceDate = null,
    double? OdometerKm = null)
{
    public WarrantyCoverage FactoryCoverage(DateTimeOffset at) => WarrantyCoverages.From(FactoryValidUntil, at);

    public WarrantyCoverage CorrosionCoverage(DateTimeOffset at) => WarrantyCoverages.From(CorrosionValidUntil, at);

    public WarrantyCoverage RoadsideCoverage(DateTimeOffset at) => WarrantyCoverages.From(RoadsideValidUntil, at);

    public WarrantyCoverage DigitalServicesCoverage(DateTimeOffset at) =>
        WarrantyCoverages.From(DigitalServicesValidUntil, at);

    public WarrantyCoverage BatteryDateCoverage(DateTimeOffset at) => WarrantyCoverages.From(BatteryValidUntil, at);

    /// <summary>Distance cover is unknown until both the limit and an odometer reading exist.</summary>
    public WarrantyCoverage BatteryDistanceCoverage =>
        BatteryLimitKm is not { } limit || OdometerKm is not { } odometer
            ? WarrantyCoverage.Unknown
            : odometer < limit ? WarrantyCoverage.Covered : WarrantyCoverage.Expired;

    public WarrantyCoverage BatteryCoverage(DateTimeOffset at) =>
        WarrantyCoverages.Combine(BatteryDateCoverage(at), BatteryDistanceCoverage);

    /// <summary>Non-negative remaining distance; null instead of a zero placeholder when unknown.</summary>
    public double? BatteryKilometresRemaining =>
        BatteryLimitKm is { } limit && OdometerKm is { } odometer
            ? Math.Max(0, limit - odometer)
            : null;

    /// <summary>When the distance limit is reached at the observed pace, if that pace is known.</summary>
    public DateTimeOffset? BatteryDistanceLimitDate(DateTimeOffset now, double? kmPerDay) =>
        BatteryKilometresRemaining is { } remaining && kmPerDay is > 0
            ? now.AddDays(remaining / kmPerDay.Value)
            : null;

    /// <summary>Whether distance runs out before the battery date; null when no pace is known.</summary>
    public bool? BatteryDistanceRunsOutFirst(DateTimeOffset now, double? kmPerDay)
    {
        var distanceDate = BatteryDistanceLimitDate(now, kmPerDay);
        if (distanceDate is not { } reached)
        {
            return null;
        }

        return BatteryValidUntil is { } date ? reached < date : true;
    }
}

/// <summary>One odometer point used to estimate the rate at which service distance is consumed.</summary>
public readonly record struct ServiceOdometerSample(DateTimeOffset Timestamp, double OdometerKm);

/// <summary>A service date forecast with the rate it was derived from.</summary>
public readonly record struct ServiceForecast(DateTimeOffset DueDate, double KilometresPerDay);

/// <summary>Service countdown and the local forecast built from recent odometer samples.</summary>
public sealed record Service(
    int? DaysToService = null,
    int? DistanceToServiceKm = null,
    int? EngineHoursToService = null,
    string? PreferredWorkshopName = null,
    string? PreferredWorkshopId = null,
    string? Trigger = null)
{
    public static readonly TimeSpan ForecastWindow = TimeSpan.FromDays(30);
    public static readonly TimeSpan MinimumSampleSpan = TimeSpan.FromDays(7);

    /// <summary>The warning threshold used by the service row: strictly fewer than thirty days.</summary>
    public bool IsDueSoon(int thresholdDays = 30) => DaysToService is { } days && days < thresholdDays;

    /// <summary>The vehicle's own countdown as a date; no countdown means no invented date.</summary>
    public DateTimeOffset? DueDateFromDays(DateTimeOffset now) =>
        DaysToService is { } days && days > 0 ? now.AddDays(days) : null;

    public ServiceForecast? Forecast(IReadOnlyList<ServiceOdometerSample> samples, DateTimeOffset now) =>
        EstimateForecast(DistanceToServiceKm, DaysToService, samples, now);

    /// <summary>
    /// Distance remaining divided by the observed 30-day rate, capped by the vehicle's own day
    /// countdown. Without both a positive distance and a week of driving there is no forecast.
    /// </summary>
    public static ServiceForecast? EstimateForecast(
        int? distanceToServiceKm,
        int? daysToService,
        IReadOnlyList<ServiceOdometerSample> samples,
        DateTimeOffset now)
    {
        if (distanceToServiceKm is not { } remaining || remaining <= 0)
        {
            return null;
        }

        var windowStart = now - ForecastWindow;
        var points = samples
            .Where(sample => sample.Timestamp >= windowStart && sample.Timestamp <= now)
            .OrderBy(sample => sample.Timestamp)
            .ToArray();
        if (points.Length < 2)
        {
            return null;
        }

        var first = points[0];
        var last = points[^1];
        var span = last.Timestamp - first.Timestamp;
        if (span < MinimumSampleSpan)
        {
            return null;
        }

        var drivenKm = last.OdometerKm - first.OdometerKm;
        if (drivenKm <= 0)
        {
            return null;
        }

        var kmPerDay = drivenKm / span.TotalDays;
        var dueDate = now.AddDays(remaining / kmPerDay);
        if (daysToService is { } days && days > 0)
        {
            var vehicleDate = now.AddDays(days);
            if (vehicleDate < dueDate)
            {
                dueDate = vehicleDate;
            }
        }

        return new ServiceForecast(dueDate, kmPerDay);
    }
}
