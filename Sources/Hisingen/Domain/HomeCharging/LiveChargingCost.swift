import Foundation

/// Prices increases in the charger's session meter. It is reset between connections and does not
/// write a second copy of the session into charging history.
struct LiveChargingCost {
    struct Estimate: Equatable {
        let amount: Double
        let currency: String
        let coversSession: Bool
        let savings: Double?
    }

    private(set) var sessionID = UUID()
    private var lastDisconnectedAt: Date?
    private var connectedAt: Date?
    private var previousEnergy: HomeChargerReading<Double>?
    private var continuousFromZero = false
    private var intervals: [HomeEnergyInterval] = []

    var priceStart: Date? { intervals.first.map { connectedAt ?? $0.start } }

    mutating func observe(_ telemetry: HomeChargerTelemetry, now: Date) {
        guard let status = telemetry.status, status.timestamp <= now, telemetry.isFresh(telemetry.status, now: now),
              let connected = status.value.cableState else { return }
        if !connected {
            if previousEnergy != nil || connectedAt != nil { resetSession() }
            lastDisconnectedAt = status.timestamp
            return
        }
        if let disconnected = lastDisconnectedAt {
            let plug = status.timestamp
            let gap = plug.timeIntervalSince(disconnected)
            if (0...HomeChargerTelemetry.defaultStaleAfter).contains(gap) { connectedAt = plug }
            lastDisconnectedAt = nil
        }
        if status.value == .finished {
            if previousEnergy != nil || connectedAt != nil { resetSession() }
            return
        }
        guard let reading = telemetry.sessionEnergyKwh, reading.value.isFinite, reading.value >= 0,
              reading.timestamp <= now, telemetry.isFresh(reading, now: now),
              connectedAt.map({ reading.timestamp >= $0 }) ?? true else { return }
        guard let previous = previousEnergy else {
            if reading.value != 0 {
                guard case .charging = telemetry.activity(now: now) else { return }
            }
            previousEnergy = reading
            continuousFromZero = reading.value == 0
            return
        }
        guard reading.timestamp > previous.timestamp else { return }
        if reading.value < previous.value {
            resetSession()
            continuousFromZero = reading.value == 0
        } else if reading.timestamp.timeIntervalSince(previous.timestamp) > HomeChargerTelemetry.defaultStaleAfter {
            continuousFromZero = false
        } else if reading.value > previous.value {
            intervals.append(HomeEnergyInterval(start: previous.timestamp, end: reading.timestamp, kwh: reading.value - previous.value))
            if intervals.count > 1_440 {
                intervals.removeFirst()
                continuousFromZero = false
            }
        }
        previousEnergy = reading
    }

    private mutating func resetSession() {
        sessionID = UUID()
        connectedAt = nil
        previousEnergy = nil
        continuousFromZero = false
        intervals.removeAll()
    }

    func estimate(prices: SessionPriceSeries?, fixedRate: Double?, fixedCurrency: String) -> Estimate? {
        guard !intervals.isEmpty else { return nil }
        if let prices, let currency = chargingCurrency(prices.currency) {
            let slots = prices.slots.sorted { $0.start < $1.start }
            let amounts = intervals.compactMap { interval in
                Self.price(interval, using: slots)
            }
            guard !amounts.isEmpty else { return nil }
            let cost = amounts.reduce(0, +)
            let coversSession = continuousFromZero && amounts.count == intervals.count
            let difference = coversSession ? immediateCost(using: slots).map { $0 - cost } : nil
            guard cost.isFinite else { return nil }
            return Estimate(amount: cost, currency: currency, coversSession: coversSession,
                            savings: difference.flatMap { $0.isFinite ? $0 : nil })
        }
        guard let fixedRate, fixedRate.isFinite, fixedRate >= 0,
              let currency = chargingCurrency(fixedCurrency) else { return nil }
        let energy = intervals.reduce(0) { $0 + $1.kwh }
        let cost = energy * fixedRate
        guard cost.isFinite else { return nil }
        return Estimate(amount: cost, currency: currency, coversSession: continuousFromZero, savings: nil)
    }

    private func immediateCost(using slots: [HomePricePoint]) -> Double? {
        guard var cursor = connectedAt, let first = intervals.first, cursor <= first.start else { return nil }
        var cost = 0.0
        for interval in intervals {
            let end = cursor.addingTimeInterval(interval.end.timeIntervalSince(interval.start))
            guard let amount = Self.price(HomeEnergyInterval(start: cursor, end: end, kwh: interval.kwh),
                                          using: slots) else { return nil }
            cost += amount
            cursor = end
        }
        return cost
    }

    private static func price(_ interval: HomeEnergyInterval, using slots: [HomePricePoint]) -> Double? {
        let duration = interval.end.timeIntervalSince(interval.start)
        guard duration > 0 else { return nil }
        var cursor = interval.start
        var weighted = 0.0
        for slot in slots where slot.end > cursor && slot.start < interval.end {
            guard slot.start <= cursor, slot.pricePerKwh.isFinite else { return nil }
            let end = min(interval.end, slot.end)
            weighted += end.timeIntervalSince(cursor) * slot.pricePerKwh
            cursor = end
            if cursor == interval.end { return interval.kwh * weighted / duration }
        }
        return nil
    }
}
