using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.History;

/// <summary>The reader-owned trip facts resolved from the append-only history ledger.</summary>
public sealed record HistoryTripMetadata(
    IReadOnlySet<string> HiddenTripIds,
    IReadOnlyDictionary<string, string> Purposes)
{
    public static HistoryTripMetadata Empty { get; } = new(
        new HashSet<string>(StringComparer.Ordinal),
        new Dictionary<string, string>(StringComparer.Ordinal));

    public bool Matches(HistoryTripMetadata other) =>
        HiddenTripIds.SetEquals(other.HiddenTripIds)
        && Purposes.Count == other.Purposes.Count
        && Purposes.All(pair => other.Purposes.TryGetValue(pair.Key, out var value)
            && string.Equals(pair.Value, value, StringComparison.Ordinal));
}

/// <summary>
/// Reads and appends the two durable trip facts. A hide, a restore and a purpose change are all
/// new rows; the newest row per trip wins, so a reload reproduces exactly what the reader chose.
/// </summary>
public static class HistoryTripMetadataStore
{
    public static HistoryTripMetadata Read(
        VehicleHistoryStore store, TripHistoryScope scope, int limit = 10_000)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(scope);
        var hidden = new List<HiddenTripUpdate>();
        foreach (var record in store.Read(scope, HistoryKind.HiddenTrip, limit: limit))
        {
            if (Parse(record) is { } entry && entry.Id is { } id)
            {
                hidden.Add(new HiddenTripUpdate(id, entry.Hidden, record.RecordedAt, record.Id));
            }
        }

        var purposes = new List<TripPurposeUpdate>();
        foreach (var record in store.Read(scope, HistoryKind.TripPurpose, limit: limit))
        {
            if (Parse(record) is not { } entry || entry.Id is not { } id)
            {
                continue;
            }

            // An older restore was written under the purpose kind. Its explicit hidden flag is
            // still a hide event, so honouring it repairs the old row instead of leaving the trip
            // hidden forever.
            if (entry.HasHidden)
            {
                hidden.Add(new HiddenTripUpdate(id, entry.Hidden, record.RecordedAt, record.Id));
            }

            if (entry.HasPurpose)
            {
                purposes.Add(new TripPurposeUpdate(id, entry.Purpose, record.RecordedAt, record.Id));
            }
        }

        return new HistoryTripMetadata(
            TripMetadataRules.ResolveHidden(hidden),
            TripMetadataRules.ResolvePurposes(purposes));
    }

    /// <summary>Appends a hide or restore. Returns the new row id, or 0 when admission is closed.</summary>
    public static long SetHidden(
        VehicleHistoryStore store,
        TripHistoryScope scope,
        string tripId,
        bool hidden,
        DateTimeOffset recordedAt)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(tripId);
        return store.Append(scope, HistoryKind.HiddenTrip, recordedAt,
            JsonSerializer.Serialize(new { id = tripId.Trim(), hidden }));
    }

    /// <summary>Appends a purpose. An empty purpose clears the trip's purpose.</summary>
    public static long SetPurpose(
        VehicleHistoryStore store,
        TripHistoryScope scope,
        string tripId,
        string? purpose,
        DateTimeOffset recordedAt)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(tripId);
        return store.Append(scope, HistoryKind.TripPurpose, recordedAt,
            JsonSerializer.Serialize(new
            {
                id = tripId.Trim(),
                purpose = string.IsNullOrWhiteSpace(purpose) ? null : purpose.Trim()
            }));
    }

    private static ParsedEntry? Parse(HistoryRecord record)
    {
        try
        {
            using var document = JsonDocument.Parse(record.Payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var id = String(root, "id") ?? String(root, "tripId");
            var hasPurpose = root.TryGetProperty("purpose", out var purposeElement);
            var purpose = hasPurpose && purposeElement.ValueKind == JsonValueKind.String
                ? purposeElement.GetString()
                : null;
            var hasHidden = root.TryGetProperty("hidden", out var hiddenElement);
            var hidden = !hasHidden || hiddenElement.ValueKind != JsonValueKind.False;
            return new ParsedEntry(id, hidden, hasHidden, hasPurpose, purpose);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? String(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text
                ? text.Trim()
                : null;

    private readonly record struct ParsedEntry(
        string? Id, bool Hidden, bool HasHidden, bool HasPurpose, string? Purpose);
}
