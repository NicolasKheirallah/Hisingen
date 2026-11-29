import Foundation

extension VehicleHistoryLedger {
    @discardableResult
    func recordFullChargeRange(vin: String, observation: FullChargeRangeObservation) -> Bool {
        guard lastMetric(vin: vin, metric: .fullChargeRange, ref: observation.sessionID) == nil else {
            return false
        }
        return recordMetric(vin: vin, metric: .fullChargeRange, value: observation.rangeKm,
                            text: String(observation.ambientCelsius), ref: observation.sessionID,
                            timestamp: observation.timestamp)
    }

    func fullChargeRanges(for vin: String) -> [FullChargeRangeObservation] {
        // The metric log's one-year retention and one sample per session bound this series.
        metrics(for: vin, metric: .fullChargeRange).compactMap { row in
            guard let sessionID = row.ref else { return nil }
            return FullChargeRangeObservation(
                sessionID: sessionID, timestamp: row.timestamp, rangeKm: row.value,
                ambientCelsius: row.text.flatMap(Double.init)
            )
        }
    }
}
