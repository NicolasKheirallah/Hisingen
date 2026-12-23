import Foundation
@testable import HisingenSupport

/// What charging in given windows adds to a monthly power-peak fee, judged against the month's
/// metered hours and the usual household load at each hour of the day.
struct PeakFeeEstimate: Sendable {
    let tariff: CapacityPeakTariff
    let peaks: MonthlyDemandPeaks
    let chargerKw: Double

    /// `nil` when the meter history does not cover every hour of the day. Comparing windows with and
    /// without a known household load would favour the unknown ones.
    init?(tariff: CapacityPeakTariff?, peaks: MonthlyDemandPeaks?, chargerKw: Double) {
        guard let tariff, tariff.ratePerKw > 0, tariff.topPeaksCount > 0, let peaks,
              (0..<24).allSatisfy({ peaks.hourlyBaselineKw[$0] != nil }),
              chargerKw.isFinite, chargerKw > 0 else { return nil }
        self.tariff = tariff
        self.peaks = peaks
        self.chargerKw = chargerKw
    }

    /// In the tariff's currency. Each month the windows touch is billed on its own peaks.
    func added(by windows: [DateInterval]) -> Double {
        let calendar = peaks.calendar
        var seconds: [Date: TimeInterval] = [:]
        for window in windows {
            var cursor = window.start
            while cursor < window.end {
                guard let hour = calendar.dateInterval(of: .hour, for: cursor), hour.end > cursor else { break }
                seconds[hour.start, default: 0] += min(hour.end, window.end).timeIntervalSince(cursor)
                cursor = hour.end
            }
        }
        let byMonth = Dictionary(grouping: seconds.keys) { calendar.dateInterval(of: .month, for: $0)?.start ?? $0 }
        return byMonth.reduce(0) { total, entry in
            let (month, hours) = entry
            let metered = peaks.monthHours
                .filter { calendar.dateInterval(of: .month, for: $0.start)?.start == month && seconds[$0.start] == nil }
                .map { (date: $0.start, kw: $0.kw) }
            var without = metered
            var with = metered
            for hour in hours {
                let base = peaks.hourlyBaselineKw[calendar.component(.hour, from: hour)] ?? 0
                without.append((hour, base))
                with.append((hour, base + chargerKw * min(1, (seconds[hour] ?? 0) / 3_600)))
            }
            return total + max(0, tariff.monthlyCost(hourlyPeaksKw: with, calendar: calendar)
                               - tariff.monthlyCost(hourlyPeaksKw: without, calendar: calendar))
        }
    }
}
