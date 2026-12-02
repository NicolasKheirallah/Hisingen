namespace Hisingen.Domain.Trips;

public sealed record TripReading(
    long Id,
    DateTimeOffset Timestamp,
    double? OdometerKm = null,
    double? TripAutomaticKm = null,
    double? TripManualKm = null,
    double? AverageConsumption = null,
    double? AmbientTemperatureCelsius = null,
    double? Latitude = null,
    double? Longitude = null);

public sealed record DetectedTrip(
    string Id,
    string Vin,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    double DistanceKm,
    double? AverageConsumption,
    double? AmbientTemperatureCelsius,
    double? StartLatitude,
    double? StartLongitude,
    double? EndLatitude,
    double? EndLongitude);

public static class TripSegmentation
{
    private const double MinimumDistanceKm = 0.05;
    private const double MaximumDistanceKm = 2_000;
    private static readonly TimeSpan MaximumGap = TimeSpan.FromMinutes(45);

    /// <summary>Detects the newest trips from readings in ascending timestamp order.</summary>
    public static IReadOnlyList<DetectedTrip> Detect(
        IReadOnlyList<TripReading> readings,
        string vin,
        int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        if (limit == 0 || readings.Count < 2)
        {
            return [];
        }

        var recent = new Queue<DetectedTrip>();
        TripReading? first = null;
        TripReading? last = null;
        var distanceKm = 0d;
        var consumption = new SampleAverage();
        var temperature = new SampleAverage();

        void FinishTrip()
        {
            if (first is not null && last is not null)
            {
                if (recent.Count == limit)
                {
                    recent.Dequeue();
                }

                recent.Enqueue(new DetectedTrip(
                    FormattableString.Invariant($"{first.Id}-{last.Id}"), vin,
                    first.Timestamp, last.Timestamp, distanceKm, consumption.Value, temperature.Value,
                    first.Latitude, first.Longitude, last.Latitude, last.Longitude));
            }

            first = last = null;
            distanceKm = 0;
            consumption = default;
            temperature = default;
        }

        for (var index = 1; index < readings.Count; index++)
        {
            var start = readings[index - 1];
            var end = readings[index];
            var gap = end.Timestamp - start.Timestamp;
            var distance = PlausibleDelta(start.OdometerKm, end.OdometerKm)
                ?? PlausibleDelta(start.TripAutomaticKm, end.TripAutomaticKm)
                ?? PlausibleDelta(start.TripManualKm, end.TripManualKm);

            if (distance is null || gap < TimeSpan.Zero || gap > MaximumGap)
            {
                FinishTrip();
                continue;
            }

            first ??= start;
            last = end;
            distanceKm += distance.Value;
            if (gap > TimeSpan.Zero)
            {
                consumption.Add(end.AverageConsumption ?? start.AverageConsumption);
                temperature.Add(end.AmbientTemperatureCelsius ?? start.AmbientTemperatureCelsius);
            }
        }

        FinishTrip();
        return recent.Reverse().ToArray();
    }

    private static double? PlausibleDelta(double? start, double? end)
    {
        var delta = end - start;
        return delta is >= MinimumDistanceKm and < MaximumDistanceKm ? delta : null;
    }

    private struct SampleAverage
    {
        private double total;
        private int count;

        public readonly double? Value => count > 0 ? total / count : null;

        public void Add(double? sample)
        {
            if (sample is { } value)
            {
                total += value;
                count++;
            }
        }
    }
}
