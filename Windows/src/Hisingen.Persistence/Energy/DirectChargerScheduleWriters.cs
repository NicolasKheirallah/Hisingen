using Hisingen.Domain;

namespace Hisingen.Persistence.Energy;

/// <summary>
/// A direct charger that accepts a one-time timer write. A provider that only reads its schedule
/// does not implement this, so Plan never offers a save the backend cannot take.
/// </summary>
public interface IDirectChargerScheduleWriter
{
    Task WriteTimerAsync(
        string chargerId,
        PlanChargerScheduleItem item,
        int scheduleIndex,
        CancellationToken cancellationToken = default);
}
