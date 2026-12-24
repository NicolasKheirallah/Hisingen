import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite("Report files")
struct ReportFileSaverTests {
    private let calendar: Calendar = {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC") ?? .current
        return calendar
    }()

    private func date(_ month: Int) -> Date {
        calendar.date(from: DateComponents(year: 2025, month: month, day: 3)) ?? .distantPast
    }

    private func report(month: Int) -> PeriodReportInput {
        let period = ReportCadence.monthly.period(containing: date(month), calendar: calendar)
        return PeriodReportInput(
            vehicleName: "Blue", vin: "YSMREPORTFILE0001", period: period, trips: [],
            charges: [PeriodReportCharge(startedAt: date(month), energyKwh: 10, cost: nil)],
            maintenance: [], currencySymbol: "kr", distanceUnit: .kilometers, generatedAt: date(month),
            redacted: false)
    }

    @Test
    func oneFilePerPeriodAndCar() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("hisingen-report-\(UUID())")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }

        try ReportFileSaver.write(report(month: 1), to: folder)
        try ReportFileSaver.write(report(month: 1), to: folder)
        try ReportFileSaver.write(report(month: 2), to: folder)

        let names = try FileManager.default.contentsOfDirectory(atPath: folder.path)
        #expect(names.count == 2 && names.allSatisfy { $0.hasSuffix(".pdf") })
        let file = try Data(contentsOf: folder.appendingPathComponent(names[0]))
        #expect(file.starts(with: Data("%PDF".utf8)))
        #expect(names.allSatisfy { !$0.contains("YSMREPORTFILE0001") })
    }

    @Test
    func aMissingFolderIsNotCreated() {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("hisingen-gone-\(UUID())")
        #expect(throws: ReportFileSaver.Unavailable.self) {
            try ReportFileSaver.write(report(month: 1), to: folder)
        }
        #expect(!FileManager.default.fileExists(atPath: folder.path))
    }

    @Test
    func missedPeriodsAreCaughtUpOldestFirst() {
        let january = ReportCadence.monthly.period(containing: date(1), calendar: calendar)
        let due = ReportFileSaver.due(after: january.key, cadence: .monthly, now: date(5), calendar: calendar)
        #expect(due.map(\.start) == [2, 3, 4].map {
            ReportCadence.monthly.period(containing: date($0), calendar: calendar).start
        })
        #expect(ReportFileSaver.due(after: nil, cadence: .monthly, now: date(5), calendar: calendar).count == 1)
        let newest = due.last.map(\.key)
        #expect(ReportFileSaver.due(after: newest, cadence: .monthly, now: date(5), calendar: calendar).isEmpty)
        #expect(ReportFileSaver.due(after: january.key, cadence: .weekly, now: date(5), calendar: calendar).count == 1)
    }
}
