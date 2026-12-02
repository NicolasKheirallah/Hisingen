using System.Text;
using Hisingen.Domain;

namespace Hisingen.Persistence.Providers;

/// <summary>
/// The read-only car services the macOS app queries beside the main telemetry: equipment,
/// software, trip meters, connectivity, air quality, health detail, saved charge locations and
/// timers. Each read is behind its feature switch and fails on its own.
/// </summary>
internal sealed class PolestarCarDataClient(
    PolestarCommandClient transport, Action<string>? diagnostics = null)
{
    private const string Chronos = "/pccs.chronos.services.";
    private static readonly Uri Pccs = new(PolestarCommandClient.PccsEndpoint);

    internal async Task<PolestarCarData> ReadAsync(
        string vin, string accessToken, IReadOnlySet<string> features, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var token = deadline.Token;
        bool On(params AppFeature[] any) => any.Any(feature => features.Contains(AppFeatures.Id(feature)));

        Uri? c3 = null;
        try
        {
            c3 = await transport.ResolveReadHostAsync(accessToken, token).ConfigureAwait(false);
        }
        catch (Exception exception) when (Optional(exception, cancellationToken))
        {
            diagnostics?.Invoke("car service discovery did not answer");
        }

        async Task<T?> Read<T>(
            bool wanted, Uri? host, string path, ProtoWriter request, Func<ProtoMessage, T?> decode)
            where T : class
        {
            if (!wanted || host is null)
            {
                return null;
            }

            var name = path[(path.LastIndexOf('/') + 1)..];
            try
            {
                var reply = await transport
                    .ReadVehicleReplyAsync(host, path, vin, accessToken, request, token).ConfigureAwait(false);
                var data = reply.Message;
                var decoded = data is not null && ProtoMessage.TryParse(data) is { } message ? decode(message) : null;
                if (decoded is null)
                {
                    // Keep provider detail out of diagnostics; only the fact of a refusal is safe.
                    diagnostics?.Invoke(reply.Refusal is null
                        ? name + " answered without readings"
                        : name + " was refused by the service");
                }

                return decoded;
            }
            catch (Exception exception) when (Optional(exception, cancellationToken))
            {
                diagnostics?.Invoke(name + " did not answer: " + exception.GetType().Name);
                return null;
            }
        }

        // The payload of a vehicle-state reply sits beside the VIN it answers for.
        Func<ProtoMessage, T?> Enveloped<T>(Func<ProtoMessage, T?> decode)
            where T : class => reply =>
                reply.Data(2) is { Length: > 0 } reported
                && !Encoding.UTF8.GetString(reported).Equals(vin, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : Nested(reply, 3) is { } payload ? decode(payload) : null;

        ProtoWriter Vehicle() => new ProtoWriter().String(1, Guid.NewGuid().ToString()).String(2, vin);
        ProtoWriter Short() => new ProtoWriter().String(2, vin);
        ProtoWriter Timers() => new ProtoWriter().Message(1, new ProtoWriter()
            .String(1, Guid.NewGuid().ToString()).String(2, vin).String(3, "RCS").Message(4, new ProtoWriter()
                .Int(1, (long)TimeZoneInfo.Local.GetUtcOffset(DateTimeOffset.UtcNow).TotalMinutes)));

        var equipment = Read(
            On(AppFeature.VehicleIdentity, AppFeature.SoftwareUpdates, AppFeature.BatteryDiagnostics),
            c3, "/car_information.CarInformation/GetMyCars", Vehicle(), reply => Equipment(reply, vin));
        var software = Read(On(AppFeature.SoftwareUpdates, AppFeature.RemoteOta), c3,
            "/ota_mobcache.OtaDiscoveryService/GetSoftwareInfo",
            new ProtoWriter().String(1, vin).String(2, "en"),
            reply => Nested(reply, 1) is { } payload ? Software(payload) : null);
        var trips = Read(On(AppFeature.TripMeters), c3,
            "/services.vehiclestates.odometer.OdometerService/GetOdometer", Short(), Enveloped(Trips));
        var connectivity = Read(On(AppFeature.ConnectivityDiagnostics), c3,
            "/services.vehiclestates.dashboard.DashboardService/GetLatestDashboard", Vehicle(),
            Enveloped(Connectivity));
        var air = Read(On(AppFeature.AirQuality, AppFeature.RemotePreCleaning), c3,
            "/services.vehiclestates.precleaning.PreCleaningService/GetPreCleaning", Short(), Enveloped(AirQuality));
        var health = Read(On(AppFeature.TyreAndWarnings, AppFeature.VehicleHealth), c3,
            "/services.vehiclestates.health.HealthService/GetHealth", Short(), Enveloped(Health));
        var showLocations = On(AppFeature.ChargeLocations);
        var showSchedules = On(AppFeature.ChargingSchedule, AppFeature.RemoteSchedules);
        var chargeLocations = Read(showLocations || showSchedules, Pccs,
            Chronos + "v1.ChargeLocationService/GetChargeLocations", Timers(),
            reply => reply);
        var globalTimer = Read(showSchedules, Pccs,
            Chronos + "v2.GlobalChargeTimerService/GetGlobalChargeTimerStream", Timers(), GlobalTimer);
        var climateTimers = Read(On(AppFeature.ClimateStatus, AppFeature.RemoteSchedules), Pccs,
            Chronos + "v1.ParkingClimateTimerService/GetTimers", Timers(), ClimateTimerState);

        await Task.WhenAll(equipment, software, trips, connectivity, air, health, chargeLocations,
            globalTimer, climateTimers).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var locations = showLocations && chargeLocations.Result is { } locationReply
            ? Locations(locationReply) : null;
        var locationSchedules = showSchedules && chargeLocations.Result is { } scheduleReply
            ? LocationSchedules(scheduleReply) : null;
        return new PolestarCarData(
            equipment.Result, software.Result, trips.Result, connectivity.Result, air.Result, health.Result,
            locations, globalTimer.Result, climateTimers.Result?.Schedules,
            climateTimers.Result is { } state ? new ClimateScheduleObservation(DateTimeOffset.UtcNow, state.Complete) : null,
            locationSchedules);
    }

    private static bool Optional(Exception exception, CancellationToken caller) =>
        exception is HttpRequestException or IOException
        || (exception is OperationCanceledException && !caller.IsCancellationRequested);

    internal static CarEquipment? Equipment(ProtoMessage reply, string vin)
    {
        foreach (var entry in reply.RepeatedData(1))
        {
            var car = Nested(ProtoMessage.TryParse(entry), 1);
            if (car is null || !string.Equals(Text(car, 1), vin, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var charging = Nested(car, 35);
            var propulsion = Nested(car, 40);
            var key = Nested(car, 39);
            var target = Nested(charging, 8);
            var phones = Nested(key, 3);
            string[] phoneNames = ["Apple", "Google", "Samsung", "Huawei", "Xiaomi", "Vivo", "Oppo",
                "Motorola", "OnePlus"];
            var lights = car.RepeatedNumbers(73).Select(MonitoredLight).ToArray();
            return new CarEquipment(
                Market: Text(car, 10),
                InstalledSoftwareVersion: Text(car, 9),
                Drivetrain: Label(propulsion, 1, "AWD", "RWD", "FWD"),
                Motor: Label(propulsion, 6, "Electric", "Diesel", "Petrol", "Petrol hybrid", "Diesel hybrid"),
                BatteryCapacityKwh: Positive(Numeric(propulsion, 5)),
                GrossWeightKg: Positive(Numeric(car, 44)),
                DriverSide: Label(car, 46, "Left", "Right"),
                Infotainment: Label(Nested(car, 42), 6, "None", "Sensus (MCA)", "Sensus (SPA/CMA)", "Android",
                    "Android (Geely)"),
                Doors: car.Number(43) is >= 1 and <= 10 and { } doors ? (int)doors : null,
                ChargePort: Label(charging, 2, "None", "Left", "Right"),
                DigitalKey: Label(key, 1, "None", "Polestar 1", "Polestar 2", "CCC"),
                DailyChargeTarget: target?.Number(6) is > 0 && target.Number(5) is >= 1 and <= 100 and { } daily
                    ? (int)daily : null,
                PlugAndCharge: charging?.Number(29) is { } plug ? plug != 0 : null,
                CompatiblePhones: phones is null ? null
                    : phoneNames.Where((_, index) => phones.Number(index + 1) is > 0).ToArray(),
                MonitoredLights: lights.Length == 0 ? null : lights)
            {
                AdvertisedCapabilities = PolestarCommandClient.ReadAdvertisedCapabilities(car)
            };
        }

        return null;
    }

    internal static CarSoftware? Software(ProtoMessage message)
    {
        var raw = message.Number(4) ?? 0;
        var state = raw switch
        {
            1 => "Download authorized",
            2 => "Downloading",
            3 => "Downloaded",
            4 => "Download failed",
            5 or 6 or 13 => "Installing",
            7 => "Aborted",
            8 or 11 => "Failed",
            9 => "Up to date",
            10 => "Deferred",
            12 => "Scheduled",
            15 => "Update announced",
            _ => "Unknown"
        };
        var version = Text(message, 6);
        var title = Text(Nested(message, 2), 1);
        var updated = Time(Nested(message, 10));
        var scheduled = Time(Nested(Nested(message, 8), 2));
        return version is null && title is null && raw == 0 && updated is null
            ? null
            : new CarSoftware(version, title, state, updated, scheduled);
    }

    internal static CarTrips? Trips(ProtoMessage message)
    {
        var metres = message.Number(2);
        var result = new CarTrips(
            metres is > 0 ? metres.Value / 1000d : null,
            Positive(Numeric(message, 3)),
            Positive(Numeric(message, 4)),
            Positive(Numeric(message, 7)),
            Whole(message, 5),
            Whole(message, 6),
            Whole(message, 8),
            Time(Nested(message, 1)));
        return result with { ReportedAt = null } == new CarTrips(null, null, null, null, null, null, null, null)
            ? null
            : result;
    }

    internal static CarConnectivity? Connectivity(ProtoMessage message)
    {
        var state = message.Number(1) switch
        {
            1 => "Unavailable",
            2 => "Disconnected",
            3 => "Connected",
            _ => null
        };
        var network = Label(message, 3, "Unknown", "CDMA 1X", "CDMA EVDO", "WCDMA", "GSM", "LTE", "5G");
        var signal = Label(message, 4, "Unknown", "Poor", "Good", "Strong");
        var wake = Label(message, 6, "Scheduled climate", "Charging active", "Telemetry poll");
        return state is null && network is null && signal is null && wake is null
            ? null
            : new CarConnectivity(state ?? "Unknown", network, signal, wake, Time(Nested(message, 2)));
    }

    internal static CarAirQuality? AirQuality(ProtoMessage message)
    {
        var result = new CarAirQuality(Whole(message, 9), Whole(message, 10), Whole(message, 14),
            Whole(message, 15), Whole(message, 16), Time(Nested(message, 2)));
        return result is { Index: null, Pm25: null, Pm10: null, OutsidePm25: null, FilterPercent: null }
            ? null
            : result;
    }

    internal static CarHealth? Health(ProtoMessage message)
    {
        // Fields 14…35 are one lamp each; 2 means the car reports a failure.
        string[] lamps = ["Left brake light", "Centre brake light", "Right brake light", "Front fog light",
            "Rear fog light", "Front-left position light", "Front-right position light",
            "Rear-left position light", "Rear-right position light", "Left high beam", "Right high beam",
            "Left low beam", "Right low beam", "Left daytime running light", "Right daytime running light",
            "Light 29", "Left front indicator", "Right front indicator", "Left rear indicator",
            "Right rear indicator", "Licence plate light", "Side marker light"];
        var failed = new List<string>();
        var reported = false;
        for (var index = 0; index < lamps.Length; index++)
        {
            if (message.Number(14 + index) is { } state)
            {
                reported = true;
                if (state == 2)
                {
                    failed.Add(lamps[index]);
                }
            }
        }

        var lowVoltage = message.Number(38) is { } battery ? battery == 2 : (bool?)null;
        var hours = Whole(message, 2);
        return !reported && lowVoltage is null && hours is null
            ? null
            : new CarHealth(hours, reported ? failed : null, lowVoltage, Time(Nested(message, 1)));
    }

    internal static IReadOnlyList<CarChargeLocation> Locations(ProtoMessage reply) =>
        reply.RepeatedData(3).Select(Parse)
            .Where(location => location is not null && Text(location, 2) is not null)
            .Select(location => new CarChargeLocation(
                Text(location, 2)!, Text(location, 3), Whole(location, 5), Whole(location, 6),
                location!.Number(7) == 1))
            .ToArray();

    internal static IReadOnlyList<PlanSchedule> LocationSchedules(ProtoMessage reply)
    {
        var result = new List<PlanSchedule>();
        foreach (var location in reply.RepeatedData(3).Select(Parse))
        {
            if (location is null)
            {
                continue;
            }

            var id = Text(location, 2);
            var name = Text(location, 3);
            foreach (var timer in location.RepeatedData(10).Select(Parse))
            {
                if (timer is not null && DailyTime(Nested(timer, 3)) is { } start
                    && DailyTime(Nested(timer, 4)) is { } stop)
                {
                    result.Add(new PlanSchedule(ScheduleKind.LocationCharging, id, result.Count,
                        start.Hour, start.Minute, stop.Hour, stop.Minute, Weekdays(timer, 5),
                        timer.Number(2) == 1, name));
                }
            }

            foreach (var departure in location.RepeatedData(11).Select(Parse))
            {
                if (departure is not null && DailyTime(Nested(departure, 3)) is { } time)
                {
                    result.Add(new PlanSchedule(ScheduleKind.Departure, id, result.Count,
                        time.Hour, time.Minute, Weekdays: Weekdays(departure, 4),
                        IsActive: departure.Number(2) == 1, LocationName: name));
                }
            }
        }

        return result;
    }

    internal static IReadOnlyList<PlanSchedule>? GlobalTimer(ProtoMessage reply) =>
        Nested(reply, 1) is { } timer && DailyTime(Nested(timer, 1)) is { } start
        && DailyTime(Nested(timer, 2)) is { } stop
            ? [new PlanSchedule(ScheduleKind.GlobalCharging, null, 0, start.Hour, start.Minute,
                stop.Hour, stop.Minute, IsActive: timer.Number(3) == 1)]
            : null;

    internal static IReadOnlyList<PlanSchedule> ClimateTimers(ProtoMessage reply)
    {
        var deleted = reply.RepeatedData(5).Select(Parse)
            .Select(entry => Text(entry, 1)).ToHashSet(StringComparer.Ordinal);
        var timers = new SortedDictionary<string, PlanSchedule>(StringComparer.Ordinal);
        foreach (var entry in reply.RepeatedData(3).Concat(reply.RepeatedData(4)).Select(Parse))
        {
            if (entry is not null && Text(entry, 1) is { } id && !deleted.Contains(id)
                && DailyTime(Nested(entry, 3)) is { } time)
            {
                timers[id] = new PlanSchedule(ScheduleKind.Climate, id, Whole(entry, 2) ?? 0,
                    time.Hour, time.Minute, Weekdays: Weekdays(entry, 6), IsActive: entry.Number(4) == 1);
            }
        }

        return timers.Values.ToArray();
    }

    internal sealed record ClimateTimerRead(IReadOnlyList<PlanSchedule> Schedules, bool Complete);

    internal static ClimateTimerRead ClimateTimerState(ProtoMessage reply)
    {
        var entries = reply.RepeatedData(3).Select(Parse).ToArray();
        var ids = entries.Select(entry => Text(entry, 1)).ToArray();
        var complete = !reply.RepeatedData(4).Any() && !reply.RepeatedData(5).Any()
            && entries.All(entry => entry is not null && !string.IsNullOrWhiteSpace(Text(entry, 1))
                && DailyTime(Nested(entry, 3)) is not null && entry.Number(2) is <= 31)
            && ids.Distinct(StringComparer.Ordinal).Count() == ids.Length;
        return new ClimateTimerRead(ClimateTimers(reply), complete);
    }

    private static string MonitoredLight(ulong value)
    {
        string[] names = ["Brake light left", "Brake light centre", "Brake light right",
            "Position light front left", "Position light front right", "Position light rear left",
            "Position light rear right", "High beam left", "High beam right", "Low beam left",
            "Low beam right", "Daytime running light left", "Daytime running light right",
            "Turn indicator front left", "Turn indicator front right", "Turn indicator rear left",
            "Turn indicator rear right", "Registration plate", "Front fog light", "Rear fog light",
            "Side marker lights"];
        return value >= 1 && value <= (ulong)names.Length ? names[value - 1] : $"Light {value}";
    }

    private static IReadOnlyList<PlanWeekday> Weekdays(ProtoMessage message, int field) =>
        message.RepeatedNumbers(field).Where(day => day is >= 1 and <= 7)
            .Select(day => (PlanWeekday)day).Distinct().ToArray();

    /// <summary>{1: hour, 2: minute}; an omitted member is zero on the wire.</summary>
    private static (int Hour, int Minute)? DailyTime(ProtoMessage? message)
    {
        if (message is null)
        {
            return null;
        }

        var hour = message.Number(1) ?? 0;
        var minute = message.Number(2) ?? 0;
        return hour < 24 && minute < 60 ? ((int)hour, (int)minute) : null;
    }

    private static ProtoMessage? Parse(byte[] data) => ProtoMessage.TryParse(data);

    private static ProtoMessage? Nested(ProtoMessage? message, int field) =>
        message?.Data(field) is { } data ? ProtoMessage.TryParse(data) : null;

    private static string? Text(ProtoMessage? message, int field) =>
        message?.Data(field) is { Length: > 0 } data ? Encoding.UTF8.GetString(data) : null;

    private static double? Numeric(ProtoMessage? message, int field) =>
        message?.DecimalNumber(field) ?? message?.Number(field);

    private static double? Positive(double? value) => value is > 0 ? value : null;

    private static int? Whole(ProtoMessage? message, int field) =>
        message?.Number(field) is > 0 and <= int.MaxValue and { } value ? (int)value : null;

    /// <summary>The label for a 1-based ordinal; 0 or an unlisted value is not reported.</summary>
    private static string? Label(ProtoMessage? message, int field, params string[] labels) =>
        message?.Number(field) is { } value && value >= 1 && value <= (ulong)labels.Length
            ? labels[value - 1]
            : null;

    private static DateTimeOffset? Time(ProtoMessage? message) =>
        message?.Number(1) is > 0 and <= 253402300799 and { } seconds
            ? DateTimeOffset.FromUnixTimeSeconds((long)seconds)
            : null;
}
