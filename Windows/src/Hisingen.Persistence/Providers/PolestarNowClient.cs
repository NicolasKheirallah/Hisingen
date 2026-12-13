using System.Collections.Concurrent;
using System.Text;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;

namespace Hisingen.Persistence.Providers;

/// <summary>The numeric Now readings together with the one health payload they came from. The
/// provider hands the health half to <see cref="PolestarCarData"/> instead of asking C3 twice.
/// The availability word and any undecoded battery wire fields travel beside the numbers.</summary>
internal sealed record PolestarNowRead(
    IReadOnlyDictionary<string, double?> Values,
    CarHealth? Health,
    string? UsageMode = null,
    IReadOnlyList<string>? BatteryRawFields = null);

internal sealed class PolestarNowClient(
    PolestarCommandClient transport, Func<DateTimeOffset>? now = null)
{
    private readonly Func<DateTimeOffset> now = now ?? (() => DateTimeOffset.UtcNow);
    private readonly C3ReadCache reads = new();
    // A service that has nothing to report is not asked again on every refresh. The optional
    // read cache only holds successful decodes, so an empty answer needs its own stand-down.
    private readonly ConcurrentDictionary<string, DateTimeOffset> backoff = new(StringComparer.Ordinal);
    private static readonly Uri Pccs = new(PolestarCommandClient.PccsEndpoint);

    internal async Task<IReadOnlyDictionary<string, double?>> ReadAsync(
        string vin, string accessToken, IReadOnlySet<string> features, CancellationToken cancellationToken) =>
        (await ReadDetailedAsync(vin, accessToken, features, cancellationToken).ConfigureAwait(false)).Values;

    internal async Task<PolestarNowRead> ReadDetailedAsync(
        string vin, string accessToken, IReadOnlySet<string> features, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var token = deadline.Token;
        var reads = new List<Task<EndpointResult>>();
        bool Enabled(AppFeature feature) => features.Contains(AppFeatures.Id(feature));
        void Add(string reading, IReadOnlyList<Endpoint> endpoints, ProtoWriter request,
            Func<ProtoMessage, EndpointResult> decode, TimeSpan lifetime)
        {
            if (endpoints.Any(endpoint => endpoint.Host is not null))
            {
                reads.Add(ReadEndpointAsync(
                    reading, endpoints, vin, accessToken, request, decode, lifetime, token));
            }
        }

        static EndpointResult Values(ProtoMessage message, Action<ProtoMessage, Dictionary<string, double?>> decode)
        {
            var values = new Dictionary<string, double?>(StringComparer.Ordinal);
            decode(message, values);
            return new EndpointResult(values);
        }

        var charging = Enabled(AppFeature.ChargingDetails) || Enabled(AppFeature.RemoteCharging);
        if (charging)
        {
            var chronos = new ProtoWriter().Message(1, new ProtoWriter().String(1, Guid.NewGuid().ToString())
                .String(2, vin).String(3, "RCS").Message(4, new ProtoWriter()
                    .Int(1, (long)TimeZoneInfo.Local.GetUtcOffset(DateTimeOffset.UtcNow).TotalMinutes)));
            Add("target-soc",
                [new(Pccs, "/pccs.chronos.services.v1.TargetSocService/GetTargetSoc", true)], chronos,
                message => Values(message, (payload, values) => Put(values, "targetSoc", Whole(payload, 1, 1, 100))),
                C3OptionalReadPolicy.Settings);
            Add("amp-limit",
                [new(Pccs, "/pccs.chronos.services.v1.AmpLimitService/GetAmpLimit", true)], chronos,
                message => Values(message, (payload, values) =>
                    Put(values, VolvoProvider.ChargingCurrentLimitKey, Whole(payload, 1, 1, 64))),
                C3OptionalReadPolicy.Settings);
        }

        try
        {
            if (await transport.ResolveReadHostAsync(accessToken, token).ConfigureAwait(false) is { } c3)
            {
                var vehicle = new ProtoWriter().String(1, Guid.NewGuid().ToString()).String(2, vin);
                var vinField2 = new ProtoWriter().String(2, vin);
                var vinField1 = new ProtoWriter().String(1, vin);
                if (Enabled(AppFeature.VehicleAvailability))
                {
                    Add("availability",
                        [new(c3, "/services.vehiclestates.availability.AvailabilityService/GetLatestAvailability", true)],
                        vehicle, message =>
                        {
                            var values = new Dictionary<string, double?>(StringComparer.Ordinal);
                            Availability(message, values);
                            return new EndpointResult(values, UsageMode: UsageMode(message));
                        },
                        C3OptionalReadPolicy.Live);
                }
                if (charging)
                {
                    Add("battery",
                        [new(c3, "/services.vehiclestates.battery.BatteryService/GetLatestBattery", true)],
                        vehicle, message =>
                        {
                            var values = new Dictionary<string, double?>(StringComparer.Ordinal);
                            Battery(message, values);
                            return new EndpointResult(values, BatteryRawFields: BatteryRawFields(message));
                        },
                        C3OptionalReadPolicy.Live);
                }

                if (Enabled(AppFeature.TripMeters))
                {
                    Add("odometer",
                        [new(c3, "/services.vehiclestates.odometer.OdometerService/GetOdometer", true)],
                        vinField2, message => Values(message, (payload, values) =>
                        {
                            if (payload.Number(2) is { } metres && metres > 0)
                            {
                                Put(values, "odometer", metres / 1000d);
                            }
                        }),
                        C3OptionalReadPolicy.Live);
                }

                if (Enabled(AppFeature.ExteriorStatus) || Enabled(AppFeature.RemoteLocks) || Enabled(AppFeature.RemoteWindows))
                {
                    Add("exterior",
                        [new(c3, "/services.vehiclestates.exterior.ExteriorService/GetLatestExterior", true)],
                        vehicle, message => Values(message, Exterior), C3OptionalReadPolicy.Live);
                }

                if (Enabled(AppFeature.TyreAndWarnings) || Enabled(AppFeature.VehicleHealth))
                {
                    Add("health",
                        [new(c3, "/services.vehiclestates.health.HealthService/GetHealth", true)],
                        vinField2, message =>
                        {
                            var values = new Dictionary<string, double?>(StringComparer.Ordinal);
                            Health(message, values);
                            return new EndpointResult(values, Health: PolestarCarDataClient.Health(message));
                        },
                        C3OptionalReadPolicy.Live);
                }

                if (Enabled(AppFeature.ClimateStatus) || Enabled(AppFeature.RemoteClimate))
                {
                    Add("climate-status",
                        [new(c3, "/services.vehiclestates.parkingclimatization.ParkingClimatizationService/GetLatestParkingClimatization", true)],
                        vehicle, message => Values(message, Climate), C3OptionalReadPolicy.Live);
                }

                if (Enabled(AppFeature.AirQuality) || Enabled(AppFeature.RemotePreCleaning))
                {
                    Add("air-quality",
                        [
                            new(c3, "/services.vehiclestates.precleaning.PreCleaningService/GetPreCleaning", true),
                            new(c3, "/services.vehiclestates.precleaning.PreCleaningService/GetLatestPreCleaning", true),
                            new(c3, "/services.vehiclestates.airquality.AirQualityService/GetLatestAirQuality", true),
                            new(c3, "/services.vehiclestates.airquality.AirQualityService/GetAirQuality", true)
                        ],
                        vinField2, message => Values(message, Cleaning), C3OptionalReadPolicy.Live);
                }

                if (Enabled(AppFeature.VehicleWeather))
                {
                    Add("weather",
                        [
                            new(c3, "/weather.WeatherService/GetWeatherReport"),
                            new(c3, "/services.vehiclestates.weather.WeatherService/GetLatestWeather", true),
                            new(Pccs, "/weather.WeatherService/GetWeatherReport")
                        ],
                        vinField1, message => Values(message, Weather), C3OptionalReadPolicy.Settings);
                }

                if (Enabled(AppFeature.VehicleLocation))
                {
                    Add("location",
                        [
                            new(c3, "/dtlinternet.DtlInternetService/GetLastKnownLocation"),
                            new(c3, "/services.vehiclestates.location.LocationService/GetLatestLocation"),
                            new(c3, "/dtlinternet.DtlInternetService/GetLocation"),
                            new(Pccs, "/pccs.chronos.services.v1.LocationService/GetLocation"),
                            new(c3, "/services.vehiclestates.location.LocationService/GetLocation")
                        ],
                        vinField1, message => Values(message, Location), C3OptionalReadPolicy.Live);
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }

        var result = new Dictionary<string, double?>(StringComparer.Ordinal);
        CarHealth? carHealth = null;
        string? usageMode = null;
        IReadOnlyList<string>? batteryRawFields = null;
        foreach (var read in await Task.WhenAll(reads).ConfigureAwait(false))
        {
            foreach (var (key, value) in read.Values)
            {
                result[key] = value;
            }

            carHealth ??= read.Health;
            usageMode ??= read.UsageMode;
            batteryRawFields ??= read.BatteryRawFields;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new PolestarNowRead(result, carHealth, usageMode, batteryRawFields);
    }

    private readonly record struct Endpoint(Uri? Host, string Path, bool Envelope = false);

    private sealed record EndpointResult(
        Dictionary<string, double?> Values,
        string? UsageMode = null,
        CarHealth? Health = null,
        IReadOnlyList<string>? BatteryRawFields = null)
    {
        public bool HasReading => Values.Count > 0 || Health is not null || UsageMode is not null
            || BatteryRawFields is { Count: > 0 };
    }

    private async Task<EndpointResult> ReadEndpointAsync(
        string reading, IReadOnlyList<Endpoint> endpoints, string vin, string accessToken,
        ProtoWriter request, Func<ProtoMessage, EndpointResult> decode, TimeSpan lifetime,
        CancellationToken cancellationToken)
    {
        var key = vin + "/" + reading;
        var at = now();
        if (reads.TryGet<EndpointResult>(key, at, out var cached) && cached is not null)
        {
            return cached;
        }

        if (backoff.TryGetValue(key, out var retryAt) && retryAt > at)
        {
            return new EndpointResult(new Dictionary<string, double?>(StringComparer.Ordinal));
        }

        return (await reads.CoalesceAsync<EndpointResult>(key,
            () => ReadEndpointUncached(
                reading, endpoints, vin, accessToken, request, decode, lifetime, key, cancellationToken))
            .ConfigureAwait(false)) ?? new EndpointResult(new Dictionary<string, double?>(StringComparer.Ordinal));
    }

    private async Task<EndpointResult?> ReadEndpointUncached(
        string reading, IReadOnlyList<Endpoint> endpoints, string vin, string accessToken,
        ProtoWriter request, Func<ProtoMessage, EndpointResult> decode, TimeSpan lifetime, string key,
        CancellationToken cancellationToken)
    {
        foreach (var endpoint in endpoints)
        {
            if (endpoint.Host is null)
            {
                continue;
            }

            try
            {
                var reply = await transport.ReadVehicleReplyAsync(
                    endpoint.Host, endpoint.Path, vin, accessToken, request, cancellationToken).ConfigureAwait(false);
                if (reply.UnauthorizedStatus is 401 or 403)
                {
                    return new EndpointResult(new Dictionary<string, double?>(StringComparer.Ordinal));
                }

                if (Body(reply.Message, endpoint.Envelope, vin) is not { } message)
                {
                    continue;
                }

                var result = decode(message);
                if (result.HasReading)
                {
                    StampSuccessfulObservation(endpoint.Path, result.Values);
                    reads.Store(key, now(), lifetime, result);
                    backoff.TryRemove(key, out _);
                    return result;
                }

                if (reply.Refusal is { } refusal && !PolestarCarDataClient.CanTryAlternative(refusal))
                {
                    backoff[key] = now() + StandDown(lifetime);
                    return new EndpointResult(new Dictionary<string, double?>(StringComparer.Ordinal));
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or IOException)
            {
                // Optional endpoints can be unavailable independently of the main telemetry read.
            }
        }

        backoff[key] = now() + StandDown(lifetime);
        return new EndpointResult(new Dictionary<string, double?>(StringComparer.Ordinal));
    }

    private static TimeSpan StandDown(TimeSpan lifetime) =>
        lifetime >= C3OptionalReadPolicy.Static ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(5);

    /// <summary>Clears cached readings and stand-downs when the account signs out or changes.</summary>
    internal void Reset()
    {
        reads.Clear();
        backoff.Clear();
    }

    private static ProtoMessage? Body(byte[]? data, bool envelope, string vin)
    {
        if (data is null || ProtoMessage.TryParse(data) is not { } response)
        {
            return null;
        }

        if (!envelope)
        {
            return response;
        }

        // The payload sits beside the VIN it answers for. A missing VIN field is accepted; a
        // different VIN is another car's frame and must not be decoded for this one.
        if (response.Data(2) is { Length: > 0 } reported
            && !Encoding.UTF8.GetString(reported).Equals(vin, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return Nested(response, 3) ?? Nested(response, 1) ?? response;
    }
    private void StampSuccessfulObservation(string path, Dictionary<string, double?> values)
    {
        var observedAt = now().ToUnixTimeSeconds();
        if (path.EndsWith("GetLatestParkingClimatization", StringComparison.Ordinal)
            && values.ContainsKey(TraySignals.ClimateActiveKey))
        {
            values.TryAdd(NowTelemetry.ClimateReportedAt, observedAt);
        }

        if (!path.EndsWith("GetLatestExterior", StringComparison.Ordinal))
        {
            return;
        }

        if (values.ContainsKey(NowTelemetry.Locked))
        {
            values.TryAdd("locksReportedAtUnixSeconds", observedAt);
        }

        foreach (var opening in NowTelemetry.Openings)
        {
            if (values.ContainsKey(opening))
            {
                values.TryAdd(NowTelemetry.OpeningReportedAt(opening), observedAt);
            }
        }
    }

    internal static DomainChargingState ChargingV2(ulong? value) => value switch
    {
        1 or 3 or 4 => DomainChargingState.Charging,
        2 or 16 => DomainChargingState.Complete,
        5 => DomainChargingState.Idle,
        6 or 7 or 8 => DomainChargingState.Scheduled,
        9 or 10 or 11 => DomainChargingState.Discharging,
        12 or 14 => DomainChargingState.SmartCharging,
        13 => DomainChargingState.Paused,
        15 => DomainChargingState.Fault,
        _ => DomainChargingState.Unknown
    };

    internal static void Availability(ProtoMessage message, Dictionary<string, double?> values)
    {
        var state = message.Number(3) switch { 1 => 1d, 2 => 0d, _ => (double?)null };
        if (state is not null)
        {
            Put(values, NowTelemetry.VehicleAvailable, state);
            Put(values, NowTelemetry.AvailabilityReportedAt, Timestamp(message, 1));
        }
    }

    /// <summary>Availability field 5 is the usage mode word, distinct from availability itself.</summary>
    internal static string? UsageMode(ProtoMessage message) => message.Number(5) switch
    {
        1 => "ABANDONED",
        2 => "INACTIVE",
        3 => "CONVENIENCE",
        4 => "ACTIVE",
        5 => "DRIVING",
        6 => "ENGINE_ON",
        7 => "ENGINE_OFF",
        _ => null
    };

    private static readonly IReadOnlySet<int> BatteryDecodedFields =
        new HashSet<int> { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19,
            20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30 };

    internal static IReadOnlyList<string>? BatteryRawFields(ProtoMessage message) =>
        ProtoRawFields.Unknown(message, BatteryDecodedFields) is { Count: > 0 } fields
            ? fields
            : null;

    private static void Battery(ProtoMessage message, Dictionary<string, double?> values)
    {
        var state = message.Number(28) is > 0 and { } v2 ? ChargingV2(v2) : message.Number(7) switch
        {
            1 => DomainChargingState.Charging,
            2 => DomainChargingState.Idle,
            3 => DomainChargingState.Scheduled,
            4 => DomainChargingState.Discharging,
            5 => DomainChargingState.Fault,
            6 => DomainChargingState.SmartCharging,
            7 => DomainChargingState.Paused,
            8 => DomainChargingState.Complete,
            _ => DomainChargingState.Unknown
        };
        if (state != DomainChargingState.Unknown)
        {
            Put(values, VehicleReadouts.ChargingStateKey, (int)state);
            Put(values, TraySignals.ChargingKey, state.IsActivelyCharging() ? 1d : 0d);
            Put(values, NowTelemetry.ChargingReportedAt, Timestamp(message, 1));
        }

        var connection = message.Number(6) switch
        {
            1 => DomainChargerConnection.Connected,
            2 => DomainChargerConnection.Disconnected,
            3 => DomainChargerConnection.Fault,
            _ => DomainChargerConnection.Unknown
        };
        if (connection != DomainChargerConnection.Unknown)
        {
            Put(values, NowTelemetry.ChargerConnection, (int)connection);
            Put(values, TraySignals.PluggedInKey, connection == DomainChargerConnection.Connected ? 1d : 0d);
        }

        Put(values, "battery", message.DecimalNumber(2) is >= 0 and <= 100 and { } percent ? percent : null);
        // Field 8 repeats the range in miles and is the only range on cars that omit field 4.
        var range = Whole(message, 4, 0, 2000)
            ?? (Whole(message, 8, 0, 2000) is { } miles
                ? miles * VolvoTelemetry.KilometersPerMile : (double?)null);
        Put(values, "range", range);
        Put(values, "minutesToFull", Whole(message, 5, 0, 1440));
        if (Whole(message, 10, 0, 1_000_000) is { } power)
        {
            Put(values, "chargingPowerWatts", power);
            Put(values, NowTelemetry.ChargingPowerReportedAt, Timestamp(message, 1));
        }
        Put(values, NowTelemetry.ChargingCurrent, Whole(message, 11, 0, 1000));
        Put(values, NowTelemetry.ChargingVoltage, Whole(message, 18, 0, 2000));
        Put(values, "reportedAtUnixSeconds", Timestamp(message, 1));

        // Consumption, energy use and the derived battery limits the C3 frame carries beside
        // the headline charge readings.
        Put(values, "minutesToTarget", Whole(message, 9, 0, 1440));
        Put(values, "minutesToMinimumSoc", Whole(message, 19, 0, 1440));
        Put(values, "averageConsumption", NonNegative(message.DecimalNumber(3)));
        Put(values, "averageConsumptionAutomatic", NonNegative(message.DecimalNumber(12)));
        Put(values, "averageConsumptionSinceCharge", NonNegative(message.DecimalNumber(13)));
        Put(values, "energyUsedManualTripWh", NonNegative(message.DecimalNumber(14)));
        Put(values, "energyUsedAutomaticTripWh", NonNegative(message.DecimalNumber(15)));
        Put(values, "energyUsedSinceChargeWh", NonNegative(message.DecimalNumber(16)));
        Put(values, "chargingType", message.Number(17) is >= 1 and <= 4 and { } type ? (double)type : null);
        Put(values, "chargerPowerState", message.Number(26) is >= 1 and <= 5 and { } powerState
            ? (double)powerState : null);
        if (Nested(message, 27) is { } discharge)
        {
            Put(values, "energyAvailableKwh", NonNegative(discharge.DecimalNumber(1)));
            Put(values, "energyAvailableIncreaseKwh", NonNegative(discharge.DecimalNumber(2)));
            Put(values, "powerLimitKw", NonNegative(discharge.DecimalNumber(3)));
        }

        EnergyBreakdown(message, 20, "energyManualTrip", values);
        EnergyBreakdown(message, 21, "energyAutomaticTrip", values);
        EnergyBreakdown(message, 22, "energySinceCharge", values);
        EnergyPercentBreakdown(message, 23, "energyManualTripPercent", values);
        EnergyPercentBreakdown(message, 24, "energyAutomaticTripPercent", values);
        EnergyPercentBreakdown(message, 25, "energySinceChargePercent", values);

        if (Nested(message, 29) is { } preconditioning)
        {
            Put(values, "batteryPreconditioningStatus",
                preconditioning.Number(1) is >= 1 and <= 5 and { } status ? (double)status : null);
            Put(values, "batteryPreconditioningEndsAtUnixSeconds", Timestamp(preconditioning, 3));
        }

        Put(values, "coldBatteryStatus",
            message.Number(30) is >= 1 and <= 5 and { } cold ? (double)cold : null);
    }

    private static void EnergyBreakdown(
        ProtoMessage message, int field, string prefix, Dictionary<string, double?> values)
    {
        if (Nested(message, field) is not { } categories)
        {
            return;
        }

        string[] names = ["Other", "Driving", "Climate", "Battery"];
        for (var index = 0; index < names.Length; index++)
        {
            var value = categories.DecimalNumber(index + 1)
                ?? (categories.Number(index + 1) is { } varint ? varint : (double?)null);
            Put(values, prefix + names[index] + "Wh", NonNegative(value));
        }
    }

    private static void EnergyPercentBreakdown(
        ProtoMessage message, int field, string prefix, Dictionary<string, double?> values)
    {
        if (Nested(message, field) is not { } categories)
        {
            return;
        }

        string[] names = ["Other", "Driving", "Climate", "Battery"];
        for (var index = 0; index < names.Length; index++)
        {
            var value = categories.DecimalNumber(index + 1)
                ?? (categories.Number(index + 1) is { } varint ? varint : (double?)null);
            Put(values, prefix + names[index], NonNegative(value));
        }
    }

    private static double? NonNegative(double? value) => value is >= 0 ? value : null;

    private static void Exterior(ProtoMessage message, Dictionary<string, double?> values)
    {
        string[] panels = ["frontLeftDoor", "frontRightDoor", "rearLeftDoor", "rearRightDoor",
            "frontLeftWindow", "frontRightWindow", "rearLeftWindow", "rearRightWindow", "hood", "tailgate", "tankLid", "sunroof"];
        if (Enumerable.Range(2, 15).Any(field => message.Number(field) is not null))
        {
            Put(values, NowTelemetry.Locked, TwoIsTrue(message.Number(2)));
            Put(values, TraySignals.AlarmTriggeredKey, TwoIsTrue(message.Number(15)));
            // Field 16 is the tailgate's own lock state, not derivable from field 12 (open/closed).
            Put(values, "tailgateLocked", TwoIsTrue(message.Number(16)));
            for (var index = 0; index < panels.Length; index++)
            {
                if (Whole(message, index + 3, 1, 3) is { } opening)
                {
                    Put(values, panels[index], opening);
                    Put(values, NowTelemetry.OpeningReportedAt(panels[index]), Timestamp(message, 1));
                }
            }

            Put(values, "locksReportedAtUnixSeconds", Timestamp(message, 1));
            Put(values, "openingsReportedAtUnixSeconds", Timestamp(message, 1));
            return;
        }

        Put(values, NowTelemetry.Locked, TwoIsTrue(Nested(message, 1)?.Number(1)));
        for (var index = 0; index < 4; index++)
        {
            var door = Nested(Nested(message, 2), index + 1);
            var window = Nested(Nested(message, 3), index + 1);
            Put(values, panels[index], Whole(door, 2, 1, 3));
            Put(values, panels[index + 4], Whole(window, 1, 1, 3));
            if (door?.Number(3) == 1)
            {
                Put(values, TraySignals.AlarmTriggeredKey, 1);
            }
        }

        Put(values, "hood", Whole(Nested(Nested(message, 5), 1) ?? Nested(message, 5), 2, 1, 3));
        Put(values, "tailgate", Whole(Nested(Nested(message, 6), 1) ?? Nested(message, 6), 2, 1, 3));
        Put(values, "tankLid", Whole(Nested(message, 7), 1, 1, 3));
        Put(values, "sunroof", Whole(Nested(message, 4), 1, 1, 3));
    }

    private static void Health(ProtoMessage message, Dictionary<string, double?> values)
    {
        for (var index = 0; index < NowTelemetry.Wheels.Count; index++)
        {
            var wheel = NowTelemetry.Wheels[index];
            var warning = message.Number(index + 9) switch
            {
                1 => NowTyreWarning.None,
                2 => NowTyreWarning.VeryLow,
                3 => NowTyreWarning.Low,
                4 => NowTyreWarning.High,
                _ => (NowTyreWarning?)null
            };
            Put(values, NowTelemetry.TyreWarning(wheel), warning is { } code ? (int)code : null);
            var pressure = message.DecimalNumber(index + 39) ?? Whole(message, index + 39, 1, 1000);
            Put(values, NowTelemetry.TyrePressure(wheel), pressure is > 0 and <= 1000 ? pressure : null);
            var referenceField = index < 2 ? 43 : 44;
            var reference = message.DecimalNumber(referenceField) ?? Whole(message, referenceField, 1, 1000);
            Put(values, NowTelemetry.TyreReferencePressure(wheel), reference is > 0 and <= 1000 ? reference : null);
        }

        foreach (var (field, key) in new[]
        {
            (5, "serviceWarning"), (6, "brakeFluidWarning"), (7, "coolantWarning"), (8, "oilWarning"),
            (13, "washerFluidWarning")
        })
        {
            Put(values, key, message.Number(field) is > 0 and { } warning ? (warning > 1 ? 1d : 0d) : null);
        }

        // Field 38 is the 12 V battery warning; 1 means the car reports no warning and 2 a
        // warning, so the clear state is a real reading rather than a missing one.
        Put(values, "lowVoltageBatteryWarning", message.Number(38) switch
        {
            1 => 0d,
            2 => 1d,
            _ => null
        });

        // Fields 14…35 are one lamp each; 2 means the car reports a failure.
        var lightsReported = false;
        var lightFailed = false;
        for (var field = 14; field <= 35; field++)
        {
            if (message.Number(field) is 1 or 2)
            {
                lightsReported = true;
                lightFailed |= message.Number(field) == 2;
            }
        }

        Put(values, "exteriorLightWarning", lightsReported ? (lightFailed ? 1d : 0d) : null);
        Put(values, "engineHoursToService", Whole(message, 2, 0, int.MaxValue));
        Put(values, "daysToService", Whole(message, 3, 0, int.MaxValue));
        Put(values, "distanceToServiceKm", Whole(message, 4, 0, int.MaxValue));
        Put(values, "healthReportedAtUnixSeconds", Timestamp(message, 1));
    }

    private static void Climate(ProtoMessage message, Dictionary<string, double?> values)
    {
        var digitalTwin = message.Data(1) is not null;
        var state = message.Number(digitalTwin ? 2 : 1);
        var active = digitalTwin
            ? state switch { 1 => 1d, 2 => 0d, _ => (double?)null }
            : state switch { >= 4 and <= 8 => 1d, 1 => 0d, _ => (double?)null };
        Put(values, TraySignals.ClimateActiveKey, active);
        Put(values, NowTelemetry.ClimateMinutes, Whole(message, 3, 1, 1440));
        Put(values, NowTelemetry.ClimateReportedAt, digitalTwin ? Timestamp(message, 1) : null);
        if (!digitalTwin)
        {
            return;
        }

        var interior = message.DecimalNumber(7);
        Put(values, "interiorTemperatureCelsius", interior is >= -100 and <= 100 ? interior : null);
        var requested = message.DecimalNumber(8) ?? message.Number(8);
        Put(values, NowTelemetry.ClimateRequestedTemperature, requested is >= 5 and <= 35 ? requested : null);
        // Wire levels 1…4 mean off, low, medium and high; 0 means the car did not say.
        Put(values, NowTelemetry.DriverSeatHeating, Whole(message, 9, 1, 4) - 1);
        Put(values, "passengerSeatHeatingLevel", Whole(message, 10, 1, 4) - 1);
        Put(values, "rearLeftSeatHeatingLevel", Whole(message, 11, 1, 4) - 1);
        Put(values, "rearRightSeatHeatingLevel", Whole(message, 12, 1, 4) - 1);
        Put(values, NowTelemetry.SteeringWheelHeating, Whole(message, 13, 1, 4) - 1);
        // 1 cooling, 2 heating, 3 neutral.
        Put(values, "climateVentilation", Whole(message, 6, 1, 3));
        Put(values, "climateSessionStartedAtUnixSeconds", Timestamp(message, 14));
        Put(values, "climateSessionEndsAtUnixSeconds", Timestamp(message, 16));
        // 1 manually from the car, 2 remote, 3 timer, 4 keep climate.
        Put(values, "climateStartReason", Whole(message, 15, 1, 4));
    }

    private static void Cleaning(ProtoMessage message, Dictionary<string, double?> values) =>
        Put(values, NowTelemetry.Cleaning, message.Number(6) switch { 1 => 1d, 2 => 0d, _ => null });

    private static void Weather(ProtoMessage message, Dictionary<string, double?> values)
    {
        var report = Nested(message, 1) ?? message;
        Put(values, NowTelemetry.AmbientTemperature,
            report.DecimalNumber(2) is >= -100 and <= 100 and { } degrees ? degrees : null);
        Put(values, "weatherReportedAtUnixSeconds", Whole(report, 1, 1, 253402300799999) / 1000);
    }

    private static void Location(ProtoMessage message, Dictionary<string, double?> values)
    {
        // The report time follows the pair: a nested timestamp, or plain seconds in the same place.
        (double Latitude, double Longitude, double? ReportedAt)? Pair(ProtoMessage? candidate, int first) =>
            candidate?.DecimalNumber(first) is >= -180 and <= 180 and { } lon
            && candidate.DecimalNumber(first + 1) is >= -90 and <= 90 and { } lat
                ? (lat, lon, Timestamp(candidate, first + 2) ?? Whole(candidate, first + 2, 1, 253402300799))
                : null;
        var direct = Pair(message, 1);
        var shifted = Pair(message, 2);
        var field2 = Pair(Nested(message, 2), 1);
        var field5 = Pair(Nested(message, 5), 1);
        var candidates = new[] { direct, shifted, field2, field5 }.Where(item => item.HasValue)
            .Select(item => item!.Value).ToArray();
        if (candidates.Select(item => (item.Latitude, item.Longitude)).Distinct().Count() == 1)
        {
            Put(values, "latitude", candidates[0].Latitude);
            Put(values, "longitude", candidates[0].Longitude);
            Put(values, NowTelemetry.LocationReportedAt,
                candidates.Select(item => item.ReportedAt).FirstOrDefault(at => at.HasValue));
        }
    }

    private static ProtoMessage? Nested(ProtoMessage? message, int field) =>
        message?.Data(field) is { } data ? ProtoMessage.TryParse(data) : null;

    private static double? Timestamp(ProtoMessage message, int field) =>
        Whole(Nested(message, field), 1, 1, 253402300799);

    private static double? Whole(ProtoMessage? message, int field, ulong minimum, ulong maximum) =>
        message?.Number(field) is { } number && number >= minimum && number <= maximum ? number : null;

    private static double? TwoIsTrue(ulong? value) => value switch { 2 => 1d, 1 => 0d, _ => null };

    private static void Put(Dictionary<string, double?> values, string key, double? value)
    {
        if (value is not null)
        {
            values[key] = value;
        }
    }
}
