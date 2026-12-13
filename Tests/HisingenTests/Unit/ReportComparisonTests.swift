import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain

struct ReportComparisonTests {
    @MainActor
    @Test
    func reportsReadOnlyTheSelectedCarAndIncludeTheFinalFractionOfADay() async {
        let scoped = ScopedPreferences(label: "CompareReports")
        let database = VehicleDatabase.inMemory()
        let history = HistoryWorkspace(database: database, preferences: scoped.store)
        let start = Date(timeIntervalSince1970: 1_790_000_000)
        let end = start.addingTimeInterval(86_400)
        let period = ReportPeriod(cadence: .weekly, start: start, end: end)
        let first = "YSMCOMPARETEST001"
        let second = "YSMCOMPARETEST002"
        for (vin, date, energy) in [(first, start, 10.0), (first, end.addingTimeInterval(-0.25), 5.0),
                                    (first, end, 100.0), (second, start, 35.0)] {
            _ = history.addManualChargingSession(
                vin: vin, startedAt: date, endedAt: date.addingTimeInterval(1800),
                locationName: nil, place: .publicCharging, energyKwh: energy, totalCost: energy, pricePerKwh: nil)
        }
        let a = await history.periodReport(vin: first, vehicleName: "", period: period, redacted: true)
        let b = await history.periodReport(vin: second, vehicleName: "", period: period, redacted: true)
        #expect(a.chargingEnergyKwh == 15)
        #expect(b.chargingEnergyKwh == 35)
        #expect(a.charges.count == 2)
        #expect(!a.incompleteHistory)
        let newest = database.charging.recentChargingSessions(for: first, limit: 1, before: end)
        #expect(newest.first?.energyDeliveredKwh == 5)
    }

    @Test
    func datePickersIncludeTheLastLocalDayAcrossClockChanges() throws {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = try #require(TimeZone(identifier: "Europe/Stockholm"))
        for (month, day, hours) in [(3, 29, 23), (10, 25, 25)] {
            let noon = try #require(calendar.date(from: DateComponents(year: 2026, month: month, day: day, hour: 12)))
            let dates = ComparisonDates(from: noon, through: noon)
            let current = try #require(dates.window(cadence: .weekly, calendar: calendar))
            #expect(current.duration == Double(hours * 3600))
            #expect(current.contains(current.end.addingTimeInterval(-0.1)))
            #expect(!current.contains(current.end))
            let earlier = try #require(dates.previous(calendar: calendar)?.window(cadence: .weekly, calendar: calendar))
            #expect(earlier.end == current.start)
            #expect(earlier.duration == 86_400)
        }
    }

    @Test
    func comparisonRejectsInvertedRanges() {
        let dates = ComparisonDates(from: Date(timeIntervalSince1970: 172_800), through: Date(timeIntervalSince1970: 0))
        #expect(dates.previous() == nil)
        #expect(dates.window(cadence: .monthly) == nil)
    }
}
