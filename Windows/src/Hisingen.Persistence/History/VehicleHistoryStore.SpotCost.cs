using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using Hisingen.Domain;
using Hisingen.Persistence.Trips;
using Microsoft.Data.Sqlite;

namespace Hisingen.Persistence.History;

public sealed partial class VehicleHistoryStore
{
    private const int SpotBackfillLimit = 400;
    private static readonly TimeSpan MaximumSpotSampleGap = HistoryInsights.ChargingCurveGapThreshold;

    /// <summary>
    /// Prices completed home sessions the stored market series fully covers. Each session is
    /// integrated at its own samples and split at price-slot boundaries, then scaled to the
    /// authoritative session energy so sparse polling cannot bias the figure. A session that
    /// predates or overruns the series stays unpriced for a later, wider pass; a manually edited
    /// or non-home session is never touched. Returns the number of rows updated.
    /// </summary>
    public int BackfillSpotCosts(
        TripHistoryScope scope, IReadOnlyList<PlannerPriceSlot> prices, int limit = SpotBackfillLimit)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(prices);
        if (limit <= 0)
        {
            return 0;
        }

        var slots = prices
            .Where(slot => slot.End > slot.Start && double.IsFinite(slot.SekPerKwh))
            .OrderBy(slot => slot.Start)
            .ToArray();
        if (slots.Length == 0)
        {
            return 0;
        }

        try
        {
            using var connection = OpenConnection(connectionString);
            var updated = 0;
            foreach (var record in Read(scope, HistoryKind.ChargingSession, limit: limit))
            {
                if (updated >= limit)
                {
                    break;
                }

                if (SessionForBackfill(record) is not { } session)
                {
                    continue;
                }

                if (session.StartedAt < slots[0].Start || session.EndedAt > slots[^1].End)
                {
                    continue;
                }

                var samples = ReadChargingSamples(connection, scope, session.StartedAt, session.EndedAt)
                    .Select(SampleForBackfill)
                    .Where(sample => sample is not null)
                    .Select(sample => sample!.Value)
                    .Where(sample => string.Equals(sample.SessionId, session.Id, StringComparison.Ordinal))
                    .OrderBy(sample => sample.At)
                    .ToArray();
                if (samples.Length < 2)
                {
                    continue;
                }

                if (samples.Any(sample => string.Equals(
                        sample.ChargingType, "dc", StringComparison.OrdinalIgnoreCase)))
                {
                    // A DC session is a public charge; the market series cannot price it.
                    continue;
                }

                if (SpotAwareCost(samples, slots, session.StartedAt, session.EndedAt,
                        session.EnergyKwh) is not { } cost)
                {
                    continue;
                }

                if (WriteSpotEstimatedCost(connection, scope, record.Id, cost))
                {
                    updated++;
                }
            }

            return updated;
        }
        catch (Exception exception) when (exception is SqliteException or IOException
            or JsonException or InvalidOperationException or FormatException)
        {
            return 0;
        }
    }

    /// <summary>The completed home sessions that still have no spot estimate. The caller can
    /// fetch a market series for exactly their range instead of downloading an arbitrary window.</summary>
    public IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)> SessionsNeedingSpotCost(
        TripHistoryScope scope, DateTimeOffset from, DateTimeOffset until, int limit = SpotBackfillLimit)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (limit <= 0 || until <= from)
        {
            return [];
        }

        try
        {
            return [.. Read(scope, HistoryKind.ChargingSession, since: from, until: until, limit: limit)
                .Select(SessionForBackfill)
                .Where(session => session is not null)
                .Select(session => session!.Value)
                .OrderBy(session => session.StartedAt)
                .Select(session => (session.StartedAt, session.EndedAt))];
        }
        catch (Exception exception) when (exception is SqliteException or IOException
            or JsonException or InvalidOperationException or FormatException)
        {
            return [];
        }
    }

    /// <summary>The per-session ChargingSample read on an already-open connection. Backfill
    /// walks up to 400 sessions; routing each through <see cref="Read"/> opened a fresh SQLite
    /// connection (pooling is off) per session. Same filter, ordering and 10,000-row cap.</summary>
    private static IReadOnlyList<HistoryRecord> ReadChargingSamples(
        SqliteConnection connection, TripHistoryScope scope, DateTimeOffset since, DateTimeOffset until)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT id, kind, recorded_ticks, payload FROM history_records
            WHERE {ScopeFilter} AND kind = $kind AND recorded_ticks >= $since AND recorded_ticks <= $until
            ORDER BY recorded_ticks DESC, id DESC LIMIT $limit
            """;
        BindScope(command, scope);
        command.Parameters.AddWithValue("$kind", (int)HistoryKind.ChargingSample);
        command.Parameters.AddWithValue("$limit", 10_000);
        command.Parameters.AddWithValue("$since", since.UtcTicks);
        command.Parameters.AddWithValue("$until", until.UtcTicks);
        var result = new List<HistoryRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new HistoryRecord(reader.GetInt64(0), (HistoryKind)reader.GetInt32(1),
                new DateTimeOffset(reader.GetInt64(2), TimeSpan.Zero), reader.GetString(3)));
        }

        return result;
    }

    private static SessionForSpotBackfill? SessionForBackfill(HistoryRecord record)
    {
        try
        {
            using var document = JsonDocument.Parse(record.Payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String
                || id.GetString() is not { Length: > 0 } sessionId
                || !root.TryGetProperty("startedAt", out var started)
                || started.ValueKind != JsonValueKind.String
                || !DateTimeOffset.TryParse(started.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var startedAt)
                || !root.TryGetProperty("endedAt", out var ended)
                || ended.ValueKind != JsonValueKind.String
                || !DateTimeOffset.TryParse(ended.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var endedAt)
                || endedAt <= startedAt)
            {
                return null;
            }

            if (root.TryGetProperty("spotEstimatedCost", out var existing)
                && existing.ValueKind == JsonValueKind.Number)
            {
                return null;
            }

            if (!root.TryGetProperty("energyKwh", out var energyValue)
                || energyValue.ValueKind != JsonValueKind.Number
                || !energyValue.TryGetDouble(out var energy) || !(energy > 0)
                || !double.IsFinite(energy))
            {
                return null;
            }

            if (root.TryGetProperty("costManuallyEdited", out var manual)
                && manual.ValueKind == JsonValueKind.True)
            {
                return null;
            }

            var basis = root.TryGetProperty("pricingBasis", out var basisValue)
                && basisValue.ValueKind == JsonValueKind.String
                ? basisValue.GetString() ?? string.Empty
                : string.Empty;
            if (basis.StartsWith("fixed", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var place = root.TryGetProperty("place", out var placeValue)
                && placeValue.ValueKind == JsonValueKind.String
                ? ChargingSessionPlaceExtensions.ParseChargingPlace(placeValue.GetString())
                : ChargingSessionPlace.Home;
            if (place != ChargingSessionPlace.Home)
            {
                return null;
            }

            return new SessionForSpotBackfill(sessionId, startedAt, endedAt, energy);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static SpotSample? SampleForBackfill(HistoryRecord record)
    {
        try
        {
            using var document = JsonDocument.Parse(record.Payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("sessionId", out var id) || id.ValueKind != JsonValueKind.String
                || id.GetString() is not { Length: > 0 } sessionId)
            {
                return null;
            }

            double? power = null;
            if (root.TryGetProperty("powerWatts", out var watts)
                && watts.ValueKind == JsonValueKind.Number && watts.TryGetDouble(out var number)
                && double.IsFinite(number))
            {
                power = Math.Max(0, number);
            }

            var chargingType = root.TryGetProperty("chargingType", out var type)
                && type.ValueKind == JsonValueKind.String
                ? type.GetString()
                : null;
            return new SpotSample(sessionId, record.RecordedAt, power, chargingType);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Time-weighted cost of one session under a fully covering price series. A missing power
    /// reading or a gap over the charging-curve threshold is uncovered time, not zero energy.
    /// </summary>
    private static double? SpotAwareCost(
        IReadOnlyList<SpotSample> samples, IReadOnlyList<PlannerPriceSlot> prices,
        DateTimeOffset sessionStart, DateTimeOffset sessionEnd, double authoritativeKwh)
    {
        if (!(authoritativeKwh > 0) || samples.Count < 2)
        {
            return null;
        }

        var integrated = 0d;
        var cost = 0d;
        var priceIndex = 0;
        for (var index = 0; index + 1 < samples.Count; index++)
        {
            var first = samples[index];
            var second = samples[index + 1];
            if (first.PowerWatts is not { } p0 || second.PowerWatts is not { } p1)
            {
                continue;
            }

            var intervalStart = first.At;
            var intervalEnd = second.At;
            var interval = (intervalEnd - intervalStart).TotalSeconds;
            if (interval <= 0 || interval > MaximumSpotSampleGap.TotalSeconds)
            {
                continue;
            }

            var cursor = intervalStart;
            while (cursor < intervalEnd)
            {
                while (priceIndex + 1 < prices.Count && prices[priceIndex].End <= cursor)
                {
                    priceIndex++;
                }

                while (priceIndex > 0 && prices[priceIndex].Start > cursor)
                {
                    priceIndex--;
                }

                var slot = prices[priceIndex];
                if (slot.Start > cursor || cursor >= slot.End)
                {
                    return null;
                }

                var sliceEnd = slot.End < intervalEnd ? slot.End : intervalEnd;
                var seconds = (sliceEnd - cursor).TotalSeconds;
                if (seconds > 0)
                {
                    var fraction = seconds / interval;
                    var offset = (cursor - intervalStart).TotalSeconds / interval;
                    var powerAtCursor = p0 + (p1 - p0) * offset;
                    var powerAtEnd = p0 + (p1 - p0) * (offset + fraction);
                    var energy = (powerAtCursor + powerAtEnd) / 2 * (seconds / 3_600);
                    integrated += energy;
                    cost += energy * slot.SekPerKwh;
                }

                cursor = sliceEnd;
            }
        }

        return integrated > 0 ? cost * authoritativeKwh / integrated : null;
    }

    private bool WriteSpotEstimatedCost(
        SqliteConnection connection, TripHistoryScope scope, long recordId, double cost)
    {
        using var command = connection.CreateCommand();
        BindScope(command, scope);
        command.CommandText = "SELECT payload FROM history_records WHERE id = $id AND " + ScopeFilter;
        command.Parameters.AddWithValue("$id", recordId);
        if (command.ExecuteScalar() is not string payload
            || JsonNode.Parse(payload) is not JsonObject root
            || root["spotEstimatedCost"] is not null)
        {
            return false;
        }

        root["spotEstimatedCost"] = cost;
        command.Parameters.Clear();
        BindScope(command, scope);
        command.CommandText = "UPDATE history_records SET payload = $payload WHERE id = $id AND " + ScopeFilter;
        command.Parameters.AddWithValue("$id", recordId);
        command.Parameters.AddWithValue("$payload", root.ToJsonString());
        return command.ExecuteNonQuery() == 1;
    }

    private readonly record struct SessionForSpotBackfill(
        string Id, DateTimeOffset StartedAt, DateTimeOffset EndedAt, double EnergyKwh);

    private readonly record struct SpotSample(
        string SessionId, DateTimeOffset At, double? PowerWatts, string? ChargingType);
}
