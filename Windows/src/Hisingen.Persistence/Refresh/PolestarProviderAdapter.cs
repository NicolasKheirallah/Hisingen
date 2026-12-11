using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Refresh;

/// <summary>
/// Production adapter over a host-supplied Polestar provider. A null provider fails closed:
/// no cars, and an empty snapshot whose every known key is missing. No vehicle, reading or
/// zero is invented, and grant or capability decisions stay in the router and authority.
/// </summary>
public sealed class PolestarProviderAdapter : IProviderAdapter
{
    // Mirrors PolestarProvider.ReadingKeys (private). A sessionless read names all of them as
    // missing so the coordinator reports Partial rather than a fabricated Fresh zero.
    private static readonly string[] MissingReadingKeys =
    [
        "battery", "range", "odometer", "chargingPowerWatts", "targetSoc"
    ];

    private readonly PolestarProvider? provider;
    private readonly Action<Exception>? report;
    private readonly Func<IReadOnlySet<string>>? nowFeatures;

    public PolestarProviderAdapter(
        PolestarProvider? provider, Action<Exception>? report = null, Func<IReadOnlySet<string>>? nowFeatures = null)
    {
        this.provider = provider;
        this.report = report;
        this.nowFeatures = nowFeatures;
    }

    public string Name => ProviderRegistry.PolestarProviderName;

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
            .DiscoverAsync(accountId, cancellationToken)
            .ConfigureAwait(false);

        // The greeting name rides on discovery (userinfo given name); Fleet normalizes it
        // per scope, and display gating stays in App.Garage.
        return [.. discovered.Cars
            .Where(car => car.Vin.IsAvailable && !string.IsNullOrWhiteSpace(car.Vin.Value))
            .Select(car => new FleetVehicle(
                Name, accountId, car.Vin.Value!, Label(car), PowertrainOf(car), Build(car))
            {
                OwnerFirstName = discovered.OwnerFirstName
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

        var request = new TripHistoryScope(Name, scope.AccountId, scope.Vin);
        try
        {
            ReadingSnapshot snapshot = await provider.ReadTelemetryAsync(request, cancellationToken, nowFeatures?.Invoke())
                .ConfigureAwait(false);
            return Shared(snapshot);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The refresh authority reports only a status, so the reason is recorded here.
            report?.Invoke(exception);
            throw;
        }
    }

    public void SignOut(string accountId)
    {
        if (provider is null)
        {
            return;
        }

        provider.SignOut(accountId);
    }

    private static string? Label(ConsumerCarTelemetry car) =>
        car.ModelName.IsAvailable && !string.IsNullOrWhiteSpace(car.ModelName.Value)
            ? car.ModelName.Value
            : null;

    /// <summary>What discovery reported about the car as built. An unreported field stays null.</summary>
    private static FactoryBuild Build(ConsumerCarTelemetry car) => new(
        car.Vin.Value!,
        ModelName: Reported(car.ModelName),
        ModelYear: Reported(car.ModelYear),
        RegistrationNumber: Reported(car.RegistrationNo),
        InternalVehicleIdentifier: Reported(car.InternalVehicleIdentifier),
        FactorySpecificationCode: Reported(car.Pno34),
        StructureWeek: Reported(car.StructureWeek));

    private static string? Reported(ProvenanceValue<string> value) =>
        value.IsAvailable && !string.IsNullOrWhiteSpace(value.Value) ? value.Value : null;

    private static VehiclePowertrain PowertrainOf(ConsumerCarTelemetry car) =>
        Reported(car.ModelName) is not { } model ? VehiclePowertrain.Unknown
            : Polestar1.IsMatch(model) ? VehiclePowertrain.PlugInHybrid : VehiclePowertrain.BatteryElectric;

    private static readonly System.Text.RegularExpressions.Regex Polestar1 = new(
        @"\bPolestar\s*1\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase
            | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static ReadingSnapshot EmptySnapshot() =>
        new(DateTimeOffset.UtcNow,
            new Dictionary<string, double?>(StringComparer.Ordinal),
            [.. MissingReadingKeys.Select(SharedKey)])
        {
            Acquisition = ReadingAcquisition.Unavailable
        };

    private static ReadingSnapshot Shared(ReadingSnapshot snapshot) => snapshot with
    {
        Values = snapshot.Values.ToDictionary(pair => SharedKey(pair.Key), pair => pair.Value, StringComparer.Ordinal),
        Missing = [.. snapshot.Missing.Select(SharedKey)]
    };

    /// <summary>The names the pages, tray, recorder and notifications read for both providers.</summary>
    private static string SharedKey(string key) => key switch
    {
        "battery" => VolvoProvider.BatteryChargeLevelKey,
        "range" => VolvoProvider.ElectricRangeKey,
        "odometer" => VolvoProvider.OdometerKey,
        "targetSoc" => VolvoProvider.TargetChargeLevelKey,
        "minutesToFull" => VolvoProvider.EstimatedChargingTimeKey,
        _ => key
    };
}
