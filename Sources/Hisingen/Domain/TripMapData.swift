import Foundation

/// A trip's two endpoints and the positions actually recorded between them. There is no line:
/// nothing here says which road was taken.
struct TripMapData: Equatable {
    struct Point: Equatable {
        let latitude: Double
        let longitude: Double
    }

    let start: Point?
    let end: Point?
    let recorded: [Point]

    var isEmpty: Bool { start == nil && end == nil && recorded.isEmpty }

    init(trip: TripHistoryEntry, records: [HistoricalTelemetryRecord]) {
        func point(_ latitude: Double?, _ longitude: Double?) -> Point? {
            guard let latitude, let longitude, (-90...90).contains(latitude), (-180...180).contains(longitude),
                  latitude != 0 || longitude != 0 else { return nil }
            return Point(latitude: latitude, longitude: longitude)
        }
        let start = point(trip.startLatitude, trip.startLongitude)
        let end = point(trip.endLatitude, trip.endLongitude)
        var recorded: [Point] = []
        for record in records.sorted(by: { $0.timestamp < $1.timestamp })
        where record.vin == trip.vin && record.timestamp > trip.startedAt && record.timestamp < trip.endedAt {
            guard let sample = point(record.latitude, record.longitude),
                  sample != start, sample != end, sample != recorded.last else { continue }
            recorded.append(sample)
        }
        self.start = start
        self.end = end
        self.recorded = recorded
    }
}
