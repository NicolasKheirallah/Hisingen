import Foundation

struct ChargingBenchmark: Sendable {
    enum Source: Int, CaseIterable, Sendable {
        case charger, receipt, vehicle
    }

    struct Sample: Sendable {
        var count = 0
        var energy = 0.0
        var pricedCount = 0
        var pricedEnergy = 0.0
        var cost = 0.0
        var currency: String?
        var mixedCurrencies = false
        var averageRate: Double? {
            guard !mixedCurrencies, pricedEnergy > 0, cost.isFinite else { return nil }
            return cost / pricedEnergy
        }
    }

    private(set) var samples: [ChargingSessionPlace: [Source: Sample]] = [:]

    init(sessions: [HistoricalChargingSession], policy: ElectricityRatePolicy) {
        for session in sessions where session.lifecycleState == .completed {
            let source: Source
            let energy: Double
            if let meter = session.wallbox {
                source = .charger
                energy = meter.energyKwh
            } else {
                source = session.energySource == .manualEntry ? .receipt : .vehicle
                energy = session.energyDeliveredKwh
            }
            guard energy.isFinite, energy > 0 else { continue }
            var sample = samples[session.place]?[source] ?? Sample()
            sample.count += 1
            sample.energy += energy
            let cost = session.recordedCostAndCurrency(policy: policy, fallbackCurrency: nil)
            let metered = source == .charger && session.manualCost == nil
            let code = (metered ? session.wallbox?.currency : session.currencySymbol)?
                .trimmingCharacters(in: .whitespacesAndNewlines)
            // Never divide a battery-side cost by wall energy or combine distinct currencies sharing a symbol.
            if let code, !code.isEmpty, let cost, cost.amount.isFinite,
               !metered || session.wallbox?.cost != nil {
                if let previous = sample.currency, previous != code { sample.mixedCurrencies = true }
                sample.currency = code
                sample.pricedCount += 1
                sample.pricedEnergy += energy
                sample.cost += cost.amount
            }
            samples[session.place, default: [:]][source] = sample
        }
    }
}
