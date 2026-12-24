import Foundation
@testable import HisingenSupport

struct MonthlyDemandPeaks: Sendable {
    enum Rule: String, CaseIterable, Identifiable, Sendable {
        case allHours, distinctDays, halfNight

        var id: Self { self }

        var label: String {
            switch self {
            case .allHours: L10n.text("Any hour")
            case .distinctDays: L10n.text("One peak per day")
            case .halfNight: L10n.text("One peak per day, half weight at night")
            }
        }

        func weight(hour: Int) -> Double {
            self == .halfNight && (hour >= 22 || hour < 6) ? 0.5 : 1
        }
    }

    struct Hour: Identifiable, Sendable {
        let start: Date
        let kw: Double
        var id: Date { start }
    }

    let topThree: [Hour]
    /// The current month's completed hours, unweighted, for tariffs that weigh them their own way.
    let monthHours: [Hour]
    let hourlyBaselineKw: [Int: Double]
    let calendar: Calendar

    init(hours: [TibberConsumptionHour], rule: Rule, now: Date,
         calendar: Calendar = MarketCalendar.stockholm) {
        self.calendar = calendar
        let valid = Self.completedHours(hours, now: now, calendar: calendar)
        let month = calendar.dateInterval(of: .month, for: now)
        var usedDays: Set<Date> = []
        let monthHours = valid.filter { reading in
            month?.contains(reading.start) == true
        }
        self.monthHours = monthHours.sorted { $0.start < $1.start }
        let weighted: [Hour] = monthHours.map { reading in
            let hour = calendar.component(.hour, from: reading.start)
            return Hour(start: reading.start, kw: reading.kw * rule.weight(hour: hour))
        }
        let ranked = weighted.sorted { left, right in
            if left.kw == right.kw { return left.start < right.start }
            return left.kw > right.kw
        }
        topThree = Array(ranked.filter {
            rule == .allHours || usedDays.insert(calendar.startOfDay(for: $0.start)).inserted
        }.prefix(3))

        let recentStart = calendar.date(byAdding: .day, value: -14, to: now) ?? now
        let recent = valid.filter { $0.start >= recentStart }
        let groups = Dictionary(grouping: recent) { calendar.component(.hour, from: $0.start) }
        hourlyBaselineKw = groups.compactMapValues { readings in
            let days = Set(readings.map { calendar.startOfDay(for: $0.start) })
            guard days.count >= 3 else { return nil }
            let ordered = readings.map(\.kw).sorted()
            return ordered[Int((Double(ordered.count - 1) * 0.75).rounded(.up))]
        }
    }

    private static func completedHours(_ hours: [TibberConsumptionHour], now: Date, calendar: Calendar) -> [Hour] {
        var unique: [Date: Double] = [:]
        for reading in hours {
            guard reading.end <= now, reading.end.timeIntervalSince(reading.start) == 3_600,
                  calendar.dateInterval(of: .hour, for: reading.start)?.start == reading.start,
                  reading.kwh.isFinite, reading.kwh >= 0 else { continue }
            unique[reading.start] = max(unique[reading.start] ?? 0, reading.kwh)
        }
        return unique.map { Hour(start: $0.key, kw: $0.value) }
    }

    func fits(_ window: DateInterval, chargerKw: Double, capKw: Double) -> Bool {
        guard var hour = calendar.dateInterval(of: .hour, for: window.start) else { return false }
        while hour.start < window.end {
            let chargingSeconds = min(hour.end, window.end).timeIntervalSince(max(hour.start, window.start))
            guard let baseline = hourlyBaselineKw[calendar.component(.hour, from: hour.start)],
                  baseline + chargerKw * chargingSeconds / hour.duration <= capKw else { return false }
            guard let next = calendar.dateInterval(of: .hour, for: hour.end), next.start > hour.start else {
                return false
            }
            hour = next
        }
        return true
    }
}
