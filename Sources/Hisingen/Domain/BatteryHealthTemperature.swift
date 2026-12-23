import Foundation

/// State of health restated at 20 °C, learned only from this car's own records. A cold pack
/// reports less range, so an estimate taken in winter reads lower than the battery is.
enum BatteryHealthTemperature {
    static let referenceCelsius = 20.0
    static let minimumSamples = 8
    static let minimumSpreadCelsius = 10.0
    /// Older records are left out, so that ageing is not mistaken for temperature.
    static let window: TimeInterval = 365 * 86_400
    static let matchWindow: TimeInterval = 2 * 3_600

    struct Adjustment: Equatable, Sendable {
        let rawPercent: Double
        let adjustedPercent: Double
        let temperatureCelsius: Double
        let sampleCount: Int
    }

    enum Result: Equatable, Sendable {
        case adjusted(Adjustment)
        /// Not enough comparable records, or no usable relation between them.
        case withheld(comparable: Int)
    }

    static func adjust(records: [BatteryHealthRecord],
                       temperatures: [(Date, Double)]) -> Result {
        guard let latest = records.max(by: { $0.timestamp < $1.timestamp }) else { return .withheld(comparable: 0) }
        let readings = temperatures.filter { $0.1.isFinite }.sorted { $0.0 < $1.0 }
        func temperature(at date: Date) -> Double? {
            var low = 0, high = readings.count
            while low < high {
                let middle = (low + high) / 2
                if readings[middle].0 < date { low = middle + 1 } else { high = middle }
            }
            return [low - 1, low].filter(readings.indices.contains)
                .map { (abs(readings[$0].0.timeIntervalSince(date)), readings[$0].1) }
                .filter { $0.0 <= matchWindow }
                .min { $0.0 < $1.0 }?.1
        }
        let samples: [(x: Double, y: Double)] = records.compactMap { record in
            guard record.measurementSource == latest.measurementSource,
                  latest.timestamp.timeIntervalSince(record.timestamp) <= window,
                  let celsius = temperature(at: record.timestamp) else { return nil }
            return (celsius, record.stateOfHealthPct)
        }
        guard samples.count >= minimumSamples,
              let coldest = samples.map(\.x).min(), let warmest = samples.map(\.x).max(),
              warmest - coldest >= minimumSpreadCelsius,
              let current = temperature(at: latest.timestamp),
              let slope = Statistics.theilSenSlope(samples), slope > 0 else {
            return .withheld(comparable: samples.count)
        }
        // No extrapolation: the restatement stops at the warmest or coldest temperature observed.
        let target = min(max(referenceCelsius, coldest), warmest)
        return .adjusted(Adjustment(
            rawPercent: latest.stateOfHealthPct,
            adjustedPercent: min(100, latest.stateOfHealthPct + slope * (target - current)),
            temperatureCelsius: target, sampleCount: samples.count))
    }
}
