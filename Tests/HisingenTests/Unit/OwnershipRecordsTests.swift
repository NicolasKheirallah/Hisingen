import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain

@Suite("Ownership records")
struct OwnershipRecordsTests {
    private let day = 86_400.0
    private let start = Date(timeIntervalSince1970: 1_750_000_000)

    private func trip(_ id: String, at offset: Double, km: Double = 10, consumption: Double? = nil,
                      from: (Double, Double)? = nil, to: (Double, Double)? = nil) -> TripHistoryEntry {
        TripHistoryEntry(id: id, vin: "TESTVIN", startedAt: start.addingTimeInterval(offset),
                         endedAt: start.addingTimeInterval(offset + 1_200), distanceKm: km,
                         averageConsumption: consumption, ambientTemperatureCelsius: nil,
                         startLatitude: from?.0, startLongitude: from?.1,
                         endLatitude: to?.0, endLongitude: to?.1)
    }

    @Test func leaseProjectionFollowsAnExtensionAndNamesItsReading() {
        var terms = LeaseTerms(start: start, end: start.addingTimeInterval(100 * day), startOdometerKm: 1_000,
                               allowanceKm: 1_000, excessRatePerKm: 2, currencyCode: "SEK")
        let reading = OdometerReading(date: start.addingTimeInterval(50 * day), km: 1_600)
        let before = terms.status(latest: reading)
        #expect(before?.projectedKm == 1_200)
        #expect(before?.projectedExcessCost == 400)
        #expect(before?.readingDate == reading.date)
        terms.extensions.append(.init(newEnd: start.addingTimeInterval(150 * day), extraKm: 1_000))
        #expect(terms.status(latest: reading)?.projectedExcessKm == 0)
        #expect(terms.status(latest: .init(date: start.addingTimeInterval(day), km: 1_100))?.projectedKm == nil)
    }

    @Test func tyreDistanceCountsOnlyWhileFitted() {
        var set = TyreSet(name: "Winter", season: .winter, rotationIntervalKm: 500)
        set.fit(at: start, km: 1_000)
        set.remove(at: start.addingTimeInterval(day), km: 1_400)
        set.fit(at: start.addingTimeInterval(10 * day), km: 5_000)
        #expect(set.distanceKm(currentKm: 5_200) == 600)
        #expect(set.rotationIsDue(currentKm: 5_200))
        set.rotate(at: start.addingTimeInterval(11 * day), km: 5_200)
        #expect(set.kmSinceRotation(currentKm: 5_300) == 100)
        let inside = trip("a", at: 100, km: 20, consumption: 20)
        let outside = trip("b", at: 2 * day, km: 20, consumption: 30)
        #expect(set.consumption(trips: [inside, outside])?.trips == 1)
    }

    @Test func warrantyTakesTheEarlierLimitAndComparesOnlyVerifiedTerms() {
        var term = WarrantyTerm(component: .battery, start: start, months: 96, odometerLimitKm: 2_000,
                                capacityThresholdPercent: 70)
        let latest = OdometerReading(date: start, km: 1_000)
        #expect(term.deadline(latest: latest, kmPerDay: 100)?.limit == .distance)
        #expect(term.deadline(latest: latest, kmPerDay: nil)?.limit == .time)
        #expect(term.healthMarginPercent(estimatedHealth: 90) == nil)
        term.verified = true
        #expect(term.healthMarginPercent(estimatedHealth: 90) == 20)
    }

    @Test func secondClaimCarriesOnlyCorrectionsInTheFiledUnit() {
        let miles = ReimbursementRate(effectiveFrom: start.addingTimeInterval(-day), ratePerUnit: 1,
                                      unit: "miles", currencyCode: "GBP")
        let first = Reimbursement.pending(trips: [trip("a", at: 0, km: 100), trip("b", at: day, km: 100)],
                                          rates: [miles], submissions: [], period: start)
        #expect(first.rows.map(\.unit) == ["miles", "miles"])
        #expect(first.rows.first?.distance == 62.1)
        let filed = [ClaimSubmission(submittedAt: start, periodStart: start, rows: first.rows)]
        let km = ReimbursementRate(effectiveFrom: start, ratePerUnit: 9, unit: "kilometers", currencyCode: "GBP")
        #expect(Reimbursement.pending(trips: [trip("a", at: 0, km: 100), trip("b", at: day, km: 100)],
                                      rates: [km], submissions: filed, period: start).rows.isEmpty)
        let second = Reimbursement.pending(trips: [trip("a", at: 0, km: 200)], rates: [km],
                                           submissions: filed, period: start)
        #expect(second.rows.map(\.tripID) == ["a", "b"])
        #expect(second.rows.map(\.unit) == ["miles", "miles"])
        #expect(second.rows.last?.removed == true)
        #expect(Reimbursement.csv(second.rows, correction: true).contains("Withdrawn"))
    }

    @Test func suggestionsNeedRepeatedBusinessDecisionsAndRespectExclusions() {
        let home = NamedPlace(id: "h", name: "Home", latitude: 57.7, longitude: 11.9)
        let office = NamedPlace(id: "o", name: "Office", latitude: 57.8, longitude: 12.0)
        let trips = (0..<3).map { trip("\($0)", at: Double($0) * day, from: (57.7, 11.9), to: (57.8, 12.0)) }
        var purposes: [String: TripPurpose] = ["0": .business, "1": .business]
        func rules(excluded: Set<String> = []) -> [PurposeRule] {
            PurposeRule.rules(trips: trips, purposes: purposes, places: [home, office], excludedPlaceIDs: excluded)
        }
        #expect(rules().first?.matches.map(\.id) == ["2"])
        #expect(rules(excluded: ["h"]).isEmpty)
        purposes["1"] = .privateTrip
        #expect(rules().isEmpty)
    }

    @Test func tripEnergyRejectsResetsChargingAndMissingReadings() {
        let driven = trip("a", at: 0)
        func sample(_ offset: Double, _ wattHours: Double) -> TripEnergy.Sample {
            .init(date: start.addingTimeInterval(offset), wattHours: wattHours)
        }
        let good = [sample(-60, 1_000), sample(1_260, 3_000)]
        #expect(TripEnergy.of(driven, importedConsumption: nil, samples: good, charging: []) == .measured(kwh: 2))
        #expect(TripEnergy.of(driven, importedConsumption: 20, samples: [], charging: []) == .imported(kwh: 2))
        #expect(TripEnergy.of(driven, importedConsumption: nil, samples: [sample(-60, 1_000), sample(600, 10),
                              sample(1_260, 3_000)], charging: []) == .counterReset)
        #expect(TripEnergy.of(driven, importedConsumption: nil, samples: good,
                              charging: [start...start.addingTimeInterval(10)]) == .chargedBetween)
        #expect(TripEnergy.of(driven, importedConsumption: nil, samples: [], charging: []) == .noReadings)
    }

    @Test func rangeErrorsHideSparseGroups() {
        let estimates = (0..<4).map {
            SavedRangeEstimate(departure: start.addingTimeInterval(Double($0) * day),
                               temperatureCelsius: $0 == 3 ? 12 : -3, kwhPer100Km: 20)
        }
        let trips = (0..<4).map { trip("\($0)", at: Double($0) * day, consumption: 22) }
        let result = RangeForecastAccuracy.compare(estimates, trips: trips)
        #expect(result.matched == 4)
        #expect(result.groups.map(\.temperature) == [-5])
        #expect(result.suppressed == 1)
        #expect(abs((result.groups.first?.meanErrorPercent ?? 0) - 10) < 0.001)
    }

    @Test func serviceSheetHoldsOnlyWhatWasSelected() {
        let items = [ServiceVisit.Item(id: "1", text: "Brake fluid"), .init(id: "2", text: "Wipers")]
        let lines = ServiceVisit.lines(items: items, selected: ["2"], odometer: nil, date: "today")
        #expect(lines.count == 2)
        #expect(lines.last == "Wipers")
    }

    @Test func recordsAreStoredPerCarAndErased() throws {
        let database = VehicleDatabase(database: try SQLiteDatabase.inMemory())
        let term = WarrantyTerm(component: .vehicle, start: start, months: 36)
        #expect(database.saveOwnershipRecord(term, kind: .warranty, id: term.id, vin: "AAA"))
        #expect(database.saveOwnershipRecord(term, kind: .warranty, id: term.id, vin: "BBB"))
        #expect(try database.allOwnershipRecords().count == 2)
        let backup = String(decoding: try database.exportBackupJSON(includeCoordinates: false), as: UTF8.self)
        #expect(backup.contains("ownershipRecords"))
        try database.wipeVehicleOrThrow(for: "AAA")
        #expect(database.ownershipRecords(WarrantyTerm.self, kind: .warranty, vin: "AAA").isEmpty)
        #expect(database.ownershipRecords(WarrantyTerm.self, kind: .warranty, vin: "BBB") == [term])
    }
}
