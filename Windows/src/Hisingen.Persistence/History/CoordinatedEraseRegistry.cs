using System.Runtime.CompilerServices;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.History;

/// <summary>Associates the two live store instances that production composes as one recorder.</summary>
internal static class CoordinatedEraseRegistry
{
    private static readonly ConditionalWeakTable<VehicleHistoryStore, HistoryLink> Histories = new();
    private static readonly ConditionalWeakTable<TripHistoryStore, TripLink> Trips = new();

    public static void Register(VehicleHistoryStore history, TripHistoryStore trips)
    {
        Histories.AddOrUpdate(history, new HistoryLink(trips));
        Trips.AddOrUpdate(trips, new TripLink(history));
    }

    public static TripHistoryStore? TripsFor(VehicleHistoryStore history) =>
        Histories.TryGetValue(history, out var link) && link.Trips.TryGetTarget(out var trips)
            ? trips
            : null;

    public static VehicleHistoryStore? HistoryFor(TripHistoryStore trips) =>
        Trips.TryGetValue(trips, out var link) && link.History.TryGetTarget(out var history)
            ? history
            : null;

    private sealed class HistoryLink(TripHistoryStore trips)
    {
        public WeakReference<TripHistoryStore> Trips { get; } = new(trips);
    }

    private sealed class TripLink(VehicleHistoryStore history)
    {
        public WeakReference<VehicleHistoryStore> History { get; } = new(history);
    }
}
