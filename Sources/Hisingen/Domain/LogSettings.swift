import Foundation
@testable import HisingenSupport

/// A place the reader named, matched to trip ends by distance.
struct NamedPlace: Codable, Equatable, Hashable, Identifiable, Sendable {
    var name: String
    var latitude: Double
    var longitude: Double

    var id: String { "\(latitude),\(longitude)" }

    /// The nearest place within reach of a position, or nil when none is close enough.
    static func nearest(latitude: Double?, longitude: Double?, in places: [NamedPlace]) -> NamedPlace? {
        guard let latitude, let longitude else { return nil }
        return places
            .map { ($0, ChargeLocationPresence.distanceMeters(latitude, longitude, $0.latitude, $0.longitude)) }
            .filter { $0.1 <= ChargeLocationPresence.matchRadiusMeters }
            .min { $0.1 < $1.1 }?.0
    }
}

/// Classifies trips on its own: every condition that is set has to hold.
struct TripRule: Codable, Equatable, Hashable, Identifiable, Sendable {
    var id = UUID().uuidString
    var purpose: TripPurpose
    /// Calendar weekdays, 1 for Sunday. Empty means any day.
    var weekdays: Set<Int> = []
    /// The hours a trip may start in, from `fromHour` up to `toHour`. Equal hours mean any time.
    var fromHour = 0
    var toHour = 0
    /// A place the trip has to start or end at. Empty means anywhere.
    var place = ""

    var hasCondition: Bool { !weekdays.isEmpty || fromHour != toHour || !place.isEmpty }

    func matches(_ trip: TripHistoryEntry, startPlace: String?, endPlace: String?, calendar: Calendar = .current) -> Bool {
        guard hasCondition, !trip.isReconciledGap else { return false }
        if !weekdays.isEmpty, !weekdays.contains(calendar.component(.weekday, from: trip.startedAt)) { return false }
        if fromHour != toHour {
            let hour = calendar.component(.hour, from: trip.startedAt)
            // A range that ends before it starts runs over midnight.
            let inside = fromHour < toHour ? (fromHour..<toHour).contains(hour) : hour >= fromHour || hour < toHour
            if !inside { return false }
        }
        if !place.isEmpty {
            let wanted = place.lowercased()
            guard startPlace?.lowercased() == wanted || endPlace?.lowercased() == wanted else { return false }
        }
        return true
    }
}

/// What a lease allows, in kilometres.
struct LeaseTerms: Codable, Equatable, Sendable {
    var startDate: Date
    var endDate: Date
    var allowedKm: Double
    var startOdometerKm: Double
    /// Charged for each kilometre over. Nil when the reader left it out.
    var excessPricePerKm: Double?

    var isValid: Bool { endDate > startDate && allowedKm > 0 && startOdometerKm >= 0 }
}

/// A public charging subscription: what it costs a month and what it makes a kWh cost.
struct PublicChargingPlan: Codable, Equatable, Hashable, Identifiable, Sendable {
    var id = UUID().uuidString
    /// Matched against the session's place name.
    var network: String
    var pricePerKwh: Double
    /// The network's price without the subscription, for what the plan saved.
    var regularPricePerKwh: Double?
    var monthlyFee: Double
}

/// What the reader set up for one car's Log.
struct LogSettings: Codable, Equatable, Sendable {
    var places: [NamedPlace] = []
    var rules: [TripRule] = []
    /// Trips whose classification the reader cleared, so a rule leaves them alone.
    var ruleExemptTripIDs: Set<String> = []
    var monthlyBudget: Double?
    var lease: LeaseTerms?
    var chargingPlans: [PublicChargingPlan] = []
    /// The petrol car the reader compares with: its price per litre and its litres per 100 km.
    var petrolPricePerLitre: Double?
    var petrolLitresPer100Km: Double?
    /// Tolls, parking and other money spent on a trip, by trip id.
    var tripExpenses: [String: Double] = [:]
    /// Section ids the reader keeps on top of Trends.
    var pinnedSections: [String] = []
    /// Off until asked for: Spotlight is read outside this app.
    var tripsInSpotlight = false

    init() {}

    /// Every field is optional in storage, so a file written before a field existed still loads.
    init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        places = try c.decodeIfPresent([NamedPlace].self, forKey: .places) ?? []
        rules = try c.decodeIfPresent([TripRule].self, forKey: .rules) ?? []
        ruleExemptTripIDs = try c.decodeIfPresent(Set<String>.self, forKey: .ruleExemptTripIDs) ?? []
        monthlyBudget = try c.decodeIfPresent(Double.self, forKey: .monthlyBudget)
        lease = try c.decodeIfPresent(LeaseTerms.self, forKey: .lease)
        chargingPlans = try c.decodeIfPresent([PublicChargingPlan].self, forKey: .chargingPlans) ?? []
        petrolPricePerLitre = try c.decodeIfPresent(Double.self, forKey: .petrolPricePerLitre)
        petrolLitresPer100Km = try c.decodeIfPresent(Double.self, forKey: .petrolLitresPer100Km)
        tripExpenses = try c.decodeIfPresent([String: Double].self, forKey: .tripExpenses) ?? [:]
        pinnedSections = try c.decodeIfPresent([String].self, forKey: .pinnedSections) ?? []
        tripsInSpotlight = try c.decodeIfPresent(Bool.self, forKey: .tripsInSpotlight) ?? false
    }

    /// The purposes the rules give to trips nobody classified. The first matching rule decides.
    func rulePurposes(for trips: [TripHistoryEntry], classified: [String: TripPurpose], details: [String: TripDetails],
                      places known: [NamedPlace], calendar: Calendar = .current) -> [String: TripPurpose] {
        guard !rules.isEmpty else { return [:] }
        var result: [String: TripPurpose] = [:]
        for trip in trips where classified[trip.id] == nil && !ruleExemptTripIDs.contains(trip.id) {
            let ends = TripEnds(trip, details: details[trip.id], places: known)
            if let rule = rules.first(where: { $0.matches(trip, startPlace: ends.start, endPlace: ends.end, calendar: calendar) }) {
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

    init(_ trip: TripHistoryEntry, details: TripDetails?, places: [NamedPlace]) {
        func name(_ typed: String?, _ latitude: Double?, _ longitude: Double?) -> String? {
            if let typed, !typed.isEmpty { return typed }
            return NamedPlace.nearest(latitude: latitude, longitude: longitude, in: places)?.name
        }
        start = name(details?.startPlace, trip.startLatitude, trip.startLongitude)
        end = name(details?.endPlace, trip.endLatitude, trip.endLongitude)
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
