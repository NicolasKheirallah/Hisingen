using System.Globalization;
using System.Text.Json;
using Hisingen.App.Platform;
using Hisingen.App.Views.History;
using Hisingen.Domain;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;

namespace Hisingen.App;

public sealed partial class App
{
    private ShellHistoryReader? shellHistoryReader;

    private ShellHistoryData ReadHistory(SessionRefreshResult result) =>
        shellHistoryReader?.Read(result) ?? new ShellHistoryData([], [], [], null);

    private sealed class ShellHistoryReader(
        VehicleHistoryStore? history, TripHistoryStore? trips, Func<string> failureText)
    {
        public ShellHistoryData Read(SessionRefreshResult result)
        {
            if (result.Scope is not { } scope)
            {
                return new ShellHistoryData([], [], [], null);
            }

            if (history is null || trips is null)
            {
                return new ShellHistoryData([], [], [],
                    failureText());
            }

            try
            {
                var sourceSamples = history.Read(scope, HistoryKind.ConsumptionUnit, limit: 10_000);
                var samples = sourceSamples
                    .Select(ParseSample)
                    .Where(sample => sample is not null)
                    .Select(sample => sample!)
                    .ToArray();
                var odometers = sourceSamples
                    .Select(ParseOdometer)
                    .Where(sample => sample is not null)
                    .Select(sample => sample!)
                    .ToArray();
                var batteryHealth = sourceSamples
                    .Select(ParseBatteryHealth)
                    .Where(sample => sample is not null)
                    .Select(sample => sample!)
                    .ToArray();
                var sessions = history.Read(scope, HistoryKind.ChargingSession, limit: 10_000)
                    .Select(ParseSession)
                    .Where(session => session is not null)
                    .Select(session => session!)
                    .ToArray();
                var detected = trips.ReadTrips(scope, limit: 10_000);
                var sessionIds = sessions.Select(session => session.Id).ToHashSet(StringComparer.Ordinal);
                var charging = history.Read(scope, HistoryKind.ChargingSample, limit: 10_000)
                    .Select(ParseChargingSample)
                    .Where(sample => sample.HasValue)
                    .Select(sample => sample.GetValueOrDefault())
                    .GroupBy(item => item.SessionId, StringComparer.Ordinal)
                    .Where(group => sessionIds.Contains(group.Key))
                    .Select(group =>
                    {
                        var readings = group.Select(item => item.Sample).OrderBy(sample => sample.Timestamp).ToArray();
                        var battery = readings.Select(sample => sample.StateOfChargePercent)
                            .Where(percent => percent.HasValue).Select(percent => percent.GetValueOrDefault()).ToArray();
                        var powers = readings.Select(sample => sample.PowerKw)
                            .Where(power => power is > 0)
                            .Select(power => power!.Value)
                            .ToArray();
                        return new LogSessionDetail(group.Key, PeakPowerKw: powers.Length > 0 ? powers.Max() : null,
                            PercentAdded: battery.Length >= 2 && battery[^1] >= battery[0] ? battery[^1] - battery[0] : null,
                            Samples: readings);
                    }).ToArray();
                return new ShellHistoryData(
                    samples, detected, sessions, null, charging, odometers, batteryHealth);
            }
            catch (Exception exception)
            {
                StartupLog.Write("history-read", exception);
                return new ShellHistoryData([], [], [],
                    failureText());
            }
        }

        private static (string SessionId, LogChargeSample Sample)? ParseChargingSample(HistoryRecord record)
        {
            try
            {
                using var document = JsonDocument.Parse(record.Payload);
                var root = document.RootElement;
                return root.ValueKind == JsonValueKind.Object && String(root, "sessionId") is { Length: > 0 } id
                    ? (id, new LogChargeSample(record.RecordedAt, Number(root, "batteryPercent"),
                        Number(root, "powerWatts") / 1000, IsPaused: Bool(root, "paused", false),
                        CurrentAmps: Number(root, "currentAmps"),
                        VoltageVolts: Number(root, "voltageVolts"))) : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static TelemetrySample? ParseSample(HistoryRecord record)
        {
            try
            {
                using var document = JsonDocument.Parse(record.Payload);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("fetchedAt", out var fetched)
                    || fetched.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParse(fetched.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var at)
                    || !root.TryGetProperty("values", out var values)
                    || values.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                return new TelemetrySample(
                    record.Id, at,
                    Number(values, "averageConsumption"),
                    String(root, "averageConsumptionUnit"),
                    Number(values, "ambientTemperatureCelsius"));
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static OdometerSample? ParseOdometer(HistoryRecord record)
        {
            try
            {
                using var document = JsonDocument.Parse(record.Payload);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("fetchedAt", out var fetched)
                    || !DateTimeOffset.TryParse(fetched.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var at)
                    || !root.TryGetProperty("values", out var values)
                    || Number(values, "odometerKm") is not { } odometer)
                {
                    return null;
                }

                return new OdometerSample(record.Id, at, odometer);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static LogMeterReading? ParseBatteryHealth(HistoryRecord record)
        {
            try
            {
                using var document = JsonDocument.Parse(record.Payload);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("fetchedAt", out var fetched)
                    || !DateTimeOffset.TryParse(fetched.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var at)
                    || !root.TryGetProperty("values", out var values)
                    || Number(values, "usableBatteryCapacityKwh") is not { } capacity)
                {
                    return null;
                }

                return new LogMeterReading(at, capacity, "kWh");
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static HistoryChargingSession? ParseSession(HistoryRecord record)
        {
            try
            {
                using var document = JsonDocument.Parse(record.Payload);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("startedAt", out var started)
                    || started.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParse(started.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var at))
                {
                    return null;
                }

                var energy = Number(root, "energyKwh", "energyKWh", "energy");
                if (energy is null && String(root, "source") != "vehicleTelemetry")
                {
                    return null;
                }

                var id = root.TryGetProperty("id", out var raw) && raw.ValueKind == JsonValueKind.String
                    ? raw.GetString() ?? record.Id.ToString(CultureInfo.InvariantCulture)
                    : record.Id.ToString(CultureInfo.InvariantCulture);
                var endedAt = Instant(root, "endedAt");
                var wallboxEnergy = Number(root, "wallboxEnergyKwh", "chargerEnergyKwh", "measuredEnergyKwh");
                return new HistoryChargingSession(
                    id,
                    at,
                    LocationName: String(root, "locationName") ?? String(root, "location"),
                    EnergyKwh: energy ?? 0,
                    WallboxEnergyKwh: wallboxEnergy,
                    WallboxCost: Number(root, "wallboxCost", "chargerCost"),
                    HasWallbox: Bool(root, "hasWallbox", wallboxEnergy is not null),
                    SpotCost: Number(root, "spotCost"),
                    StoredCost: Number(root, "storedCost", "cost"),
                    TariffPricePerKwh: Number(root, "tariffPricePerKwh"),
                    CurrencySymbol: String(root, "currencySymbol") ?? String(root, "currency"),
                    EndedAt: endedAt > at ? endedAt : null,
                    EnergyKnown: Bool(root, "energyKwhKnown", energy is not null));
            }
            catch (JsonException)
            {
                return null;
            }
        }

    }
}
