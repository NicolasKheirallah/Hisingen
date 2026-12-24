import Foundation

/// What the reader asks of the planner besides the lowest price.
struct ChargingPlanRules: Equatable, Sendable {
    /// Charging must be done by this moment.
    var readyBy: Date?
    /// The battery level that is charged to at once, whatever the price. Zero is off.
    var minimumPercentage = 0
    /// Charging may stop and start again to use separate cheap hours.
    var splitsWindows = false
    /// The household cap wins over `readyBy` and the minimum charge. Off keeps the ready-by time first.
    var capIsStrict = false
    /// The forecast at departure is below freezing, so a window that finishes near it is preferred.
    var finishesLate = false

    func preferringLateFinish(if enabled: Bool, weather: VehicleWeather?) -> ChargingPlanRules {
        guard enabled, let readyBy,
              let hour = weather?.hourlyTemperatures?.last(where: { $0.time <= readyBy }),
              readyBy.timeIntervalSince(hour.time) < 3_600 else { return self }
        var rules = self
        rules.finishesLate = hour.temperatureCelsius <= 0
        return rules
    }

    /// The departure within the next day. `weekdays` overrides `daily` for the weekday the departure
    /// falls on (1 is Sunday); a negative minute means that day has none.
    static func nextReadyBy(daily minute: Int?, weekdays: [Int: Int], after now: Date,
                            calendar: Calendar = .current) -> Date? {
        guard let minute else { return nil }
        guard !weekdays.isEmpty else { return nextReadyBy(minuteOfDay: minute, after: now, calendar: calendar) }
        let today = calendar.startOfDay(for: now)
        for offset in 0...1 {
            guard let day = calendar.date(byAdding: .day, value: offset, to: today) else { continue }
            let chosen = weekdays[calendar.component(.weekday, from: day)] ?? minute
            guard (0..<1_440).contains(chosen),
                  let departure = calendar.date(bySettingHour: chosen / 60, minute: chosen % 60, second: 0, of: day),
                  departure > now, departure.timeIntervalSince(now) <= 24 * 3_600 else { continue }
            return departure
        }
        return nil
    }

    /// The next time the clock shows `minuteOfDay`, in the reader's own time zone.
    static func nextReadyBy(minuteOfDay: Int, after now: Date, calendar: Calendar = .current) -> Date? {
        guard (0..<1_440).contains(minuteOfDay) else { return nil }
        return calendar.nextDate(after: now, matching: DateComponents(hour: minuteOfDay / 60, minute: minuteOfDay % 60, second: 0),
                                 matchingPolicy: .nextTime)
    }
}

/// A plan under `ChargingPlanRules`, shared by the planner card and the background controller so both
/// show and act on the same windows.
struct SmartChargingPlan: Equatable, Sendable {
    enum Reason: Equatable, Sendable {
        case cheapest
        /// The battery is under the reader's minimum, so this charges now.
        case minimumCharge
        /// No priced window finishes in time, so this is the latest start that still does.
        case readyBy
        /// The strict household cap leaves too little time, so this charges as much as the cap allows.
        case capLimited
        /// Freezing forecast, so this finishes close to the departure instead of at the cheapest time.
        case coldMorning
    }

    /// The whole plan. `chargingWindows` lists its parts when it has more than one.
    var plan: ChargingPlan
    var reason: Reason
    /// What finishing late costs over the cheapest window, when it was chosen for the cold.
    var extraCost = 0.0

    /// The part to act on first, as a plan of its own.
    var next: ChargingPlan {
        guard let window = plan.windows.first else { return plan }
        var part = plan
        part.start = window.start
        part.end = window.end
        part.hours = window.duration / 3_600
        part.windows = []
        return part
    }
}

/// What the strict household cap costs: the energy that will be missing at the ready-by time.
struct CapShortfall: Equatable, Sendable {
    var shortfallKwh: Double
    /// When the whole charge could be done under the cap, or `nil` when the meter data shows no such time.
    var earliestFinish: Date?
}

extension ChargingPlan {
    /// The stretches the car charges in, earliest first.
    var chargingWindows: [DateInterval] {
        windows.isEmpty ? [DateInterval(start: start, end: max(start, end))] : windows
    }
}

extension ChargingPlanner {
    /// How finely a split plan can place its hours, and the most and shortest pieces it may have. Each
    /// extra piece sends the car a stop and a start.
    static let splitStep: TimeInterval = 900
    static let maximumSplitWindows = 3
    static let minimumSplitWindow: TimeInterval = 3_600

    /// `energyKwh` reaches the charge limit; `minimumEnergyKwh` reaches the reader's minimum level and is
    /// zero when the battery is already there. `canSchedule` is the household power limit. The minimum
    /// charge and the ready-by time come before price and before that limit, unless `rules.capIsStrict`.
    /// `addedFee` is what charging in the given windows adds to the monthly power-peak fee, in the price
    /// series' currency. It is added to the energy cost when windows are compared.
    static func smartPlan(
        prices: [ElectricityPricePoint],
        now: Date,
        energyKwh: Double,
        minimumEnergyKwh: Double = 0,
        chargerPowerKw: Double,
        rules: ChargingPlanRules,
        granularity: TimeInterval = 3_600,
        currency: String = "SEK",
        canSchedule: (DateInterval) -> Bool = { _ in true },
        addedFee: (([DateInterval]) -> Double)? = nil
    ) -> SmartChargingPlan? {
        guard energyKwh.isFinite, energyKwh > 0, chargerPowerKw.isFinite, chargerPowerKw > 0 else { return nil }
        let deadline = rules.readyBy.flatMap { $0 > now ? $0 : nil }
        let allowed: (DateInterval) -> Bool = { window in
            (deadline.map { window.end <= $0 } ?? true) && canSchedule(window)
        }
        // What the windows cost in all: the energy at its planned price and any higher peak fee.
        func total(_ plan: ChargingPlan) -> Double {
            plan.averagePrice * energyKwh + (addedFee?(plan.chargingWindows) ?? 0)
        }
        let single = cheapestWindow(prices: prices, now: now, energyKwh: energyKwh, chargerPowerKw: chargerPowerKw,
                                    granularity: granularity, currency: currency, canSchedule: allowed,
                                    surcharge: addedFee.map { fee in { fee([$0]) } })
        var best = single
        if rules.splitsWindows {
            var splits = [splitPlan(prices: prices, now: now, energyKwh: energyKwh, chargerPowerKw: chargerPowerKw,
                                    currency: currency, deadline: deadline, canSchedule: canSchedule)]
            if let addedFee {
                // The split search adds up hourly prices only, so it is also run over the hours that raise no fee.
                splits.append(splitPlan(prices: prices, now: now, energyKwh: energyKwh, chargerPowerKw: chargerPowerKw,
                                        currency: currency, deadline: deadline,
                                        canSchedule: { canSchedule($0) && addedFee([$0]) <= 0 }))
            }
            if let split = splits.compactMap({ $0 }).min(by: { total($0) < total($1) }),
               single.map({ split.windows.count > 1 && (addedFee == nil || total(split) < total($0)) }) ?? true {
                best = split
            }
        }

        func priced(_ plan: ChargingPlan, _ reason: SmartChargingPlan.Reason) -> SmartChargingPlan {
            var plan = plan
            if let addedFee {
                let fee = addedFee(plan.chargingWindows)
                let nowFee = addedFee([DateInterval(start: now, duration: max(splitStep, plan.hours * 3_600))])
                plan.peakFee = fee
                if reason == .cheapest { plan.savings += nowFee - fee }
            }
            return SmartChargingPlan(plan: plan, reason: reason)
        }

        if minimumEnergyKwh > 0, best.map({ $0.start > now }) ?? true {
            let duration = max(splitStep, minimumEnergyKwh / chargerPowerKw * 3_600)
            if !rules.capIsStrict || canSchedule(DateInterval(start: now, duration: duration)) {
                return priced(
                    unpriced(start: now, duration: duration, energyKwh: minimumEnergyKwh, prices: prices, now: now, currency: currency),
                    .minimumCharge)
            }
        }
        if let best, rules.finishesLate, let deadline,
           let late = cheapestWindow(prices: prices, now: now, energyKwh: energyKwh, chargerPowerKw: chargerPowerKw,
                                     granularity: granularity, currency: currency,
                                     canSchedule: { canSchedule($0) && $0.end <= deadline && deadline.timeIntervalSince($0.end) <= 3_600 },
                                     surcharge: addedFee.map { fee in { fee([$0]) } }),
           late.end > best.end {
            var plan = priced(late, .coldMorning)
            plan.extraCost = max(0, total(late) - total(best))
            return plan
        }
        if let best { return priced(best, .cheapest) }
        guard let deadline else { return nil }
        let duration = max(splitStep, energyKwh / chargerPowerKw * 3_600)
        let start = max(now, deadline.addingTimeInterval(-duration))
        if rules.capIsStrict, !canSchedule(DateInterval(start: start, duration: duration)) {
            let windows = cappedRuns(now: now, deadline: deadline, duration: duration,
                                     splits: rules.splitsWindows, canSchedule: canSchedule)
            guard let first = windows.first, let last = windows.last else { return nil }
            let seconds = windows.reduce(0) { $0 + $1.duration }
            var plan = unpriced(start: first.start, duration: seconds, energyKwh: min(energyKwh, seconds / 3_600 * chargerPowerKw),
                                prices: prices, now: now, currency: currency)
            plan.end = last.end
            if windows.count > 1 { plan.windows = windows }
            return priced(plan, .capLimited)
        }
        return priced(
            unpriced(start: start, duration: duration, energyKwh: energyKwh, prices: prices, now: now, currency: currency),
            .readyBy)
    }

    /// The most time the cap leaves before `deadline`: the longest single stretch, or with split charging
    /// the longest stretches together. Never more than `duration`.
    static func cappedRuns(now: Date, deadline: Date, duration: TimeInterval, splits: Bool,
                           canSchedule: (DateInterval) -> Bool) -> [DateInterval] {
        var runs: [DateInterval] = []
        var cursor = now
        let limit = min(deadline, now.addingTimeInterval(72 * 3_600))
        while cursor < limit {
            var end = cursor
            while end < limit, end.timeIntervalSince(cursor) < duration {
                let next = min(nextStep(after: end), limit)
                guard canSchedule(DateInterval(start: cursor, end: next)) else { break }
                end = next
            }
            if end > cursor {
                runs.append(DateInterval(start: cursor, end: end))
                cursor = end
            } else {
                cursor = nextStep(after: cursor)
            }
        }
        var chosen: [DateInterval] = []
        var left = duration
        for run in runs.sorted(by: { $0.duration == $1.duration ? $0.start < $1.start : $0.duration > $1.duration })
            .prefix(splits ? maximumSplitWindows : 1) where left > 0 {
            let used = min(left, run.duration)
            chosen.append(DateInterval(start: run.start, duration: used))
            left -= used
        }
        return chosen.sorted { $0.start < $1.start }
    }

    private static func nextStep(after date: Date) -> Date {
        Date(timeIntervalSince1970: (date.timeIntervalSince1970 / splitStep).rounded(.down) * splitStep + splitStep)
    }

    /// Set only when the strict cap keeps the whole charge from finishing by the ready-by time.
    static func capShortfall(
        now: Date, energyKwh: Double, chargerPowerKw: Double, rules: ChargingPlanRules,
        canSchedule: (DateInterval) -> Bool
    ) -> CapShortfall? {
        guard rules.capIsStrict, let deadline = rules.readyBy, deadline > now,
              energyKwh.isFinite, energyKwh > 0, chargerPowerKw.isFinite, chargerPowerKw > 0 else { return nil }
        let duration = energyKwh / chargerPowerKw * 3_600
        let runs = cappedRuns(now: now, deadline: deadline, duration: duration,
                              splits: rules.splitsWindows, canSchedule: canSchedule)
        let missing = duration - runs.reduce(0) { $0 + $1.duration }
        guard missing > 1 else { return nil }
        let later = cappedRuns(now: now, deadline: now.addingTimeInterval(72 * 3_600), duration: duration,
                               splits: rules.splitsWindows, canSchedule: canSchedule)
        var finish: Date?
        if rules.splitsWindows {
            if later.reduce(0, { $0 + $1.duration }) >= duration - 1 { finish = later.last?.end }
        } else {
            finish = earliestFinish(after: now, duration: duration, canSchedule: canSchedule)
        }
        return CapShortfall(shortfallKwh: missing / 3_600 * chargerPowerKw, earliestFinish: finish)
    }

    private static func earliestFinish(after now: Date, duration: TimeInterval,
                                       canSchedule: (DateInterval) -> Bool) -> Date? {
        var start = now
        while start < now.addingTimeInterval(72 * 3_600) {
            let window = DateInterval(start: start, duration: duration)
            if canSchedule(window) { return window.end }
            start = nextStep(after: start)
        }
        return nil
    }

    /// A window chosen for its time. Its average covers the priced part, or the current price when none
    /// of it is priced yet, and it claims no saving.
    private static func unpriced(start: Date, duration: TimeInterval, energyKwh: Double,
                                 prices: [ElectricityPricePoint], now: Date, currency: String) -> ChargingPlan {
        let end = start.addingTimeInterval(duration)
        let current = currentPrice(prices: prices, at: now) ?? 0
        return ChargingPlan(start: start, end: end, hours: duration / 3_600, energyKwh: energyKwh,
                            averagePrice: averagePrice(prices, from: start, to: end)?.price ?? current,
                            currentPrice: current, savings: 0, currency: currency)
    }

    private static func averagePrice(_ prices: [ElectricityPricePoint], from start: Date, to end: Date)
        -> (price: Double, covered: TimeInterval)? {
        var cost = 0.0
        var covered = 0.0
        for slot in prices where slot.startDate < end && slot.endDate > start && slot.sekPerKwh.isFinite {
            let seconds = min(end, slot.endDate).timeIntervalSince(max(start, slot.startDate))
            cost += seconds * slot.sekPerKwh
            covered += seconds
        }
        return covered > 0 ? (cost / covered, covered) : nil
    }

    /// The cheapest set of up to `maximumSplitWindows` windows. Works on quarter-hour cells and keeps, for
    /// every number of windows and of charged cells, the cheapest way to get there.
    static func splitPlan(
        prices: [ElectricityPricePoint], now: Date, energyKwh: Double, chargerPowerKw: Double,
        currency: String, deadline: Date?, canSchedule: (DateInterval) -> Bool
    ) -> ChargingPlan? {
        let step = splitStep
        guard let horizon = dataHorizonEnd(prices: prices) else { return nil }
        let limit = min(horizon, deadline ?? horizon, now.addingTimeInterval(48 * 3_600))
        let needed = (energyKwh / chargerPowerKw * 3_600 / step).rounded(.up)
        guard needed.isFinite, needed >= 1, needed * step <= limit.timeIntervalSince(now) + step else { return nil }
        let units = Int(needed)

        struct Cell {
            var start: Date
            var end: Date
            var price: Double?
        }
        var cells: [Cell] = []
        var hourAnswers: [Date: Bool] = [:]
        var cursor = now
        while cursor < limit {
            let boundary = Date(timeIntervalSince1970: (cursor.timeIntervalSince1970 / step).rounded(.down) * step + step)
            let end = min(boundary, limit)
            // The household limit is an hourly average, so a cell is allowed only if its whole hour is.
            let hourStart = Date(timeIntervalSince1970: (cursor.timeIntervalSince1970 / 3_600).rounded(.down) * 3_600)
            let hourFits = hourAnswers[hourStart] ?? canSchedule(DateInterval(start: hourStart, duration: 3_600))
            hourAnswers[hourStart] = hourFits
            let average = averagePrice(prices, from: cursor, to: end)
            let covered = average.map { abs($0.covered - end.timeIntervalSince(cursor)) < 1 } ?? false
            cells.append(Cell(start: cursor, end: end, price: hourFits && covered ? average?.price : nil))
            cursor = end
        }

        let minimumRun = max(1, min(units, Int(minimumSplitWindow / step)))
        let windows = maximumSplitWindows
        let runs = minimumRun + 1
        func index(_ window: Int, _ unit: Int, _ run: Int) -> Int { (window * (units + 1) + unit) * runs + run }
        let size = (windows + 1) * (units + 1) * runs
        // An extra window has to save more than this before it is worth another stop and start.
        let known = cells.compactMap(\.price)
        guard known.count >= units else { return nil }
        let penalty = max(0.000_1, abs(known.reduce(0, +)) / Double(known.count) * Double(units) * 0.01)

        var costs = [Double](repeating: .infinity, count: size)
        costs[index(0, 0, 0)] = 0
        /// The run length each state was reached from; -1 is unreachable.
        var origins = [[Int8]]()
        origins.reserveCapacity(cells.count)
        for (position, cell) in cells.enumerated() {
            var next = [Double](repeating: .infinity, count: size)
            var origin = [Int8](repeating: -1, count: size)
            for window in 0...windows {
                for unit in 0...min(units, position) {
                    for run in 0..<runs {
                        let cost = costs[index(window, unit, run)]
                        guard cost.isFinite else { continue }
                        if run == 0 || run == minimumRun {
                            let idle = index(window, unit, 0)
                            if cost < next[idle] { next[idle] = cost; origin[idle] = Int8(run) }
                        }
                        guard let price = cell.price, unit < units, run > 0 || window < windows else { continue }
                        // The position term settles ties in favour of the earlier cell.
                        let total = cost + price + Double(position) * 1e-9 + (run == 0 && window > 0 ? penalty : 0)
                        let target = index(run == 0 ? window + 1 : window, unit + 1, min(run + 1, minimumRun))
                        if total < next[target] { next[target] = total; origin[target] = Int8(run) }
                    }
                }
            }
            costs = next
            origins.append(origin)
        }

        var bestCost = Double.infinity
        var state = (window: 0, unit: units, run: 0)
        for window in 1...windows {
            for run in [0, minimumRun] where costs[index(window, units, run)] < bestCost {
                bestCost = costs[index(window, units, run)]
                state = (window, units, run)
            }
        }
        guard bestCost.isFinite else { return nil }

        var chosen: [Cell] = []
        for position in cells.indices.reversed() {
            let previous = Int(origins[position][index(state.window, state.unit, state.run)])
            guard previous >= 0 else { return nil }
            if state.run == 0 {
                state.run = previous
            } else {
                chosen.append(cells[position])
                state = (previous == 0 ? state.window - 1 : state.window, state.unit - 1, previous)
            }
        }
        var merged: [DateInterval] = []
        var cost = 0.0
        var seconds = 0.0
        for cell in chosen.reversed() {
            let duration = cell.end.timeIntervalSince(cell.start)
            cost += (cell.price ?? 0) * duration
            seconds += duration
            if let last = merged.last, last.end == cell.start {
                merged[merged.count - 1] = DateInterval(start: last.start, end: cell.end)
            } else {
                merged.append(DateInterval(start: cell.start, end: cell.end))
            }
        }
        guard let first = merged.first, let last = merged.last, seconds > 0 else { return nil }
        let average = cost / seconds
        let current = currentPrice(prices: prices, at: now) ?? average
        return ChargingPlan(start: first.start, end: last.end, hours: seconds / 3_600, energyKwh: energyKwh,
                            averagePrice: average, currentPrice: current, savings: (current - average) * energyKwh,
                            currency: currency, windows: merged)
    }
}
