using System.Text;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;

namespace Hisingen.Persistence.Providers;

internal sealed class PolestarNowClient(
    PolestarCommandClient transport, Func<DateTimeOffset>? now = null)
{
    private readonly Func<DateTimeOffset> now = now ?? (() => DateTimeOffset.UtcNow);
    private static readonly Uri Pccs = new(PolestarCommandClient.PccsEndpoint);

    internal async Task<IReadOnlyDictionary<string, double?>> ReadAsync(
        string vin, string accessToken, IReadOnlySet<string> features, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var token = deadline.Token;
        var reads = new List<Task<IReadOnlyDictionary<string, double?>>>();
        bool Enabled(AppFeature feature) => features.Contains(AppFeatures.Id(feature));
        void Add(Uri host, string path, ProtoWriter request, Action<ProtoMessage, Dictionary<string, double?>> decode,
            bool envelope = true) => reads.Add(ReadOneAsync(host, path, vin, accessToken, request, decode, envelope, token));

        var charging = Enabled(AppFeature.ChargingDetails) || Enabled(AppFeature.RemoteCharging);
        if (charging)
        {
            var chronos = new ProtoWriter().Message(1, new ProtoWriter().String(1, Guid.NewGuid().ToString())
                .String(2, vin).String(3, "RCS").Message(4, new ProtoWriter()
                    .Int(1, (long)TimeZoneInfo.Local.GetUtcOffset(DateTimeOffset.UtcNow).TotalMinutes)));
            Add(Pccs, "/pccs.chronos.services.v1.TargetSocService/GetTargetSoc", chronos,
                (message, values) => Put(values, "targetSoc", Whole(message, 1, 1, 100)));
            Add(Pccs, "/pccs.chronos.services.v1.AmpLimitService/GetAmpLimit", chronos,
                (message, values) => Put(values, VolvoProvider.ChargingCurrentLimitKey, Whole(message, 1, 1, 64)));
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
                    Add(c3, "/services.vehiclestates.availability.AvailabilityService/GetLatestAvailability",
                        vehicle, Availability);
                }
                if (charging)
                {
                    Add(c3, "/services.vehiclestates.battery.BatteryService/GetLatestBattery", vehicle, Battery);
                }

                if (Enabled(AppFeature.ExteriorStatus) || Enabled(AppFeature.RemoteLocks) || Enabled(AppFeature.RemoteWindows))
                {
                    Add(c3, "/services.vehiclestates.exterior.ExteriorService/GetLatestExterior", vehicle, Exterior);
                }

                if (Enabled(AppFeature.TyreAndWarnings) || Enabled(AppFeature.VehicleHealth))
                {
                    Add(c3, "/services.vehiclestates.health.HealthService/GetHealth", vinField2, Health);
                }

                if (Enabled(AppFeature.ClimateStatus) || Enabled(AppFeature.RemoteClimate))
                {
                    Add(c3, "/services.vehiclestates.parkingclimatization.ParkingClimatizationService/GetLatestParkingClimatization",
                        vehicle, Climate);
                }

                if (Enabled(AppFeature.AirQuality) || Enabled(AppFeature.RemotePreCleaning))
                {
                    Add(c3, "/services.vehiclestates.precleaning.PreCleaningService/GetPreCleaning", vinField2, Cleaning);
                }

                if (Enabled(AppFeature.VehicleWeather))
                {
                    Add(c3, "/weather.WeatherService/GetWeatherReport", vinField1, Weather, envelope: false);
                }

                if (Enabled(AppFeature.VehicleLocation))
                {
                    Add(c3, "/dtlinternet.DtlInternetService/GetLastKnownLocation", vinField1, Location, envelope: false);
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }

        var result = new Dictionary<string, double?>(StringComparer.Ordinal);
        foreach (var read in await Task.WhenAll(reads).ConfigureAwait(false))
        {
            foreach (var (key, value) in read)
            {
                result[key] = value;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    private async Task<IReadOnlyDictionary<string, double?>> ReadOneAsync(
        Uri host, string path, string vin, string token, ProtoWriter request,
        Action<ProtoMessage, Dictionary<string, double?>> decode, bool envelope, CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, double?>(StringComparer.Ordinal);
        try
        {
            var reply = await transport.ReadVehicleReplyAsync(host, path, vin, token, request, cancellationToken)
                .ConfigureAwait(false);
            var data = reply.Message;
            if (data is null || ProtoMessage.TryParse(data) is not { } response)
            {
                return values;
            }

            if (envelope && response.Data(2) is { Length: > 0 } reported
                && !Encoding.UTF8.GetString(reported).Equals(vin, StringComparison.OrdinalIgnoreCase))
            {
                return values;
            }

            if ((envelope ? Nested(response, 3) : response) is { } message)
            {
                decode(message, values);
                StampSuccessfulObservation(path, values);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or IOException)
        {
            // Optional endpoints can be unavailable independently of the main telemetry read.
        }

        return values;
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
        Put(values, "range", Whole(message, 4, 0, 2000));
        Put(values, "minutesToFull", Whole(message, 5, 0, 1440));
        if (Whole(message, 10, 0, 1_000_000) is { } power)
        {
            Put(values, "chargingPowerWatts", power);
            Put(values, NowTelemetry.ChargingPowerReportedAt, Timestamp(message, 1));
        }
        Put(values, NowTelemetry.ChargingCurrent, Whole(message, 11, 0, 1000));
        Put(values, NowTelemetry.ChargingVoltage, Whole(message, 18, 0, 2000));
        Put(values, "reportedAtUnixSeconds", Timestamp(message, 1));
    }

    private static void Exterior(ProtoMessage message, Dictionary<string, double?> values)
    {
        string[] panels = ["frontLeftDoor", "frontRightDoor", "rearLeftDoor", "rearRightDoor",
            "frontLeftWindow", "frontRightWindow", "rearLeftWindow", "rearRightWindow", "hood", "tailgate", "tankLid", "sunroof"];
        if (Enumerable.Range(2, 15).Any(field => message.Number(field) is not null))
        {
            Put(values, NowTelemetry.Locked, TwoIsTrue(message.Number(2)));
            Put(values, TraySignals.AlarmTriggeredKey, TwoIsTrue(message.Number(15)));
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

        var requested = message.DecimalNumber(8) ?? message.Number(8);
        Put(values, NowTelemetry.ClimateRequestedTemperature, requested is >= 5 and <= 35 ? requested : null);
        // Wire levels 1…4 mean off, low, medium and high; 0 means the car did not say.
        Put(values, NowTelemetry.DriverSeatHeating, Whole(message, 9, 1, 4) - 1);
        Put(values, NowTelemetry.SteeringWheelHeating, Whole(message, 13, 1, 4) - 1);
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
