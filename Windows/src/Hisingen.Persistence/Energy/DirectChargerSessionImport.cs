using Hisingen.Domain;

namespace Hisingen.Persistence.Energy;

/// <summary>Where an imported charger session goes. The domain import set is the de-duplicating
/// gate; a sink decides how a genuinely new session is stored.</summary>
public interface IChargingSessionSink
{
    /// <summary>Returns true when the session was stored, false when it was already known.</summary>
    bool Commit(NormalizedChargingSession session);
}

/// <summary>What one import pass did. A failed vendor read is reported, never counted as empty.</summary>
public readonly record struct DirectChargerImportResult(
    int Added, int Offered, bool Failed, string? Failure = null)
{
    public static DirectChargerImportResult Fail(string failure) => new(0, 0, true, failure);
}

/// <summary>
/// Reads a direct charger's finished sessions and offers each genuinely new one to the sink.
/// Re-running the import for the same window is safe: an overlapping report from the same charger
/// is an alternate account of one session, not a second delivery.
/// </summary>
public static class DirectChargerSessionImport
{
    public static async Task<DirectChargerImportResult> ImportAsync(
        IDirectChargerProvider provider, string chargerId, DateTimeOffset from, DateTimeOffset to,
        IChargingSessionSink sink, Func<DateTimeOffset>? now = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(chargerId);
        ArgumentNullException.ThrowIfNull(sink);
        if (to <= from)
        {
            return new DirectChargerImportResult(0, 0, false);
        }

        var earliest = (now ?? (() => DateTimeOffset.UtcNow))() - provider.SessionLookback;
        var start = from < earliest ? earliest : from;
        if (start >= to)
        {
            return new DirectChargerImportResult(0, 0, false);
        }

        IReadOnlyList<HomeChargingSessionCandidate> candidates;
        try
        {
            candidates = await provider.SessionsAsync(chargerId, start, to, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (DirectChargerException error)
        {
            return DirectChargerImportResult.Fail(error.Message);
        }
        catch (Exception error)
        {
            return DirectChargerImportResult.Fail(error.Message);
        }

        return Accept(candidates, provider.Kind, chargerId, sink);
    }

    /// <summary>Normalizes and de-duplicates an already-read candidate list.</summary>
    public static DirectChargerImportResult Accept(
        IEnumerable<HomeChargingSessionCandidate> candidates, ChargerKind kind, string chargerId,
        IChargingSessionSink sink)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(sink);
        var offered = 0;
        var added = 0;
        foreach (var candidate in candidates)
        {
            if (!string.Equals(candidate.ChargerId, chargerId, StringComparison.Ordinal)
                || HomeSessionReconstructor.Normalize(candidate, kind) is not { } session)
            {
                continue;
            }

            offered++;
            if (sink.Commit(session))
            {
                added++;
            }
        }

        return new DirectChargerImportResult(added, offered, false);
    }
}
