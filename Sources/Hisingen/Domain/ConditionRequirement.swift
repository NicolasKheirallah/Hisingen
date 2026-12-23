import Foundation
@testable import HisingenSupport

/// Something that must also be true when a condition trigger fires. Each one reads its own value and
/// judges its own age, and a value that is missing or old blocks the rule.
struct ConditionRequirement: Codable, Equatable, Identifiable, Sendable {
    enum Kind: String, Codable, CaseIterable, Sendable {
        case atPlace, pluggedIn, batteryBelow, colderThan

        var title: String {
            switch self {
            case .atPlace: return L10n.text("Car is at a place")
            case .pluggedIn: return L10n.text("Cable is plugged in")
            case .batteryBelow: return L10n.text("Battery is below")
            case .colderThan: return L10n.text("Outside is colder than")
            }
        }

        /// How old a reading may be before it no longer answers the question.
        var maximumAge: TimeInterval {
            switch self {
            case .pluggedIn, .batteryBelow: return 6 * 3_600
            case .atPlace: return 12 * 3_600
            case .colderThan: return 3 * 3_600
            }
        }
    }

    var id = UUID()
    var kind: Kind
    /// Percent for the battery, degrees Celsius for the weather.
    var value = 0
    /// A saved charge location or a named place. `nil` means any saved charge location.
    var placeID: String?

    enum Verdict: Equatable, Sendable {
        case met
        case notMet
        /// The question cannot be answered, with the reason in the reader's words.
        case blocked(String)

        var reason: String? {
            if case .blocked(let reason) = self { return reason }
            return nil
        }
    }

    func check(_ state: VehicleState?, places: [NamedPlace], locationAllowed: Bool, now: Date) -> Verdict {
        if kind == .atPlace, !locationAllowed {
            return .blocked(L10n.text("Vehicle location is switched off."))
        }
        guard let state else { return .blocked(L10n.text("No reading from the car yet.")) }
        let answer: Bool?
        let readAt: Date?
        switch kind {
        case .pluggedIn:
            answer = state.isPluggedIn
            readAt = state.reportedDate(for: .charging) ?? state.vehicleReportedAt ?? state.freshness.fetchedAt
        case .batteryBelow:
            answer = state.energy.batteryPercentage.map { $0 < Double(value) }
            readAt = state.reportedDate(for: .battery) ?? state.vehicleReportedAt ?? state.freshness.fetchedAt
        case .colderThan:
            answer = state.weather?.temperatureCelsius.map { $0 < Double(value) }
            readAt = state.weather?.timestamp
        case .atPlace:
            let location = state.location
            readAt = location?.timestamp ?? state.reportedDate(for: .location)
            if location?.latitude == nil || location?.longitude == nil {
                answer = nil
            } else if let placeID, placeID.hasPrefix(NamedPlace.locationIDPrefix) {
                guard places.contains(where: { $0.locationID == placeID }) else {
                    return .blocked(L10n.text("The place no longer exists."))
                }
                answer = NamedPlace.presence(latitude: location?.latitude ?? 0, longitude: location?.longitude ?? 0,
                                             in: places.filter { $0.locationID == placeID }, previous: nil) != nil
            } else {
                let presence = state.chargeLocationPresence
                answer = placeID.map { presence?.locationID == $0 } ?? (presence != nil)
            }
        }
        guard let answer, let readAt else {
            return .blocked(L10n.format("No reading for: %@", kind.title))
        }
        guard now.timeIntervalSince(readAt) <= kind.maximumAge else {
            return .blocked(L10n.format("The reading is too old for: %@", kind.title))
        }
        return answer ? .met : .notMet
    }

    /// The first thing that stops the rule, or `nil` when every requirement is met.
    static func obstacle(_ requirements: [ConditionRequirement], state: VehicleState?, places: [NamedPlace],
                         locationAllowed: Bool, now: Date) -> Verdict? {
        let verdicts = requirements.map { $0.check(state, places: places, locationAllowed: locationAllowed, now: now) }
        return verdicts.first { $0.reason != nil } ?? verdicts.first { $0 != .met }
    }
}
