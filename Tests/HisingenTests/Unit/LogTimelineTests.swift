import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
@Suite("Log timeline and setup")
struct LogTimelineTests {
    private let vin = "YSMTESTLOG0000001"
    private var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "Europe/Stockholm") ?? .gmt
        return calendar
    }

    private func date(_ day: Int, _ hour: Int, _ minute: Int = 0) -> Date {
        calendar.date(from: DateComponents(year: 2026, month: 11, day: day, hour: hour, minute: minute)) ?? .distantPast
    }

    private func trip(_ id: String, _ start: Date, minutes: Double = 30, km: Double = 20,
                      from: (Double, Double)? = nil, to: (Double, Double)? = nil, gap: Bool = false) -> TripHistoryEntry {
        TripHistoryEntry(id: id, vin: vin, startedAt: start, endedAt: start.addingTimeInterval(minutes * 60),
                         distanceKm: km, averageConsumption: 18, ambientTemperatureCelsius: nil,
                         startLatitude: from?.0, startLongitude: from?.1, endLatitude: to?.0, endLongitude: to?.1,
                         isReconciledGap: gap)
    }

    private func session(_ id: String, _ start: Date, kwh: Double) -> HistoricalChargingSession {
        HistoricalChargingSession(id: id, vin: vin, startedAt: start, endedAt: start.addingTimeInterval(3_600),
                                  startSoc: 20, endSoc: 80, energyDeliveredKwh: kwh, peakPowerKw: 11, averagePowerKw: 10,
                                  locationName: nil, createdAt: start)
    }

    @Test
    func daysAreNewestFirstWithTheirOwnTotals() throws {
        let days = LogDay.build(
            trips: [trip("a", date(3, 8), km: 12), trip("b", date(3, 17), km: 14), trip("c", date(1, 9), km: 5)],
            sessions: [session("s", date(3, 20), kwh: 30)], warnings: [], changes: [], commands: [], calendar: calendar)
        #expect(days.map(\.day) == [date(3, 0), date(1, 0)])
        let first = try #require(days.first)
        #expect(first.distanceKm == 26)
        #expect(first.energyKwh == 30)
        #expect(first.entries.map(\.id) == ["charging|s", "trips|b", "trips|a"])
    }

    @Test
    func aChargeAndItsStateChangeAreOneRow() {
        let change = VehicleActivity(vin: vin, timestamp: date(3, 20), kind: .charging, subject: "charging", before: "idle", after: "charging")
        let lock = VehicleActivity(vin: vin, timestamp: date(3, 21), kind: .locks, subject: "locks", before: "locked", after: "unlocked")
        let withSession = LogDay.build(trips: [], sessions: [session("s", date(3, 20), kwh: 30)], warnings: [],
                                       changes: [change, lock], commands: [], calendar: calendar)
        #expect(withSession.first?.entries.count == 2)
        let without = LogDay.build(trips: [], sessions: [], warnings: [], changes: [change], commands: [], calendar: calendar)
        #expect(without.first?.entries.count == 1)
    }

    @Test
    func repeatedCommandResultsShareARow() throws {
        func command(_ id: String, _ minute: Int, _ status: String = "failed", _ name: String = "climate-start") -> RemoteCommandAuditRecord {
            RemoteCommandAuditRecord(id: id, vin: vin, command: name, status: status,
                                     executedAt: date(3, 9).addingTimeInterval(Double(minute) * 60), durationMs: nil, errorMessage: nil)
        }
        let day = try #require(LogDay.build(
            trips: [], sessions: [], warnings: [], changes: [],
            commands: [command("a", 0), command("b", 20), command("c", 21), command("d", 22), command("e", 23, "completed"),
                       command("f", 24, "completed", "lock")], calendar: calendar).first)
        let rows = day.entries.map { entry -> String in
            guard case .command(let record, let count) = entry else { return "" }
            return "\(record.id)\(count)"
        }
        #expect(rows == ["f1", "e1", "d3", "a1"])
    }

    @Test
    func everySectionHasAPage() {
        #expect(LogPage.holding("trips") == .timeline)
        #expect(LogPage.holding("efficiency") == .trends)
        #expect(LogPage.holding("monthly-mileage") == .reports)
        for section in ["trips", "charging-sessions", "warnings", "automations"] {
            let filter = HistoryDashboardView.TimelineFilter.holding(section)
            #expect(filter != .all && filter.shows(section), "\(section) opens a filter that shows it")
        }
    }

    @Test
    func aRuleNeedsEveryConditionAndLeavesClearedTripsAlone() {
        let office = NamedPlace(id: "office", name: "Office", latitude: 57.70, longitude: 11.97)
        let weekday = trip("work", date(4, 8), to: (57.7001, 11.9701))
        let evening = trip("evening", date(4, 21), to: (57.7001, 11.9701))
        let elsewhere = trip("shop", date(4, 9), to: (57.80, 11.97))
        var settings = LogSettings()
        settings.rules = [TripRule(purpose: .business, weekdays: Set(2...6), fromHour: 7, toHour: 18, place: "office")]
        func purposes(_ settings: LogSettings, classified: [String: TripPurpose] = [:]) -> [String: TripPurpose] {
            settings.rulePurposes(for: [weekday, evening, elsewhere], classified: classified, details: [:],
                                  places: [office], calendar: calendar)
        }
        #expect(purposes(settings) == ["work": .business])
        #expect(purposes(settings, classified: ["work": .privateTrip]).isEmpty)
        settings.ruleExemptTripIDs = ["work"]
        #expect(purposes(settings).isEmpty)
        #expect(!TripRule(purpose: .business).matches(weekday, ends: TripEnds(weekday, details: nil, places: [])), "a rule without conditions fits nothing")
    }

    @Test
    func anHourRangeCanRunOverMidnight() {
        let night = TripRule(purpose: .privateTrip, fromHour: 22, toHour: 5)
        func fits(_ trip: TripHistoryEntry) -> Bool {
            night.matches(trip, ends: TripEnds(trip, details: nil, places: []), calendar: calendar)
        }
        #expect(fits(trip("late", date(4, 23))))
        #expect(fits(trip("early", date(4, 4))))
        #expect(!fits(trip("noon", date(4, 12))))
    }

    @Test
    func aTypedPlaceBeatsTheKnownOneAndAFarOneHasNoName() {
        let home = NamedPlace(id: "home", name: "Home", latitude: 57.70, longitude: 11.97)
        let drive = trip("a", date(4, 8), from: (57.7001, 11.9701), to: (57.9, 12.2))
        #expect(TripEnds(drive, details: nil, places: [home]) == TripEnds(drive, details: TripDetails(), places: [home]))
        #expect(TripEnds(drive, details: nil, places: [home]).start == "Home")
        #expect(TripEnds(drive, details: nil, places: [home]).end == nil)
        #expect(TripEnds(drive, details: TripDetails(startPlace: "Garage", endPlace: "Harbour"), places: [home]).route == "Garage → Harbour")
    }

    @Test
    func settingsStoredBeforeAFieldExistedStillLoad() throws {
        let old = Data(#"{"pinnedSections": ["distance"]}"#.utf8)
        let settings = try JSONDecoder().decode(LogSettings.self, from: old)
        #expect(settings.pinnedSections == ["distance"])
        #expect(settings.rules.isEmpty && settings.ruleMadePurposes.isEmpty)
    }

    @Test
    func deletingASessionTakesItsSamplesAndSparesOthers() {
        let database = VehicleDatabase.inMemory()
        let ledger = database.charging
        let mine = ledger.addManualChargingSession(vin: vin, startedAt: date(3, 8), endedAt: date(3, 9), locationName: nil,
                                                   place: .home, energyKwh: 10, totalCost: 20, pricePerKwh: nil, currencySymbol: "kr")
        let kept = ledger.addManualChargingSession(vin: vin, startedAt: date(4, 8), endedAt: date(4, 9), locationName: nil,
                                                   place: .home, energyKwh: 10, totalCost: 20, pricePerKwh: nil, currencySymbol: "kr")
        ledger.recordChargingSample(sessionId: mine, vin: vin, soc: 40, powerKw: 11, voltage: nil, current: nil)
        ledger.deleteChargingSession(id: mine, vin: "ANOTHERCAR0000001")
        #expect(ledger.recentChargingSessions(for: vin, limit: 10).count == 2, "another car's id does not delete it")
        ledger.deleteChargingSession(id: mine, vin: vin)
        #expect(ledger.recentChargingSessions(for: vin, limit: 10).map(\.id) == [kept])
    }

    @Test
    func storedCommandsReadAsWords() {
        let commands: [RemoteCommand] = [.lock, .stopClimate, .setChargeTarget(80), .setAmpLimit(16), .cancelOTA]
        for command in commands {
            // Read in Swedish: an English title can be the same words the identifier spells.
            let title = L10n.withInterfaceLanguageOverride("sv") { RemoteCommand.title(forIdentifier: command.identifier) }
            #expect(!title.isEmpty && title != command.identifier.replacingOccurrences(of: "-", with: " ").capitalized,
                    "\(command.identifier) has a name of its own")
        }
    }
}
