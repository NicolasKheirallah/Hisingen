import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Writes one finished period's report into the reader's folder.
///
/// The name depends only on the car and the period, so writing a period again replaces its file
/// instead of adding a second one. A missing folder is an error rather than something to create:
/// an unplugged disk must not be replaced by a new folder under the same path.
struct ReportFileSaver: Sendable {
    struct Unavailable: Error {}

    static func fileName(_ report: PeriodReportInput) -> String {
        let car = VehicleOpaqueIdentifier.value(for: report.vin, byteCount: 3)
        let name = VehiclePeriodReport.fileName(report)
        return name.replacingOccurrences(of: ".txt", with: "-\(report.period.cadence.rawValue)-\(car).txt")
    }

    /// How many finished periods are written after the folder comes back.
    static let catchUpLimit = 12

    /// The finished periods still to write, oldest first: those after `lastSaved`, or only the
    /// latest when nothing was saved yet or the cadence changed.
    static func due(after lastSaved: String?, cadence: ReportCadence, now: Date,
                    calendar: Calendar) -> [ReportPeriod] {
        var period = cadence.completedPeriod(endingAt: now, calendar: calendar)
        guard let lastSaved, lastSaved.hasPrefix("\(cadence.rawValue)|") else { return [period] }
        var periods: [ReportPeriod] = []
        while period.key != lastSaved, periods.count < catchUpLimit {
            periods.append(period)
            period = cadence.completedPeriod(endingAt: period.start, calendar: calendar)
        }
        return periods.reversed()
    }

    static func write(_ report: PeriodReportInput, to folder: URL) throws {
        var isDirectory: ObjCBool = false
        guard FileManager.default.fileExists(atPath: folder.path, isDirectory: &isDirectory),
              isDirectory.boolValue else { throw Unavailable() }
        try Data(VehiclePeriodReport.text(report).utf8)
            .write(to: folder.appendingPathComponent(fileName(report)), options: .atomic)
    }
}
