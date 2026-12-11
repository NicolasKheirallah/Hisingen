using System.Globalization;
using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.History;

/// <summary>
/// Writes the history families the Windows recorder used to leave absent. The generic ledger has
/// held these kinds since the macOS import learned to read them; this pass turns a fresh snapshot
/// into warning, tyre, battery, cabin, air-quality and charging-state activity rows.
/// </summary>
/// <remarks>
/// A family is written only when the snapshot actually carries the reading. Warning rows follow the
/// source's open/close semantics: a reported clear closes an open episode, but an absent reading
/// leaves it open rather than pretending the car is clear.
/// </remarks>
public static class HistoryFamilyRecorder
{
    // Warning rows are state changes, not heartbeats. Reading the whole ledger keeps an old open
    // episode from being missed (and reopened) behind newer rows for other warnings.
    private const int WarningScanLimit = int.MaxValue;

    // exteriorLightWarning is a provider warning that the shared Now list does not carry yet.
    private static readonly string[] WarningCodes = NowTelemetry.Warnings
        .Append("exteriorLightWarning")
        .Distinct(StringComparer.Ordinal)
        .ToArray();

    // The normalized keys RecordWarnings can ever look up; OpenWarnings only needs the newest
    // row per such key, so the scan can stop as soon as every one has been seen.
    private static readonly HashSet<string> RequiredWarningKeys = WarningCodes
        .Select(HistoryFamilies.WarningKey)
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>Records every family the snapshot can prove, under one writer revision.</summary>
    public static int Record(
        VehicleHistoryStore store,
        TripHistoryScope scope,
        ReadingSnapshot snapshot,
        PolestarCarData? carData = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(scope);
        var revision = store.BeginWriter(scope);
        if (revision is null)
        {
            return 0;
        }

        var at = snapshot.FetchedAt;
        var written = 0;
        written += RecordWarnings(store, scope, snapshot, at, revision);
        written += RecordTyres(store, scope, snapshot, at, revision);
        written += RecordBattery(store, scope, snapshot, at, revision);
        written += RecordCabin(store, scope, snapshot, at, revision);
        written += RecordAirQuality(store, scope, snapshot, at, revision);
        written += RecordHealth(store, scope, snapshot, at, revision);
        written += RecordChargingActivity(store, scope, snapshot, at, revision);
        written += RecordCarData(store, scope, carData, at, revision);
        return written;
    }

    /// <summary>Connectivity and software state come from the car-data report rather than the
    /// flat reading, so they keep their own reporter and timestamp.</summary>
    private static int RecordCarData(
        VehicleHistoryStore store, TripHistoryScope scope, PolestarCarData? carData,
        DateTimeOffset at, string revision)
    {
        if (carData is null)
        {
            return 0;
        }

        var written = 0;
        if (carData.Connectivity is { } connectivity)
        {
            var title = connectivity.Network ?? "Connectivity";
            var note = string.Join(" · ", new[]
            {
                connectivity.Network, connectivity.Signal, connectivity.WakeReason
            }.Where(part => !string.IsNullOrWhiteSpace(part)));
            // The macOS connectivity gate: an unchanged network/signal/wake report inside the
            // hour is the same reading, not a new row on every refresh.
            if (!IsUnchangedConnectivity(store, scope, at, title, connectivity.State, note))
            {
                var payload = JsonSerializer.Serialize(new
                {
                    title,
                    value = connectivity.State,
                    note,
                    reportedAt = connectivity.UpdatedAt ?? at
                });
                written += Append(store, scope, HistoryKind.Connectivity, at, payload, revision);
            }
        }

        if (carData.Software is { } software && software.Version is { Length: > 0 } version
            && !IsCurrentSoftwareVersion(store, scope, version))
        {
            var payload = JsonSerializer.Serialize(new
            {
                title = "Software",
                version,
                value = software.State,
                description = software.ReleaseNotes ?? software.Title,
                reportedAt = software.UpdatedAt ?? at
            });
            written += Append(store, scope, HistoryKind.SoftwareVersion, at, payload, revision);
        }

        return written;
    }

    private static bool IsUnchangedConnectivity(
        VehicleHistoryStore store, TripHistoryScope scope, DateTimeOffset at,
        string title, string? value, string note)
    {
        var last = store.Read(scope, HistoryKind.Connectivity, limit: 1);
        if (last.Count == 0 || at - last[0].RecordedAt >= TimeSpan.FromHours(1))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(last[0].Payload);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && string.Equals(StringOf(root, "title"), title, StringComparison.Ordinal)
                && string.Equals(StringOf(root, "value"), value, StringComparison.Ordinal)
                && string.Equals(StringOf(root, "note"), note, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsCurrentSoftwareVersion(
        VehicleHistoryStore store, TripHistoryScope scope, string version)
    {
        foreach (var record in store.Read(scope, HistoryKind.SoftwareVersion, limit: 20))
        {
            try
            {
                using var document = JsonDocument.Parse(record.Payload);
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && StringOf(document.RootElement, "version") is { } current)
                {
                    return string.Equals(current, version, StringComparison.Ordinal);
                }
            }
            catch (JsonException)
            {
            }
        }

        return false;
    }

    private static int RecordWarnings(
        VehicleHistoryStore store, TripHistoryScope scope, ReadingSnapshot snapshot,
        DateTimeOffset at, string revision)
    {
        var open = OpenWarnings(store, scope);
        var reportedAt = ReadingTime(snapshot, "healthReportedAtUnixSeconds") ?? at;
        var written = 0;
        foreach (var code in WarningCodes)
        {
            if (NowTelemetry.Flag(snapshot, code) is not { } reported)
            {
                continue;
            }

            var key = HistoryFamilies.WarningKey(code);
            if (reported)
            {
                if (open.ContainsKey(key))
                {
                    continue;
                }

                var payload = JsonSerializer.Serialize(new
                {
                    code,
                    message = WarningTitle(code),
                    severity = "warning",
                    active = true,
                    isOpen = true,
                    reportedAt
                });
                written += Append(store, scope, HistoryKind.Warning, at, payload, revision);
            }
            else if (open.TryGetValue(key, out var episodeAt))
            {
                var payload = JsonSerializer.Serialize(new
                {
                    code,
                    message = WarningTitle(code),
                    severity = "warning",
                    active = false,
                    isOpen = false,
                    reportedAt,
                    clearedAt = reportedAt,
                    openedAt = episodeAt
                });
                written += Append(store, scope, HistoryKind.Warning, at, payload, revision);
            }
        }

        return written;
    }

    private static Dictionary<string, DateTimeOffset> OpenWarnings(
        VehicleHistoryStore store, TripHistoryScope scope)
    {
        var result = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in store.Read(scope, HistoryKind.Warning, limit: WarningScanLimit))
        {
            // Rows are newest first. Only the newest row for a code decides whether the episode is
            // still open; an older open row must not resurrect a warning the car has cleared.
            // One parse per row extracts the code, the open state and the open time together.
            string key;
            bool isOpen;
            DateTimeOffset? openedAt;
            try
            {
                using var document = JsonDocument.Parse(record.Payload);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || StringOf(root, "code", "warning", "subject") is not { Length: > 0 } code
                    || string.IsNullOrWhiteSpace(code))
                {
                    continue;
                }

                key = HistoryFamilies.WarningKey(code);
                if (!seen.Add(key))
                {
                    continue;
                }

                isOpen = HistoryFamilies.IsWarningOpen(root);
                openedAt = isOpen
                    ? TimeOf(root, "openedAt", "firstSeen", "reportedAt", "timestamp")
                    : null;
            }
            catch (JsonException)
            {
                continue;
            }

            if (isOpen)
            {
                result[key] = openedAt ?? record.RecordedAt;
            }

            // Every code the recorder can act on has its newest row accounted for; older rows
            // for those codes cannot change the result, and other codes are never looked up.
            if (RequiredWarningKeys.IsSubsetOf(seen))
            {
                break;
            }
        }

        return result;
    }

    private static string? StringOf(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                && value.GetString() is { Length: > 0 } text)
            {
                return text;
            }
        }

        return null;
    }

    private static DateTimeOffset? TimeOf(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var at))
            {
                return at;
            }
        }

        return null;
    }

    private static int RecordTyres(
        VehicleHistoryStore store, TripHistoryScope scope, ReadingSnapshot snapshot,
        DateTimeOffset at, string revision)
    {
        var reportedAt = ReadingTime(snapshot, "healthReportedAtUnixSeconds") ?? at;
        // Tyres change slowly. A refresh heartbeat must not add four rows every poll: keep a
        // reading when a wheel's value actually changed (≥ 1 kPa) or once an hour has passed.
        var previous = LatestTyreStates(store, scope);
        var written = 0;
        foreach (var wheel in NowTelemetry.Wheels)
        {
            if (NowTelemetry.Number(snapshot, NowTelemetry.TyrePressure(wheel)) is not { } kilopascals)
            {
                continue;
            }

            if (previous.TryGetValue(wheel, out var last)
                && Math.Abs(last.Kilopascals - kilopascals) < 1
                && reportedAt - last.At < TimeSpan.FromHours(1))
            {
                continue;
            }

            var payload = JsonSerializer.Serialize(new
            {
                position = wheel,
                kilopascals,
                referenceKilopascals = NowTelemetry.Number(snapshot, NowTelemetry.TyreReferencePressure(wheel)),
                reportedAt
            });
            written += Append(store, scope, HistoryKind.TyrePressure, at, payload, revision);
        }

        return written;
    }

    private static Dictionary<string, (DateTimeOffset At, double Kilopascals)> LatestTyreStates(
        VehicleHistoryStore store, TripHistoryScope scope)
    {
        var result = new Dictionary<string, (DateTimeOffset At, double Kilopascals)>(StringComparer.Ordinal);
        foreach (var record in store.Read(scope, HistoryKind.TyrePressure, limit: 16))
        {
            try
            {
                using var document = JsonDocument.Parse(record.Payload);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || StringOf(root, "position", "wheel", "corner") is not { Length: > 0 } position
                    || result.ContainsKey(position)
                    || DoubleOf(root, "kilopascals", "kPa", "pressureKpa", "pressure") is not { } pressure)
                {
                    continue;
                }

                result[position] = (
                    TimeOf(root, "reportedAt", "timestamp", "measuredAt") ?? record.RecordedAt,
                    pressure);
            }
            catch (JsonException)
            {
            }
        }

        return result;
    }

    private static int RecordBattery(
        VehicleHistoryStore store, TripHistoryScope scope, ReadingSnapshot snapshot,
        DateTimeOffset at, string revision)
    {
        var percent = NowTelemetry.Number(snapshot, "batteryChargeLevelPercent")
            ?? NowTelemetry.Number(snapshot, "battery");
        if (percent is not (>= 0 and <= 100))
        {
            return 0;
        }

        var plugged = Plugged(snapshot);
        // Mirror the macOS battery-level gate: keep a row when the level moved a point or
        // more, the cable state flipped, or 30 quiet minutes passed. Writing every refresh
        // filled the ledger with identical rows a parked car re-reports.
        if (LatestBatteryLevel(store, scope) is { } last
            && at - last.At < TimeSpan.FromMinutes(30)
            && Math.Abs(percent.Value - last.Percent) < 1
            && plugged == last.Plugged)
        {
            return 0;
        }

        var payload = JsonSerializer.Serialize(new
        {
            batteryPercent = percent,
            plugged,
            reportedAt = ReadingTime(snapshot, "reportedAtUnixSeconds") ?? at
        });
        return Append(store, scope, HistoryKind.BatteryLevel, at, payload, revision);
    }

    private static bool? Plugged(ReadingSnapshot snapshot)
    {
        if (NowTelemetry.Number(snapshot, NowTelemetry.ChargerConnection) is { } connection
            && connection is >= 0 and <= 3 && connection == Math.Truncate(connection))
        {
            return (DomainChargerConnection)(int)connection == DomainChargerConnection.Connected;
        }

        return NowTelemetry.Flag(snapshot, TraySignals.PluggedInKey)
            ?? NowTelemetry.Flag(snapshot, "isPluggedIn");
    }

    private static (DateTimeOffset At, double Percent, bool? Plugged)? LatestBatteryLevel(
        VehicleHistoryStore store, TripHistoryScope scope)
    {
        foreach (var record in store.Read(scope, HistoryKind.BatteryLevel, limit: 20))
        {
            try
            {
                using var document = JsonDocument.Parse(record.Payload);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || DoubleOf(root, "batteryPercent", "batteryChargeLevelPercent", "battery")
                        is not { } percent)
                {
                    continue;
                }

                bool? plugged = null;
                foreach (var name in new[] { "plugged", "isPluggedIn" })
                {
                    if (root.TryGetProperty(name, out var flag)
                        && flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        plugged = flag.GetBoolean();
                        break;
                    }
                }

                return (record.RecordedAt, percent, plugged);
            }
            catch (JsonException)
            {
            }
        }

        return null;
    }

    private static int RecordCabin(
        VehicleHistoryStore store, TripHistoryScope scope, ReadingSnapshot snapshot,
        DateTimeOffset at, string revision)
    {
        var interior = NowTelemetry.Number(snapshot, "interiorTemperatureCelsius");
        var requested = NowTelemetry.Number(snapshot, "climateRequestedTemperatureCelsius");
        if (interior is null && requested is null)
        {
            return 0;
        }

        // One cabin row per hour is plenty for a temperature trend (the macOS gate); a refresh
        // repeats the same cabin reading minutes apart while parked.
        var lastCabin = store.Read(scope, HistoryKind.CabinClimate, limit: 1);
        if (lastCabin.Count > 0 && at - lastCabin[0].RecordedAt < TimeSpan.FromHours(1))
        {
            return 0;
        }

        var payload = JsonSerializer.Serialize(new
        {
            interiorCelsius = interior,
            requestedCelsius = requested,
            reportedAt = ReadingTime(snapshot, NowTelemetry.ClimateReportedAt) ?? at
        });
        return Append(store, scope, HistoryKind.CabinClimate, at, payload, revision);
    }

    private static int RecordAirQuality(
        VehicleHistoryStore store, TripHistoryScope scope, ReadingSnapshot snapshot,
        DateTimeOffset at, string revision)
    {
        var aqi = NowTelemetry.Number(snapshot, "airQualityIndex");
        var pm25 = NowTelemetry.Number(snapshot, "particulateMatter25");
        var pm10 = NowTelemetry.Number(snapshot, "particulateMatter10");
        var filter = NowTelemetry.Number(snapshot, "filterRemainingPercent");
        var hepa = NowTelemetry.Number(snapshot, "hepaFilterRemainingPercent");
        if (aqi is null && pm25 is null && pm10 is null && filter is null && hepa is null)
        {
            return 0;
        }

        // The macOS air-quality gate: skip while the newest row is under an hour old and AQI,
        // PM2.5 and PM10 each moved by less than five (an absent reading counts as zero there
        // too). The gate applies only when the predecessor payload actually parsed: a corrupt
        // predecessor proves nothing about the previous values, so comparing against invented
        // zeroes would suppress a reading this row cannot be judged against.
        var lastAir = store.Read(scope, HistoryKind.AirQuality, limit: 1);
        if (lastAir.Count > 0 && at - lastAir[0].RecordedAt < TimeSpan.FromHours(1))
        {
            double? lastAqi = null;
            double? lastPm25 = null;
            double? lastPm10 = null;
            var parsed = false;
            try
            {
                using var document = JsonDocument.Parse(lastAir[0].Payload);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    parsed = true;
                    lastAqi = DoubleOf(document.RootElement, "airQualityIndex", "aqi");
                    lastPm25 = DoubleOf(document.RootElement, "particulateMatter25", "pm25");
                    lastPm10 = DoubleOf(document.RootElement, "particulateMatter10", "pm10");
                }
            }
            catch (JsonException)
            {
            }

            if (parsed
                && Math.Abs((aqi ?? 0) - (lastAqi ?? 0)) < 5
                && Math.Abs((pm25 ?? 0) - (lastPm25 ?? 0)) < 5
                && Math.Abs((pm10 ?? 0) - (lastPm10 ?? 0)) < 5)
            {
                return 0;
            }
        }

        var payload = JsonSerializer.Serialize(new
        {
            airQualityIndex = aqi,
            particulateMatter25 = pm25,
            particulateMatter10 = pm10,
            filterRemainingPercent = filter,
            hepaFilterRemainingPercent = hepa,
            reportedAt = at
        });
        return Append(store, scope, HistoryKind.AirQuality, at, payload, revision);
    }

    private static int RecordHealth(
        VehicleHistoryStore store, TripHistoryScope scope, ReadingSnapshot snapshot,
        DateTimeOffset at, string revision)
    {
        var capacity = NowTelemetry.Number(snapshot, "usableBatteryCapacityKwh");
        if (capacity is not > 0)
        {
            return 0;
        }

        var odometer = NowTelemetry.Number(snapshot, "odometerKm")
            ?? NowTelemetry.Number(snapshot, "odometer");
        // Without distance the reading cannot join the health trend; never store it as 0 km.
        if (odometer is not > 0)
        {
            return 0;
        }

        if (!IsBatteryHealthMilestone(store, scope, capacity.Value, odometer, at))
        {
            return 0;
        }

        var payload = JsonSerializer.Serialize(new
        {
            usableBatteryCapacityKwh = capacity,
            odometerKm = odometer,
            recordedAt = at,
            // The state of health is derived from capacity against the configured reference.
            source = "calculated-v2"
        });
        return Append(store, scope, HistoryKind.Health, at, payload, revision);
    }

    /// <summary>
    /// A refresh repeats the same health reading minutes apart. Keep a row only when an hour has
    /// passed, the pack moved by at least half a percent, or the car covered 500 km since the
    /// previous milestone. Without this the health ledger grew on every refresh forever.
    /// </summary>
    private static bool IsBatteryHealthMilestone(
        VehicleHistoryStore store, TripHistoryScope scope, double capacity,
        double? odometer, DateTimeOffset at)
    {
        foreach (var record in store.Read(scope, HistoryKind.Health, limit: 20))
        {
            if (HealthReadingOf(record.Payload) is not { } previous)
            {
                continue;
            }

            if (at - previous.At >= TimeSpan.FromHours(1))
            {
                return true;
            }

            if (previous.Capacity is { } previousCapacity && previousCapacity > 0
                && Math.Abs(capacity - previousCapacity) / previousCapacity * 100 >= 0.5)
            {
                return true;
            }

            if (odometer is { } currentOdometer && previous.Odometer is { } previousOdometer
                && currentOdometer - previousOdometer >= 500)
            {
                return true;
            }

            return false;
        }

        return true;
    }

    private static (DateTimeOffset At, double? Capacity, double? Odometer)? HealthReadingOf(
        string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || TimeOf(root, "recordedAt", "timestamp", "fetchedAt", "date") is not { } at)
            {
                return null;
            }

            return (at,
                DoubleOf(root, "usableBatteryCapacityKwh", "effectiveUsableKwh", "capacityKwh",
                    "estimatedUsableCapacityKwh"),
                DoubleOf(root, "odometerKm", "odometer"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static double? DoubleOf(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
                && value.TryGetDouble(out var number) && double.IsFinite(number))
            {
                return number;
            }
        }

        return null;
    }

    private static int RecordChargingActivity(
        VehicleHistoryStore store, TripHistoryScope scope, ReadingSnapshot snapshot,
        DateTimeOffset at, string revision)
    {
        var state = VehicleReadouts.ChargingStateOf(snapshot);
        if (state == DomainChargingState.Unknown)
        {
            return 0;
        }

        var previous = LatestActivity(store, scope, "charging-state");
        if (previous is not null
            && TryString(previous, "state", out var last)
            && string.Equals(last, state.ToString(), StringComparison.Ordinal))
        {
            return 0;
        }

        var payload = JsonSerializer.Serialize(new
        {
            kind = "charging-state",
            subject = "charging-state",
            title = "Charging",
            value = state.ToString(),
            state = state.ToString(),
            reportedAt = ReadingTime(snapshot, NowTelemetry.ChargingReportedAt) ?? at
        });
        return Append(store, scope, HistoryKind.Activity, at, payload, revision);
    }

    private static string? LatestActivity(
        VehicleHistoryStore store, TripHistoryScope scope, string subject)
    {
        foreach (var record in store.Read(scope, HistoryKind.Activity, limit: 50))
        {
            if (TryString(record.Payload, "kind", out var kind)
                && string.Equals(kind, subject, StringComparison.Ordinal))
            {
                return record.Payload;
            }
        }

        return null;
    }

    private static bool TryString(string payload, string name, out string? value)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(name, out var element)
                && element.ValueKind == JsonValueKind.String)
            {
                value = element.GetString();
                return true;
            }
        }
        catch (JsonException)
        {
        }

        value = null;
        return false;
    }

    private static int Append(
        VehicleHistoryStore store, TripHistoryScope scope, HistoryKind kind,
        DateTimeOffset at, string payload, string revision) =>
        store.Append(scope, kind, at, payload, revision) > 0 ? 1 : 0;

    private static DateTimeOffset? ReadingTime(ReadingSnapshot snapshot, string key) =>
        NowTelemetry.Number(snapshot, key) is > 0 and <= 253402300799 and { } seconds
            ? DateTimeOffset.FromUnixTimeSeconds((long)seconds)
            : null;

    private static string WarningTitle(string code) => code switch
    {
        "serviceWarning" => "Service due",
        "brakeFluidWarning" => "Brake fluid",
        "coolantWarning" => "Coolant",
        "oilWarning" => "Engine oil",
        "washerFluidWarning" => "Washer fluid",
        "lowVoltageBatteryWarning" => "12 V battery",
        "softwareWarning" => "Software",
        "exteriorLightWarning" => "Exterior light",
        TraySignals.AlarmTriggeredKey => "Alarm",
        _ => code
    };
}
