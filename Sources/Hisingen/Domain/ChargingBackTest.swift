import Foundation

/// What the planner would have done for past charging sessions, using only the prices that were
/// published when each one started. It reads history and prices and writes nothing.
struct ChargingBackTest: Equatable, Sendable {
    struct Session: Equatable, Sendable {
        var start: Date
        var end: Date
        var energyKwh: Double
    }

    var compared = 0
    /// Cost of the sessions as they happened, and of the planned windows for the same energy.
    var actualCost = 0.0
    var plannedCost = 0.0
    var withoutPrices = 0
    var withoutEnergy = 0
    /// The energy did not fit between plugging in and the departure.
    var tooShort = 0
    var firstWithoutPrices: Date?
    var lastWithoutPrices: Date?

    /// Day-ahead prices for tomorrow are published in the early afternoon.
    static let publicationHour = 13

    static func knownPriceEnd(at date: Date, calendar: Calendar) -> Date? {
        let days = calendar.component(.hour, from: date) >= publicationHour ? 2 : 1
        return calendar.date(byAdding: .day, value: days, to: calendar.startOfDay(for: date))
    }

    /// Mean price over `windows`, weighted by time; `nil` when any part has no price.
    static func meanPrice(_ prices: [ElectricityPricePoint], over windows: [DateInterval]) -> Double? {
        var seconds = 0.0
        var weighted = 0.0
        for window in windows {
            var covered = 0.0
            for point in prices where point.endDate > window.start && point.startDate < window.end {
                let overlap = min(point.endDate, window.end).timeIntervalSince(max(point.startDate, window.start))
                covered += overlap
                weighted += overlap * point.sekPerKwh
            }
            guard covered >= window.duration - 60 else { return nil }
            seconds += covered
        }
        return seconds > 0 ? weighted / seconds : nil
    }

    static func run(sessions: [Session], prices: [ElectricityPricePoint], readyByMinute: Int,
                    chargerPowerKw: Double, calendar: Calendar = .current) -> ChargingBackTest {
        var result = ChargingBackTest()
        for session in sessions.sorted(by: { $0.start < $1.start }) {
            guard session.energyKwh > 0.5, session.end > session.start, chargerPowerKw > 0 else {
                result.withoutEnergy += 1
                continue
            }
            func missingPrices() {
                result.withoutPrices += 1
                result.firstWithoutPrices = result.firstWithoutPrices ?? session.start
                result.lastWithoutPrices = session.start
            }
            guard let actual = meanPrice(prices, over: [DateInterval(start: session.start, end: session.end)]),
                  let horizon = knownPriceEnd(at: session.start, calendar: calendar),
                  let departure = calendar.nextDate(after: session.start,
                      matching: DateComponents(hour: readyByMinute / 60, minute: readyByMinute % 60),
                      matchingPolicy: .nextTime) else {
                missingPrices()
                continue
            }
            let deadline = min(departure, horizon)
            let duration = session.energyKwh / chargerPowerKw * 3_600
            guard deadline.timeIntervalSince(session.start) >= duration else {
                result.tooShort += 1
                continue
            }
            let known = prices.filter { $0.startDate < horizon && $0.endDate > session.start }
            guard case let .available(window) = ChargingPlanner.cheapestWindow(
                    prices: known, within: DateInterval(start: session.start, end: deadline), duration: duration,
                    canSchedule: { _ in true }),
                  let planned = meanPrice(known, over: [window]) else {
                missingPrices()
                continue
            }
            result.compared += 1
            result.actualCost += actual * session.energyKwh
            result.plannedCost += planned * session.energyKwh
        }
        return result
    }
}
