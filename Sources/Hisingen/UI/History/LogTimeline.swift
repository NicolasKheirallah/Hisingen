import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// One thing that happened to the car, as the day timeline lists it.
enum LogEntry: Identifiable, Sendable {
    case trip(TripHistoryEntry)
    case charge(HistoricalChargingSession)
    case warning(VehicleDatabase.WarningEventRecord)
    case change(VehicleActivity)
    /// The newest of `count` identical results in a row, such as three failed tries.
    case command(RemoteCommandAuditRecord, count: Int = 1)

    var id: String {
        switch self {
        case .trip(let trip): Self.id(.trips, trip.id)
        case .charge(let session): Self.id(.charging, session.id)
        case .warning(let event): "warning|\(event.id)"
        case .change(let change): Self.id(.activity, change.id)
        case .command(let record, _): Self.id(.commands, record.id)
        }
    }

    /// The id a search result carries, so opening one lands on its row.
    static func id(_ category: LogFilter.Category, _ key: String) -> String { category.rawValue + "|" + key }

    /// Where the entry stands in its day: a drive by when it ended, everything else by when it began.
    var date: Date {
        switch self {
        case .trip(let trip): trip.endedAt
        case .charge(let session): session.startedAt
        case .warning(let event): event.firstSeen
        case .change(let change): change.timestamp
        case .command(let record, _): record.executedAt
        }
    }
}

/// A day of the log with its totals, newest entry first.
struct LogDay: Identifiable, Sendable {
    let day: Date
    let entries: [LogEntry]
    let distanceKm: Double
    let energyKwh: Double

    var id: Date { day }

    static func build(trips: [TripHistoryEntry], sessions: [HistoricalChargingSession],
                      warnings: [VehicleDatabase.WarningEventRecord], changes: [VehicleActivity],
                      commands: [RemoteCommandAuditRecord], calendar: Calendar = .current) -> [LogDay] {
        // The warning timeline already says when a warning came and went, and a session row covers a
        // change of charging state, so their activity rows would list the same event twice.
        let warned = !warnings.isEmpty
        let changes = changes.filter { !(warned && $0.kind == .warning) && !(!sessions.isEmpty && $0.kind == .charging) }
        let entries: [LogEntry] = trips.map(LogEntry.trip) + sessions.map(LogEntry.charge)
            + warnings.map(LogEntry.warning) + changes.map(LogEntry.change) + commands.map { LogEntry.command($0) }
        return Dictionary(grouping: entries) { calendar.startOfDay(for: $0.date) }
            .map { day, entries in
                var distance = 0.0, energy = 0.0
                for entry in entries {
                    switch entry {
                    case .trip(let trip): distance += trip.distanceKm
                    case .charge(let session): energy += session.wallbox?.energyKwh ?? session.energyDeliveredKwh
                    default: break
                    }
                }
                let sorted = entries.sorted { $0.date == $1.date ? $0.id > $1.id : $0.date > $1.date }
                return LogDay(day: day, entries: foldingRepeats(sorted),
                              distanceKm: distance, energyKwh: energy)
            }
            .sorted { $0.day > $1.day }
    }

    /// Joins neighbouring entries for the same command with the same result, ten minutes apart at most.
    private static func foldingRepeats(_ entries: [LogEntry]) -> [LogEntry] {
        var folded: [LogEntry] = []
        var oldest: Date?
        for entry in entries {
            if case .command(let record, _) = entry {
                if case .command(let newest, let count)? = folded.last, let last = oldest,
                   newest.command == record.command, newest.status == record.status,
                   last.timeIntervalSince(record.executedAt) <= 600 {
                    folded[folded.count - 1] = .command(newest, count: count + 1)
                } else {
                    folded.append(entry)
                }
                oldest = record.executedAt
            } else {
                folded.append(entry)
            }
        }
        return folded
    }
}

/// The three things the Log is opened for: what happened, how it develops, and what to hand over.
enum LogPage: String, CaseIterable, Sendable {
    case timeline, trends, reports

    var title: String {
        switch self {
        case .timeline: L10n.text("Timeline")
        case .trends: L10n.text("Trends")
        case .reports: L10n.text("Reports")
        }
    }

    static func holding(_ sectionID: String) -> LogPage {
        switch sectionID {
        case "overview", "timeline", "trips", "charging-sessions", "charging-curve", "activity", "warnings", "automations":
            .timeline
        case "month", "reports", "monthly-mileage", "year-review", "limits": .reports
        default: .trends
        }
    }
}
