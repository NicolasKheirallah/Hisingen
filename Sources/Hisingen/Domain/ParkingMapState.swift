import Foundation

/// What the parking card may draw for the last position the car was allowed to report.
/// The age survives privacy mode; the coordinates do not.
enum ParkingMapState: Equatable, Sendable {
    case map(latitude: Double, longitude: Double, observedAt: Date?)
    case hidden(observedAt: Date?)
    case unavailable

    init(location: VehicleLocation?, privacyMode: Bool) {
        guard let location, let latitude = location.latitude, let longitude = location.longitude,
              (-90...90).contains(latitude), (-180...180).contains(longitude),
              latitude != 0 || longitude != 0 else {
            self = .unavailable
            return
        }
        self = privacyMode ? .hidden(observedAt: location.timestamp)
            : .map(latitude: latitude, longitude: longitude, observedAt: location.timestamp)
    }
}
