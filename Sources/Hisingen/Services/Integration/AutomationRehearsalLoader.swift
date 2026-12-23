import Foundation
@testable import HisingenDomain

/// Collects what is stored on this Mac for a rehearsal. It reads the history database and the saved
/// price series; it sends nothing.
enum AutomationRehearsalLoader {
    static func car(vin: String, places: [ChargeLocationSnapshot], interval: DateInterval,
                    database: VehicleDatabase) -> AutomationRehearsal.Car {
        // One day more, so the first reading in the period has one to be compared with.
        let since = interval.start.addingTimeInterval(-86_400)
        let battery = database.history.metrics(for: vin, metric: .batteryLevel, since: since, until: interval.end).map {
            AutomationRehearsal.BatterySample(at: $0.timestamp, percent: $0.value, isPluggedIn: $0.text.map { $0 == "plugged" })
        }
        let positions = database.history.recentTelemetry(for: vin, limit: 20_000, since: since, before: interval.end)
            .compactMap { row -> AutomationRehearsal.PositionSample? in
                guard let latitude = row.latitude, let longitude = row.longitude else { return nil }
                return .init(at: row.timestamp, latitude: latitude, longitude: longitude)
            }
        return AutomationRehearsal.Car(vin: vin, battery: battery, positions: positions.sorted { $0.at < $1.at },
                                       places: places.filter(\.isSavedLocation),
                                       namedPlaces: database.history.namedPlaces())
    }

    static func prices(_ stored: PlannerPrices, policy: ElectricityRatePolicy,
                       interval: DateInterval) -> [AutomationRehearsal.PriceSample] {
        let since = interval.start.addingTimeInterval(-86_400)
        return stored.points.filter { $0.startDate >= since && $0.startDate < interval.end }
            .sorted { $0.startDate < $1.startDate }
            .compactMap { point in
                stored.readerPrice(policy: policy, at: point.startDate).map {
                    .init(at: point.startDate, perKwh: $0, currency: stored.readerCurrency)
                }
            }
    }
}
