using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Export;

public static class RecentTripExport
{
    public static string? Create(TripHistoryStore store, TripHistoryScope scope, HistoryExportFormat format)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(scope);
        if (format is not (HistoryExportFormat.Csv or HistoryExportFormat.Json))
        {
            throw new ArgumentOutOfRangeException(nameof(format));
        }

        var trips = store.ReadTrips(scope, limit: 3_000);
        if (trips.Count == 0)
        {
            return null;
        }

        var range = new HistoryExportPeriod(trips.Min(trip => trip.StartedAt), trips.Max(trip => trip.EndedAt));
        var request = new HistoryExportRequest(HistoryExportScope.SelectedPeriod, range,
            includePreciseLocation: false, format, redactVin: true);
        var rows = trips.Select(trip => new HistoryExportRow(trip.Id, scope.Vin, trip.StartedAt, trip.EndedAt,
            trip.DistanceKm, trip.AverageConsumption, trip.AmbientTemperatureCelsius, provenance: "vehicle",
            isEstimate: true));
        return new HistoryExporter(request).Export(rows);
    }
}
