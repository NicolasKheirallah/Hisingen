import Foundation
@testable import HisingenSupport

/// Classifies trips on its own: every condition that is set has to hold.
struct TripRule: Codable, Equatable, Hashable, Identifiable, Sendable {
    var id = UUID().uuidString
    var purpose: TripPurpose
    /// Calendar weekdays, 1 for Sunday. Empty means any day.
    var weekdays: Set<Int> = []
    /// The hours a trip may start in, from `fromHour` up to `toHour`. Equal hours mean any time.
    var fromHour = 0
    var toHour = 0
    /// The id of a place the trip has to start or end at. Empty means anywhere.
    var place = ""

    var hasCondition: Bool { !weekdays.isEmpty || fromHour != toHour || !place.isEmpty }

    func matches(_ trip: TripHistoryEntry, ends: TripEnds, calendar: Calendar = .current) -> Bool {
        guard hasCondition, !trip.isReconciledGap else { return false }
        if !weekdays.isEmpty, !weekdays.contains(calendar.component(.weekday, from: trip.startedAt)) { return false }
        if fromHour != toHour {
            let hour = calendar.component(.hour, from: trip.startedAt)
            // A range that ends before it starts runs over midnight.
            let inside = fromHour < toHour ? (fromHour..<toHour).contains(hour) : hour >= fromHour || hour < toHour
            if !inside { return false }
        }
        return place.isEmpty || ends.placeIDs.contains(place)
    }
}

/// What the reader set up for one car's Log. Places, the budget, the lease and charging plans are kept
/// with the features they belong to.
struct LogSettings: Codable, Equatable, Sendable {
    var rules: [TripRule] = []
    /// Trips whose classification the reader cleared, so a rule leaves them alone.
    var ruleExemptTripIDs: Set<String> = []
    /// What a rule filled in, by trip id. The trip itself is stored like one classified by hand.
    var ruleMadePurposes: [String: TripPurpose] = [:]
    /// Section ids the reader keeps on top of Trends.
    var pinnedSections: [String] = []

    init() {}

    /// Every field is optional in storage, so a file written before a field existed still loads.
    init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        rules = try c.decodeIfPresent([TripRule].self, forKey: .rules) ?? []
        ruleExemptTripIDs = try c.decodeIfPresent(Set<String>.self, forKey: .ruleExemptTripIDs) ?? []
        ruleMadePurposes = try c.decodeIfPresent([String: TripPurpose].self, forKey: .ruleMadePurposes) ?? [:]
        pinnedSections = try c.decodeIfPresent([String].self, forKey: .pinnedSections) ?? []
    }

    /// Trips whose purpose is still the one a rule gave them, so it says nothing about the reader's own
    /// habits. One the reader changed since counts as theirs.
    func ruleMadeTripIDs(among purposes: [String: TripPurpose]) -> Set<String> {
        Set(ruleMadePurposes.filter { purposes[$0.key] == $0.value }.keys)
    }

    /// The purposes the rules give to trips nobody classified. The first matching rule decides.
    func rulePurposes(for trips: [TripHistoryEntry], classified: [String: TripPurpose], details: [String: TripDetails],
                      places known: [NamedPlace], calendar: Calendar = .current) -> [String: TripPurpose] {
        guard !rules.isEmpty else { return [:] }
        var result: [String: TripPurpose] = [:]
        for trip in trips where classified[trip.id] == nil && !ruleExemptTripIDs.contains(trip.id) {
            let ends = TripEnds(trip, details: details[trip.id], places: known)
            if let rule = rules.first(where: { $0.matches(trip, ends: ends, calendar: calendar) }) {
                result[trip.id] = rule.purpose
            }
        }
        return result
    }
}

/// Where a trip began and ended, by name: what the reader typed on it, else the known place it was at.
struct TripEnds: Equatable, Sendable {
    let start: String?
    let end: String?
    /// The known places at either end, by position or by the name typed for it.
    let placeIDs: Set<String>

    init(_ trip: TripHistoryEntry, details: TripDetails?, places: [NamedPlace]) {
        var ids: Set<String> = []
        func name(_ typed: String?, _ latitude: Double?, _ longitude: Double?) -> String? {
            let known = NamedPlace.at(latitude: latitude, longitude: longitude, in: places)
            if let known { ids.insert(known.id) }
            guard let typed, !typed.isEmpty else { return known?.name }
            if let named = places.first(where: { $0.name.caseInsensitiveCompare(typed) == .orderedSame }) { ids.insert(named.id) }
            return typed
        }
        start = name(details?.startPlace, trip.startLatitude, trip.startLongitude)
        end = name(details?.endPlace, trip.endLatitude, trip.endLongitude)
        placeIDs = ids
    }

    /// "Home → Office", or the one end that has a name.
    var route: String? {
        switch (start, end) {
        case (let start?, let end?): return "\(start) → \(end)"
        case (let start?, nil): return L10n.format("From %@", start)
        case (nil, let end?): return L10n.format("To %@", end)
        case (nil, nil): return nil
        }
    }
}
