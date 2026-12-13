import Foundation

struct DepartureScenario: Equatable, Sendable {
    struct SolarInput: Sendable {
        let forecast: SolarForecast
        let array: SolarArray

        func fraction(_ window: DateInterval, power: Double, energy: Double) -> Double? {
            SolarCoverage.fraction(forecast: forecast, array: array, window: window,
                                   chargerKw: power, energyKwh: energy)
        }
    }

    struct Option: Equatable, Sendable {
        let window: DateInterval
        let cost: Double?
        let solarFraction: Double?
    }

    let requiredKwh: Double
    let immediate: Option?
    let cheapest: Option?
    let mostSolar: Option?
    let latest: Option?
    let reachablePercent: Double?
    let estimatedRangeKm: Int?

    var savings: Double? {
        guard let baseline = immediate?.cost, let best = cheapest?.cost else { return nil }
        return max(0, baseline - best)
    }

    static func calculate(
        now: Date, departure: Date, battery: Double, rangeKm: Int?, target: Int,
        capacityKwh: Double, powerKw: Double, prices: [ElectricityPricePoint],
        solar: SolarInput? = nil,
        fits: (DateInterval) -> Bool = { _ in true }
    ) -> Self? {
        let available = departure.timeIntervalSince(now)
        guard available.isFinite, available > 0, (0...100).contains(battery), (1...100).contains(target),
              capacityKwh.isFinite, capacityKwh > 0, powerKw.isFinite, powerKw > 0 else { return nil }
        let needed = ChargingPlannerSupport.neededEnergyKwh(
            batteryPercentage: battery, targetPercentage: target, usableCapacityKwh: capacityKwh)
        let duration = needed / powerKw * 3600
        guard duration.isFinite else { return nil }
        let run = min(duration, available)
        let slots = prices.filter { $0.endDate > now && $0.startDate < departure }
            .sorted { $0.startDate < $1.startDate }

        func option(start: Date) -> Option? {
            guard duration > 0, duration <= available else { return nil }
            let window = DateInterval(start: start, duration: duration)
            guard start >= now, window.end <= departure, fits(window) else { return nil }
            return Option(window: window, cost: cost(window, powerKw: powerKw, ordered: slots),
                          solarFraction: solar?.fraction(window, power: powerKw, energy: needed))
        }

        let immediate = option(start: now)
        let latest = option(start: departure.addingTimeInterval(-duration))
        var best: Option?
        var sunniest: Option?
        let horizon = DateInterval(start: now, end: departure)
        let priced = cost(horizon, powerKw: powerKw, ordered: slots) != nil
        let forecasted = solar?.fraction(horizon, power: powerKw, energy: needed) != nil
        if duration > 0, duration <= available, priced || forecasted {
            // Either edge of a run can cross a price or production boundary.
            var starts: Set<Date> = [now, departure.addingTimeInterval(-duration)]
            for slot in slots {
                starts.insert(slot.startDate)
                starts.insert(slot.endDate.addingTimeInterval(-duration))
            }
            if forecasted, let solar {
                for point in solar.forecast.points {
                    starts.insert(point.start)
                    starts.insert(point.end.addingTimeInterval(-duration))
                }
            }
            for start in starts.sorted() {
                guard let candidate = option(start: start) else { continue }
                if priced, let cost = candidate.cost, cost < (best?.cost ?? .infinity) - 0.000001 {
                    best = candidate
                }
                guard forecasted, let share = candidate.solarFraction, share > 0 else { continue }
                let previous = sunniest?.solarFraction ?? 0
                let cheaper = (candidate.cost ?? .infinity) < (sunniest?.cost ?? .infinity) - 0.000001
                if sunniest == nil || share > previous + 1e-9 || (abs(share - previous) <= 1e-9 && cheaper) {
                    sunniest = candidate
                }
            }
        }

        let reachable: Double?
        if duration == 0 {
            reachable = battery
        } else if duration <= available {
            reachable = immediate != nil || latest != nil || best != nil || sunniest != nil ? Double(target) : nil
        } else if fits(DateInterval(start: now, duration: run)) {
            reachable = battery + (Double(target) - battery) * run / duration
        } else {
            reachable = nil
        }
        let range = rangeKm.flatMap { value -> Int? in
            guard let reachable, battery >= 10, value > 0 else { return nil }
            return Int(exactly: (Double(value) * reachable / battery).rounded())
        }
        return Self(requiredKwh: needed, immediate: immediate, cheapest: best, mostSolar: sunniest, latest: latest,
                    reachablePercent: reachable, estimatedRangeKm: range)
    }

    private static func cost(_ window: DateInterval, powerKw: Double, ordered: [ElectricityPricePoint]) -> Double? {
        var cursor = window.start
        var total = 0.0
        for slot in ordered where slot.endDate > window.start && slot.startDate < window.end {
            let start = max(window.start, slot.startDate)
            let end = min(window.end, slot.endDate)
            guard start == cursor, end > start, slot.sekPerKwh.isFinite else { return nil }
            total += end.timeIntervalSince(start) / 3600 * powerKw * slot.sekPerKwh
            cursor = end
        }
        return cursor == window.end && total.isFinite ? total : nil
    }
}
