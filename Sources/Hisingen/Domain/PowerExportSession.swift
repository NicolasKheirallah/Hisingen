import Foundation

/// One stretch in which the car reported power leaving the battery (vehicle to load or home),
/// read from the stored battery levels.
struct PowerExportSession: Equatable, Sendable, Identifiable {
    let start: Date
    let end: Date
    let startPercent: Double
    let endPercent: Double

    var id: Date { start }
    /// Battery points used. The car reports no exported energy, so any kWh figure is an estimate.
    var usedPercent: Double { max(0, startPercent - endPercent) }

    /// Readings further apart than this are not joined: the car may have stopped in between.
    static let maximumGap: TimeInterval = 45 * 60

    static func sessions(from levels: [VehicleMetricRecord]) -> [PowerExportSession] {
        var result: [PowerExportSession] = []
        var first: VehicleMetricRecord?
        var last: VehicleMetricRecord?
        func close(with following: VehicleMetricRecord?) {
            guard let start = first, var end = last else { return }
            // The first reading after the export carries the level it ended on.
            if let following, following.timestamp.timeIntervalSince(end.timestamp) <= maximumGap,
               let level = following.value, level <= (end.value ?? level) {
                end = following
            }
            if end.timestamp > start.timestamp, let from = start.value, let to = end.value {
                result.append(PowerExportSession(start: start.timestamp, end: end.timestamp,
                                                 startPercent: from, endPercent: to))
            }
            first = nil
            last = nil
        }
        for record in levels {
            if record.text == "exporting" {
                if let previous = last, record.timestamp.timeIntervalSince(previous.timestamp) > maximumGap {
                    close(with: nil)
                }
                if first == nil { first = record }
                last = record
            } else {
                close(with: record)
            }
        }
        close(with: nil)
        return result
    }
}
