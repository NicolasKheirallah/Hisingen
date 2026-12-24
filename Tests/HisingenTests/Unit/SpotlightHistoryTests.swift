import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Spotlight history entries")
@MainActor
struct SpotlightHistoryTests {
    private let vin = "YSMSPOTLIGHT00001"

    private func trip(_ id: String, endingAfter seconds: Double = 3_600) -> TripHistoryEntry {
        TripHistoryEntry(
            id: id, vin: vin, startedAt: Date(timeIntervalSince1970: 1_700_000_000),
            endedAt: Date(timeIntervalSince1970: 1_700_000_000 + seconds), distanceKm: 12, averageConsumption: nil,
            ambientTemperatureCelsius: nil, startLatitude: 57.123456, startLongitude: 11.9,
            endLatitude: nil, endLongitude: nil)
    }

    @Test
    func privateTripsStayOutAndNothingIdentifyingGoesIn() {
        let trips = [trip("\(vin)-a"), trip("\(vin)-b", endingAfter: 7_200)]
        let purposes: [String: TripPurpose] = ["\(vin)-a": .privateTrip]
        func entries(includingPrivate: Bool) -> [SpotlightHistoryEntry] {
            SpotlightHistoryIndexer.entries(
                vin: vin, carName: "Blue", trips: trips, purposes: purposes, sessions: [],
                includesPrivateTrips: includingPrivate, unit: .kilometers)
        }

        #expect(entries(includingPrivate: false).count == 1)
        #expect(entries(includingPrivate: true).count == 2)
        for entry in entries(includingPrivate: true) {
            let text = "\(entry.id) \(entry.title) \(entry.summary)"
            #expect(!text.contains(vin))
            #expect(!text.contains("57.12"))
        }
        #expect(Set(entries(includingPrivate: true).map(\.id)).count == 2)
        #expect(!SpotlightHistoryIndexer.carDomain(vin).contains(vin))
        #expect(SpotlightHistoryIndexer.carDomain(vin).hasPrefix(SpotlightHistoryIndexer.domain + "."))
    }

    @Test
    func indexingIsOffUntilAsked() {
        let scoped = ScopedPreferences(label: "spotlight")
        #expect(!scoped.store.indexHistoryInSpotlight)
        #expect(!scoped.store.indexPrivateTripsInSpotlight)
    }
}
