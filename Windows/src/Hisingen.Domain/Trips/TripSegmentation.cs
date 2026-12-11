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
    double? EndLongitude,
    bool IsReconciledGap = false);

/// <summary>Turns ascending telemetry into trips with the same counter rules as the macOS ledger.
/// Movement must come from a plausible distance source; a source switch can either continue the
/// trip (odometer falling back or trip meters swapping) or end it (a trip meter going back to the
/// odometer), and a long silence normally ends a trip unless the caller asks to reconcile it.</summary>
public static class TripSegmentation
{
    private const double MinimumDistanceKm = 0.05;
    private const double MaximumDistanceKm = 2_000;
    private static readonly TimeSpan MaximumGap = TimeSpan.FromMinutes(45);

    private enum DistanceSource
    {
        Odometer,
        Automatic,
        Manual
    }

    public static IReadOnlyList<DetectedTrip> Detect(
        IReadOnlyList<TripReading> readings,
        string vin,
        int limit,
        bool includeReconciledGaps = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        if (limit == 0 || readings.Count < 2)
        {
            return [];
        }

        var trips = new List<DetectedTrip>();
        TripReading? segmentStart = null;
        TripReading? segmentEnd = null;
        var segmentDistance = 0d;
        DistanceSource? distanceSource = null;
        var temperatureTotal = 0d;
        var temperatureCount = 0;
        var consumptionTotal = 0d;
        var consumptionCount = 0;
        var hasCounterTransition = false;

        void FinishSegment()
        {
            if (segmentStart is { } start && segmentEnd is { } end
                && segmentDistance >= MinimumDistanceKm)
            {
                trips.Add(new DetectedTrip(
                    FormattableString.Invariant($"{start.Id}-{end.Id}"), vin,
                    start.Timestamp, end.Timestamp, segmentDistance,
                    hasCounterTransition && consumptionCount > 0
                        ? consumptionTotal / consumptionCount : null,
                    temperatureCount > 0 ? temperatureTotal / temperatureCount : null,
                    start.Latitude, start.Longitude, end.Latitude, end.Longitude));
            }

            segmentStart = null;
            segmentEnd = null;
            segmentDistance = 0;
            temperatureTotal = 0;
            temperatureCount = 0;
            consumptionTotal = 0;
            consumptionCount = 0;
            hasCounterTransition = false;
        }

        for (var index = 1; index < readings.Count; index++)
        {
            var start = readings[index - 1];
            var end = readings[index];
            var gap = end.Timestamp - start.Timestamp;
            var odometerDelta = Delta(start.OdometerKm, end.OdometerKm);
            var automaticDelta = Delta(start.TripAutomaticKm, end.TripAutomaticKm);
            var manualDelta = Delta(start.TripManualKm, end.TripManualKm);

            if (gap < TimeSpan.Zero || gap > MaximumGap)
            {
                FinishSegment();
                distanceSource = null;
                if (includeReconciledGaps && gap > MaximumGap
                    && odometerDelta is >= 1.0 and < MaximumDistanceKm)
                {
                    var averageTemperature = Average(
                        start.AmbientTemperatureCelsius, end.AmbientTemperatureCelsius);
                    trips.Add(new DetectedTrip(
                        FormattableString.Invariant($"{start.Id}-{end.Id}-gap"), vin,
                        start.Timestamp, end.Timestamp, odometerDelta.Value, null,
                        averageTemperature, start.Latitude, start.Longitude,
                        end.Latitude, end.Longitude, IsReconciledGap: true));
                }

                continue;
            }

            // At most three candidates (odometer, automatic, manual), in that order. Keeping
            // them in scalars instead of allocating a list per reading reproduces the previous
            // list scans exactly: the continued-source pick, then the first moving candidate.
            double? odometerCandidate = odometerDelta is { } odometer && odometer < MaximumDistanceKm
                ? odometer : null;
            double? automaticCandidate = automaticDelta is { } automatic && automatic < MaximumDistanceKm
                ? automatic : null;
            double? manualCandidate = manualDelta is { } manual && manual < MaximumDistanceKm
                ? manual : null;

            (DistanceSource Source, double Distance)? continued = null;
            if (distanceSource is { } previousSource)
            {
                if (previousSource == DistanceSource.Odometer && odometerCandidate is { } continuedOdometer)
                {
                    continued = (DistanceSource.Odometer, continuedOdometer);
                }
                else if (previousSource == DistanceSource.Automatic && automaticCandidate is { } continuedAutomatic)
                {
                    continued = (DistanceSource.Automatic, continuedAutomatic);
                }
                else if (previousSource == DistanceSource.Manual && manualCandidate is { } continuedManual)
                {
                    continued = (DistanceSource.Manual, continuedManual);
                }
            }

            (DistanceSource Source, double Distance)? firstMoving = null;
            if (odometerCandidate is { } firstOdometer
                && firstOdometer >= MinimumDistanceKm && firstOdometer > 0)
            {
                firstMoving = (DistanceSource.Odometer, firstOdometer);
            }
            else if (automaticCandidate is { } firstAutomatic
                && firstAutomatic >= MinimumDistanceKm && firstAutomatic > 0)
            {
                firstMoving = (DistanceSource.Automatic, firstAutomatic);
            }
            else if (manualCandidate is { } firstManual
                && firstManual >= MinimumDistanceKm && firstManual > 0)
            {
                firstMoving = (DistanceSource.Manual, firstManual);
            }

            var movement = continued ?? firstMoving;
            var counterAdvanced = movement is { Distance: >= MinimumDistanceKm };
            if (distanceSource is { } previous && movement is { Distance: > 0 } moved && previous != moved.Source)
            {
                var fallbackMovesAwayFromOdometer = previous == DistanceSource.Odometer;
                var switchesTripMeters = previous != DistanceSource.Odometer
                    && moved.Source != DistanceSource.Odometer;
                if (fallbackMovesAwayFromOdometer || switchesTripMeters)
                {
                    hasCounterTransition = true;
                }
                else
                {
                    FinishSegment();
                    distanceSource = null;
                }
            }

            var movingBetweenOdometerTicks = movement?.Source == DistanceSource.Odometer
                && (automaticCandidate is >= MinimumDistanceKm
                    || manualCandidate is >= MinimumDistanceKm);
            if (!counterAdvanced && !movingBetweenOdometerTicks)
            {
                FinishSegment();
                continue;
            }

            if (movement is { } chosen)
            {
                distanceSource = chosen.Source;
                segmentStart ??= start;
                segmentEnd = end;
                if (counterAdvanced)
                {
                    segmentDistance += chosen.Distance;
                }
            }

            if (end.AverageConsumption is { } consumption)
            {
                consumptionTotal += consumption;
                consumptionCount++;
            }

            if (gap == TimeSpan.Zero)
            {
                continue;
            }

            var temperature = end.AmbientTemperatureCelsius ?? start.AmbientTemperatureCelsius;
            if (temperature is { } value)
            {
                temperatureTotal += value;
                temperatureCount++;
            }
        }

        FinishSegment();
        return trips.Count <= limit ? trips.AsEnumerable().Reverse().ToArray()
            : trips.Skip(trips.Count - limit).Reverse().ToArray();
    }

    private static double? Delta(double? start, double? end)
    {
        if (start is not { } current || end is not { } next)
        {
            return null;
        }

        var delta = next - current;
        return delta >= 0 ? delta : null;
    }

    private static double? Average(double? first, double? second) => (first, second) switch
    {
        ({ } a, { } b) => (a + b) / 2,
        ({ } a, null) => a,
        (null, { } b) => b,
        _ => null
    };
}
