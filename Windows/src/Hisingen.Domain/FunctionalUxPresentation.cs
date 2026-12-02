using System.Security.Cryptography;
using System.Text;

namespace Hisingen.Domain;

public static class FunctionalUxSectionIds
{
    public const string Identity = "identity";
    public const string FactoryPassport = "factory-passport";
    public const string ChargingHistory = "charging-history";
    public const string MonthlyCharging = "monthly-charging";
    public const string Efficiency = "efficiency";
    public const string Distance = "distance";
    public const string DrivingPatterns = "driving-patterns";
}

/// <summary>
/// Shared presentation decisions that keep Windows from turning a missing capability or reading
/// into an actionable control.
/// </summary>
public static class FunctionalUxPresentation
{
    public static CarIdentityProjection ProjectCarIdentity(
        bool canExposeIdentity,
        bool redact,
        string? modelName,
        string? modelYear,
        string? registration,
        string? vin)
    {
        if (!canExposeIdentity)
        {
            return CarIdentityProjection.Hidden;
        }

        var model = modelName?.Trim() ?? string.Empty;
        var year = modelYear?.Trim() ?? string.Empty;
        var identifier = vin?.Trim() ?? string.Empty;
        return new CarIdentityProjection(
            model,
            year,
            redact ? string.Empty : registration?.Trim() ?? string.Empty,
            redact ? string.Empty : identifier,
            MaskedVin(identifier, redact));
    }

    private static string MaskedVin(string vin, bool redact)
    {
        if (redact || vin.Length < 12)
        {
            return redact ? string.Empty : vin;
        }

        return vin[..5] + "••••••••" + vin[^4..];
    }

    public static bool IsCarIdentitySection(string? anchorId) =>
        anchorId is FunctionalUxSectionIds.Identity
            or FunctionalUxSectionIds.FactoryPassport;

    public static bool CanExposeCarIdentity(
        bool hasContent,
        SpecificationAvailabilityVerdict verdict) =>
        hasContent && verdict.IsRenderable;

    public static bool IsCarSpecificationSupported(
        SpecificationCategory category,
        bool fallbackSupported,
        IReadOnlySet<SpecificationCategory>? supportedCategories) =>
        supportedCategories?.Contains(category) ?? fallbackSupported;

    public static SpecificationAvailabilityVerdict EvaluateCarSpecification(
        SpecificationCategory category,
        bool featureEnabled,
        bool providerReported,
        bool cached,
        bool signedIn,
        bool fallbackSupported,
        IReadOnlySet<SpecificationCategory>? supportedCategories)
    {
        var supported = IsCarSpecificationSupported(
            category, fallbackSupported, supportedCategories);
        return new(
            category,
            SpecificationAvailability.Evaluate(
                category,
                featureEnabled,
                providerReported,
                cached,
                signedIn,
                supported));
    }

    public static IReadOnlyList<T> AdmitCarIdentityRows<T>(
        SpecificationAvailabilityVerdict verdict,
        IEnumerable<T> rows,
        Func<T, bool> isPrivate,
        bool redact)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(isPrivate);
        if (!verdict.IsRenderable)
        {
            return [];
        }

        return [.. rows.Where(row => !redact || !isPrivate(row))];
    }

    public static bool IsHistoryChartVisible(
        HistoryGroup group,
        string stableSectionId,
        bool hasData) =>
        hasData && group.Contains(stableSectionId);

    public static IReadOnlyList<T> FilterHistoryRange<T>(
        IEnumerable<T> source,
        HistoryRange range,
        Func<T, DateTimeOffset> timestamp)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(timestamp);
        return [.. source.Where(item => range.Contains(timestamp(item)))];
    }

    public static bool CanPairHomeCharger(
        bool handlerAvailable,
        bool hasCharger,
        bool mappingUsable,
        bool pending) =>
        handlerAvailable && hasCharger && mappingUsable && !pending;

    public static async Task<T> AwaitSettingsOperation<T>(
        Task<T> operation,
        TimeSpan statusTimeout,
        Action statusStillPending,
        Func<TimeSpan, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(statusStillPending);
        if (statusTimeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(statusTimeout));
        }

        if (!operation.IsCompleted)
        {
            var timer = (delay ?? Task.Delay)(statusTimeout);
            await Task.WhenAny(operation, timer);
            if (!operation.IsCompleted)
            {
                statusStillPending();
            }
        }

        return await operation;
    }

    public static string RedactedAccountDiscriminator(string provider, string accountId)
    {
        var input = Encoding.UTF8.GetBytes(
            (provider ?? string.Empty) + "\0" + (accountId ?? string.Empty));
        return Convert.ToHexString(SHA256.HashData(input).AsSpan(0, 4));
    }

    public static FunctionalUxReadoutCompleteness ClassifyReadouts(
        IEnumerable<bool> expectedReadings)
    {
        ArgumentNullException.ThrowIfNull(expectedReadings);
        var any = false;
        var all = true;
        foreach (var hasReading in expectedReadings)
        {
            any |= hasReading;
            all &= hasReading;
        }

        return !any
            ? FunctionalUxReadoutCompleteness.None
            : all
                ? FunctionalUxReadoutCompleteness.Complete
                : FunctionalUxReadoutCompleteness.Partial;
    }

    public static IReadOnlyList<NowQuickControl> VisibleNowControls(
        IEnumerable<NowQuickControl> chosen,
        IReadOnlySet<NowFeatureFlag> enabledFeatures,
        bool hasElectricRange,
        IReadOnlySet<NowCapability> capabilities,
        bool supportsTrunkControl)
    {
        var selected = chosen.ToHashSet();
        return NowQuickControls.Applicable(
                NowQuickControls.All.Where(selected.Contains),
                enabledFeatures,
                hasElectricRange,
                capabilities,
                supportsTrunkControl)
            .ToArray();
    }

    public static bool ShowsEnergyHero(
        NowVehicleContext? vehicle,
        bool hasBatteryReading,
        bool hasRangeReading) =>
        vehicle is { HasElectricRange: true } || hasBatteryReading || hasRangeReading;
}

public enum FunctionalUxReadoutCompleteness
{
    None,
    Partial,
    Complete
}

public sealed record CarIdentityProjection(
    string ModelName,
    string ModelYear,
    string Registration,
    string Vin,
    string DisplayVin)
{
    public static CarIdentityProjection Hidden { get; } = new(
        string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
}
