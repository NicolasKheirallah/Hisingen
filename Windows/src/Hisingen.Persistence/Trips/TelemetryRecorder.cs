using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hisingen.Domain;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;

namespace Hisingen.Persistence.Trips;

/// <summary>Synchronizes persisted consent into the recorder before it admits an observation.</summary>
public delegate void TelemetryPrivacyGate(
    PreferencesStore preferences, TripHistoryStore trips, TripHistoryScope scope);

/// <summary>The price of one charging instant, in both market and billed terms. A null context
/// leaves the session unpriced rather than inventing a zero.</summary>
public readonly record struct ChargingPriceContext(
    double SpotPricePerKwh,
    double RetailPricePerKwh,
    string Currency,
    string Basis);

/// <summary>A reading with absent provider fields left absent and non-finite numbers discarded.</summary>
public readonly record struct TelemetryReading(
    DateTimeOffset FetchedAt,
    double? OdometerKm,
    double? TripAutomaticKm,
    double? TripManualKm,
    double? AverageConsumption,
    double? AmbientTemperatureCelsius,
    double? Latitude,
    double? Longitude,
    IReadOnlyList<string> Missing,
    string? AverageConsumptionUnit = null,
    double? UsableBatteryCapacityKwh = null)
{
    public bool HasCounters =>
        OdometerKm is not null || TripAutomaticKm is not null || TripManualKm is not null;

    public TripSample ToTripSample(bool persistLocation)
    {
        var keepLocation = persistLocation && Latitude is >= -90 and <= 90
            && Longitude is >= -180 and <= 180;
        return new TripSample(FetchedAt, OdometerKm, TripAutomaticKm, TripManualKm,
            AverageConsumption, AmbientTemperatureCelsius,
            keepLocation ? Latitude : null, keepLocation ? Longitude : null);
    }
}

/// <summary>The normalized payload written to the history ledger beside each trip sample.</summary>
internal sealed record TelemetryPayload(
    [property: JsonPropertyName("fetchedAt")] string FetchedAt,
    [property: JsonPropertyName("values")] IReadOnlyDictionary<string, double> Values,
    [property: JsonPropertyName("missing")] IReadOnlyList<string> Missing,
    [property: JsonPropertyName("persistLocation")] bool PersistLocation,
    [property: JsonPropertyName("averageConsumptionUnit")] string? AverageConsumptionUnit = null);

/// <summary>An admitted refresh. Stale tokens are rejected by the stores, not by local state.</summary>
public sealed class TelemetryRefresh
{
    internal TelemetryRefresh(
        TripHistoryScope scope,
        TripHistoryStore.Refresh refresh,
        DateTimeOffset recordedAt,
        bool persistLocation,
        string historyRevision)
    {
        Scope = scope;
        StoreRefresh = refresh;
        RecordedAt = recordedAt;
        PersistLocation = persistLocation;
        HistoryRevision = historyRevision;
    }

    public TripHistoryScope Scope { get; }
    public DateTimeOffset RecordedAt { get; }
    internal TripHistoryStore.Refresh StoreRefresh { get; }
    internal bool PersistLocation { get; }
    internal string HistoryRevision { get; }
}

/// <summary>
/// Routes one normalized telemetry reading to the trip store and the history ledger. Admission
/// stays in the stores: consent is synchronized first, and every write still carries the store
/// refresh token so a queued observation cannot survive an opt-out, an erase or a scope change.
/// </summary>
public sealed class TelemetryRecorder
{
    private readonly TripHistoryStore trips;
    private readonly VehicleHistoryStore history;
    private readonly PreferencesStore preferences;
    private readonly TelemetryPrivacyGate privacyGate;
    private readonly Func<DateTimeOffset> now;
    private readonly Func<DateTimeOffset, ChargingPriceContext?>? chargingPrice;
    private readonly Func<TripHistoryScope, double?>? usableCapacity;

    public TelemetryRecorder(
        TripHistoryStore trips,
        VehicleHistoryStore history,
        PreferencesStore preferences,
        TelemetryPrivacyGate? privacyGate = null,
        Func<DateTimeOffset>? now = null,
        Func<DateTimeOffset, ChargingPriceContext?>? chargingPrice = null,
        Func<TripHistoryScope, double?>? usableCapacity = null)
    {
        ArgumentNullException.ThrowIfNull(trips);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(preferences);
        this.trips = trips;
        this.history = history;
        this.preferences = preferences;
        CoordinatedEraseRegistry.Register(history, trips);
        this.privacyGate = privacyGate ?? ApplyBridge;
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        this.chargingPrice = chargingPrice;
        this.usableCapacity = usableCapacity;
        Scope = null;
    }

    public TelemetryRecorder(
        TripHistoryScope scope,
        TripHistoryStore trips,
        VehicleHistoryStore history,
        PreferencesStore preferences,
        TelemetryPrivacyGate? privacyGate = null,
        Func<DateTimeOffset>? now = null,
        Func<DateTimeOffset, ChargingPriceContext?>? chargingPrice = null,
        Func<TripHistoryScope, double?>? usableCapacity = null)
        : this(trips, history, preferences, privacyGate, now, chargingPrice, usableCapacity)
    {
        ArgumentNullException.ThrowIfNull(scope);
        Scope = scope;
    }

    /// <summary>Scope supplied by the scope-bound constructor, if any.</summary>
    public TripHistoryScope? Scope { get; }

    public TelemetryRefresh? BeginRefresh(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (history.GetPendingErase(scope) is not null)
        {
            return null;
        }

        privacyGate(preferences, trips, scope);
        if (!preferences.Get(PreferenceKeys.StoreChargingHistory))
        {
            history.ClearChargingRecording(scope);
        }

        var historyRevision = history.BeginWriter(scope);
        if (historyRevision is null)
        {
            return null;
        }

        var refresh = trips.BeginRefresh(scope);
        if (refresh is null)
        {
            return null;
        }

        var privacy = trips.GetPrivacy(scope);
        if (privacy.ErasePending)
        {
            return null;
        }

        return new TelemetryRefresh(scope, refresh, now(), privacy.PersistLocation, historyRevision);
    }

    public TelemetryRefresh? BeginRefresh() => Scope is { } scope ? BeginRefresh(scope) : null;

    /// <summary>
    /// Normalizes a coordinator snapshot and writes it to both stores. A rejected trip sample
    /// writes no history row; fields absent from the snapshot stay absent in both.
    /// </summary>
    public bool Record(TelemetryRefresh refresh, ReadingSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        if (!RefreshStillAuthorized(refresh))
        {
            return false;
        }

        var chargingRecorded = RecordCharging(refresh, snapshot);
        var reading = Normalize(snapshot);
        if (!reading.HasCounters)
        {
            return chargingRecorded;
        }

        // The history twin is written first and backed out if the trip row is refused, so a trip row
        // is never left without its history row. Each write is still gated by its own store barrier,
        // so an erase that starts between the two writes removes or refuses whichever row it reaches.
        var payload = Serialize(reading, refresh.PersistLocation);
        var historyId = history.Append(
            refresh.Scope, HistoryKind.ConsumptionUnit, reading.FetchedAt, payload,
            refresh.HistoryRevision);
        if (historyId == 0)
        {
            return chargingRecorded;
        }

        bool admitted;
        try
        {
            admitted = trips.Record(refresh.StoreRefresh, reading.ToTripSample(refresh.PersistLocation));
        }
        catch
        {
            history.Remove(refresh.Scope, historyId);
            throw;
        }

        if (!admitted)
        {
            history.Remove(refresh.Scope, historyId);
        }

        return admitted || chargingRecorded;
    }

    private bool RecordCharging(TelemetryRefresh refresh, ReadingSnapshot snapshot)
    {
        if (!preferences.Get(PreferenceKeys.StoreChargingHistory))
        {
            history.ClearChargingRecording(refresh.Scope);
            return false;
        }

        var state = VehicleReadouts.ChargingStateOf(snapshot);
        if (state == DomainChargingState.Unknown || ReportedTime(snapshot, NowTelemetry.ChargingReportedAt) is not { } at
            || at > snapshot.FetchedAt.AddMinutes(2) || at < snapshot.FetchedAt.AddMinutes(-30))
        {
            return false;
        }

        var watts = ReportedTime(snapshot, NowTelemetry.ChargingPowerReportedAt) is { } powerAt
            && (at - powerAt).Duration() <= TimeSpan.FromMinutes(1)
            && NowTelemetry.Number(snapshot, "chargingPowerWatts") is >= 0 and <= 1_000_000 and { } power ? power : (double?)null;
        var battery = ReportedTime(snapshot, "reportedAtUnixSeconds") is { } batteryAt
            && (at - batteryAt).Duration() <= TimeSpan.FromMinutes(1)
            && NowTelemetry.Number(snapshot, "batteryChargeLevelPercent") is >= 0 and <= 100 and { } percent
                ? percent : (double?)null;
        double? current = NowTelemetry.Number(snapshot, NowTelemetry.ChargingCurrent)
            is >= 0 and <= 1_000 and { } amps ? amps : null;
        double? voltage = NowTelemetry.Number(snapshot, NowTelemetry.ChargingVoltage)
            is >= 0 and <= 2_000 and { } volts ? volts : null;
        double? capacity = NowTelemetry.Number(snapshot, "usableBatteryCapacityKwh")
            is > 0 and <= 500 and { } usable
                ? usable
                : usableCapacity?.Invoke(refresh.Scope) is > 0 and <= 500 and { } configured
                    ? configured
                    : null;
        var price = chargingPrice?.Invoke(at);
        return history.RecordCharging(refresh.Scope, refresh.HistoryRevision,
            new ChargingObservation(at, state, watts, battery, current, voltage,
                UsableBatteryCapacityKwh: capacity,
                SpotCost: price?.SpotPricePerKwh,
                TariffPricePerKwh: price?.RetailPricePerKwh,
                CurrencySymbol: price?.Currency,
                CostManuallyEdited: null,
                PricingBasis: price?.Basis));
    }

    private static DateTimeOffset? ReportedTime(ReadingSnapshot snapshot, string key) =>
        NowTelemetry.Number(snapshot, key) is > 0 and <= 253402300799 and { } seconds
            ? DateTimeOffset.FromUnixTimeSeconds((long)seconds) : null;

    public bool Record(ReadingSnapshot snapshot)
    {
        var refresh = BeginRefresh();
        return refresh is not null && Record(refresh, snapshot);
    }

    /// <summary>Appends a caller-built record through the same erase barrier.</summary>
    public long Append(TelemetryRefresh refresh, HistoryKind kind, string payload)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        ArgumentNullException.ThrowIfNull(payload);
        if (!RefreshStillAuthorized(refresh))
        {
            return 0;
        }

        return history.Append(refresh.Scope, kind, refresh.RecordedAt, payload, refresh.HistoryRevision);
    }

    public long Append(HistoryKind kind, string payload)
    {
        var refresh = BeginRefresh();
        return refresh is null ? 0 : Append(refresh, kind, payload);
    }

    /// <summary>Maps snapshot keys onto trip fields without inventing values.</summary>
    public static TelemetryReading Normalize(ReadingSnapshot snapshot)
    {
        var values = snapshot.Values;
        var consumptionUnit = values.ContainsKey("averageConsumptionLPer100Km") ? "l"
            : values.Keys.Any(key => key.Contains("kWh", StringComparison.OrdinalIgnoreCase)
                || key.Contains("kwh", StringComparison.OrdinalIgnoreCase)) ? "kWh" : null;
        return new TelemetryReading(
            snapshot.FetchedAt,
            Pick(values, "odometerKm", "odometer"),
            Pick(values, "tripAutomaticKm", "tripAutoKm", "automaticTripKm"),
            Pick(values, "tripManualKm", "tripManualKm", "manualTripKm"),
            Pick(values, "averageConsumption", "averageConsumptionLPer100Km", "avgConsumption"),
            Pick(values, "ambientTemperatureCelsius", "ambientTemperature", "ambientTempC"),
            Pick(values, "latitude", "lat"),
            Pick(values, "longitude", "lon", "lng"),
            snapshot.Missing.ToArray(),
            consumptionUnit,
            Pick(values, "usableBatteryCapacityKwh"));
    }

    private static void ApplyBridge(
        PreferencesStore preferences, TripHistoryStore trips, TripHistoryScope scope) =>
        RecorderPrivacyBridge.Apply(preferences, trips, scope);

    private bool RefreshStillAuthorized(TelemetryRefresh refresh)
    {
        // Consent can be changed while a provider request is in flight. Synchronize it now, not
        // only when the request starts: revocation must rotate both stores' barriers before this
        // callback is allowed to touch either one.
        if (history.GetPendingErase(refresh.Scope) is not null)
        {
            return false;
        }

        privacyGate(preferences, trips, refresh.Scope);
        var consented = preferences.Get(PreferenceKeys.PersistLocationHistory);
        var privacy = trips.GetPrivacy(refresh.Scope);
        if (privacy.ErasePending || privacy.PersistLocation != consented
            || refresh.PersistLocation != consented
            || history.GetPendingErase(refresh.Scope) is not null)
        {
            return false;
        }

        return true;
    }

    private static double? Pick(IReadOnlyDictionary<string, double?> values, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (values.TryGetValue(key, out var value) && value is { } number && double.IsFinite(number))
            {
                return number;
            }
        }

        return null;
    }

    private static string Serialize(TelemetryReading reading, bool persistLocation)
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        Add(values, "odometerKm", reading.OdometerKm);
        Add(values, "tripAutomaticKm", reading.TripAutomaticKm);
        Add(values, "tripManualKm", reading.TripManualKm);
        Add(values, "averageConsumption", reading.AverageConsumption);
        Add(values, "usableBatteryCapacityKwh", reading.UsableBatteryCapacityKwh);
        Add(values, "ambientTemperatureCelsius", reading.AmbientTemperatureCelsius);
        if (persistLocation)
        {
            Add(values, "latitude", reading.Latitude);
            Add(values, "longitude", reading.Longitude);
        }

        var payload = new TelemetryPayload(
            reading.FetchedAt.ToString("O", CultureInfo.InvariantCulture),
            values,
            reading.Missing,
            persistLocation,
            reading.AverageConsumptionUnit);
        return JsonSerializer.Serialize(payload);
    }

    private static void Add(Dictionary<string, double> values, string key, double? value)
    {
        if (value is { } number && double.IsFinite(number))
        {
            values[key] = number;
        }
    }
}
