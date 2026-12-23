import Foundation
@testable import HisingenSupport

/// Sets each imported journey against what Hisingen already has, before anything is written.
enum JourneyReconciliation {
    enum Status: Equatable, Sendable {
        /// The same journey was imported before; importing adds nothing.
        case alreadyImported
        /// A trip typed in or imported earlier covers the same time.
        case overlapsEntry
        /// Inferred trips cover the same time; `inferredKm` is what they add up to.
        case matches(inferredKm: Double, differs: Bool)
        /// Only a stretch without readings covers it, so there is no distance to compare.
        case withoutReadings
        /// Nothing was recorded at that time.
        case new
    }

    struct Row: Equatable, Identifiable, Sendable {
        let journey: JourneyLogImport.Journey
        let status: Status

        var id: String { journey.trip.id }
        var includedByDefault: Bool { status != .alreadyImported && status != .overlapsEntry }
    }

    static let slack: TimeInterval = 15 * 60

    static func rows(_ journeys: [JourneyLogImport.Journey], inferred: [TripHistoryEntry],
                     logged: [LoggedTrip]) -> [Row] {
        let known = Set(logged.map(\.id))
        var seen: Set<String> = []
        return journeys.sorted { $0.trip.startedAt < $1.trip.startedAt }.compactMap { journey in
            let trip = journey.trip
            guard seen.insert(trip.id).inserted else { return nil }
            let status: Status
            if known.contains(trip.id) {
                status = .alreadyImported
            } else if logged.contains(where: { $0.startedAt < trip.endedAt && trip.startedAt < $0.endedAt }) {
                status = .overlapsEntry
            } else {
                let near = inferred.filter {
                    $0.startedAt < trip.endedAt.addingTimeInterval(slack)
                        && trip.startedAt.addingTimeInterval(-slack) < $0.endedAt
                }
                // A neighbouring drive inside the slack is not this journey.
                let shared = near.filter { $0.startedAt < trip.endedAt && trip.startedAt < $0.endedAt }
                let candidates = shared.isEmpty ? near : shared
                let driven = candidates.filter { !$0.isReconciledGap }
                if !driven.isEmpty {
                    let km = driven.reduce(0) { $0 + $1.distanceKm }
                    status = .matches(inferredKm: km,
                                      differs: abs(km - trip.distanceKm) > max(1, trip.distanceKm * 0.1))
                } else {
                    status = candidates.isEmpty ? .new : .withoutReadings
                }
            }
            return Row(journey: journey, status: status)
        }
    }

    /// When every date in a file could be read either way, the order whose journeys line up with
    /// more inferred trips is the likelier one.
    static func prefersMonthFirst(dayFirst: [JourneyLogImport.Journey], monthFirst: [JourneyLogImport.Journey],
                                  inferred: [TripHistoryEntry]) -> Bool {
        func matched(_ journeys: [JourneyLogImport.Journey]) -> Int {
            rows(journeys, inferred: inferred, logged: []).count {
                if case .matches(_, false) = $0.status { true } else { false }
            }
        }
        return matched(monthFirst) > matched(dayFirst)
    }
}
