import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct SharedTripSegmentationTests {
    @Test func matchesSharedContract() throws {
        let repository = (0..<4).reduce(URL(fileURLWithPath: #filePath)) { url, _ in
            url.deletingLastPathComponent()
        }
        let source = repository.appendingPathComponent("Shared/Fixtures/trip-segmentation.json")
        let fixture = try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: source))
        let epoch = Date(timeIntervalSince1970: fixture.epoch)

        for item in fixture.cases {
            let readings = item.readings.map { row in
                HistoricalTelemetryRecord(
                    id: row.id, vin: fixture.vin,
                    timestamp: epoch.addingTimeInterval(Double(row.minute) * 60),
                    odometerKm: row.odometer, tripManualKm: row.manual, tripAutomaticKm: row.automatic,
                    averageConsumption: row.consumption, averageConsumptionUnit: nil,
                    ambientTemperatureCelsius: row.temperature, latitude: row.latitude, longitude: row.longitude
                )
            }
            let actual = TripSegmentation.trips(from: readings, vin: fixture.vin, limit: item.limit)
            #expect(actual.count == item.expected.count, "\(item.name)")
            for (trip, expected) in zip(actual, item.expected) {
                #expect(trip.id == expected.id, "\(item.name)")
                #expect(trip.vin == fixture.vin, "\(item.name)")
                #expect(trip.startedAt == epoch.addingTimeInterval(Double(expected.startMinute) * 60), "\(item.name)")
                #expect(trip.endedAt == epoch.addingTimeInterval(Double(expected.endMinute) * 60), "\(item.name)")
                #expect(trip.distanceKm == expected.distanceKm, "\(item.name)")
                #expect(trip.averageConsumption == expected.averageConsumption, "\(item.name)")
                #expect(trip.ambientTemperatureCelsius == expected.ambientTemperatureCelsius, "\(item.name)")
                #expect(trip.startLatitude == expected.startLatitude, "\(item.name)")
                #expect(trip.startLongitude == expected.startLongitude, "\(item.name)")
                #expect(trip.endLatitude == expected.endLatitude, "\(item.name)")
                #expect(trip.endLongitude == expected.endLongitude, "\(item.name)")
            }
        }
    }

    private struct Fixture: Decodable {
        let epoch: Double
        let vin: String
        let cases: [TripCase]
    }

    private struct TripCase: Decodable {
        let name: String
        let limit: Int
        let readings: [Reading]
        let expected: [ExpectedTrip]
    }

    private struct Reading: Decodable {
        let id: Int64
        let minute: Int
        let odometer: Double?
        let automatic: Double?
        let manual: Double?
        let consumption: Double?
        let temperature: Double?
        let latitude: Double?
        let longitude: Double?
    }

    private struct ExpectedTrip: Decodable {
        let id: String
        let startMinute: Int
        let endMinute: Int
        let distanceKm: Double
        let averageConsumption: Double?
        let ambientTemperatureCelsius: Double?
        let startLatitude: Double?
        let startLongitude: Double?
        let endLatitude: Double?
        let endLongitude: Double?
    }
}
