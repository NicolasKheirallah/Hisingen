using Hisingen.Domain;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.History;

/// <summary>
/// Fetches a market series for the sessions that the current today/tomorrow cache could not
/// price, then applies the existing per-session backfill. Swedish spot, ENTSO-E and Tibber all
/// answer historical ranges through their clients; this class owns only the range selection and
/// the bounded retry, so the caller decides which provider those slots came from.
/// </summary>
public sealed class HistoricalSpotBackfill(
    VehicleHistoryStore store,
    Func<DateTimeOffset, DateTimeOffset, CancellationToken, Task<IReadOnlyList<PlannerPriceSlot>>> fetch,
    Func<DateTimeOffset>? now = null)
{
    private static readonly TimeSpan MaximumRange = TimeSpan.FromDays(31);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromHours(6);

    private readonly VehicleHistoryStore store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly Func<DateTimeOffset, DateTimeOffset, CancellationToken, Task<IReadOnlyList<PlannerPriceSlot>>> fetch =
        fetch ?? throw new ArgumentNullException(nameof(fetch));
    private readonly Func<DateTimeOffset> now = now ?? (() => DateTimeOffset.UtcNow);
    private readonly object gate = new();
    private DateTimeOffset? lastAttempt;

    /// <summary>
    /// Prices as many unpriced completed home sessions as the provider can cover. It runs at most
    /// every six hours and never asks for more than 31 days, so one old session cannot turn every
    /// refresh into a month-long download. A provider answer that covers only part of a session
    /// leaves that session pending; the store's backfill refuses to invent the missing half.
    /// </summary>
    public async Task<int> RunAsync(
        TripHistoryScope scope, TimeSpan? window = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var at = now();
        lock (gate)
        {
            if (lastAttempt is { } attempted && at - attempted < RetryInterval)
            {
                return 0;
            }

            lastAttempt = at;
        }

        var range = window ?? TimeSpan.FromDays(31);
        if (range <= TimeSpan.Zero)
        {
            return 0;
        }

        if (range > MaximumRange)
        {
            range = MaximumRange;
        }

        var from = at - range;
        var sessions = store.SessionsNeedingSpotCost(scope, from, at);
        if (sessions.Count == 0)
        {
            return 0;
        }

        // One request covers the oldest needed day through the newest session. That keeps a
        // week of history to a single provider page where the client supports it.
        var start = sessions.Min(session => session.Start).AddHours(-1);
        var end = sessions.Max(session => session.End).AddHours(1);
        if (end <= start)
        {
            return 0;
        }

        IReadOnlyList<PlannerPriceSlot> slots;
        try
        {
            slots = await fetch(start, end, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is not OperationCanceledException)
        {
            // A price provider gap or a malformed answer leaves the session pending; it must not
            // fail the refresh that already recorded the vehicle reading.
            return 0;
        }

        if (slots.Count == 0)
        {
            return 0;
        }

        return store.BackfillSpotCosts(scope, slots);
    }
}
