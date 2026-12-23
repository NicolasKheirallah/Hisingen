import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Command line snapshot")
@MainActor
struct CommandLineSnapshotTests {
    private let vin = "YSMSNAPSHOT000001"

    private func fixture() throws -> (ScopedPreferences, VehicleDatabase, CommandLineSnapshotBuilder) {
        let scoped = ScopedPreferences(label: "cli-snapshot")
        let database = VehicleDatabase(database: try SQLiteDatabase.inMemory())
        scoped.store.vin = vin
        return (scoped, database, CommandLineSnapshotBuilder(preferences: scoped.store, database: database))
    }

    @Test
    func theSnapshotCommandParsesItsOptions() throws {
        #expect(try CommandLineInvocation.parse(["snapshot"]) == .snapshot(vin: nil, days: 30, identify: false))
        #expect(try CommandLineInvocation.parse(["snapshot", "--days", "7", "--identify", "--vin=car-1", "--json"])
                == .snapshot(vin: "car-1", days: 7, identify: true))
        #expect(throws: CommandLineUsageError.self) { try CommandLineInvocation.parse(["snapshot", "--days", "0"]) }
        #expect(throws: CommandLineUsageError.self) { try CommandLineInvocation.parse(["snapshot", "trips"]) }
    }

    @Test
    func theDefaultSnapshotNamesNoCarAndNoPlace() async throws {
        let (scoped, database, builder) = try fixture()
        let now = Date()
        let logged = LoggedTrip(
            id: "logged-1", vin: vin, startedAt: now.addingTimeInterval(-7_200), endedAt: now.addingTimeInterval(-3_600),
            distanceKm: 42, startLatitude: 57.123456, startLongitude: 11.654321,
            endLatitude: 57.2, endLongitude: 11.7)
        let saved = database.history.saveLoggedTrip(
            logged, details: TripDetails(startPlace: "Secret Street", note: "private note"), purpose: nil)
        #expect(saved)
        let audited = database.history.recordCommandAudit(
            vin: vin, command: "lock", status: "failed", error: "No answer from \(vin)", timestamp: now)
        #expect(audited)

        let json = try await builder.build(vehicle: nil, days: 30, identify: false, now: now).json()

        #expect(!json.contains(vin))
        #expect(!json.contains("57.123456"))
        #expect(!json.contains("Secret Street"))
        #expect(!json.contains("private note"))
        #expect(!json.lowercased().contains("latitude"))
        let object = try #require(try JSONSerialization.jsonObject(with: Data(json.utf8)) as? [String: Any])
        #expect(object["schemaVersion"] as? Int == 1)
        let car = try #require((object["cars"] as? [[String: Any]])?.first)
        #expect(car["vin"] is NSNull)
        #expect(car["name"] is NSNull)
        #expect(car["serviceHealth"] is NSNull)
        #expect((car["car"] as? String)?.hasPrefix("car-") == true)
        #expect((car["trips"] as? [[String: Any]])?.first?["ambientTemperatureCelsius"] is NSNull)
        #expect((car["outcomes"] as? [[String: Any]])?.first?["durationMs"] is NSNull)
        #expect((car["periods"] as? [[String: Any]])?.count == 2)
        _ = scoped
    }

    @Test
    func aReferenceIsStableSelectsItsCarAndDiffersBetweenMacs() async throws {
        let (scoped, _, builder) = try fixture()
        let first = CommandLineCarReference.reference(for: vin, preferences: scoped.store)
        #expect(first == CommandLineCarReference.reference(for: vin.lowercased(), preferences: scoped.store))
        let other = ScopedPreferences(label: "cli-snapshot-other")
        #expect(first != CommandLineCarReference.reference(for: vin, preferences: other.store))

        let snapshot = try await builder.build(vehicle: first, days: 1, identify: true)
        #expect(snapshot.cars.map(\.car) == [first])
        #expect(snapshot.cars.first?.vin == vin)
    }

    @Test
    func plansPricesAndActiveOldPlansAreListed() async throws {
        let (scoped, database, builder) = try fixture()
        let now = Date()
        let old = now.addingTimeInterval(-40 * 86_400)
        database.chargingPlans.insert(ChargingPlanRecord(
            vin: vin, createdAt: old, revision: 1, targetPercentage: 80, deadline: now.addingTimeInterval(3_600),
            hasReadyBy: true, executor: "car",
            windows: [.init(start: now, end: now.addingTimeInterval(1_800))]))
        database.electricityPrices.save(zone: scoped.store.electricityPriceZone, points: [
            ElectricityPricePoint(startDate: now, endDate: now.addingTimeInterval(900), sekPerKwh: 0.5),
            ElectricityPricePoint(startDate: old, endDate: old.addingTimeInterval(900), sekPerKwh: 9),
        ], fetchedAt: now)

        let snapshot = try await builder.build(vehicle: nil, days: 30, identify: false, now: now)

        #expect(snapshot.cars.first?.plans.map(\.targetPercentage) == [80])
        #expect(snapshot.cars.first?.plans.first?.outcome == nil)
        #expect(snapshot.prices.market.map(\.pricePerKwh) == [0.5])
    }
}
