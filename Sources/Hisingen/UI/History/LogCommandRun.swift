import Foundation
@testable import HisingenDomain

/// The same command with the same outcome several times in a row on one day, listed once.
struct LogCommandRun: Identifiable, Equatable, Sendable {
    let latest: RemoteCommandAuditRecord
    let count: Int
    var id: String { latest.id }

    /// `records` run newest first, as the log reads them.
    static func build(_ records: [RemoteCommandAuditRecord], calendar: Calendar = .current) -> [LogCommandRun] {
        records.reduce(into: []) { runs, record in
            if let last = runs.last, last.latest.command == record.command, last.latest.status == record.status,
               calendar.isDate(last.latest.executedAt, inSameDayAs: record.executedAt) {
                runs[runs.count - 1] = LogCommandRun(latest: last.latest, count: last.count + 1)
            } else {
                runs.append(LogCommandRun(latest: record, count: 1))
            }
        }
    }
}
