using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Refresh;

/// <summary>
/// Production adapter over a host-supplied Volvo provider. A null provider means there is no
/// signed-in Volvo session: discovery lists no cars and telemetry returns an empty snapshot
/// whose every known key is missing. No vehicle, reading or zero is ever invented, and no
/// grant or capability decision is made here; the router and authority own those.
/// </summary>
public sealed class VolvoProviderAdapter : IProviderAdapter
{
    /// <summary>The keys the provider can answer. A sessionless read names all of them as
    /// missing so the coordinator reports Partial rather than a fabricated Fresh zero.</summary>
    private static readonly string[] MissingReadingKeys =
    [
        VolvoProvider.BatteryChargeLevelKey,
        VolvoProvider.ElectricRangeKey,
        VolvoProvider.ChargingPowerKey,
        VolvoProvider.ChargingCurrentLimitKey,
        VolvoProvider.TargetChargeLevelKey,
        VolvoProvider.EstimatedChargingTimeKey,
        VolvoProvider.OdometerKey,
        VolvoProvider.FuelLevelKey,
        VolvoProvider.SpeedKey
    ];

    private readonly VolvoProvider? provider;
    private readonly Action<Exception>? report;
    private readonly Func<IReadOnlySet<string>>? nowFeatures;

    public VolvoProviderAdapter(
        VolvoProvider? provider, Func<IReadOnlySet<string>>? nowFeatures = null, Action<Exception>? report = null)
    {
        this.provider = provider;
        this.report = report;
        this.nowFeatures = nowFeatures;
    }

    public string Name => ProviderRegistry.VolvoProviderName;

    /// <summary>Lists only VINs the provider actually reported. A VIN reported by two accounts or
    /// providers is still two cars; the registry owns that separation.</summary>
    public async Task<IReadOnlyList<FleetVehicle>> DiscoverAsync(
        string accountId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        cancellationToken.ThrowIfCancellationRequested();
        if (provider is null)
        {
            return [];
        }

        var discovered = await provider
            .DiscoverAsync(new VolvoRequestScope(accountId), cancellationToken)
            .ConfigureAwait(false);

        return [.. discovered
            .Where(vehicle => !string.IsNullOrWhiteSpace(vehicle.Vin))
            .Select(vehicle => new FleetVehicle(
                Name, accountId, vehicle.Vin.Trim(), Label(vehicle), vehicle.Powertrain,
                new FactoryBuild(vehicle.Vin.Trim(), ModelName: Label(vehicle),
                    ModelYear: vehicle.ModelYear?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ExteriorColour: vehicle.ExteriorColour, Upholstery: vehicle.Upholstery,
                    NumberOfSeats: vehicle.NumberOfSeats, DriveType: vehicle.DriveType,
                    EnginePowerKw: vehicle.EnginePowerKw, Gearbox: vehicle.Gearbox,
                    GrossWeightKg: vehicle.GrossWeightKg,
                    FuelType: vehicle.FuelType, SteeringOrientation: vehicle.SteeringOrientation),
                reportedBatteryCapacityKwh: vehicle.ReportedBatteryCapacityKwh)
            {
                VolvoCapabilities = vehicle.Capabilities,
                ExteriorImageUri = HttpsUri(vehicle.ExteriorImageUrl),
                InteriorImageUri = HttpsUri(vehicle.InteriorImageUrl),
                NumberOfDoors = vehicle.NumberOfDoors
            })];
    }

    public async Task<ReadingSnapshot> ReadTelemetryAsync(
        TripHistoryScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        if (provider is null)
        {
            return EmptySnapshot();
        }

        var request = new VolvoRequestScope(scope.AccountId, scope.Vin);
        try
        {
            var reading = await provider.ReadTelemetryDetailedAsync(request, cancellationToken, nowFeatures?.Invoke())
                .ConfigureAwait(false);
            return reading.Snapshot with { RetryAfter = reading.RetryAfter };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Mirrors PolestarProviderAdapter: the refresh authority reports only a status, so
            // the reason is recorded here before the fault surfaces unchanged.
            try
            {
                report?.Invoke(exception);
            }
            catch (Exception)
            {
            }

            throw;
        }
    }

    public void SignOut(string accountId)
    {
        if (provider is null)
        {
            return;
        }

        _ = provider.SignOut(accountId);
    }

    private static string? Label(VolvoDiscoveredVehicle vehicle) =>
        string.IsNullOrWhiteSpace(vehicle.Model) ? null : vehicle.Model.Trim();

    private static Uri? HttpsUri(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri
            : null;

    private static ReadingSnapshot EmptySnapshot() =>
        new(DateTimeOffset.UtcNow,
            new Dictionary<string, double?>(StringComparer.Ordinal),
            MissingReadingKeys)
        {
            Acquisition = ReadingAcquisition.Unavailable
        };
}
