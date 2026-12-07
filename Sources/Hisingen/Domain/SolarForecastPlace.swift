import Foundation

/// Where the radiation is forecast: the car's reported position, or one of the saved charge
/// locations the reader picked, so a car parked away from home still gets the sun over the place
/// it will charge.
enum SolarForecastPlace: Equatable, Sendable {
    case vehicle(latitude: Double, longitude: Double)
    case saved(id: String, alias: String, latitude: Double, longitude: Double)

    var latitude: Double {
        switch self {
        case .vehicle(let latitude, _), .saved(_, _, let latitude, _): return latitude
        }
    }

    var longitude: Double {
        switch self {
        case .vehicle(_, let longitude), .saved(_, _, _, let longitude): return longitude
        }
    }
}
