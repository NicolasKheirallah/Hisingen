using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.History;

public static class SelectedHistoryErase
{
    public static bool TryErase(TripHistoryScope? selected, TripHistoryScope requested,
        VehicleHistoryStore history, TripHistoryStore trips, Action<TripHistoryScope> invalidate)
    {
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(trips);
        ArgumentNullException.ThrowIfNull(invalidate);
        if (selected != requested)
        {
            return false;
        }

        invalidate(requested);
        new HistoryEraseCoordinator(history, trips).Erase(requested);
        return true;
    }
}
