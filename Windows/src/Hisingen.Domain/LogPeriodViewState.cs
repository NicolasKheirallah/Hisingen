using Hisingen.Domain.Trips;

namespace Hisingen.Domain;

public enum LogPeriodStatus
{
    NeverRecorded,
    Unreadable,
    NothingInRange,
    HasData
}

public sealed record LogPeriodViewState(
    HistoryRange Range,
    IReadOnlyList<TelemetrySample> Samples,
    IReadOnlyList<DetectedTrip> Trips,
    IReadOnlyList<HistoryChargingSession> Sessions,
    IReadOnlyList<EfficiencyPoint> Trend,
    LogPeriodStatus Status)
{
    public const int MaxRows = 3_000;

    public static LogPeriodViewState Create(
        HistoryRange range,
        IReadOnlyList<TelemetrySample> samples,
        IReadOnlyList<DetectedTrip> trips,
        IReadOnlyList<HistoryChargingSession> sessions,
        IReadOnlySet<string> hiddenTripIds,
        bool storeUnreadable)
    {
        var periodSamples = samples.Where(sample => range.Contains(sample.Timestamp))
            .OrderByDescending(sample => sample.Timestamp).Take(MaxRows).ToArray();
        var periodTrips = trips.Where(trip => !hiddenTripIds.Contains(trip.Id) && range.Contains(trip.EndedAt))
            .OrderByDescending(trip => trip.EndedAt).Take(MaxRows).ToArray();
        var periodSessions = sessions.Where(session => range.Contains(session.StartedAt))
            .OrderByDescending(session => session.StartedAt).Take(MaxRows).ToArray();

        var status = LogPeriodStatus.HasData;
        if (storeUnreadable)
        {
            status = LogPeriodStatus.Unreadable;
        }
        else if (samples.Count == 0 && trips.Count == 0 && sessions.Count == 0)
        {
            status = LogPeriodStatus.NeverRecorded;
        }
        else if (periodSamples.Length == 0 && periodTrips.Length == 0 && periodSessions.Length == 0)
        {
            status = LogPeriodStatus.NothingInRange;
        }

        return new LogPeriodViewState(range, Array.AsReadOnly(periodSamples), Array.AsReadOnly(periodTrips),
            Array.AsReadOnly(periodSessions), HistoryInsights.EfficiencyTrend(periodSamples), status);
    }
}
