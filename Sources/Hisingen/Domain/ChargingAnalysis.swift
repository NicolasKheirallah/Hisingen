import Foundation
@testable import HisingenSupport

/// How fast this car has charged at each home charger, per battery band, from its own stored samples.
/// Powers are grid-side, like the planner's: battery gain times the planner's loss factor over time.
struct ChargingSpeedHistory: Equatable, Sendable {
    static let bands: [ClosedRange<Double>] = [0...50, 50...80, 80...100]
    /// Fewer usable sessions than this in a band and the configured power is used.
    static let minimumSessions = 3
    /// The two newest sessions both this far from the older ones means the setup changed.
    static let changeThreshold = 0.3
    /// A longer gap between samples is not counted as charging time.
    static let maximumSampleGap: TimeInterval = 1_800
    static let homeKey = "home"

    struct Band: Equatable, Sendable, Identifiable {
        var id: String { "\(charger)|\(band)" }
        let charger: String
        let band: Int
        let powerKw: Double
        let sessions: Int
        let setupChanged: Bool
        var isUsable: Bool { sessions >= ChargingSpeedHistory.minimumSessions && !setupChanged }
    }

    var bands: [Band] = []
    /// The charger of the newest home session, where the next charge is expected.
    var currentCharger: String?

    static func measure(_ history: [(session: HistoricalChargingSession, samples: [HistoricalChargingSample])],
                        capacityKwh: Double) -> ChargingSpeedHistory {
        guard capacityKwh.isFinite, capacityKwh > 0 else { return ChargingSpeedHistory() }
        var observed: [String: [Int: [(date: Date, kw: Double)]]] = [:]
        var current: (date: Date, key: String)?
        for (session, samples) in history where session.place == .home {
            guard !samples.contains(where: { $0.chargingType.flatMap(ChargingType.init(rawValue:)) == .dc }) else { continue }
            let key = session.wallbox?.chargerID ?? homeKey
            if current.map({ session.startedAt > $0.date }) ?? true { current = (session.startedAt, key) }
            let capacity = session.usableCapacityKwh ?? capacityKwh
            var gain = [Double](repeating: 0, count: Self.bands.count)
            var seconds = gain
            let ordered = samples.sorted { $0.timestamp < $1.timestamp }
            for (first, second) in zip(ordered, ordered.dropFirst()) {
                let elapsed = second.timestamp.timeIntervalSince(first.timestamp)
                guard elapsed > 0, elapsed <= maximumSampleGap, second.soc >= first.soc, first.powerKw != 0 else { continue }
                let rise = second.soc - first.soc
                for (index, band) in Self.bands.enumerated() {
                    if rise > 0 {
                        let part = min(second.soc, band.upperBound) - max(first.soc, band.lowerBound)
                        guard part > 0 else { continue }
                        gain[index] += part
                        seconds[index] += elapsed * part / rise
                    } else if first.soc >= band.lowerBound, first.soc < band.upperBound {
                        seconds[index] += elapsed
                    }
                }
            }
            for index in Self.bands.indices where gain[index] >= 5 && seconds[index] >= 900 {
                let kw = gain[index] / 100 * capacity * ChargingPlannerSupport.chargingLossFactor / (seconds[index] / 3_600)
                observed[key, default: [:]][index, default: []].append((session.startedAt, kw))
            }
        }
        var result = ChargingSpeedHistory(currentCharger: current?.key)
        for (charger, byBand) in observed.sorted(by: { $0.key < $1.key }) {
            for (band, values) in byBand.sorted(by: { $0.key < $1.key }) {
                let ordered = values.sorted { $0.date < $1.date }.map(\.kw)
                var changed = false
                if ordered.count >= 5, let older = median(Array(ordered.dropLast(2))) {
                    let newest = ordered.suffix(2).map { $0 / older - 1 }
                    changed = newest.allSatisfy { $0 > changeThreshold } || newest.allSatisfy { $0 < -changeThreshold }
                }
                guard let power = median(ordered) else { continue }
                result.bands.append(Band(charger: charger, band: band, powerKw: power,
                                         sessions: ordered.count, setupChanged: changed))
            }
        }
        return result
    }

    /// The average power from `battery` to `target` at the expected charger. Bands without enough
    /// sessions count at the configured power. `nil` when no band on the way can be used.
    func powerKw(battery: Double?, target: Int?, configuredKw: Double) -> Double? {
        guard let battery, let target, Double(target) > battery, configuredKw > 0,
              let charger = currentCharger else { return nil }
        var hours = 0.0
        var points = 0.0
        var learned = false
        for (index, band) in Self.bands.enumerated() {
            let part = min(Double(target), band.upperBound) - max(battery, band.lowerBound)
            guard part > 0 else { continue }
            let known = bands.first { $0.charger == charger && $0.band == index && $0.isUsable }
            learned = learned || known != nil
            hours += part / (known?.powerKw ?? configuredKw)
            points += part
        }
        return learned && hours > 0 ? points / hours : nil
    }

    private static func median(_ values: [Double]) -> Double? {
        let sorted = values.sorted()
        guard !sorted.isEmpty else { return nil }
        let middle = sorted.count / 2
        return sorted.count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2
    }
}

/// Wall energy against battery energy for sessions where both cover the same charge.
struct ChargingLossSummary: Equatable, Sendable {
    struct Total: Equatable, Sendable {
        var sessions = 0
        var wallKwh = 0.0
        var batteryKwh = 0.0
        var lossKwh: Double { wallKwh - batteryKwh }
        var share: Double { wallKwh > 0 ? lossKwh / wallKwh : 0 }
    }

    /// Losses above this are a counter or matching fault, not charging.
    static let maximumShare = 0.35
    /// How far the car's session may reach outside the charger's.
    static let tolerance: TimeInterval = 600

    /// The car's own power readings, integrated.
    var measured = Total()
    /// Battery energy derived from the change in battery level.
    var estimated = Total()
    /// Sessions with both counters that do not match and are left out.
    var rejected = 0

    static func summarize(_ sessions: [HistoricalChargingSession]) -> ChargingLossSummary {
        var summary = ChargingLossSummary()
        let shared = Dictionary(grouping: sessions.compactMap(\.wallbox?.sessionKey), by: { $0 }).filter { $0.value.count > 1 }
        for session in sessions {
            guard let wallbox = session.wallbox, let ended = session.endedAt,
                  session.energySource != .wallboxOnly, session.energySource != .manualEntry else { continue }
            guard session.confidence != .low, shared[wallbox.sessionKey] == nil, (wallbox.missingKwh ?? 0) <= 0,
                  let from = wallbox.startedAt, let to = wallbox.endedAt,
                  session.startedAt >= from.addingTimeInterval(-tolerance), ended <= to.addingTimeInterval(tolerance),
                  wallbox.energyKwh.isFinite, session.energyDeliveredKwh.isFinite, session.energyDeliveredKwh > 0,
                  wallbox.energyKwh > session.energyDeliveredKwh,
                  (wallbox.energyKwh - session.energyDeliveredKwh) / wallbox.energyKwh <= maximumShare else {
                summary.rejected += 1
                continue
            }
            var total = session.energySource == .observedPowerIntegration ? summary.measured : summary.estimated
            total.sessions += 1
            total.wallKwh += wallbox.energyKwh
            total.batteryKwh += session.energyDeliveredKwh
            if session.energySource == .observedPowerIntegration { summary.measured = total } else { summary.estimated = total }
        }
        return summary
    }
}
