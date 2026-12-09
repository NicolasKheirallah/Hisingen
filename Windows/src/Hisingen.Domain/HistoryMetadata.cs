namespace Hisingen.Domain;

/// <summary>One persisted hide or restore event for a detected trip.</summary>
public readonly record struct HiddenTripUpdate(
    string TripId,
    bool Hidden,
    DateTimeOffset RecordedAt,
    long Sequence);

/// <summary>One persisted purpose choice for a detected trip. A null purpose clears it.</summary>
public readonly record struct TripPurposeUpdate(
    string TripId,
    string? Purpose,
    DateTimeOffset RecordedAt,
    long Sequence);

/// <summary>
/// The latest reader-owned facts about trips. Append-only history keeps every edit, so the
/// newest event for a trip decides its state; a restore is a newer event rather than a delete.
/// </summary>
public static class TripMetadataRules
{
    public static IReadOnlySet<string> ResolveHidden(IEnumerable<HiddenTripUpdate> updates)
    {
        ArgumentNullException.ThrowIfNull(updates);
        var latest = new Dictionary<string, HiddenTripUpdate>(StringComparer.Ordinal);
        foreach (var update in updates)
        {
            if (string.IsNullOrWhiteSpace(update.TripId))
            {
                continue;
            }

            var id = update.TripId.Trim();
            if (!latest.TryGetValue(id, out var current) || IsNewer(update, current))
            {
                latest[id] = update with { TripId = id };
            }
        }

        return latest.Values.Where(update => update.Hidden)
            .Select(update => update.TripId)
            .ToHashSet(StringComparer.Ordinal);
    }

    public static IReadOnlyDictionary<string, string> ResolvePurposes(IEnumerable<TripPurposeUpdate> updates)
    {
        ArgumentNullException.ThrowIfNull(updates);
        var latest = new Dictionary<string, TripPurposeUpdate>(StringComparer.Ordinal);
        foreach (var update in updates)
        {
            if (string.IsNullOrWhiteSpace(update.TripId))
            {
                continue;
            }

            var id = update.TripId.Trim();
            if (!latest.TryGetValue(id, out var current) || IsNewer(update, current))
            {
                latest[id] = update with { TripId = id };
            }
        }

        var purposes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var update in latest.Values)
        {
            if (!string.IsNullOrWhiteSpace(update.Purpose))
            {
                purposes[update.TripId] = update.Purpose.Trim();
            }
        }

        return purposes;
    }

    private static bool IsNewer(HiddenTripUpdate candidate, HiddenTripUpdate current) =>
        candidate.RecordedAt > current.RecordedAt
        || candidate.RecordedAt == current.RecordedAt && candidate.Sequence > current.Sequence;

    private static bool IsNewer(TripPurposeUpdate candidate, TripPurposeUpdate current) =>
        candidate.RecordedAt > current.RecordedAt
        || candidate.RecordedAt == current.RecordedAt && candidate.Sequence > current.Sequence;
}
