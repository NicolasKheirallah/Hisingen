import Foundation

/// What the headline above a chart says. Each returns `nil` when the readings do not carry a conclusion.
extension HistoryInsights {
    // MARK: - Charging curve

    enum ChargeShape: Equatable, Sendable {
        /// Most of the charge ran at one power. `slowsFromSoc` is where it fell away for good.
        case steady(powerKw: Double, slowsFromSoc: Double?, slowsAt: Date?)
        case peak(powerKw: Double, soc: Double)
    }

    static func chargeShape(_ curve: [ChargingCurvePoint]) -> ChargeShape? {
        let samples = curve.compactMap { point -> (point: ChargingCurvePoint, power: Double)? in
            guard let power = point.powerKw, power > 0 else { return nil }
            return (point, power)
        }
        guard samples.count >= 5, let typical = Statistics.median(samples.map(\.power)),
              let top = samples.max(by: { $0.power < $1.power }) else { return nil }
        let steady = samples.filter { abs($0.power - typical) <= typical * 0.1 }.count
        guard Double(steady) >= Double(samples.count) * 0.6 else {
            return .peak(powerKw: top.power, soc: top.point.soc)
        }
        let tail = samples.reversed().prefix { $0.power < typical * 0.9 }
        guard tail.count >= 3, let last = tail.first, last.power < typical * 0.8, let start = tail.last else {
            return .steady(powerKw: typical, slowsFromSoc: nil, slowsAt: nil)
        }
        return .steady(powerKw: typical, slowsFromSoc: start.point.soc, slowsAt: start.point.timestamp)
    }

    // MARK: - Tyres

    enum TyreFinding: Equatable, Sendable {
        case slowLeak(TyrePosition)
        case low(TyrePosition)
        case normal

        var position: TyrePosition? {
            switch self {
            case .slowLeak(let position), .low(let position): return position
            case .normal: return nil
            }
        }
    }

    /// A tyre counts as low when the car says so or its latest reading is a tenth under the
    /// recommended pressure. "Normal" needs a reading near its recommended pressure for all four
    /// tyres and no warning of any kind from the car.
    static func tyreFinding(_ records: [TyrePressureRecord], reported: [TyrePressure]) -> TyreFinding? {
        if let leak = TyrePressureTrend.slowLeak(in: records) { return .slowLeak(leak.position) }
        if let warned = reported.first(where: { $0.warning == .veryLow }) ?? reported.first(where: { $0.warning == .low }) {
            return .low(warned.position)
        }
        let latest = TyrePosition.allCases.compactMap { position -> (position: TyrePosition, ratio: Double)? in
            guard let record = records.filter({ $0.position == position }).max(by: { $0.timestamp < $1.timestamp }),
                  let reference = record.referenceKilopascals, reference > 0 else { return nil }
            return (position, record.kilopascals / reference)
        }
        if let lowest = latest.min(by: { $0.ratio < $1.ratio }), lowest.ratio <= 0.9 { return .low(lowest.position) }
        guard latest.count == TyrePosition.allCases.count, latest.allSatisfy({ $0.ratio < 1.15 }),
              !reported.contains(where: { $0.warning.needsAttention || $0.warning == .sensorFault }) else { return nil }
        return .normal
    }

    // MARK: - Battery health

    struct HealthForecast: Equatable, Sendable {
        let fromKm: Double
        let nowKm: Double
        /// Where the dashed line ends, or `nil` when too little distance is recorded to look ahead.
        let untilKm: Double?
        /// Percentage points per 10,000 km, negative while capacity falls.
        let slope: Double
        let interceptPct: Double
        /// One standard deviation of the estimates around the line.
        let deviation: Double

        func value(atKm km: Double) -> Double { interceptPct + slope * km / 10_000 }
    }

    /// Uses the same slope as the Trend figure below the chart. Needs four estimates over 5,000 km,
    /// and 10,000 km before it looks ahead.
    static func healthForecast(_ records: [BatteryHealthRecord]) -> HealthForecast? {
        let ordered = records.sorted { $0.odometerKm < $1.odometerKm }
        guard ordered.count >= 4, let first = ordered.first?.odometerKm, let last = ordered.last?.odometerKm,
              last - first >= 5_000, let slope = batteryHealthTrendRobust(from: records).stateOfHealthPctPer10kKm,
              let intercept = Statistics.median(ordered.map { $0.stateOfHealthPct - slope * $0.odometerKm / 10_000 })
        else { return nil }
        let squares = ordered.reduce(0) { $0 + pow($1.stateOfHealthPct - intercept - slope * $1.odometerKm / 10_000, 2) }
        return HealthForecast(fromKm: first, nowKm: last, untilKm: slope < 0 && last - first >= 10_000 ? last + 10_000 : nil,
                              slope: slope, interceptPct: intercept,
                              deviation: (squares / Double(ordered.count - 2)).squareRoot())
    }

    // MARK: - Locations

    /// The cheapest and dearest named places in one currency, when their prices differ by 5 % or more.
    static func placeExtremes(_ rows: [LocationCostRow], currency: String?, excluding unnamed: String)
        -> (cheapest: LocationCostRow, dearest: LocationCostRow)? {
        let priced = rows.filter { $0.currency == currency && $0.name != unnamed && $0.averageCostPerKwh != nil }
            .sorted { ($0.averageCostPerKwh ?? 0) < ($1.averageCostPerKwh ?? 0) }
        guard currency != nil, let first = priced.first, let last = priced.last,
              let low = first.averageCostPerKwh, let high = last.averageCostPerKwh, high > 0, high >= low * 1.05 else { return nil }
        return (first, last)
    }

    // MARK: - House energy

    struct DailyUse: Equatable, Sendable {
        /// Average per day over the latest week, or over every day while there is no earlier week to compare with.
        let average: Double
        let days: Int
        /// Average of the days before the latest week.
        let usual: Double?
        /// The first day of the latest week.
        let weekStart: Date?
    }

    /// `days` are finished days only. A comparison needs five days in the latest week and seven before it.
    static func dailyUse(_ days: [(start: Date, kwh: Double)], calendar: Calendar = .current) -> DailyUse? {
        guard let last = days.map(\.start).max(),
              let weekStart = calendar.date(byAdding: .day, value: -6, to: last) else { return nil }
        let mean: ([(start: Date, kwh: Double)]) -> Double = { $0.reduce(0) { $0 + $1.kwh } / Double(max(1, $0.count)) }
        let week = days.filter { $0.start >= weekStart }, earlier = days.filter { $0.start < weekStart }
        guard week.count >= 5, earlier.count >= 7 else {
            return DailyUse(average: mean(days), days: days.count, usual: nil, weekStart: nil)
        }
        return DailyUse(average: mean(week), days: week.count, usual: mean(earlier), weekStart: weekStart)
    }
}
