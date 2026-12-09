using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Refresh;

/// <summary>
/// Keeps the last answered reading across a restart. The cache is a fallback only: a restored
/// reading is always stale and is replaced by the next provider answer.
/// </summary>
public interface ISnapshotCache
{
    ReadingSnapshot? Read(TripHistoryScope scope);

    void Write(TripHistoryScope scope, ReadingSnapshot snapshot);

    void Clear(TripHistoryScope scope);
}
