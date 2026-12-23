import Foundation
@testable import HisingenSupport

/// A spot the reader named. Trips and rules refer to it by identity or position, never by a copy
/// of its name, so renaming it changes what history reads without rewriting it.
struct NamedPlace: Equatable, Identifiable, Sendable {
    static let locationIDPrefix = "place-"
    static let defaultRadiusMeters = 150.0

    let id: String
    var name: String
    let latitude: Double
    let longitude: Double
    var radiusMeters: Double = defaultRadiusMeters

    /// How a location rule refers to this place.
    var locationID: String { Self.locationIDPrefix + id }

    func distanceMeters(latitude: Double, longitude: Double) -> Double {
        let radians = Double.pi / 180
        let a = pow(sin((latitude - self.latitude) * radians / 2), 2)
            + cos(self.latitude * radians) * cos(latitude * radians)
            * pow(sin((longitude - self.longitude) * radians / 2), 2)
        return 2 * 6_371_000 * asin(min(1, a.squareRoot()))
    }

    /// Where a place rule considers the car to be. A car stays in the place it was in until it is
    /// clearly outside, so a position that drifts across the edge is not a new arrival.
    static func presence(latitude: Double, longitude: Double, in places: [NamedPlace], previous: String?) -> String? {
        if let match = at(latitude: latitude, longitude: longitude, in: places) { return match.locationID }
        guard let previous, let place = places.first(where: { $0.locationID == previous }),
              place.distanceMeters(latitude: latitude, longitude: longitude)
                <= place.radiusMeters + max(50, place.radiusMeters / 2) else { return nil }
        return previous
    }

    /// A place rule that just ran does not run again for this long.
    static let ruleCooldown: TimeInterval = 15 * 60

    /// The nearest place whose circle holds the position.
    static func at(latitude: Double?, longitude: Double?, in places: [NamedPlace]) -> NamedPlace? {
        guard let latitude, let longitude else { return nil }
        return places
            .map { ($0, $0.distanceMeters(latitude: latitude, longitude: longitude)) }
            .filter { $0.1 <= $0.0.radiusMeters }
            .min { $0.1 < $1.1 }?.0
    }
}
