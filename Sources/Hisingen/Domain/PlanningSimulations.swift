import Foundation

/// A read-only split of one supply between two cars. It sends nothing.
enum SharedSupply {
    struct Car: Equatable, Sendable {
        var energyKwh: Double
        var deadline: Date
        var maximumKw: Double
    }

    struct Result: Equatable, Sendable {
        /// When the car has its energy, or `nil` when it does not get it in time.
        var finish: Date?
        var shortfallKwh: Double
        /// The first moment this car draws power.
        var start: Date?
    }

    static let step: TimeInterval = 900
    /// An AC charger cannot go below this.
    static let minimumKw = 1.4

    /// `sharedPlug` charges one car at a time, earliest departure first, and the cable is moved by hand.
    static func simulate(_ cars: [Car], supplyKw: Double, sharedPlug: Bool, now: Date) -> [Result]? {
        guard supplyKw.isFinite, supplyKw > 0, !cars.isEmpty,
              cars.allSatisfy({ $0.energyKwh >= 0 && $0.energyKwh.isFinite && $0.maximumKw > 0
                  && $0.deadline > now && $0.deadline.timeIntervalSince(now) <= 72 * 3_600 }) else { return nil }
        var left = cars.map(\.energyKwh)
        var results = cars.map { _ in Result(finish: nil, shortfallKwh: 0, start: nil) }
        for index in cars.indices where left[index] <= 0.001 { results[index].finish = now }
        var time = now
        let last = cars.map(\.deadline).max() ?? now
        var plugged: Int?
        while time < last {
            var waiting = cars.indices.filter { left[$0] > 0.001 && time < cars[$0].deadline }
            if sharedPlug {
                if plugged.map({ !waiting.contains($0) }) ?? true {
                    plugged = waiting.min { cars[$0].deadline < cars[$1].deadline }
                }
                waiting = plugged.map { [$0] } ?? []
            } else {
                waiting.sort { laxity(cars[$0], left: left[$0], at: time) < laxity(cars[$1], left: left[$1], at: time) }
            }
            var available = supplyKw
            for index in waiting {
                let hours = min(step, cars[index].deadline.timeIntervalSince(time)) / 3_600
                let power = min(cars[index].maximumKw, available, left[index] / hours)
                guard power > 0, power >= min(minimumKw, left[index] / hours) else { continue }
                available -= power
                if results[index].start == nil { results[index].start = time }
                left[index] -= power * hours
                if left[index] <= 0.001 {
                    results[index].finish = time.addingTimeInterval(hours * 3_600)
                }
            }
            time = time.addingTimeInterval(step)
        }
        for index in cars.indices { results[index].shortfallKwh = max(0, left[index] <= 0.001 ? 0 : left[index]) }
        return results
    }

    private static func laxity(_ car: Car, left: Double, at time: Date) -> TimeInterval {
        car.deadline.timeIntervalSince(time) - left / car.maximumKw * 3_600
    }
}

/// The same forecast period with and without solar panels and a home battery. Read only.
enum StorageTrial {
    struct Hour: Equatable, Sendable {
        var start: Date
        var solarKw: Double
        var houseKw: Double
        var carKw: Double
        var pricePerKwh: Double?
    }

    struct Battery: Equatable, Sendable {
        var capacityKwh: Double
        /// Never discharged below this share.
        var reservePercent: Double
        var powerKw: Double
    }

    enum Scenario: CaseIterable, Sendable { case neither, solar, storage, both }

    struct Outcome: Equatable, Sendable {
        var scenario: Scenario
        var gridKwh: Double
        /// `nil` when an hour has no price.
        var cost: Double?
        /// Load the import budget and the battery could not serve.
        var unmetKwh: Double
        /// The share of house and car load that was served.
        var coverage: Double
    }

    /// Charging efficiency of the battery, one disclosed assumption.
    static let efficiency = 0.9

    static func run(_ hours: [Hour], battery: Battery, importBudgetKw: Double) -> [Outcome] {
        guard !hours.isEmpty, importBudgetKw >= 0, battery.capacityKwh >= 0, battery.powerKw >= 0,
              (0...100).contains(battery.reservePercent) else { return [] }
        let prices = hours.compactMap(\.pricePerKwh).sorted()
        let median = prices.isEmpty ? nil : prices[prices.count / 2]
        let reserve = battery.capacityKwh * battery.reservePercent / 100
        return Scenario.allCases.map { scenario in
            let hasSolar = scenario == .solar || scenario == .both
            let hasStorage = scenario == .storage || scenario == .both
            var stored = reserve
            var grid = 0.0, unmet = 0.0, cost = 0.0, load = 0.0
            for hour in hours {
                let demand = max(0, hour.houseKw) + max(0, hour.carKw)
                load += demand
                let solar = hasSolar ? max(0, hour.solarKw) : 0
                var deficit = max(0, demand - solar)
                let cheap = hour.pricePerKwh.flatMap { price in median.map { price < $0 } } ?? false
                var charged = 0.0
                if hasStorage {
                    charged = min(battery.powerKw, max(0, solar - demand), (battery.capacityKwh - stored) / efficiency)
                    stored += charged * efficiency
                    var out = cheap ? 0 : min(battery.powerKw, deficit, stored - reserve)
                    out += min(max(0, deficit - out - importBudgetKw), battery.powerKw - out, stored - reserve - out)
                    stored -= out
                    deficit -= out
                }
                let used = min(importBudgetKw, deficit)
                unmet += deficit - used
                var bought = used
                if hasStorage, cheap {
                    let extra = min(importBudgetKw - used, battery.powerKw - charged, (battery.capacityKwh - stored) / efficiency)
                    if extra > 0 {
                        stored += extra * efficiency
                        bought += extra
                    }
                }
                grid += bought
                cost += bought * (hour.pricePerKwh ?? 0)
            }
            return Outcome(scenario: scenario, gridKwh: grid, cost: prices.count == hours.count ? cost : nil,
                           unmetKwh: unmet, coverage: load > 0 ? (load - unmet) / load : 1)
        }
    }
}

/// An estimate of a day without published prices, from the same hours of earlier days. It is never a
/// contracted price, and it says how far it has been off.
struct PriceEstimate: Equatable, Sendable {
    struct Hour: Equatable, Sendable {
        var start: Date
        var pricePerKwh: Double
    }

    static let minimumDays = 5
    static let usedDays = 7

    let hours: [Hour]
    /// The days behind the estimate.
    let days: Int
    /// Mean absolute difference between earlier estimates and the prices later published.
    let meanError: Double?
    let testedDays: Int

    static func estimate(_ points: [ElectricityPricePoint], calendar: Calendar) -> PriceEstimate? {
        var sums: [Date: [Int: (total: Double, seconds: Double)]] = [:]
        for point in points where point.sekPerKwh.isFinite && point.endDate > point.startDate {
            let day = calendar.startOfDay(for: point.startDate)
            let hour = calendar.component(.hour, from: point.startDate)
            let seconds = point.endDate.timeIntervalSince(point.startDate)
            let previous = sums[day]?[hour] ?? (0, 0)
            sums[day, default: [:]][hour] = (previous.total + point.sekPerKwh * seconds, previous.seconds + seconds)
        }
        // A day with missing hours would skew the hours it has.
        let complete = sums.filter { $0.value.count >= 23 }
            .mapValues { $0.mapValues { $0.total / $0.seconds } }
        let days = complete.keys.sorted()
        guard days.count >= minimumDays, let lastDay = days.last,
              let target = calendar.date(byAdding: .day, value: 1, to: lastDay) else { return nil }

        func mean(_ hour: Int, over earlier: ArraySlice<Date>) -> Double? {
            let values = earlier.compactMap { complete[$0]?[hour] }
            return values.isEmpty ? nil : values.reduce(0, +) / Double(values.count)
        }
        var errors: [Double] = []
        var tested = 0
        for index in days.indices where index >= minimumDays {
            let earlier = days[max(0, index - usedDays)..<index]
            let differences = (complete[days[index]] ?? [:]).compactMap { hour, actual in
                mean(hour, over: earlier).map { abs($0 - actual) }
            }
            guard !differences.isEmpty else { continue }
            errors += differences
            tested += 1
        }
        let basis = days.suffix(usedDays)
        let hours = (0..<24).compactMap { hour -> Hour? in
            guard let price = mean(hour, over: basis),
                  let start = calendar.date(bySettingHour: hour, minute: 0, second: 0, of: target) else { return nil }
            return Hour(start: start, pricePerKwh: price)
        }
        guard !hours.isEmpty else { return nil }
        return PriceEstimate(hours: hours, days: basis.count,
                            meanError: errors.isEmpty ? nil : errors.reduce(0, +) / Double(errors.count),
                            testedDays: tested)
    }

    /// The cheapest run of `length` whole hours on the estimated day.
    func cheapest(hours length: Int) -> (start: Date, end: Date, average: Double)? {
        guard length > 0, length <= hours.count else { return nil }
        var best: (start: Date, end: Date, average: Double)?
        for first in 0...(hours.count - length) {
            let run = hours[first..<(first + length)]
            let average = run.reduce(0) { $0 + $1.pricePerKwh } / Double(length)
            if average < (best?.average ?? .infinity), let start = run.first?.start, let end = run.last?.start {
                best = (start, end.addingTimeInterval(3_600), average)
            }
        }
        return best
    }
}
