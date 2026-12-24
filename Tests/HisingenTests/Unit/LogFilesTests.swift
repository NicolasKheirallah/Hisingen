import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

/// What the Log writes to disk or hands over.
@Suite("Log files")
@MainActor
struct LogFilesTests {
    private let start = Date(timeIntervalSince1970: 1_790_000_000)
    private let vin = "YSMLOGFILES000001"

    private func charge(_ id: String, place: ChargingSessionPlace, kwh: Double, cost: Double, currency: String = "kr") -> HistoricalChargingSession {
        HistoricalChargingSession(id: id, vin: vin, startedAt: start, endedAt: start.addingTimeInterval(3_600), startSoc: 20, endSoc: 60,
                                  energyDeliveredKwh: kwh, peakPowerKw: 11, averagePowerKw: 10, locationName: nil, createdAt: start,
                                  currencySymbol: currency, estimatedCost: cost, place: place, costManuallyEdited: true)
    }

    private func report(trips: Int = 1) -> PeriodReportInput {
        PeriodReportInput(
            vehicleName: "Polestar 2", vin: vin, period: ReportCadence.monthly.period(containing: start),
            trips: (0..<trips).map { _ in PeriodReportTrip(endedAt: start, distanceKm: 120, energyKwh: 24, cost: 36, priceUsedFallback: false) },
            charges: [], maintenance: [], depreciation: nil, depreciationBasis: nil, currencySymbol: "kr",
            distanceUnit: .kilometers, generatedAt: start, redacted: false)
    }

    @Test func theHomeStatementLeavesPublicChargesOutAndTotalsOneCurrency() throws {
        func statement(_ sessions: [HistoricalChargingSession]) -> LogDocument.Section? {
            LogDocument.chargingStatement(sessions: sessions, details: [], currency: "kr", policy: .fixed, fallbackPrice: 1).sections.first
        }
        let one = try #require(statement([charge("a", place: .home, kwh: 10, cost: 20), charge("b", place: .publicCharging, kwh: 50, cost: 300)]))
        #expect(one.rows.count == 1)
        #expect(one.total?[1] == Format.energyKwh(10, decimals: 2))
        #expect(one.total?[3] == Format.currency(20, symbol: "kr"))
        let mixed = try #require(statement([charge("a", place: .home, kwh: 10, cost: 20), charge("c", place: .home, kwh: 5, cost: 4, currency: "€")]))
        #expect(mixed.total?[3] == "–", "two currencies have no sum")
    }

    @Test func aDocumentBecomesAPDFWithoutNamingTheVIN() {
        let document = LogDocument.periodReport(report(trips: 90))
        let data = document.pdfData()
        #expect(data.starts(with: Data("%PDF".utf8)) && data.count > 1_000)
        #expect(!document.fileName.contains(vin) && !document.details.joined().contains(vin))
    }

    @Test func aRepeatedCommandIsOneRowPerDay() {
        func sent(_ id: String, _ command: String, _ status: String, hours: Double) -> RemoteCommandAuditRecord {
            RemoteCommandAuditRecord(id: id, vin: vin, command: command, status: status,
                                     executedAt: Calendar.current.startOfDay(for: start).addingTimeInterval(hours * 3_600),
                                     durationMs: nil, errorMessage: nil)
        }
        let runs = LogCommandRun.build([
            sent("6", "lock", "confirmed", hours: 34), sent("5", "lock", "confirmed", hours: 20), sent("4", "lock", "confirmed", hours: 19),
            sent("3", "lock", "failed", hours: 18), sent("2", "unlock", "confirmed", hours: 17)
        ])
        #expect(runs.map(\.id) == ["6", "5", "3", "2"])
        #expect(runs.map(\.count) == [1, 2, 1, 1])
    }

    @Test func tripEndsGatherIntoPlacesTheMostVisitedFirst() {
        func trip(_ id: String, _ latitude: Double, gap: Bool = false) -> TripHistoryEntry {
            TripHistoryEntry(id: id, vin: vin, startedAt: start, endedAt: start.addingTimeInterval(600), distanceKm: 5,
                             averageConsumption: nil, ambientTemperatureCelsius: nil, startLatitude: nil, startLongitude: nil,
                             endLatitude: latitude, endLongitude: 11.97, isReconciledGap: gap)
        }
        let places = LogMapPlace.build(
            from: [trip("a", 57.80), trip("b", 57.7000), trip("c", 57.7003), trip("gap", 57.80, gap: true)],
            places: [NamedPlace(id: "home", name: "Home", latitude: 57.7001, longitude: 11.97)])
        #expect(places.map(\.count) == [2, 1])
        #expect(places.map(\.name) == ["Home", nil])
    }

    @Test func everyExportHasAFormat() {
        for item in LogExportItem.allCases {
            #expect(!item.formats.isEmpty && !item.title.isEmpty)
            #expect(Set(item.formats).count == item.formats.count)
        }
    }

    @Test func otherLogbooksCanBeRead() throws {
        let csv = "Departure;Arrival;Origin;Destination;Trip distance;Classification\n2026-10-01 08:00;2026-10-01 08:40;Home;Office;31,5;Business\n"
        let journeys = try JourneyLogImport.parse(csv, vin: vin, timeZone: .gmt).journeys
        let journey = try #require(journeys.first)
        #expect(journeys.count == 1 && journey.trip.distanceKm == 31.5 && journey.trip.endedAt.timeIntervalSince(journey.trip.startedAt) == 2_400)
        #expect(journey.details.startPlace == "Home" && journey.details.endPlace == "Office" && journey.purpose == .business)
    }
}
