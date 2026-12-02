namespace Hisingen.Persistence.Trips;

public sealed record TripHistoryScope
{
    public TripHistoryScope(string provider, string accountId, string vin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentException.ThrowIfNullOrWhiteSpace(vin);
        Provider = provider;
        AccountId = accountId;
        Vin = vin.Trim().ToUpperInvariant();
    }

    public string Provider { get; }
    public string AccountId { get; }
    public string Vin { get; }
}

public sealed record TripSample(
    DateTimeOffset Timestamp,
    double? OdometerKm = null,
    double? TripAutomaticKm = null,
    double? TripManualKm = null,
    double? AverageConsumption = null,
    double? AmbientTemperatureCelsius = null,
    double? Latitude = null,
    double? Longitude = null);
