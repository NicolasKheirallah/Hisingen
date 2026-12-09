using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Hisingen.Domain;

namespace Hisingen.Persistence.Providers;

/// <summary>
/// The read-only car services the macOS app queries beside the main telemetry: equipment,
/// software, trip meters, connectivity, air quality, saved charge locations and timers. Health is
/// read once by <see cref="PolestarNowClient"/> and merged in by the provider, so this client never
/// duplicates that call. Each remaining read is behind its feature switch and fails on its own.
/// </summary>
internal sealed class PolestarCarDataClient(
    PolestarCommandClient transport, Action<string>? diagnostics = null, Func<string>? locale = null,
    Func<DateTimeOffset>? now = null)
{
    private const string Chronos = "/pccs.chronos.services.";
    private static readonly Uri Pccs = new(PolestarCommandClient.PccsEndpoint);
    private static readonly TimeSpan ExceptionBackoff = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RefusalBackoff = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan EmptyBackoff = TimeSpan.FromHours(1);
    private readonly Func<string> softwareLocale = locale ?? (() => CultureInfo.CurrentUICulture.Name);
    private readonly Func<DateTimeOffset> clock = now ?? (() => DateTimeOffset.UtcNow);
    // A car that does not expose an optional service keeps answering empty. Remember that per
    // car and read so the refresh loop does not ask again every cycle or log the same absence.
    private readonly ConcurrentDictionary<string, DateTimeOffset> backoff = new(StringComparer.Ordinal);
    private readonly C3ReadCache reads = new();

    private readonly record struct Endpoint(Uri? Host, string Path, bool Envelope = false);

    internal async Task<PolestarCarData> ReadAsync(
        string vin, string accessToken, string? alternateAccessToken,
        IReadOnlySet<string> features, CancellationToken cancellationToken,
        IReadOnlyDictionary<VehicleCapability, bool>? advertisedCapabilities = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var token = deadline.Token;
        var unauthorizedStatus = 0;
        bool On(params AppFeature[] any) => any.Any(feature => features.Contains(AppFeatures.Id(feature)));
        bool RefusedByVehicle(VehicleCapability capability) =>
            advertisedCapabilities is { } capabilities
            && capabilities.TryGetValue(capability, out var supported)
            && !supported;

        Uri? c3 = null;
        try
        {
            c3 = await transport.ResolveReadHostAsync(accessToken, alternateAccessToken, token).ConfigureAwait(false);
        }
        catch (Exception exception) when (Optional(exception, cancellationToken))
        {
            diagnostics?.Invoke("car service discovery did not answer");
        }

        async Task<T?> Read<T>(
            bool wanted, IReadOnlyList<Endpoint> endpoints, ProtoWriter request,
            Func<ProtoMessage, T?> decode, TimeSpan lifetime, string reading)
            where T : class
        {
            if (!wanted || endpoints.All(endpoint => endpoint.Host is null))
            {
                return null;
            }

            var cacheKey = vin + "/" + reading;
            var at = clock();
            if (reads.TryGet<T>(cacheKey, at, out var cached))
            {
                return cached;
            }

            if (backoff.TryGetValue(cacheKey, out var retryAt) && retryAt > at)
            {
                return null;
            }

            return await reads.CoalesceAsync(cacheKey,
                () => ReadUncached(endpoints, request, decode, lifetime, reading, cacheKey)).ConfigureAwait(false);
        }

        async Task<T?> ReadUncached<T>(
            IReadOnlyList<Endpoint> endpoints, ProtoWriter request, Func<ProtoMessage, T?> decode,
            TimeSpan lifetime, string reading, string cacheKey)
            where T : class
        {
            string? lastRefusal = null;
            foreach (var endpoint in endpoints)
            {
                if (endpoint.Host is null)
                {
                    continue;
                }

                try
                {
                    var reply = await transport.ReadVehicleReplyAsync(
                        endpoint.Host, endpoint.Path, vin, accessToken, request, token).ConfigureAwait(false);
                    if (reply.UnauthorizedStatus is 401 or 403)
                    {
                        if (unauthorizedStatus == 0)
                        {
                            unauthorizedStatus = reply.UnauthorizedStatus;
                        }

                        // The provider renews and replays a 401/403 once, so never suppress that
                        // retry or try an alternate spelling of an endpoint the account cannot use.
                        return null;
                    }

                    var decoded = DecodeEndpoint(reply, endpoint.Envelope, decode);
                    if (decoded is not null)
                    {
                        reads.Store(cacheKey, clock(), lifetime, decoded);
                        backoff.TryRemove(cacheKey, out _);
                        return decoded;
                    }

                    if (reply.Refusal is { } refusal)
                    {
                        lastRefusal = refusal;
                        if (!CanTryAlternative(refusal))
                        {
                            backoff[cacheKey] = clock() + RefusalBackoff;
                            diagnostics?.Invoke(reading + " was refused by the service");
                            return null;
                        }
                    }
                    else
                    {
                        // An empty answer means "not reported by this car": stand down for
                        // the empty lifetime instead of asking the next spelling, which
                        // would treat a present-but-empty service as unimplemented.
                        backoff[cacheKey] = clock() + EmptyBackoff;
                        return null;
                    }
                }
                catch (Exception exception) when (Optional(exception, cancellationToken))
                {
                    backoff[cacheKey] = clock() + ExceptionBackoff;
                    diagnostics?.Invoke(reading + " did not answer: " + exception.GetType().Name);
                    return null;
                }
            }

            if (lastRefusal is not null)
            {
                backoff[cacheKey] = clock() + RefusalBackoff;
                // Keep provider detail out of diagnostics; only the fact of a refusal is safe.
                diagnostics?.Invoke(reading + " was refused by the service");
            }
            else
            {
                // An empty optional answer means "not reported by this car", not a failure.
                // Remember it for a while so the fan-out does not ask the same service every cycle.
                backoff[cacheKey] = clock() + EmptyBackoff;
            }

            return null;
        }

        T? DecodeEndpoint<T>(PolestarReadResult reply, bool envelope, Func<ProtoMessage, T?> decode)
            where T : class
        {
            if (reply.Message is not { } data || ProtoMessage.TryParse(data) is not { } message)
            {
                return null;
            }

            if (!envelope)
            {
                return decode(message);
            }

            // The payload of a vehicle-state reply sits beside the VIN it answers for.
            if (message.Data(2) is { Length: > 0 } reported
                && !Encoding.UTF8.GetString(reported).Equals(vin, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var payload = Nested(message, 3) ?? Nested(message, 1) ?? message;
            return decode(payload);
        }

        ProtoWriter Vehicle() => new ProtoWriter().String(1, Guid.NewGuid().ToString()).String(2, vin);
        ProtoWriter Short() => new ProtoWriter().String(2, vin);
        ProtoWriter Timers() => new ProtoWriter().Message(1, new ProtoWriter()
            .String(1, Guid.NewGuid().ToString()).String(2, vin).String(3, "RCS").Message(4, new ProtoWriter()
                .Int(1, (long)TimeZoneInfo.Local.GetUtcOffset(DateTimeOffset.UtcNow).TotalMinutes)));

        var equipment = Read(
            On(AppFeature.VehicleIdentity, AppFeature.SoftwareUpdates, AppFeature.BatteryDiagnostics),
            [new(c3, "/car_information.CarInformation/GetMyCars")], Vehicle(),
            reply => Equipment(reply, vin), C3OptionalReadPolicy.Static, "equipment");
        var softwareWanted = On(AppFeature.SoftwareUpdates, AppFeature.RemoteOta)
            && !RefusedByVehicle(VehicleCapability.SoftwareStatus);
        var software = Read(softwareWanted,
            [new(c3, "/ota_mobcache.OtaDiscoveryService/GetSoftwareInfo")],
            new ProtoWriter().String(1, vin).String(2, SoftwareLocale()),
            reply => Nested(reply, 1) is { } payload ? Software(payload) : null,
            C3OptionalReadPolicy.Static, "software");
        // The Scheduler is a second source of the schedule and software id. macOS asks it beside
        // GetSoftwareInfo, whose stream can be empty while a scheduled install still exists.
        var scheduleWanted = On(AppFeature.SoftwareUpdates, AppFeature.RemoteOta)
            && !RefusedByVehicle(VehicleCapability.SoftwareInstallControl);
        var softwareSchedule = Read(scheduleWanted,
            [new(c3, "/ota_mobcache.SchedulerService/GetSchedule")],
            new ProtoWriter().String(1, vin),
            reply => Nested(reply, 1) is { } scheduler ? SoftwareSchedule(scheduler) : null,
            C3OptionalReadPolicy.Static, "software-schedule");
        var trips = Read(On(AppFeature.TripMeters) && !RefusedByVehicle(VehicleCapability.TripMeters),
            [new(c3, "/services/vehiclestates.odometer.OdometerService/GetOdometer", Envelope: true)],
            Short(), Trips, C3OptionalReadPolicy.Live, "trips");
        // No connectivity capability is advertised by the Windows capability producers, so this
        // read stays feature-gated and relies on the empty/refusal stand-down to avoid a loop.
        var connectivity = Read(On(AppFeature.ConnectivityDiagnostics),
            [new(c3, "/services.vehiclestates.dashboard.DashboardService/GetLatestDashboard", Envelope: true)],
            Vehicle(), Connectivity, C3OptionalReadPolicy.Live, "connectivity");
        var airWanted = On(AppFeature.AirQuality, AppFeature.RemotePreCleaning)
            && !RefusedByVehicle(VehicleCapability.PreCleaning);
        var air = Read(airWanted,
            [
                new(c3, "/services.vehiclestates.precleaning.PreCleaningService/GetPreCleaning", Envelope: true),
                new(c3, "/services.vehiclestates.precleaning.PreCleaningService/GetLatestPreCleaning", Envelope: true),
                new(c3, "/services.vehiclestates.airquality.AirQualityService/GetLatestAirQuality", Envelope: true),
                new(c3, "/services.vehiclestates.airquality.AirQualityService/GetAirQuality", Envelope: true)
            ],
            Short(), AirQuality, C3OptionalReadPolicy.Live, "air-quality");
        var showLocations = On(AppFeature.ChargeLocations);
        var showSchedules = On(AppFeature.ChargingSchedule, AppFeature.RemoteSchedules);
        var chargeLocations = Read(showLocations || showSchedules,
            [new(Pccs, Chronos + "v1.ChargeLocationService/GetChargeLocations")],
            Timers(), reply => reply, C3OptionalReadPolicy.Static, "charge-locations");
        var globalTimer = Read(showSchedules,
            [new(Pccs, Chronos + "v2.GlobalChargeTimerService/GetGlobalChargeTimerStream")],
            Timers(), GlobalTimer, C3OptionalReadPolicy.Settings, "global-charge-timer");
        var climateTimers = Read(On(AppFeature.ClimateStatus, AppFeature.RemoteSchedules),
            [new(Pccs, Chronos + "v1.ParkingClimateTimerService/GetTimers")],
            Timers(), ClimateTimerState, C3OptionalReadPolicy.Settings, "parking-climate-timer");

        await Task.WhenAll(equipment, software, softwareSchedule, trips, connectivity, air,
            chargeLocations, globalTimer, climateTimers).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var locations = showLocations && chargeLocations.Result is { } locationReply
            ? Locations(locationReply) : null;
        var locationSchedules = showSchedules && chargeLocations.Result is { } scheduleReply
            ? LocationSchedules(scheduleReply) : null;
        return new PolestarCarData(
            equipment.Result, MergeSoftware(software.Result, softwareSchedule.Result),
            trips.Result, connectivity.Result, air.Result, null,
            locations, globalTimer.Result, climateTimers.Result?.Schedules,
            climateTimers.Result is { } state ? new ClimateScheduleObservation(DateTimeOffset.UtcNow, state.Complete) : null,
            locationSchedules, unauthorizedStatus);
    }

    private string SoftwareLocale()
    {
        try
        {
            var locale = softwareLocale()?.Trim();
            return string.IsNullOrEmpty(locale) ? "en" : locale;
        }
        catch (InvalidOperationException)
        {
            return "en";
        }
    }

    /// <summary>Clears per-car read stand-downs and cached optional readings when the account
    /// signs out or changes.</summary>
    internal void Reset()
    {
        backoff.Clear();
        reads.Clear();
    }

    /// <summary>A refusal that describes the endpoint rather than the account may be a spelling
    /// this backend does not deploy, so the next path in the list is worth trying. A permission or
    /// authorization refusal applies to every spelling and stops the ladder.</summary>
    internal static bool CanTryAlternative(string refusal) =>
        !refusal.Contains("authorization", StringComparison.OrdinalIgnoreCase)
        && !refusal.Contains("permitted", StringComparison.OrdinalIgnoreCase)
        && !refusal.Contains("permission", StringComparison.OrdinalIgnoreCase);

    /// <summary>GetSoftwareInfo's state and descriptions with the Scheduler's independent
    /// schedule, relative time, setter and software id. An empty info read with a live schedule
    /// still yields a Scheduled reading rather than dropping the install.</summary>
    internal static CarSoftware? MergeSoftware(CarSoftware? info, CarSoftwareSchedule? schedule)
    {
        if (info is null && schedule is null)
        {
            return null;
        }

        var merged = info ?? new CarSoftware(null, null,
            schedule?.ScheduledAt is null ? "Unknown" : "Scheduled", null, schedule?.ScheduledAt);
        return schedule is null ? merged : merged with
        {
            ScheduledAt = merged.ScheduledAt ?? schedule.ScheduledAt,
            ScheduleRelativeMinutes = schedule.RelativeMinutes,
            ScheduleSetBy = schedule.SetBy,
            SoftwareId = schedule.SoftwareId
        };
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
                AdvertisedCapabilities = PolestarCommandClient.ReadAdvertisedCapabilities(car),
                ContentCodes = Text(car, 47)?
                    .Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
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
        var description = Nested(message, 2);
        var title = Text(description, 1);
        // The long description is the release notes; the short one is the fallback when the
        // backend only carries the summary.
        var longDescription = Text(description, 3);
        var shortDescription = Text(description, 2);
        var releaseNotes = longDescription ?? shortDescription;
        var updated = Time(Nested(message, 10));
        var scheduled = Time(Nested(Nested(message, 8), 2));
        var installDuration = Nested(message, 5)?.Number(1) is > 0 and <= int.MaxValue and { } seconds
            ? (int)seconds : (int?)null;
        // `new_sw_version` is the target while an update is pending and the running version in a
        // settled state. Keep that distinction instead of claiming both at once.
        var settled = raw is 0 or 9;
        return version is null && title is null && releaseNotes is null && raw == 0 && updated is null
            ? null
            : new CarSoftware(version, title, state, updated, scheduled, releaseNotes)
            {
                RawState = raw is > 0 and <= int.MaxValue ? (int)raw : null,
                EstimatedInstallDurationSeconds = installDuration,
                InstalledVersion = settled ? version : null,
                LatestAvailableVersion = settled ? null : version,
                QbCode = Text(message, 3),
                Originator = Text(message, 11),
                ShortDescription = shortDescription
            };
    }

    /// <summary>
    /// Scheduler fields confirmed by the macOS source: 1 status, 2 relative_time, 3 scheduled_time,
    /// 4 software_id and 5 set_by. The backend answers -2 for "nothing scheduled"; only a positive
    /// countdown is kept, and the setter is kept only inside the enum the source knows.
    /// </summary>
    internal static CarSoftwareSchedule? SoftwareSchedule(ProtoMessage message)
    {
        var scheduledAt = Time(Nested(message, 3));
        var relative = message.Number(2) is { } rawRelative
            ? unchecked((int)rawRelative) : (int?)null;
        if (relative is <= 0 or > 10_080)
        {
            relative = null;
        }

        var setBy = message.Number(5) is >= 0 and <= 3 and { } rawSetBy ? (int)rawSetBy : (int?)null;
        var softwareId = Meaningful(Text(message, 4));
        return scheduledAt is null && relative is null && setBy is null && softwareId is null
            ? null
            : new CarSoftwareSchedule(scheduledAt, relative, setBy, softwareId);
    }

    private static string? Meaningful(string? text) =>
        text?.Trim() is { Length: > 0 } value && value is not ("null" or "undefined") ? value : null;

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
        var bars = message.Number(4) switch { 2 => 1, 3 => 3, 4 => 4, _ => (int?)null };
        return state is null && network is null && signal is null && wake is null
            ? null
            : new CarConnectivity(state ?? "Unknown", network, signal, wake, Time(Nested(message, 2)))
            {
                SignalBars = bars
            };
    }

    internal static CarAirQuality? AirQuality(ProtoMessage message)
    {
        var result = new CarAirQuality(Whole(message, 9), Whole(message, 10), Whole(message, 14),
            Whole(message, 15), Whole(message, 16), Time(Nested(message, 2)))
        {
            CleaningState = message.Number(6) switch
            {
                1 => "On",
                2 => "Off",
                3 => "Pending",
                _ => null
            },
            RuntimeRemainingMinutes = Whole(message, 11),
            StartedAt = Time(Nested(message, 4)),
            EndingAt = Time(Nested(message, 5)),
            StartReason = message.Number(7) is >= 1 and <= 4 and { } reason ? (int)reason : null,
            LastCycleValid = message.Number(8) is { } valid ? valid != 0 : null,
            ErrorKind = message.Number(13) is >= 0 and <= 5 and { } error ? (int)error : null,
            RawFields = ProtoRawFields.Unknown(message, AirQualityFields)
        };
        return result is { Index: null, Pm25: null, Pm10: null, OutsidePm25: null, FilterPercent: null }
            && result.CleaningState is null
            && result.RuntimeRemainingMinutes is null
            && result.StartedAt is null
            && result.EndingAt is null
            && result.StartReason is null
            && result.LastCycleValid is null
            && result.ErrorKind is null
            && result.RawFields is not { Count: > 0 }
            ? null
            : result;
    }

    /// <summary>The PreCleaning fields this build understands; everything else stays raw.</summary>
    private static readonly IReadOnlySet<int> AirQualityFields =
        new HashSet<int> { 2, 4, 5, 6, 7, 8, 9, 10, 11, 13, 14, 15, 16 };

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

        // Field 46 is a newer lamp block with its own wire numbering; a failing lamp keeps a
        // stable name (or its wire id) instead of being dropped.
        if (message.Data(46) is { } nested && ProtoMessage.TryParse(nested) is { } lightBlock)
        {
            for (var field = 1; field <= 48; field++)
            {
                if (lightBlock.Number(field) is not { } state)
                {
                    continue;
                }

                reported = true;
                if (state == 2)
                {
                    var name = HealthLightName(field) ?? $"Light {field}";
                    if (!failed.Contains(name, StringComparer.Ordinal))
                    {
                        failed.Add(name);
                    }
                }
            }
        }

        var lowVoltage = message.Number(38) is { } battery ? battery == 2 : (bool?)null;
        var hours = Whole(message, 2);
        return !reported && lowVoltage is null && hours is null
            ? null
            : new CarHealth(hours, reported ? failed : null, lowVoltage, Time(Nested(message, 1)));
    }

    /// <summary>Health.LightWarnings field ids, distinct from the MyCars light enum.</summary>
    private static string? HealthLightName(int field) => field switch
    {
        1 => "Front-left turn indicator",
        2 => "Front-right turn indicator",
        3 => "Rear-left turn indicator",
        4 => "Rear-right turn indicator",
        5 => "Left turn indicator",
        6 => "Right turn indicator",
        7 => "Left side turn indicator",
        8 => "Right side turn indicator",
        9 => "Left low beam",
        10 => "Right low beam",
        11 => "Low beam any",
        12 => "Left high beam",
        13 => "Right high beam",
        14 => "High beam any",
        15 => "Rear-left fog light",
        16 => "Rear-right fog light",
        17 => "Front fog light",
        18 => "Rear fog light",
        19 => "Left brake light",
        20 => "Right brake light",
        21 => "Centre brake light",
        22 => "Brake light any",
        23 => "Front-left position light",
        24 => "Front-right position light",
        25 => "Rear-left position light",
        26 => "Rear-right position light",
        27 => "Front position light",
        28 => "Rear position light",
        29 => "Left daytime running light",
        30 => "Right daytime running light",
        31 => "Daytime running light any",
        32 => "Registration plate light",
        33 => "Left side marker light",
        34 => "Right side marker light",
        35 => "Side marker light any",
        36 => "Left reverse light",
        37 => "Right reverse light",
        38 => "Reverse light any",
        39 => "Left concealable headlamp",
        40 => "Right concealable headlamp",
        41 => "Left cornering light",
        42 => "Right cornering light",
        _ => null
    };

    internal static IReadOnlyList<CarChargeLocation> Locations(ProtoMessage reply) =>
        reply.RepeatedData(3).Select(Parse)
            .Where(location => location is not null && Text(location, 2) is not null)
            .Select(location =>
            {
                // The coordinate message carries longitude first, then latitude.
                var coordinate = Nested(location, 4);
                var longitude = Numeric(coordinate, 1);
                var latitude = Numeric(coordinate, 2);
                return new CarChargeLocation(
                    Text(location, 2)!, Text(location, 3), Whole(location, 5), Whole(location, 6),
                    location!.Number(7) == 1,
                    latitude is >= -90 and <= 90 ? latitude : null,
                    longitude is >= -180 and <= 180 ? longitude : null);
            })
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
