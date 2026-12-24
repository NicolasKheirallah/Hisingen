import Foundation

/// Business suggestions for trips between saved places the reader has already classified the same
/// way. Nothing is stored until the reader accepts, so filed totals never include a suggestion.
///
/// Trip rules run first: a trip a rule classified is neither suggested nor counted as a decision, and
/// one the reader took out of the rules is left alone here too.
struct PurposeRule: Equatable, Identifiable, Sendable {
    /// Fewer earlier decisions than this is a coincidence, not a habit.
    static let minimumDecisions = 2

    let from: NamedPlace
    let to: NamedPlace
    let decisions: Int
    /// Unclassified trips the rule would mark as business.
    let matches: [TripHistoryEntry]

    var id: String { from.id + ">" + to.id }

    static func rules(trips: [TripHistoryEntry], purposes: [String: TripPurpose], places: [NamedPlace],
                      excludedPlaceIDs: Set<String>, ruleMadeTripIDs: Set<String> = [],
                      exemptTripIDs: Set<String> = []) -> [PurposeRule] {
        struct Route: Hashable { let from: String; let to: String }
        var business: [Route: Int] = [:]
        var private_: Set<Route> = []
        var open: [Route: [TripHistoryEntry]] = [:]
        for trip in trips where !ruleMadeTripIDs.contains(trip.id) {
            guard let start = NamedPlace.at(latitude: trip.startLatitude, longitude: trip.startLongitude, in: places),
                  let end = NamedPlace.at(latitude: trip.endLatitude, longitude: trip.endLongitude, in: places),
                  !excludedPlaceIDs.contains(start.id), !excludedPlaceIDs.contains(end.id) else { continue }
            let route = Route(from: start.id, to: end.id)
            switch purposes[trip.id] {
            case .business: business[route, default: 0] += 1
            case .privateTrip: private_.insert(route)
            case nil: if !exemptTripIDs.contains(trip.id) { open[route, default: []].append(trip) }
            }
        }
        let byID = Dictionary(places.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
        return business.compactMap { route, count -> PurposeRule? in
            guard count >= minimumDecisions, !private_.contains(route), let matches = open[route],
                  let from = byID[route.from], let to = byID[route.to] else { return nil }
            return PurposeRule(from: from, to: to, decisions: count, matches: matches)
        }
        .sorted { ($1.matches.count, $0.id) < ($0.matches.count, $1.id) }
    }
}
