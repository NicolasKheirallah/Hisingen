using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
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

/// <summary>
/// One-entry cache for <see cref="HistoryFamilies.Read"/>. A hit requires the same privacy
/// scope, reference capacity and local zone plus an unchanged store fingerprint, so steady-state
/// refreshes with no new history rows skip the thirteen-kind decode entirely. The cached lists
/// never escape: the reader's own arrays are cloned on the way in and out. A null fingerprint
/// (the store could not be fingerprinted) bypasses the cache and reads fresh, every time.
/// </summary>
internal sealed class HistoryFamiliesCache
{
    private readonly object gate = new();
    private readonly Func<VehicleHistoryStore, TripHistoryScope, string?> fingerprintOf;
    private CacheEntry? entry;
    private long generation;

    internal HistoryFamiliesCache(Func<VehicleHistoryStore, TripHistoryScope, string?> fingerprintOf)
    {
        this.fingerprintOf = fingerprintOf
            ?? throw new ArgumentNullException(nameof(fingerprintOf));
    }

    internal StoredHistoryFamilies GetOrRead(
        VehicleHistoryStore store,
        TripHistoryScope scope,
        double? referenceCapacityKwh,
        Func<StoredHistoryFamilies> read)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(read);
        var fingerprint = fingerprintOf(store, scope);
        var referenceKey = referenceCapacityKwh?.ToString("R", CultureInfo.InvariantCulture)
            ?? string.Empty;
        var zoneId = TimeZoneInfo.Local.Id;
        long readGeneration;
        lock (gate)
        {
            // Captured with the hit check: an Invalidate() that lands during the read below
            // bumps the generation, and the store at the end of this call then drops its
            // result instead of resurrecting the entry that edit just removed.
            readGeneration = generation;
            if (fingerprint is not null
                && entry is { } cached
                && string.Equals(cached.Provider, scope.Provider, StringComparison.Ordinal)
                && string.Equals(cached.AccountId, scope.AccountId, StringComparison.Ordinal)
                && string.Equals(cached.Vin, scope.Vin, StringComparison.Ordinal)
                && cached.ReferenceKey == referenceKey
                && cached.ZoneId == zoneId
                && cached.Fingerprint == fingerprint)
            {
                return Clone(cached.Families);
            }
        }

        var fresh = read();
        if (fingerprint is not null)
        {
            lock (gate)
            {
                if (readGeneration == generation)
                {
                    entry = new CacheEntry(
                        scope.Provider, scope.AccountId, scope.Vin,
                        referenceKey, zoneId, fingerprint, Clone(fresh));
                }
            }
        }

        return fresh;
    }

    /// <summary>Drops the cached families. In-place payload edits call this; appends move the fingerprint.</summary>
    internal void Invalidate()
    {
        lock (gate)
        {
            entry = null;
            generation++;
        }
    }

    internal static StoredHistoryFamilies Clone(StoredHistoryFamilies families)
    {
        ArgumentNullException.ThrowIfNull(families);
        return new StoredHistoryFamilies(
            Copy(families.Observations),
            Copy(families.FuelFills),
            Copy(families.BatteryHealth),
            Copy(families.Maintenance),
            families.Coverage)
        {
            WarningEpisodes = Copy(families.WarningEpisodes),
            AirQualityReadings = Copy(families.AirQualityReadings),
            TyrePressureReadings = Copy(families.TyrePressureReadings),
            SoftwareChanges = Copy(families.SoftwareChanges),
            BatteryLevels = Copy(families.BatteryLevels),
            EnergyBreakdowns = Copy(families.EnergyBreakdowns)
        };
    }

    private static T[] Copy<T>(IReadOnlyList<T>? values) => values?.ToArray() ?? [];

    private sealed record CacheEntry(
        string Provider,
        string AccountId,
        string Vin,
        string ReferenceKey,
        string ZoneId,
        string Fingerprint,
        StoredHistoryFamilies Families);
}

/// <summary>One session's parsed charging samples, ascending by timestamp, in first-seen order.</summary>
internal sealed record ShellChargeSampleGroup(string SessionId, IReadOnlyList<LogChargeSample> Samples);

/// <summary>
/// The three core projections the shell reader decodes from history on every refresh, before any
/// per-refresh assembly: ConsumptionUnit samples/odometers/battery-health readings, parsed
/// charging sessions, and each session's parsed charging samples. Assembly that depends on the
/// current refresh (trip detection, overstay rules, derived energy) stays outside the cache.
/// </summary>
internal sealed record ShellCoreData(
    IReadOnlyList<TelemetrySample> Samples,
    IReadOnlyList<OdometerSample> Odometers,
    IReadOnlyList<LogMeterReading> BatteryHealth,
    IReadOnlyList<HistoryChargingSession> Sessions,
    IReadOnlyList<ShellChargeSampleGroup> ChargeSamples);

/// <summary>
/// The ConsumptionUnit kind's share of <see cref="ShellCoreData"/>: one parse pass fanned out to
/// the sample/odometer/battery-health projections. Cached and reused independently of the
/// charging kinds (see <see cref="HistoryCoreCache.GetOrReadPerKind"/>).
/// </summary>
internal sealed record ShellConsumptionCore(
    IReadOnlyList<TelemetrySample> Samples,
    IReadOnlyList<OdometerSample> Odometers,
    IReadOnlyList<LogMeterReading> BatteryHealth);

/// <summary>
/// One-entry cache for the shell reader's core projections, mirroring
/// <see cref="HistoryFamiliesCache"/>: a hit requires the same scope and reference capacity plus
/// an unchanged core fingerprint, so steady-state refreshes skip re-reading and re-parsing every
/// ConsumptionUnit, ChargingSession and ChargingSample row. The monolithic
/// <see cref="GetOrRead"/> clones on the way in and out; <see cref="GetOrReadPerKind"/> instead
/// caches each kind under its own fingerprint segment and hands out the cached lists read-only.
/// A null fingerprint (the store could not be fingerprinted) bypasses the cache and reads fresh,
/// every time. The instance also memoizes
/// sample-derived session energy across fingerprint moves (a new sample for the active session
/// must not force re-integration of every older unknown session), and <see cref="Invalidate"/>
/// drops both the entry and the memo while bumping the generation that guards in-flight stores.
/// </summary>
internal sealed class HistoryCoreCache
{
    private const int MaximumDerivedEnergyMemoEntries = 4096;
    private readonly object gate = new();
    private readonly Func<VehicleHistoryStore, TripHistoryScope, string?> fingerprintOf;
    private readonly Dictionary<DerivedEnergyKey, double?> derivedEnergyMemo = [];
    private CacheEntry? entry;
    private KindCacheEntry? kindEntry;
    private long generation;

    internal HistoryCoreCache(Func<VehicleHistoryStore, TripHistoryScope, string?> fingerprintOf)
    {
        this.fingerprintOf = fingerprintOf
            ?? throw new ArgumentNullException(nameof(fingerprintOf));
    }

    internal ShellCoreData GetOrRead(
        VehicleHistoryStore store,
        TripHistoryScope scope,
        double? referenceCapacityKwh,
        Func<ShellCoreData> read)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(read);
        var fingerprint = fingerprintOf(store, scope);
        var referenceKey = referenceCapacityKwh?.ToString("R", CultureInfo.InvariantCulture)
            ?? string.Empty;
        long readGeneration;
        lock (gate)
        {
            readGeneration = generation;
            if (fingerprint is not null
                && entry is { } cached
                && string.Equals(cached.Provider, scope.Provider, StringComparison.Ordinal)
                && string.Equals(cached.AccountId, scope.AccountId, StringComparison.Ordinal)
                && string.Equals(cached.Vin, scope.Vin, StringComparison.Ordinal)
                && cached.ReferenceKey == referenceKey
                && cached.Fingerprint == fingerprint)
            {
                return Clone(cached.Core);
            }
        }

        var fresh = read();
        if (fingerprint is not null)
        {
            lock (gate)
            {
                if (readGeneration == generation)
                {
                    entry = new CacheEntry(
                        scope.Provider, scope.AccountId, scope.Vin,
                        referenceKey, fingerprint, Clone(fresh));
                }
            }
        }

        return fresh;
    }

    /// <summary>
    /// Per-kind counterpart of <see cref="GetOrRead"/>: each core kind (ConsumptionUnit,
    /// ChargingSession, ChargingSample) is cached under its own fingerprint segment, so an
    /// append to one kind re-reads and re-parses only that kind while the other kinds' parsed
    /// payloads are reused. One fingerprint snapshot is taken per call and every kind key
    /// carries the fingerprint's global segments (recording epoch, pending erase), so an erase
    /// or scrub invalidates all three kinds even before a per-kind revision moves. The sample
    /// groups are cached unfiltered (grouped by session id, ascending); assembly filters them
    /// to the sessions read in the same call, so a sessions-only or samples-only change regroups
    /// from cached parsed rows without re-parsing the other kind. Row payloads are immutable
    /// store records and every mutation path (append, in-place rewrite, delete) bumps the
    /// per-kind write revision through the store's triggers, which is what makes reuse safe;
    /// a write landing mid-read is tagged with the pre-write fingerprint exactly as in
    /// <see cref="GetOrRead"/> and the next call's moved segment forces that kind's re-read.
    /// Unlike <see cref="GetOrRead"/>, no defensive clones are made: the returned lists are the
    /// cached ones and callers must treat them as read-only (the shell reader only reads them).
    /// A null or unparseable fingerprint falls back to keying every kind by the whole string
    /// (or bypassing the cache entirely when null), matching <see cref="GetOrRead"/>.
    /// </summary>
    internal ShellCoreData GetOrReadPerKind(
        VehicleHistoryStore store,
        TripHistoryScope scope,
        double? referenceCapacityKwh,
        Func<ShellConsumptionCore> readConsumption,
        Func<IReadOnlyList<HistoryChargingSession>> readSessions,
        Func<IReadOnlyList<ShellChargeSampleGroup>> readSampleGroups)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(readConsumption);
        ArgumentNullException.ThrowIfNull(readSessions);
        ArgumentNullException.ThrowIfNull(readSampleGroups);
        var fingerprint = fingerprintOf(store, scope);
        var referenceKey = referenceCapacityKwh?.ToString("R", CultureInfo.InvariantCulture)
            ?? string.Empty;
        var keys = PerKindKeys.Of(fingerprint);
        long readGeneration;
        lock (gate)
        {
            readGeneration = generation;
        }

        KindCacheEntry? cached;
        lock (gate)
        {
            cached = kindEntry is { } current
                && string.Equals(current.Provider, scope.Provider, StringComparison.Ordinal)
                && string.Equals(current.AccountId, scope.AccountId, StringComparison.Ordinal)
                && string.Equals(current.Vin, scope.Vin, StringComparison.Ordinal)
                && current.ReferenceKey == referenceKey
                ? current
                : null;
        }

        var consumptionMiss = fingerprint is null || cached is null
            || cached.ConsumptionKey != keys.Consumption;
        var sessionsMiss = fingerprint is null || cached is null
            || cached.SessionsKey != keys.Sessions;
        var samplesMiss = fingerprint is null || cached is null
            || cached.SamplesKey != keys.Samples;
        if (!consumptionMiss && !sessionsMiss && !samplesMiss)
        {
            return cached!.Assembled;
        }

        var consumption = consumptionMiss ? readConsumption() : cached!.Consumption;
        var sessions = sessionsMiss ? readSessions() : cached!.Sessions;
        var sampleGroups = samplesMiss ? readSampleGroups() : cached!.SampleGroups;
        var assembled = Assemble(consumption, sessions, sampleGroups);
        if (fingerprint is not null)
        {
            lock (gate)
            {
                if (readGeneration == generation)
                {
                    kindEntry = new KindCacheEntry(
                        scope.Provider, scope.AccountId, scope.Vin, referenceKey,
                        keys.Consumption, consumption,
                        keys.Sessions, sessions,
                        keys.Samples, sampleGroups,
                        assembled);
                }
            }
        }

        return assembled;
    }

    /// <summary>Groups the cached per-kind payloads into one core snapshot: sample groups keep
    /// only sessions that exist in this assembly, preserving their ascending order.</summary>
    private static ShellCoreData Assemble(
        ShellConsumptionCore consumption,
        IReadOnlyList<HistoryChargingSession> sessions,
        IReadOnlyList<ShellChargeSampleGroup> sampleGroups)
    {
        var sessionIds = sessions.Select(session => session.Id).ToHashSet(StringComparer.Ordinal);
        return new ShellCoreData(
            consumption.Samples,
            consumption.Odometers,
            consumption.BatteryHealth,
            sessions,
            sampleGroups
                .Where(group => sessionIds.Contains(group.SessionId))
                .ToArray());
    }

    /// <summary>Drops the cached core data and the derived-energy memo, and bars any read already
    /// in flight from storing its result.</summary>
    internal void Invalidate()
    {
        lock (gate)
        {
            entry = null;
            kindEntry = null;
            generation++;
            derivedEnergyMemo.Clear();
        }
    }

    /// <summary>
    /// Returns the memoized derived energy for one session's sample set, computing and storing it
    /// on a miss. The key carries the scope, session bounds, sample count and first/last sample
    /// ticks, so a session whose samples grew or whose bounds moved recomputes while unchanged
    /// sessions keep their value across unrelated appends.
    /// </summary>
    internal double? GetOrComputeDerivedEnergy(DerivedEnergyKey key, Func<double?> compute)
    {
        ArgumentNullException.ThrowIfNull(compute);
        lock (gate)
        {
            if (derivedEnergyMemo.TryGetValue(key, out var memoized))
            {
                return memoized;
            }
        }

        var derived = compute();
        lock (gate)
        {
            if (derivedEnergyMemo.Count >= MaximumDerivedEnergyMemoEntries)
            {
                derivedEnergyMemo.Clear();
            }

            derivedEnergyMemo[key] = derived;
        }

        return derived;
    }

    internal static ShellCoreData Clone(ShellCoreData core)
    {
        ArgumentNullException.ThrowIfNull(core);
        return new ShellCoreData(
            Copy(core.Samples),
            Copy(core.Odometers),
            Copy(core.BatteryHealth),
            Copy(core.Sessions),
            core.ChargeSamples
                .Select(group => new ShellChargeSampleGroup(group.SessionId, Copy(group.Samples)))
                .ToArray());
    }

    private static T[] Copy<T>(IReadOnlyList<T>? values) => values?.ToArray() ?? [];

    internal readonly record struct DerivedEnergyKey(
        string Provider,
        string AccountId,
        string Vin,
        string SessionId,
        long StartedTicks,
        long EndedTicks,
        int SampleCount,
        long FirstSampleTicks,
        long LastSampleTicks);

    private sealed record CacheEntry(
        string Provider,
        string AccountId,
        string Vin,
        string ReferenceKey,
        string Fingerprint,
        ShellCoreData Core);

    private sealed record KindCacheEntry(
        string Provider,
        string AccountId,
        string Vin,
        string ReferenceKey,
        string ConsumptionKey,
        ShellConsumptionCore Consumption,
        string SessionsKey,
        IReadOnlyList<HistoryChargingSession> Sessions,
        string SamplesKey,
        IReadOnlyList<ShellChargeSampleGroup> SampleGroups,
        ShellCoreData Assembled);

    /// <summary>
    /// The per-kind keys split out of one core fingerprint. The store encodes the fingerprint as
    /// per-kind write revisions ("&lt;kindId&gt;:&lt;revision&gt;;" per core kind) followed by the
    /// global epoch and pending-erase segments; each kind's key is its own segment plus those
    /// globals, so a global move invalidates every kind. A fingerprint that does not parse
    /// cleanly into exactly that shape (including the opaque strings test delegates return)
    /// keys every kind by the whole string, which is the monolithic behaviour.
    /// </summary>
    private readonly record struct PerKindKeys(string Consumption, string Sessions, string Samples)
    {
        internal static PerKindKeys Of(string? fingerprint)
        {
            if (fingerprint is null)
            {
                return new PerKindKeys(string.Empty, string.Empty, string.Empty);
            }

            string? consumption = null;
            string? sessions = null;
            string? samples = null;
            var globals = new List<string>();
            foreach (var segment in fingerprint.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                if (segment.StartsWith("epoch=", StringComparison.Ordinal)
                    || segment.StartsWith("pending=", StringComparison.Ordinal))
                {
                    globals.Add(segment);
                    continue;
                }

                var separator = segment.IndexOf(':');
                if (separator <= 0
                    || !int.TryParse(segment[..separator], NumberStyles.None,
                        CultureInfo.InvariantCulture, out var kindId)
                    || !long.TryParse(segment[(separator + 1)..], NumberStyles.None,
                        CultureInfo.InvariantCulture, out _))
                {
                    return Whole(fingerprint);
                }

                if (kindId == (int)HistoryKind.ConsumptionUnit)
                {
                    consumption = segment;
                }
                else if (kindId == (int)HistoryKind.ChargingSession)
                {
                    sessions = segment;
                }
                else if (kindId == (int)HistoryKind.ChargingSample)
                {
                    samples = segment;
                }
                else
                {
                    return Whole(fingerprint);
                }
            }

            if (consumption is null || sessions is null || samples is null)
            {
                return Whole(fingerprint);
            }

            var globalKey = string.Join(";", globals);
            return new PerKindKeys(
                consumption + "|" + globalKey,
                sessions + "|" + globalKey,
                samples + "|" + globalKey);
        }

        private static PerKindKeys Whole(string fingerprint) => new(fingerprint, fingerprint, fingerprint);
    }
}

public sealed partial class App
{
    private ShellHistoryReader? shellHistoryReader;
    private readonly HistoryFamiliesCache familiesCache = new(HistoryFamiliesFingerprint);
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

            var reference = ReferenceCapacityFor(scope);
            data = shellHistoryReader?.Read(result, OverstayRulesOf(), reference) ?? data;
            var families = familiesCache.GetOrRead(
                store, scope, reference,
                () => HistoryFamilies.Read(store, scope, referenceCapacityKwh: reference));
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
            PublishLogHistorySupplement(ref logHistorySupplement, supplement);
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
    /// The store's one-snapshot fingerprint of everything the families decode can change with
    /// (see <see cref="VehicleHistoryStore.ReadHistoryFamiliesFingerprint"/>). Any failure returns
    /// null, which disables the cache rather than risking a stale read.
    /// </summary>
    internal static string? HistoryFamiliesFingerprint(VehicleHistoryStore store, TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(scope);
        try
        {
            return store.ReadHistoryFamiliesFingerprint(scope);
        }
        catch (Exception exception) when (exception is SqliteException
            or IOException or InvalidOperationException)
        {
            StartupLog.Write("history-families-fingerprint", exception);
            return null;
        }
    }

    /// <summary>
    /// The core-kinds counterpart of <see cref="HistoryFamiliesFingerprint"/>: the store's
    /// one-snapshot write-revision fingerprint for ConsumptionUnit, ChargingSession and
    /// ChargingSample. Any failure returns null, which disables the core cache rather than
    /// risking a stale read.
    /// </summary>
    internal static string? HistoryCoreFingerprint(VehicleHistoryStore store, TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(scope);
        try
        {
            return store.ReadCoreHistoryFingerprint(scope);
        }
        catch (Exception exception) when (exception is SqliteException
            or IOException or InvalidOperationException)
        {
            StartupLog.Write("history-core-fingerprint", exception);
            return null;
        }
    }

    /// <summary>
    /// Publishes a supplement only when it is at least as new as the one already there, so two
    /// concurrent reads cannot let the slower earlier read overwrite the newer refresh between a
    /// check and a write. Returns whether the candidate was installed. The compare-exchange loop
    /// re-reads after losing a race and re-evaluates against the winner.
    /// </summary>
    internal static bool PublishLogHistorySupplement(
        ref LogHistorySupplement? slot, LogHistorySupplement candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        while (true)
        {
            var existing = Volatile.Read(ref slot);
            if (existing is not null && candidate.ReadAt < existing.ReadAt)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref slot, candidate, existing) == existing)
            {
                return true;
            }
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
            var updated = store.UpdateFuelFill(scope, id, draft, DateTimeOffset.UtcNow);
            if (updated)
            {
                // An in-place payload rewrite moves no fingerprint component (same count, id
                // and ticks), so drop the cached families outright.
                familiesCache.Invalidate();
            }

            return updated;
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
            var updated = store.UpdateMaintenance(scope, id, draft, DateTimeOffset.UtcNow);
            if (updated)
            {
                // An in-place payload rewrite moves no fingerprint component (same count, id
                // and ticks), so drop the cached families outright.
                familiesCache.Invalidate();
            }

            return updated;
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

    /// <summary>
    /// Trapezoidal energy over a session's own power samples, mirroring the charging ledger's
    /// integration rules in VehicleHistoryStore.Charging: an interval integrates only when it is
    /// positive and no longer than <see cref="HistoryInsights.ChargingCurveGapThreshold"/>, both
    /// powers are finite (negatives clamp to zero), and a paused stretch contributes only the
    /// interval into the first paused sample (later paused intervals are uncovered, as after a
    /// gap). Returns null when no interval integrates, so the session stays unknown.
    /// </summary>
    internal static double? DeriveSessionEnergyKwh(
        IReadOnlyList<LogChargeSample> readings,
        DateTimeOffset? startedAt = null,
        DateTimeOffset? endedAt = null)
    {
        ArgumentNullException.ThrowIfNull(readings);
        bool InBounds(LogChargeSample sample) =>
            (startedAt is null || sample.Timestamp >= startedAt)
            && (endedAt is null || sample.Timestamp <= endedAt);

        // The shell reader's per-session samples are already ascending, so re-sorting them on
        // every refresh is pure allocation. Validate monotonicity over the in-bounds samples
        // first (one cheap pass); only an unordered input pays for the filtered sort, which
        // reproduces the previous behaviour exactly, ties included (OrderBy is stable).
        var alreadyOrdered = true;
        DateTimeOffset? previousTimestamp = null;
        foreach (var sample in readings)
        {
            if (!InBounds(sample))
            {
                continue;
            }

            if (previousTimestamp is { } earlier && sample.Timestamp < earlier)
            {
                alreadyOrdered = false;
                break;
            }

            previousTimestamp = sample.Timestamp;
        }

        var total = 0d;
        LogChargeSample? previous = null;
        var wasActive = false;
        void Step(LogChargeSample sample)
        {
            var active = !sample.IsPaused;
            if ((active || wasActive)
                && previous?.PowerKw is { } previousPower
                && sample.PowerKw is { } currentPower
                && double.IsFinite(previousPower) && double.IsFinite(currentPower))
            {
                var elapsed = sample.Timestamp - previous.Timestamp;
                if (elapsed > TimeSpan.Zero && elapsed <= HistoryInsights.ChargingCurveGapThreshold)
                {
                    total += (Math.Max(0, previousPower) + Math.Max(0, currentPower)) / 2
                        * elapsed.TotalHours;
                }
            }

            wasActive = active;
            previous = sample;
        }

        if (alreadyOrdered)
        {
            foreach (var sample in readings)
            {
                if (InBounds(sample))
                {
                    Step(sample);
                }
            }
        }
        else
        {
            foreach (var sample in readings.Where(InBounds).OrderBy(sample => sample.Timestamp))
            {
                Step(sample);
            }
        }

        return total > 0 && double.IsFinite(total) ? total : null;
    }

    /// <summary>
    /// Gives a session whose stored energy is unknown the energy integrated from its samples.
    /// Stored and wallbox energy always win. A derived session is known-estimated: EnergyKnown
    /// lets existing cost/totals paths price it, while SessionEnergy still attributes it as
    /// Estimated (never measured) unless a wallbox total exists.
    /// </summary>
    internal static HistoryChargingSession WithSampleDerivedEnergy(
        HistoryChargingSession session, IReadOnlyList<LogChargeSample>? readings)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.HasKnownEnergy || session.EnergyKwh > 0
            || readings is null || readings.Count == 0)
        {
            return session;
        }

        return ApplyDerivedEnergy(session,
            DeriveSessionEnergyKwh(readings, session.StartedAt, session.EndedAt));
    }

    /// <summary>Applies an already-derived (possibly memoized) energy total to a session whose
    /// stored energy is unknown. Stored and wallbox energy always win, as in
    /// <see cref="WithSampleDerivedEnergy"/>.</summary>
    internal static HistoryChargingSession ApplyDerivedEnergy(
        HistoryChargingSession session, double? derived)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.HasKnownEnergy || session.EnergyKwh > 0
            || derived is not { } value || value <= 0 || !double.IsFinite(value))
        {
            return session;
        }

        return session with
        {
            EnergyKwh = value,
            EnergyKnown = true,
            EnergySource = "observedPowerIntegration"
        };
    }

    private sealed class ShellHistoryReader(
        VehicleHistoryStore? history, TripHistoryStore? trips, Func<string> failureText)
    {
        private readonly HistoryCoreCache coreCache = new(HistoryCoreFingerprint);

        // The assembled session views (details, resolved sessions) for one core snapshot and
        // overstay-rule set. A core-cache hit returns the same ShellCoreData instance, so the
        // reference check is the whole invalidation key alongside the rules key; any per-kind
        // miss assembles a new ShellCoreData and rebuilds exactly once. Volatile: the record is
        // immutable and read as one snapshot.
        private volatile AssembledCore? assembledCore;

        private sealed record AssembledCore(
            ShellCoreData Core,
            string OverstayKey,
            IReadOnlyList<LogSessionDetail> Charging,
            IReadOnlyList<HistoryChargingSession> ResolvedSessions);

        public ShellHistoryData Read(
            SessionRefreshResult result,
            IReadOnlyList<ChargingOverstayRule> overstayRules,
            double? referenceCapacityKwh = null)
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
                // The three core kinds are cached per-kind (see HistoryCoreCache): a steady-state
                // refresh with no new write skips all three reads and parses, and a write to one
                // kind re-reads only that kind. Trip detection keeps its own store-side cache and
                // is read fresh here. The session assembly (dictionaries, overstay details,
                // derived energy) is memoized on the assembled core instance plus the overstay
                // rules, so a full core hit also skips the reassembly.
                var core = coreCache.GetOrReadPerKind(
                    history, scope, referenceCapacityKwh,
                    () => ReadConsumption(scope),
                    () => ReadSessions(scope),
                    () => ReadSampleGroups(scope));
                var detected = trips.ReadTrips(scope, limit: 10_000);
                var overstayKey = OverstayKeyOf(overstayRules);
                var memo = assembledCore;
                IReadOnlyList<LogSessionDetail> charging;
                IReadOnlyList<HistoryChargingSession> resolvedSessions;
                if (memo is not null
                    && ReferenceEquals(memo.Core, core)
                    && memo.OverstayKey == overstayKey)
                {
                    charging = memo.Charging;
                    resolvedSessions = memo.ResolvedSessions;
                }
                else
                {
                    var sessions = core.Sessions;
                    var sessionsById = sessions.ToDictionary(session => session.Id, StringComparer.Ordinal);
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

                    var withSamples = core.ChargeSamples
                        .Select(group => DetailFor(group.SessionId, group.Samples))
                        .ToArray();
                    var detailedIds = withSamples.Select(detail => detail.SessionId).ToHashSet(StringComparer.Ordinal);
                    charging = withSamples
                        .Concat(sessions
                            .Where(session => !detailedIds.Contains(session.Id))
                            .Select(session => DetailFor(session.Id, [])))
                        .ToArray();
                    var samplesById = core.ChargeSamples.ToDictionary(
                        group => group.SessionId, group => group.Samples, StringComparer.Ordinal);
                    resolvedSessions = sessions
                        .Select(session => WithDerivedEnergyMemoized(
                            scope,
                            session,
                            samplesById.TryGetValue(session.Id, out var readings) ? readings : null))
                        .ToArray();
                    assembledCore = new AssembledCore(core, overstayKey, charging, resolvedSessions);
                }

                return new ShellHistoryData(
                    core.Samples, detected, resolvedSessions, null, charging,
                    core.Odometers, core.BatteryHealth);
            }
            catch (Exception exception)
            {
                StartupLog.Write("history-read", exception);
                return new ShellHistoryData([], [], [],
                    failureText());
            }
        }

        /// <summary>
        /// Reads and parses only the ConsumptionUnit kind: one parse per payload fanned out to
        /// the sample/odometer/battery-health projections, exactly as the uncached reader did.
        /// </summary>
        private ShellConsumptionCore ReadConsumption(TripHistoryScope scope)
        {
            var store = history ?? throw new InvalidOperationException("History store is unavailable.");
            var sourceSamples = store.Read(scope, HistoryKind.ConsumptionUnit, limit: int.MaxValue);
            // ParseConsumptionUnit reproduces each projection's own guards (and their
            // evaluation order) from that single JsonDocument, disposed per row.
            var samples = new List<TelemetrySample>();
            var odometers = new List<OdometerSample>();
            var batteryHealth = new List<LogMeterReading>();
            foreach (var record in sourceSamples)
            {
                var (sample, odometer, health) = ParseConsumptionUnit(record);
                if (sample is not null)
                {
                    samples.Add(sample);
                }

                if (odometer is not null)
                {
                    odometers.Add(odometer);
                }

                if (health is not null)
                {
                    batteryHealth.Add(health);
                }
            }

            return new ShellConsumptionCore(samples, odometers, batteryHealth);
        }

        /// <summary>Reads and parses only the ChargingSession kind.</summary>
        private IReadOnlyList<HistoryChargingSession> ReadSessions(TripHistoryScope scope)
        {
            var store = history ?? throw new InvalidOperationException("History store is unavailable.");
            return store.Read(scope, HistoryKind.ChargingSession, limit: int.MaxValue)
                .Select(ParseSession)
                .Where(session => session is not null)
                .Select(session => session!)
                .ToArray();
        }

        /// <summary>
        /// Reads and parses only the ChargingSample kind, grouped (ascending) by session id but
        /// not filtered to existing sessions: the core cache filters at assembly time against
        /// the sessions it read in the same call, so a sessions-only change can regroup these
        /// cached groups without re-parsing samples.
        /// </summary>
        private IReadOnlyList<ShellChargeSampleGroup> ReadSampleGroups(TripHistoryScope scope)
        {
            var store = history ?? throw new InvalidOperationException("History store is unavailable.");
            return store.Read(scope, HistoryKind.ChargingSample, limit: int.MaxValue)
                .Select(ParseChargingSample)
                .Where(sample => sample.HasValue)
                .Select(sample => sample.GetValueOrDefault())
                .GroupBy(item => item.SessionId, StringComparer.Ordinal)
                .Select(group => new ShellChargeSampleGroup(
                    group.Key,
                    group.Select(item => item.Sample).OrderBy(sample => sample.Timestamp).ToArray()))
                .ToArray();
        }

        /// <summary>A stable rendering of the overstay rules the assembled details were priced
        /// with. The rules are re-parsed from preferences on every read, so identity never
        /// matches; the assembled memo keys on their content instead.</summary>
        private static string OverstayKeyOf(IReadOnlyList<ChargingOverstayRule> rules)
        {
            if (rules.Count == 0)
            {
                return string.Empty;
            }

            var builder = new StringBuilder();
            foreach (var rule in rules)
            {
                builder.Append(rule.Id).Append('|')
                    .Append((int)rule.Scope).Append('|')
                    .Append(rule.Target).Append('|')
                    .Append(rule.GraceMinutes).Append('|')
                    .Append(rule.Amount.ToString("R", CultureInfo.InvariantCulture)).Append('|')
                    .Append((int)rule.Unit).Append('|')
                    .Append(rule.CurrencySymbol).Append(';');
            }

            return builder.ToString();
        }

        /// <summary>
        /// <see cref="WithSampleDerivedEnergy"/> with the integration memoized in the core cache:
        /// per-session sample groups are ascending (see <see cref="ReadSampleGroups"/>), so the memo key's
        /// first/last ticks are the group's endpoints and an unchanged session never re-integrates.
        /// </summary>
        private HistoryChargingSession WithDerivedEnergyMemoized(
            TripHistoryScope scope,
            HistoryChargingSession session,
            IReadOnlyList<LogChargeSample>? readings)
        {
            if (session.HasKnownEnergy || session.EnergyKwh > 0
                || readings is null || readings.Count == 0)
            {
                return session;
            }

            var key = new HistoryCoreCache.DerivedEnergyKey(
                scope.Provider, scope.AccountId, scope.Vin, session.Id,
                session.StartedAt.UtcTicks, session.EndedAt?.UtcTicks ?? long.MinValue,
                readings.Count,
                readings[0].Timestamp.UtcTicks,
                readings[readings.Count - 1].Timestamp.UtcTicks);
            var derived = coreCache.GetOrComputeDerivedEnergy(key,
                () => DeriveSessionEnergyKwh(readings, session.StartedAt, session.EndedAt));
            return ApplyDerivedEnergy(session, derived);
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

        /// <summary>
        /// Parses one ConsumptionUnit payload once and derives the sample, odometer and
        /// battery-health projections from that single document (disposed on return; no
        /// JsonElement escapes into the records, which hold only copied scalar/string values).
        /// Each projection keeps its original guard chain and evaluation order against the
        /// shared root, so malformed-payload tolerance is unchanged per projection: the sample
        /// requires a string fetchedAt and an object values; the odometer/battery-health
        /// projections evaluate fetched.GetString() and Number(values, ...) exactly as before
        /// (including the non-JsonException they raise for a non-string fetchedAt or a
        /// non-object values, which Read's catch still turns into a failed read). A
        /// JsonException from the parse itself still skips all three projections for the row.
        /// </summary>
        private static (TelemetrySample? Sample, OdometerSample? Odometer, LogMeterReading? BatteryHealth)
            ParseConsumptionUnit(HistoryRecord record)
        {
            try
            {
                using var document = JsonDocument.Parse(record.Payload);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return (null, null, null);
                }

                TelemetrySample? sample = null;
                if (root.TryGetProperty("fetchedAt", out var sampleFetched)
                    && sampleFetched.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(sampleFetched.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var sampleAt)
                    && root.TryGetProperty("values", out var sampleValues)
                    && sampleValues.ValueKind == JsonValueKind.Object)
                {
                    sample = new TelemetrySample(
                        record.Id, sampleAt,
                        Number(sampleValues, "averageConsumption"),
                        String(root, "averageConsumptionUnit"),
                        Number(sampleValues, "ambientTemperatureCelsius"));
                }

                OdometerSample? odometer = null;
                if (root.TryGetProperty("fetchedAt", out var odometerFetched)
                    && DateTimeOffset.TryParse(odometerFetched.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var odometerAt)
                    && root.TryGetProperty("values", out var odometerValues)
                    && Number(odometerValues, "odometerKm") is { } odometerKm)
                {
                    odometer = new OdometerSample(record.Id, odometerAt, odometerKm);
                }

                LogMeterReading? batteryHealth = null;
                if (root.TryGetProperty("fetchedAt", out var healthFetched)
                    && DateTimeOffset.TryParse(healthFetched.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var healthAt)
                    && root.TryGetProperty("values", out var healthValues)
                    && Number(healthValues, "usableBatteryCapacityKwh") is { } capacity)
                {
                    batteryHealth = new LogMeterReading(healthAt, capacity, "kWh");
                }

                return (sample, odometer, batteryHealth);
            }
            catch (JsonException)
            {
                return (null, null, null);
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
