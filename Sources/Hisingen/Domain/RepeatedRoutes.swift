import Foundation
@testable import HisingenSupport

/// Journeys driven again and again, compared only with each other: the same direction, both ends
/// close together or under the same name, and about the same length.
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
    static func routes(from trips: [TripHistoryEntry], details: [String: TripDetails] = [:],
                       places: [NamedPlace] = []) -> [Route] {
        var groups: [(first: Journey, trips: [TripHistoryEntry])] = []
        for trip in trips.sorted(by: { $0.startedAt < $1.startedAt }) where !trip.isReconciledGap {
            let ends = TripEnds(trip, details: details[trip.id], places: places)
            let journey = Journey(
                start: End(name: ends.start, latitude: trip.startLatitude, longitude: trip.startLongitude),
                end: End(name: ends.end, latitude: trip.endLatitude, longitude: trip.endLongitude), distanceKm: trip.distanceKm)
            guard journey.start.isKnown, journey.end.isKnown else { continue }
            // Compared with the first of each group, so a group cannot drift down the road.
            if let index = groups.firstIndex(where: { $0.first.isSimilar(to: journey) }) {
                groups[index].trips.append(trip)
            } else {
                groups.append((journey, [trip]))
            }
        }
        return groups.filter { $0.trips.count >= minimumTrips }
            .map { Route(trips: $0.trips.reversed()) }
            .sorted { ($0.trips.count, $0.latest.startedAt) > ($1.trips.count, $1.latest.startedAt) }
    }

    private struct End {
        let name: String?
        let latitude: Double?
        let longitude: Double?

        var isKnown: Bool { name != nil || latitude != nil && longitude != nil }

        /// By name when both ends have one, otherwise by position.
        func isSame(as other: End) -> Bool {
            if let name, let otherName = other.name { return name.caseInsensitiveCompare(otherName) == .orderedSame }
            guard let latitude, let longitude, let otherLatitude = other.latitude, let otherLongitude = other.longitude else { return false }
            return NamedPlace(id: "", name: "", latitude: latitude, longitude: longitude)
                .distanceMeters(latitude: otherLatitude, longitude: otherLongitude) <= endToleranceMeters
        }
    }

    private struct Journey {
        let start: End
        let end: End
        let distanceKm: Double

        func isSimilar(to other: Journey) -> Bool {
            start.isSame(as: other.start) && end.isSame(as: other.end)
                && abs(distanceKm - other.distanceKm) <= max(0.5, distanceKm * distanceTolerance)
        }
    }

    private static func median(_ values: [Double]) -> Double? {
        guard !values.isEmpty else { return nil }
        let sorted = values.sorted()
        let middle = sorted.count / 2
        return sorted.count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2
    }
}
