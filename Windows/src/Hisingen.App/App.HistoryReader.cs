using System.Globalization;
using System.Text.Json;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;

namespace Hisingen.App;

/// <summary>
/// Stored facts the Log page needs beside the shell snapshot. It is built on the same background
/// read as the samples, so the page never queries SQLite while it is drawing.
/// </summary>
internal sealed record LogHistorySupplement(
    string Vin,
    IReadOnlySet<string> HiddenTripIds,
    IReadOnlyDictionary<string, string> TripPurposes,
    IReadOnlyList<LogObservation> Observations,
    IReadOnlyList<FuelFill> FuelFills,
    IReadOnlyList<LogMeterReading> BatteryHealth,
    IReadOnlyList<MaintenanceEntry> Maintenance,
    LogRecordingCoverage? Coverage,
    double? ReferenceCapacityKwh,
    DateTimeOffset ReadAt,
    IReadOnlyList<AirQualityReading>? AirQuality = null,
    IReadOnlyList<TyrePressureReading>? TyrePressures = null,
    IReadOnlyList<BatteryLevelPoint>? BatteryLevels = null,
    IReadOnlyList<HistoryInsights.SoftwareChange>? SoftwareChanges = null,
    IReadOnlyList<HistoryInsights.SavedChargingLocation>? SavedLocations = null,
    IReadOnlyList<EnergyBreakdownReading>? EnergyBreakdowns = null);

/// <summary>The common shape of a session the reader adds by hand.</summary>
internal sealed record ManualChargingSessionInput(
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    double EnergyKwh,
    string? LocationName,
    double? Cost,
    string? CurrencySymbol,
    string? Note,
    ChargingSessionPlace Place = ChargingSessionPlace.Home);

public sealed partial class App
{
    private ShellHistoryReader? shellHistoryReader;
    private LogHistorySupplement? logHistorySupplement;
    private DateTimeOffset? lastFamilyRecordedAt;
    private TripHistoryScope? lastFamilyScope;

    internal LogHistorySupplement? CurrentLogHistorySupplement => Volatile.Read(ref logHistorySupplement);

    private ShellHistoryData ReadHistory(SessionRefreshResult result)
    {
        var store = history;
        if (result.Scope is not { } scope || store is null)
        {
            var empty = shellHistoryReader?.Read(result, OverstayRulesOf())
                ?? new ShellHistoryData([], [], [], null);
            Volatile.Write(ref logHistorySupplement, null);
            return empty;
        }

        var data = new ShellHistoryData([], [], [], null);
        try
        {
            // The recorder writes telemetry and charging rows before the projection; the lower
            // volume families (warnings, tyres, battery level, cabin, air quality) are recorded
            // here from the same fresh snapshot, before this read, so the Log sees them in the
            // same refresh. One snapshot is recorded once even when the projection republishes.
            if (result is { IsCached: false, IsOffline: false, Reading.Snapshot: { } snapshot }
                && (lastFamilyScope != scope
                    || snapshot.FetchedAt > (lastFamilyRecordedAt ?? DateTimeOffset.MinValue)))
            {
                try
                {
                    HistoryFamilyRecorder.Record(store, scope, snapshot, CarDataOf(scope));
                    lastFamilyRecordedAt = snapshot.FetchedAt;
                    lastFamilyScope = scope;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    StartupLog.Write("history-families", exception);
                }
            }

            data = shellHistoryReader?.Read(result, OverstayRulesOf()) ?? data;
            var reference = ReferenceCapacityFor(scope);
            var families = HistoryFamilies.Read(store, scope, referenceCapacityKwh: reference);
            var metadata = HistoryTripMetadataStore.Read(store, scope);
            var active = store.ReadActiveChargingSession(scope);
            var supplement = new LogHistorySupplement(
                scope.Vin,
                metadata.HiddenTripIds,
                metadata.Purposes,
                ObservationsOf(families),
                families.FuelFills,
                BatteryHealthOf(families.BatteryHealth, data.BatteryHealthReadings, reference),
                families.Maintenance,
                families.Coverage is { } coverage
                    ? new LogRecordingCoverage(coverage.From, coverage.To,
                        coverage.SampledDays, coverage.ExpectedDays, coverage.ConfidenceNote)
                    : null,
                reference,
                DateTimeOffset.UtcNow,
                families.AirQualityReadings,
                families.TyrePressureReadings,
                families.BatteryLevels,
                families.SoftwareChanges,
                SavedLocationsOf(),
                families.EnergyBreakdowns);
            // A slower earlier read must not replace a newer supplement after the shell already
            // presented the newer refresh.
            var existing = Volatile.Read(ref logHistorySupplement);
            if (existing is null || supplement.ReadAt >= existing.ReadAt)
            {
                Volatile.Write(ref logHistorySupplement, supplement);
            }
            data = WithActiveSession(data, active);
            return data with
            {
                BatteryHealthReadings = supplement.BatteryHealth,
                CommandAudit = CommandAuditOf(scope)
            };
        }
        catch (Exception exception)
        {
            StartupLog.Write("history-supplement", exception);
            Volatile.Write(ref logHistorySupplement, null);
            return data;
        }
    }

    /// <summary>
    /// Reads the whole receipt ledger for the Log audit. The ledger is read-only here; a failed
    /// read leaves the audit empty instead of breaking the rest of the history.
    /// </summary>
    private IReadOnlyList<LogAuditRow> CommandAuditOf(TripHistoryScope scope)
    {
        if (receipts is not { } store)
        {
            return [];
        }

        try
        {
            return store.ReadAll(scope)
                .Select(receipt => new LogAuditRow(
                    receipt.IssuedAt,
                    receipt.Command.ToString(),
                    CommandObservation.AuditOutcome(receipt),
                    receipt.ObservedAt is { } observed && observed >= receipt.IssuedAt
                        ? (observed - receipt.IssuedAt).TotalMilliseconds
                        : null,
                    receipt.OutcomeUncertain ? "Outcome uncertain" : null))
                .ToArray();
        }
        catch (Exception exception)
        {
            StartupLog.Write("command-audit", exception);
            return [];
        }
    }

    /// <summary>
    /// Hides, restores or reclassifies one trip. The host owns persistence; the page calls this
    /// directly so a restore is written as a restore, not as a purpose row.
    /// </summary>
    internal bool PersistTripHidden(string tripId, bool hidden)
    {
        var store = history;
        if (store is null || session?.SelectedScope() is not { } scope)
        {
            return false;
        }

        try
        {
            return HistoryTripMetadataStore.SetHidden(store, scope, tripId, hidden,
                DateTimeOffset.UtcNow) > 0;
        }
        catch (Exception exception)
        {
            StartupLog.Write("trip-visibility", exception);
            return false;
        }
    }

    /// <summary>
    /// Saved charge locations give the Log its aliases and coordinate anchors. A location with
    /// only a name still anchors the alias; a coordinate is kept only when both parts are valid.
    /// </summary>
    private IReadOnlyList<HistoryInsights.SavedChargingLocation> SavedLocationsOf()
    {
        if (session?.SelectedScope() is not { } scope
            || CarDataOf(scope)?.ChargeLocations is not { Count: > 0 } places)
        {
            return [];
        }

        return places
            .Where(place => !string.IsNullOrWhiteSpace(place.Name))
            .Select(place => new HistoryInsights.SavedChargingLocation(
                place.Name!.Trim(),
                place.Latitude is { } latitude && latitude is >= -90 and <= 90 ? latitude : null,
                place.Longitude is { } longitude && longitude is >= -180 and <= 180 ? longitude : null,
                null))
            .ToArray();
    }

    /// <summary>Stores a purpose. An empty purpose clears it.</summary>
    internal bool PersistTripPurpose(string tripId, string? purpose)
    {
        var store = history;
        if (store is null || session?.SelectedScope() is not { } scope)
        {
            return false;
        }

        try
        {
            return HistoryTripMetadataStore.SetPurpose(store, scope, tripId, purpose,
                DateTimeOffset.UtcNow) > 0;
        }
        catch (Exception exception)
        {
            StartupLog.Write("trip-purpose", exception);
            return false;
        }
    }

    /// <summary>Merges the reader's session corrections without erasing facts they left blank.</summary>
    internal bool TryUpdateChargingSession(ChargingSessionEditArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var store = history;
        if (store is null || session?.SelectedScope() is not { } scope)
        {
            return false;
        }

        try
        {
            var metadata = new ChargingSessionMetadata(
                LocationName: args.LocationName,
                WallboxEnergyKwh: args.WallboxEnergyKwh,
                WallboxCost: args.WallboxCost,
                StoredCost: args.StoredCost,
                CurrencySymbol: args.CurrencySymbol,
                Note: args.Note,
                OverstayFee: args.OverstayFee,
                Place: args.Place,
                CostManuallyEdited: args.StoredCost is not null ? true : null,
                WallboxEndedAt: args.WallboxEndedAt,
                ChargerId: args.ChargerId);
            return store.UpdateChargingSessionMetadata(scope, args.SessionId, metadata)
                || store.UpdateActiveChargingSessionMetadata(scope, args.SessionId, metadata);
        }
        catch (Exception exception)
        {
            StartupLog.Write("session-edit", exception);
            return false;
        }
    }

    /// <summary>Files a hand-entered session as a normal history row with manual provenance.</summary>
    internal bool TryAddChargingSession(ManualChargingSessionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var store = history;
        if (store is null || session?.SelectedScope() is not { } scope
            || input.EnergyKwh <= 0 || !double.IsFinite(input.EnergyKwh))
        {
            return false;
        }

        if (input.EndedAt is { } end && end <= input.StartedAt)
        {
            return false;
        }

        try
        {
            var id = "manual-" + Guid.NewGuid().ToString("N");
            var payload = JsonSerializer.Serialize(new
            {
                id,
                startedAt = input.StartedAt,
                endedAt = input.EndedAt,
                energyKwh = input.EnergyKwh,
                energyKwhKnown = true,
                energySource = "manual",
                locationName = input.LocationName,
                storedCost = input.Cost,
                currencySymbol = input.CurrencySymbol,
                note = input.Note,
                place = input.Place.ToStorageValue(),
                costManuallyEdited = input.Cost is not null,
                lifecycleState = "completed",
                source = "manual"
            });
            return store.Append(scope, HistoryKind.ChargingSession, DateTimeOffset.UtcNow, payload) > 0;
        }
        catch (Exception exception)
        {
            StartupLog.Write("session-add", exception);
            return false;
        }
    }

    /// <summary>Adds one reader-entered fill-up after the same validation the dialog uses.</summary>
    internal bool TryAddFuelFill(FuelFillDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var store = history;
        if (store is null || session?.SelectedScope() is not { } scope
            || HistoryEntryValidation.Validate(draft, DateTimeOffset.Now) != HistoryEditValidationCode.Valid)
        {
            return false;
        }

        try
        {
            return store.AddFuelFill(scope, draft, DateTimeOffset.UtcNow) > 0;
        }
        catch (Exception exception)
        {
            StartupLog.Write("fuel-add", exception);
            return false;
        }
    }

    internal bool TryUpdateFuelFill(long id, FuelFillDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var store = history;
        if (store is null || session?.SelectedScope() is not { } scope)
        {
            return false;
        }

        try
        {
            return store.UpdateFuelFill(scope, id, draft, DateTimeOffset.UtcNow);
        }
        catch (Exception exception)
        {
            StartupLog.Write("fuel-edit", exception);
            return false;
        }
    }

    internal bool TryDeleteFuelFill(long id)
    {
        var store = history;
        if (store is null || session?.SelectedScope() is not { } scope)
        {
            return false;
        }

        try
        {
            return store.DeleteFuelFill(scope, id);
        }
        catch (Exception exception)
        {
            StartupLog.Write("fuel-delete", exception);
            return false;
        }
    }

    internal bool TryAddMaintenance(MaintenanceDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var store = history;
        if (store is null || session?.SelectedScope() is not { } scope
            || HistoryEntryValidation.Validate(draft, DateTimeOffset.Now) != HistoryEditValidationCode.Valid)
        {
            return false;
        }

        try
        {
            return store.AddMaintenance(scope, draft, DateTimeOffset.UtcNow) > 0;
        }
        catch (Exception exception)
        {
            StartupLog.Write("maintenance-add", exception);
            return false;
        }
    }

    internal bool TryUpdateMaintenance(long id, MaintenanceDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var store = history;
        if (store is null || session?.SelectedScope() is not { } scope)
        {
            return false;
        }

        try
        {
            return store.UpdateMaintenance(scope, id, draft, DateTimeOffset.UtcNow);
        }
        catch (Exception exception)
        {
            StartupLog.Write("maintenance-edit", exception);
            return false;
        }
    }

    internal bool TryDeleteMaintenance(long id)
    {
        var store = history;
        if (store is null || session?.SelectedScope() is not { } scope)
        {
            return false;
        }

        try
        {
            return store.DeleteMaintenance(scope, id);
        }
        catch (Exception exception)
        {
            StartupLog.Write("maintenance-delete", exception);
            return false;
        }
    }

    /// <summary>The reader's overstay rules, stored by Settings in the same JSON shape macOS uses.</summary>
    private IReadOnlyList<ChargingOverstayRule> OverstayRulesOf() =>
        preferences is { } store
            ? ChargingOverstayRule.ParseMany(store.Get(SettingsPreferences.OverstayRules))
            : [];

    private double? ReferenceCapacityFor(TripHistoryScope scope)
    {
        var selected = providers?.Fleet.Selected;
        FleetVehicle? vehicle = selected is { } car && car.Scope == scope ? car : null;
        var specification = preferences is { } store
            ? VehiclePreferenceStore.Specification(store, scope.Vin)
            : (Capacity: (double?)null, Range: (double?)null);
        var state = new VehicleHealthState(
            vehicle?.Powertrain ?? VehiclePowertrain.Unknown,
            HealthModelOf(vehicle?.Label),
            null,
            null,
            vehicle?.ReportedBatteryCapacityKwh,
            DateTimeOffset.UtcNow,
            vehicle?.Build?.ModelYear);
        return state.MeasuredCapacityReference(
            new VehicleSpecificationOverride(specification.Capacity, specification.Range))?.Kwh;
    }

    private static IReadOnlyList<LogObservation> ObservationsOf(StoredHistoryFamilies families) =>
        families.Observations
            .Where(entry => entry.Family != HistoryObservationFamily.Health)
            .Select(entry => new LogObservation(
                KindOf(entry.Family), entry.At, entry.Title, entry.Value, entry.Note))
            .ToArray();

    private static LogObservationKind KindOf(HistoryObservationFamily family) => family switch
    {
        HistoryObservationFamily.Fuel => LogObservationKind.Fuel,
        HistoryObservationFamily.Warning => LogObservationKind.Warning,
        HistoryObservationFamily.Tyre => LogObservationKind.Tyre,
        HistoryObservationFamily.AirCleaning => LogObservationKind.AirCleaning,
        HistoryObservationFamily.AirQuality => LogObservationKind.AirQuality,
        HistoryObservationFamily.Cabin => LogObservationKind.CabinTemperature,
        HistoryObservationFamily.Health => LogObservationKind.Health,
        HistoryObservationFamily.BatteryLevel => LogObservationKind.Battery,
        HistoryObservationFamily.Activity => LogObservationKind.Activity,
        HistoryObservationFamily.Connectivity => LogObservationKind.Other,
        HistoryObservationFamily.Software => LogObservationKind.Other,
        HistoryObservationFamily.EnergyBreakdown => LogObservationKind.Other,
        _ => LogObservationKind.Other
    };

    /// <summary>
    /// Turns stored capacity readings into state of health where a reference exists. Without a
    /// reference the capacity stays a capacity: a percentage against a guessed denominator would
    /// be a fabricated health claim.
    /// </summary>
    private static IReadOnlyList<LogMeterReading> BatteryHealthOf(
        IReadOnlyList<BatteryHealthRecord> stored,
        IReadOnlyList<LogMeterReading>? capacityReadings,
        double? referenceCapacityKwh)
    {
        var readings = new Dictionary<DateTimeOffset, LogMeterReading>();
        foreach (var reading in stored)
        {
            readings[reading.Timestamp] = new LogMeterReading(
                reading.Timestamp, reading.StateOfHealthPct, "%",
                string.IsNullOrWhiteSpace(reading.MeasurementSource)
                    ? null
                    : "Source: " + reading.MeasurementSource);
        }

        foreach (var reading in capacityReadings ?? Array.Empty<LogMeterReading>())
        {
            if (readings.ContainsKey(reading.Timestamp))
            {
                continue;
            }

            if (string.Equals(reading.Unit, "%", StringComparison.OrdinalIgnoreCase))
            {
                readings[reading.Timestamp] = reading;
                continue;
            }

            if (HistoryInsights.StateOfHealthPercent(reading.Value, referenceCapacityKwh) is { } soh)
            {
                readings[reading.Timestamp] = new LogMeterReading(
                    reading.Timestamp, soh, "%",
                    "Calculated from the reported usable capacity against the reference pack size.");
            }
            else
            {
                readings[reading.Timestamp] = reading;
            }
        }

        return readings.Values.OrderBy(reading => reading.Timestamp).ToArray();
    }

    private static ShellHistoryData WithActiveSession(
        ShellHistoryData data, ActiveChargingSession? active)
    {
        if (active is null || data.Sessions.Any(session => session.Id == active.Id))
        {
            return data;
        }

        var metadata = active.Metadata;
        var live = new HistoryChargingSession(
            active.Id,
            active.StartedAt,
            LocationName: metadata.LocationName,
            EnergyKwh: active.EnergyKwh ?? 0,
            WallboxEnergyKwh: metadata.WallboxEnergyKwh,
            WallboxCost: metadata.WallboxCost,
            HasWallbox: metadata.WallboxEnergyKwh is not null || metadata.WallboxCost is not null,
            SpotCost: metadata.SpotCost,
            StoredCost: metadata.StoredCost,
            TariffPricePerKwh: metadata.TariffPricePerKwh,
            CurrencySymbol: metadata.CurrencySymbol,
            EndedAt: null,
            EnergyKnown: active.EnergyKwh is not null,
            Note: metadata.Note,
            OverstayFee: metadata.OverstayFee,
            IsActive: true,
            LastObservedAt: active.LastObservedAt,
            Place: metadata.Place ?? ChargingSessionPlace.Home,
            CostManuallyEdited: metadata.CostManuallyEdited ?? false,
            LifecycleState: ChargingSessionLifecycleState.Active,
            ChargerId: metadata.ChargerId,
            WallboxEndedAt: metadata.WallboxEndedAt);
        return data with { Sessions = data.Sessions.Append(live).ToArray() };
    }

    private sealed class ShellHistoryReader(
        VehicleHistoryStore? history, TripHistoryStore? trips, Func<string> failureText)
    {
        public ShellHistoryData Read(
            SessionRefreshResult result, IReadOnlyList<ChargingOverstayRule> overstayRules)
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
                var sourceSamples = history.Read(scope, HistoryKind.ConsumptionUnit, limit: int.MaxValue);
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
                var sessions = history.Read(scope, HistoryKind.ChargingSession, limit: int.MaxValue)
                    .Select(ParseSession)
                    .Where(session => session is not null)
                    .Select(session => session!)
                    .ToArray();
                var detected = trips.ReadTrips(scope, limit: 10_000);
                var sessionsById = sessions.ToDictionary(session => session.Id, StringComparer.Ordinal);
                var sessionIds = sessionsById.Keys.ToHashSet(StringComparer.Ordinal);
                LogSessionDetail DetailFor(
                    string sessionId, IReadOnlyList<LogChargeSample> readings)
                {
                    var battery = readings.Select(sample => sample.StateOfChargePercent)
                        .Where(percent => percent.HasValue).Select(percent => percent.GetValueOrDefault()).ToArray();
                    var powers = readings.Select(sample => sample.PowerKw)
                        .Where(power => power is > 0)
                        .Select(power => power!.Value)
                        .ToArray();
                    sessionsById.TryGetValue(sessionId, out var session);
                    var overstay = session is null
                        ? null
                        : ChargingOverstayFee.Resolve(session, overstayRules);
                    return new LogSessionDetail(
                        sessionId,
                        PeakPowerKw: powers.Length > 0 ? powers.Max() : null,
                        PercentAdded: battery.Length >= 2 && battery[^1] >= battery[0]
                            ? battery[^1] - battery[0] : null,
                        Note: session?.Note,
                        OverstayFee: overstay?.Amount ?? session?.OverstayFee,
                        OverstayBillableMinutes: overstay?.BillableMinutes,
                        OverstayGraceMinutes: overstay?.Rule.GraceMinutes,
                        OverstayRateText: overstay?.Rule.RateText,
                        OverstayCurrency: overstay?.Rule.CurrencySymbol,
                        OverstayCableOutAt: overstay?.PluggedUntil,
                        Samples: readings);
                }

                var withSamples = history.Read(scope, HistoryKind.ChargingSample, limit: int.MaxValue)
                    .Select(ParseChargingSample)
                    .Where(sample => sample.HasValue)
                    .Select(sample => sample.GetValueOrDefault())
                    .GroupBy(item => item.SessionId, StringComparer.Ordinal)
                    .Where(group => sessionIds.Contains(group.Key))
                    .Select(group => DetailFor(
                        group.Key,
                        group.Select(item => item.Sample).OrderBy(sample => sample.Timestamp).ToArray()))
                    .ToArray();
                var detailedIds = withSamples.Select(detail => detail.SessionId).ToHashSet(StringComparer.Ordinal);
                var charging = withSamples
                    .Concat(sessions
                        .Where(session => !detailedIds.Contains(session.Id))
                        .Select(session => DetailFor(session.Id, [])))
                    .ToArray();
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
                        Number(root, "powerWatts") / 1000, Number(root, "pricePerKwh", "spotPricePerKwh"),
                        IsPaused: Bool(root, "paused", false),
                        CurrentAmps: Number(root, "currentAmps"),
                        VoltageVolts: Number(root, "voltageVolts"),
                        ChargingType: Text(root, "chargingType"))) : null;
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

        private static string? Text(JsonElement root, params string[] names)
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

        private static DateTimeOffset? Instant(JsonElement root, params string[] names)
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

        private static string? NestedText(JsonElement root, string objectName, params string[] names) =>
            root.TryGetProperty(objectName, out var nested) && nested.ValueKind == JsonValueKind.Object
                ? Text(nested, names)
                : null;

        private static DateTimeOffset? NestedInstant(JsonElement root, string objectName, params string[] names) =>
            root.TryGetProperty(objectName, out var nested) && nested.ValueKind == JsonValueKind.Object
                ? Instant(nested, names)
                : null;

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
                var chargerId = Text(root, "wallboxChargerID", "wallboxChargerId", "chargerId", "chargerID")
                    ?? NestedText(root, "wallbox", "chargerID", "chargerId", "id");
                var wallboxEndedAt = Instant(root, "wallboxEndedAt", "pluggedUntil", "chargerSessionEndedAt")
                    ?? NestedInstant(root, "wallbox", "endedAt", "pluggedUntil");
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
                    EnergyKnown: Bool(root, "energyKwhKnown", energy is not null),
                    Note: String(root, "note"),
                    OverstayFee: Number(root, "overstayFee"),
                    Place: ChargingSessionPlaceExtensions.ParseChargingPlace(
                        Text(root, "place", "chargingPlace")),
                    CostManuallyEdited: Bool(root, "costManuallyEdited", false),
                    LifecycleState: ChargingSessionLifecycleExtensions.ParseLifecycle(
                        Text(root, "lifecycleState", "lifecycle")),
                    ChargerId: chargerId,
                    WallboxEndedAt: wallboxEndedAt is { } plugged && endedAt is { } stop && plugged > stop
                        ? plugged
                        : null,
                    SpotEstimatedCost: Number(root, "spotEstimatedCost"),
                    PricingBasis: String(root, "pricingBasis"),
                    SpotCostIsRate: Bool(root, "spotCostIsRate", false),
                    EstimatedCost: Number(root, "estimatedCost"),
                    TargetSocPercent: Number(root, "targetSoc", "targetSocPercent"),
                    AveragePowerKw: Number(root, "averageKw", "averagePowerKw"),
                    PeakPowerKw: Number(root, "peakKw", "peakPowerKw"),
                    SampleCoverage: Number(root, "sampleCoverage"),
                    Confidence: String(root, "confidence"),
                    Latitude: Number(root, "latitude", "locationLatitude"),
                    Longitude: Number(root, "longitude", "locationLongitude"),
                    NightTariffPricePerKwh: Number(root, "nightTariffPricePerKwh"),
                    NightTariffStartHour: Number(root, "nightTariffStartHour") is { } nightStart
                        ? (int)nightStart : null,
                    NightTariffEndHour: Number(root, "nightTariffEndHour") is { } nightEnd
                        ? (int)nightEnd : null,
                    ChargerMaxPowerKw: Number(root, "chargerMaxPowerKw", "chargerPowerKw"),
                    ChargingType: String(root, "chargingType"),
                    StartSocPercent: Number(root, "startSoc", "startBatteryPercent"),
                    EndSocPercent: Number(root, "endSoc", "endBatteryPercent"),
                    CompletionReason: String(root, "completionReason"),
                    EnergySource: String(root, "energySource"),
                    UsableCapacityKwh: Number(root, "usableCapacityKwh"),
                    SummaryVersion: Number(root, "summaryVersion") is { } version
                        ? (int)version : null,
                    NightTariffEnabled: Bool(root, "nightTariffEnabled", false));
            }
            catch (JsonException)
            {
                return null;
            }
        }

    }
}
