import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// Spotlight never stores a VIN: the index key is a digest. Activation therefore has to be
/// resolved against the vehicles this Mac already knows, which is what these two tests pin.
@MainActor
struct SpotlightIndexerTests {
    @Test
    func anIndexedVehicleResolvesBackToItsVIN() {
        let vin = "YV1ABCDEFGH123456"
        let identifier = SpotlightIndexer.activityIdentifier(for: vin)
        #expect(SpotlightIndexer.vin(forActivityIdentifier: identifier, among: [vin]) == vin)
        // A removal and a write must agree on normalization, so a lowercase key still resolves.
        #expect(SpotlightIndexer.vin(forActivityIdentifier: identifier, among: [vin.lowercased()]) == vin.lowercased())
    }

    @Test
    func aTripResultOpensItsCarAndMoment() throws {
        let vin = "YV1ABCDEFGH123456"
        let ended = Date(timeIntervalSince1970: 1_800_000_000)
        let trip = LoggedTrip(id: "logged-1", vin: vin, startedAt: ended.addingTimeInterval(-900), endedAt: ended, distanceKm: 12).entry
        let entry = try #require(SpotlightHistoryIndexer.entries(
            vin: vin, carName: "Blue", trips: [trip], purposes: [:], sessions: [], includesPrivateTrips: false, unit: .kilometers).first)
        #expect(!entry.id.contains(vin) && !entry.title.contains(vin))
        #expect(SpotlightHistoryIndexer.target(of: entry.id, among: ["OTHER", vin]) == .init(vin: vin, date: ended))
        #expect(SpotlightHistoryIndexer.target(of: entry.id, among: ["OTHER"]) == nil)
        #expect(SpotlightIndexer.vin(forActivityIdentifier: entry.id, among: [vin]) == nil)
        #expect(SpotlightHistoryIndexer.target(of: SpotlightIndexer.activityIdentifier(for: vin), among: [vin]) == nil)
    }

    @Test
    func anotherCarsIdentifierResolvesToNothing() {
        let identifier = SpotlightIndexer.activityIdentifier(for: "YV1ABCDEFGH123456")
        #expect(SpotlightIndexer.vin(forActivityIdentifier: identifier,
                                     among: ["YV1ZZZZZZZZ999999"]) == nil)
        #expect(SpotlightIndexer.vin(forActivityIdentifier: "not-a-hisingen-key", among: []) == nil)
    }
}
