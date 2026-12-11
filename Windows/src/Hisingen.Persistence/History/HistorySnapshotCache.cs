using System.Text.Json;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.History;

/// <summary>
/// The durable half of the reading cache, stored as one rank-capped <see cref="HistoryKind.Cache"/>
/// row per refresh. Only a well-formed snapshot with finite numbers is restored; anything else is
/// ignored rather than half-read.
/// </summary>
public sealed class HistorySnapshotCache(VehicleHistoryStore store) : ISnapshotCache
{
    private const int MaximumValues = 5_000;
    private const int MaximumMissing = 5_000;

    private readonly VehicleHistoryStore store = store
        ?? throw new ArgumentNullException(nameof(store));

    public ReadingSnapshot? Read(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var record = store.Read(scope, HistoryKind.Cache, limit: 1).FirstOrDefault();
        if (string.IsNullOrEmpty(record.Payload))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(record.Payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("fetchedAt", out var fetched)
                || fetched.ValueKind != JsonValueKind.String
                || !DateTimeOffset.TryParse(fetched.GetString(), out var fetchedAt)
                || !root.TryGetProperty("values", out var values)
                || values.ValueKind != JsonValueKind.Object
                || values.GetPropertyCount() > MaximumValues
                || !root.TryGetProperty("missing", out var missing)
                || missing.ValueKind != JsonValueKind.Array
                || missing.GetArrayLength() > MaximumMissing)
            {
                return null;
            }

            var readings = new Dictionary<string, double?>(values.GetPropertyCount(), StringComparer.Ordinal);
            foreach (var pair in values.EnumerateObject())
            {
                if (pair.Name.Length is 0 or > 256)
                {
                    return null;
                }

                if (pair.Value.ValueKind == JsonValueKind.Null)
                {
                    readings[pair.Name] = null;
                }
                else if (pair.Value.ValueKind == JsonValueKind.Number
                    && pair.Value.TryGetDouble(out var number) && double.IsFinite(number))
                {
                    readings[pair.Name] = number;
                }
                else
                {
                    return null;
                }
            }

            var missingKeys = new List<string>(missing.GetArrayLength());
            foreach (var item in missing.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: > 0 } key)
                {
                    return null;
                }

                missingKeys.Add(key);
            }

            // Reasons are optional: a cache row written before they were carried restores
            // with none, and the views fall back to their generic unavailable wording.
            var reasons = new Dictionary<string, string>(StringComparer.Ordinal);
            if (root.TryGetProperty("reasons", out var reasonValues)
                && reasonValues.ValueKind != JsonValueKind.Null)
            {
                if (reasonValues.ValueKind != JsonValueKind.Object
                    || reasonValues.GetPropertyCount() > MaximumValues)
                {
                    return null;
                }

                foreach (var pair in reasonValues.EnumerateObject())
                {
                    if (pair.Name.Length is 0 or > 256
                        || pair.Value.ValueKind != JsonValueKind.String
                        || !IsReasonToken(pair.Value.GetString()))
                    {
                        return null;
                    }

                    reasons[pair.Name] = pair.Value.GetString()!;
                }
            }

            var snapshot = new ReadingSnapshot(fetchedAt, readings, missingKeys)
            {
                Acquisition = root.TryGetProperty("acquisition", out var acquisition)
                    && acquisition.ValueKind == JsonValueKind.String
                    && Enum.TryParse<ReadingAcquisition>(acquisition.GetString(), out var parsed)
                        ? parsed : ReadingAcquisition.Normal,
                RetryAfter = root.TryGetProperty("retryAfterSeconds", out var retry)
                    && retry.ValueKind == JsonValueKind.Number
                    && retry.TryGetInt32(out var seconds) && seconds is > 0 and <= 86_400
                        ? TimeSpan.FromSeconds(seconds) : null,
                Reasons = reasons
            };
            return snapshot;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Write(TripHistoryScope scope, ReadingSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var values = new Dictionary<string, double?>(snapshot.Values.Count, StringComparer.Ordinal);
        foreach (var (key, value) in snapshot.Values)
        {
            if (key.Length is > 0 and <= 256 && (value is null || double.IsFinite(value.Value)))
            {
                values[key] = value;
            }
        }

        var reasons = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, code) in snapshot.Reasons)
        {
            if (key.Length is > 0 and <= 256 && IsReasonToken(code))
            {
                reasons[key] = code;
            }
        }

        var payload = JsonSerializer.Serialize(new
        {
            fetchedAt = snapshot.FetchedAt,
            values,
            missing = snapshot.Missing,
            acquisition = snapshot.Acquisition.ToString(),
            retryAfterSeconds = snapshot.RetryAfter is { TotalSeconds: > 0 } delay
                ? (int?)Math.Min(86_400, Math.Ceiling(delay.TotalSeconds)) : null,
            reasons = reasons.Count == 0 ? null : reasons
        });
        store.Append(scope, HistoryKind.Cache, snapshot.FetchedAt, payload);
    }

    public void Clear(TripHistoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        store.ClearCache(scope);
    }

    /// <summary>The same enum-like token class the provider decode accepts, so a stored
    /// reason is only ever restored in a form a view may safely show.</summary>
    private static bool IsReasonToken(string? code) =>
        code is { Length: > 0 and <= 64 }
        && code.All(character => character is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_');
}
