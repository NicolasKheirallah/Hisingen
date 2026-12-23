import Foundation
@testable import HisingenSupport

/// Journeys driven again and again, compared only with each other: the same direction, both ends
/// close together and about the same length.
enum RepeatedRoutes {
    static let minimumTrips = 3
    static let endToleranceMeters = 300.0
    static let distanceTolerance = 0.15

    struct Route: Equatable, Identifiable, Sendable {
        /// Newest first.
        let trips: [TripHistoryEntry]

        var id: String { trips.last?.id ?? "" }
        var latest: TripHistoryEntry { trips[0] }
        var medianDistanceKm: Double { RepeatedRoutes.median(trips.map(\.distanceKm)) ?? 0 }
        var medianDuration: TimeInterval { RepeatedRoutes.median(trips.map(\.duration)) ?? 0 }
        var durations: ClosedRange<TimeInterval> {
            let all = trips.map(\.duration)
            return (all.min() ?? 0)...(all.max() ?? 0)
        }
        /// How many of the trips had a temperature, and the range those span.
        var temperatures: (count: Int, range: ClosedRange<Double>?) {
            let all = trips.compactMap(\.ambientTemperatureCelsius)
            return (all.count, all.min().flatMap { low in all.max().map { low...$0 } })
        }
        /// How many of the trips had a consumption figure of their own, and their median.
        var consumption: (count: Int, median: Double?) {
            let all = trips.compactMap(\.averageConsumption).filter(HistoryInsights.efficiencyBounds.contains)
            return (all.count, RepeatedRoutes.median(all))
        }
    }

    /// Most driven first. A stretch without readings has no journey time, so it is left out.
    static func routes(from trips: [TripHistoryEntry]) -> [Route] {
        var groups: [[TripHistoryEntry]] = []
        for trip in trips.sorted(by: { $0.startedAt < $1.startedAt })
        where !trip.isReconciledGap && trip.startLatitude != nil && trip.endLatitude != nil
            && trip.startLongitude != nil && trip.endLongitude != nil {
            // Compared with the first of each group, so a group cannot drift down the road.
            if let index = groups.firstIndex(where: { similar($0[0], trip) }) {
                groups[index].append(trip)
            } else {
                groups.append([trip])
            }
        }
        return groups.filter { $0.count >= minimumTrips }
            .map { Route(trips: $0.reversed()) }
            .sorted { ($0.trips.count, $0.latest.startedAt) > ($1.trips.count, $1.latest.startedAt) }
    }

    private static func similar(_ a: TripHistoryEntry, _ b: TripHistoryEntry) -> Bool {
        func near(_ latitude: Double?, _ longitude: Double?, _ otherLatitude: Double?, _ otherLongitude: Double?) -> Bool {
            guard let latitude, let longitude, let otherLatitude, let otherLongitude else { return false }
            return NamedPlace(id: "", name: "", latitude: latitude, longitude: longitude)
                .distanceMeters(latitude: otherLatitude, longitude: otherLongitude) <= endToleranceMeters
        }
        return near(a.startLatitude, a.startLongitude, b.startLatitude, b.startLongitude)
            && near(a.endLatitude, a.endLongitude, b.endLatitude, b.endLongitude)
            && abs(a.distanceKm - b.distanceKm) <= max(0.5, a.distanceKm * distanceTolerance)
    }

    private static func median(_ values: [Double]) -> Double? {
        guard !values.isEmpty else { return nil }
        let sorted = values.sorted()
        let middle = sorted.count / 2
        return sorted.count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2
    }
}
