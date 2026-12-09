using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hisingen.Persistence.History;

/// <summary>What a destructive history action is aimed at.</summary>
public enum HistoryEraseScope
{
    Samples,
    Locations,
    Session,
    Everything
}

/// <summary>Kind-level rules for the erase scopes, independent of any storage tier.</summary>
public static class HistoryEraseScopeRules
{
    /// <summary>Whether a scope acts on rows of this kind, by removal or by scrubbing.</summary>
    public static bool Includes(this HistoryEraseScope scope, HistoryKind kind) => scope switch
    {
        HistoryEraseScope.Everything => true,
        // High-volume telemetry ages out; sessions, health, fuel, maintenance and trip
        // metadata are the low-volume summaries that outlive a sample prune.
        // The source sample erase touches only charging samples and telemetry/consumption
        // records; warnings and cache are handled by their own retention rules.
        HistoryEraseScope.Samples => kind is HistoryKind.ChargingSample or HistoryKind.ConsumptionUnit
            or HistoryKind.BatteryLevel or HistoryKind.EnergyBreakdown,
        // Deliberately broader than the source's two column updates: every payload is scrubbed
        // before it can be exported, except the market/cache tier which holds no coordinates.
        HistoryEraseScope.Locations => kind != HistoryKind.Cache,
        // Cached snapshots are session tier. Receipts and baselines live in the preferences and
        // command stores, outside this history database, and are purged by their own scopes.
        HistoryEraseScope.Session => kind == HistoryKind.Cache,
        _ => false
    };

    public static bool RemovesRows(this HistoryEraseScope scope) =>
        scope is HistoryEraseScope.Samples or HistoryEraseScope.Everything;

    public static bool ScrubsLocations(this HistoryEraseScope scope) => scope == HistoryEraseScope.Locations;

    public static bool TurnsOffLocationConsent(this HistoryEraseScope scope) => scope == HistoryEraseScope.Locations;
}

/// <summary>Per-kind retention horizons and the validated Settings sample-retention override.</summary>
public sealed class HistoryRetentionPolicy
{
    public const int DefaultRetentionDays = 90;
    public const int CacheRowCap = 24;
    private static readonly int[] AllowedRetentionDays = [30, 90, 180, 365];

    private readonly int? sampleOverrideDays;

    public HistoryRetentionPolicy(int? savedSampleRetentionDays = null)
    {
        sampleOverrideDays = savedSampleRetentionDays;
        SampleRetentionDays = NormalizeRetentionDays(savedSampleRetentionDays);
    }

    /// <summary>Saved picker value after validation; unset and out-of-range values become 90.</summary>
    public int SampleRetentionDays { get; }

    public static int NormalizeRetentionDays(int? savedDays) =>
        savedDays.HasValue && AllowedRetentionDays.Contains(savedDays.Value)
            ? savedDays.Value
            : DefaultRetentionDays;

    /// <summary>
    /// Days kept for a kind. Cache has a seven-day snapshot horizon, but the prune bound is the
    /// row-rank cap (see ExpiredRows); the age value is metadata for the wiring layer.
    /// </summary>
    public int HorizonDays(HistoryKind kind) =>
        kind == HistoryKind.ChargingSample && sampleOverrideDays.HasValue
            ? SampleRetentionDays
            : kind switch
            {
                HistoryKind.ChargingSession or HistoryKind.Health
                    or HistoryKind.Fuel or HistoryKind.Maintenance or HistoryKind.TripPurpose
                    or HistoryKind.HiddenTrip or HistoryKind.SoftwareVersion => 730,
                // Without an explicit picker value the source's manual retention default is 90 days.
                HistoryKind.ChargingSample => 90,
                HistoryKind.ConsumptionUnit => 365,
                HistoryKind.Activity => 180,
                HistoryKind.Warning => 365,
                HistoryKind.Diagnostic => 1,
                HistoryKind.Cache => 7,
                HistoryKind.TyrePressure => 365,
                HistoryKind.AirQuality => 365,
                HistoryKind.CabinClimate => 180,
                HistoryKind.Connectivity => 180,
                HistoryKind.BatteryLevel or HistoryKind.EnergyBreakdown => 365,
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown history kind.")
            };

    /// <summary>
    /// Days a location-bearing payload is kept. It follows the saved sample-retention picker, so
    /// coordinates never outlive the horizon the user chose for samples.
    /// </summary>
    public int LocationHorizonDays => SampleRetentionDays;

    /// <summary>Kinds whose payloads hold coordinates or location labels (see PayloadScrubber).</summary>
    public static bool CarriesLocation(HistoryKind kind) =>
        kind is HistoryKind.ChargingSession or HistoryKind.ChargingSample or HistoryKind.ConsumptionUnit;

    public static bool IsDurable(HistoryKind kind) =>
        kind is HistoryKind.Fuel or HistoryKind.Maintenance or HistoryKind.HiddenTrip;

    /// <summary>
    /// The age a prune uses for one kind: its own horizon, capped at the location horizon when the
    /// payload carries coordinates. Each kind is pruned by its own value, never a shared cutoff.
    /// </summary>
    public int PruneHorizonDays(HistoryKind kind) =>
        CarriesLocation(kind) ? Math.Min(HorizonDays(kind), LocationHorizonDays) : HorizonDays(kind);

    public bool ShouldExpire(
        HistoryKind kind,
        DateTimeOffset recordedAt,
        DateTimeOffset now,
        bool isOpenWarning = false,
        int cacheRank = 0) =>
        ExpiredRows.Includes(kind, recordedAt, now, this, isOpenWarning, cacheRank);
}

/// <summary>Reads one row against the retention rules without touching storage.</summary>
public static class ExpiredRows
{
    /// <summary>
    /// Tests one row for expiry. <paramref name="cacheRank"/> is a one-based position in a
    /// newest-first cache ordering; a rank below one means the row was not ranked.
    /// </summary>
    public static bool Includes(
        HistoryKind kind,
        DateTimeOffset recordedAt,
        DateTimeOffset now,
        HistoryRetentionPolicy policy,
        bool isOpenWarning = false,
        int cacheRank = 0)
    {
        ArgumentNullException.ThrowIfNull(policy);
        // The source never ages these out; it only wipes them on explicit erase.
        if (HistoryRetentionPolicy.IsDurable(kind))
        {
            return false;
        }

        // An open episode is still true of the car; dropping it would reopen a second episode.
        if (kind == HistoryKind.Warning && isOpenWarning)
        {
            return false;
        }

        if (kind == HistoryKind.Cache)
        {
            return cacheRank > HistoryRetentionPolicy.CacheRowCap;
        }

        return recordedAt < now - TimeSpan.FromDays(policy.PruneHorizonDays(kind));
    }
}

public static class WarningRetention
{
    /// <summary>
    /// Returns true unless a payload explicitly proves the warning is closed. Unknown legacy
    /// shapes fail closed so pruning cannot hide an episode that may still be active.
    /// </summary>
    public static bool IsOpen(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return true;
            }

            var root = document.RootElement;
            if (TryBoolean(root, "isOpen", out var isOpen)
                || TryBoolean(root, "open", out isOpen))
            {
                return isOpen;
            }

            if (TryBoolean(root, "closed", out var closed)
                || TryBoolean(root, "resolved", out closed))
            {
                return !closed;
            }

            foreach (var key in new[] { "endedAt", "closedAt", "resolvedAt", "clearedAt", "cleared_at" })
            {
                if (!root.TryGetProperty(key, out var value))
                {
                    continue;
                }

                return value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                    || (value.ValueKind == JsonValueKind.String
                        && string.IsNullOrWhiteSpace(value.GetString()));
            }

            foreach (var key in new[] { "status", "state" })
            {
                if (!root.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var state = value.GetString() ?? string.Empty;
                if (state.Equals("open", StringComparison.OrdinalIgnoreCase)
                    || state.Equals("active", StringComparison.OrdinalIgnoreCase)
                    || state.Equals("pending", StringComparison.OrdinalIgnoreCase)
                    || state.Equals("triggered", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (state.Equals("closed", StringComparison.OrdinalIgnoreCase)
                    || state.Equals("resolved", StringComparison.OrdinalIgnoreCase)
                    || state.Equals("cleared", StringComparison.OrdinalIgnoreCase)
                    || state.Equals("inactive", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }
        catch (JsonException)
        {
            return true;
        }

        return true;
    }

    private static bool TryBoolean(JsonElement root, string name, out bool value)
    {
        if (root.TryGetProperty(name, out var element)
            && element.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = element.GetBoolean();
            return true;
        }

        value = default;
        return false;
    }
}

/// <summary>Removes coordinate and address fields from a history payload, recursively.</summary>
public static class PayloadScrubber
{
    // A location wipe removes coordinates, address text and the charging-location label.
    private static readonly string[] LocationKeys =
    [
        "latitude", "longitude", "startlatitude", "startlongitude", "endlatitude", "endlongitude",
        "lat", "lon", "lng", "address", "addr", "locationname", "location_name",
        "placename", "place_name"
    ];

    public static string Scrub(string payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return TryScrub(payload, out var scrubbed) ? scrubbed : payload;
    }

    public static string ScrubRequired(string payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return TryScrub(payload, out var scrubbed)
            ? scrubbed
            : throw new InvalidDataException(
                "A history payload could not be proven free of location fields.");
    }

    private static bool TryScrub(string payload, out string scrubbed)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(payload);
        }
        catch (JsonException)
        {
            scrubbed = payload;
            return false;
        }

        if (node is JsonObject root)
        {
            ScrubObject(root);
            scrubbed = root.ToJsonString();
            return true;
        }

        if (node is JsonArray array)
        {
            foreach (var element in array)
            {
                ScrubValue(element);
            }

            scrubbed = array.ToJsonString();
            return true;
        }

        scrubbed = payload;
        return false;
    }

    private static void ScrubObject(JsonObject value)
    {
        foreach (var key in LocationKeys)
        {
            var matched = value.Select(property => property.Key)
                .Where(property => string.Equals(property, key, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            foreach (var property in matched)
            {
                value.Remove(property);
            }
        }

        foreach (var property in value)
        {
            ScrubValue(property.Value);
        }
    }

    private static void ScrubArray(JsonArray value)
    {
        foreach (var item in value)
        {
            ScrubValue(item);
        }
    }

    private static void ScrubValue(JsonNode? value)
    {
        switch (value)
        {
            case JsonObject nested:
                ScrubObject(nested);
                break;
            case JsonArray nested:
                ScrubArray(nested);
                break;
        }
    }
}
