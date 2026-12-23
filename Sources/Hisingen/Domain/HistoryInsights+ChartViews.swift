import Foundation

/// Groupings behind the alternative chart views.
extension HistoryInsights {
    // MARK: - Driving

    /// Trip starts per weekday and hour. Rows follow the calendar's own first weekday.
    static func tripsByWeekdayAndHour(_ trips: [TripHistoryEntry], calendar: Calendar = .current) -> [[Int]] {
        var grid = Array(repeating: Array(repeating: 0, count: 24), count: 7)
        for trip in trips.observed {
            let row = (calendar.component(.weekday, from: trip.startedAt) - calendar.firstWeekday + 7) % 7
            grid[row][calendar.component(.hour, from: trip.startedAt)] += 1
        }
        return grid
    }

    struct DayPartTrips: Equatable, Sendable {
        let part: TimeOfDay
        let weekday: Int
        let weekend: Int
    }

    static func tripsByDayPart(_ trips: [TripHistoryEntry], calendar: Calendar = .current) -> [DayPartTrips] {
        let trips = trips.observed
        return [TimeOfDay.morning, .afternoon, .evening, .night].map { part in
            let matching = trips.filter { timeOfDay(for: $0.startedAt, calendar: calendar) == part }
            let weekend = matching.filter { calendar.isDateInWeekend($0.startedAt) }.count
            return DayPartTrips(part: part, weekday: matching.count - weekend, weekend: weekend)
        }
    }

    struct RunningDistance: Equatable, Sendable {
        /// Whole days since the start of the period, from 0.
        let day: Int
        let distanceKm: Double
    }

    /// Distance since `start`, one point per day that has a reading. The baseline is the last
    /// reading before the period, or its first reading when nothing earlier exists.
    static func runningDistance(from points: [OdometerPoint], start: Date, end: Date,
                                calendar: Calendar = .current) -> [RunningDistance] {
        let ordered = points.sorted { $0.timestamp < $1.timestamp }
        let inside = ordered.filter { $0.timestamp >= start && $0.timestamp < end }
        guard let baseline = ordered.last(where: { $0.timestamp < start }) ?? inside.first else { return [] }
        var byDay: [Int: Double] = [:]
        for point in inside {
            let day = calendar.dateComponents([.day], from: start, to: calendar.startOfDay(for: point.timestamp)).day ?? 0
            byDay[max(0, day)] = max(0, point.odometerKm - baseline.odometerKm)
        }
        return byDay.keys.sorted().map { RunningDistance(day: $0, distanceKm: byDay[$0] ?? 0) }
    }

    // MARK: - Spread and distribution

    struct Spread: Equatable, Identifiable, Sendable {
        let start: Date
        let low: Double
        let typical: Double
        let high: Double
        let count: Int
        var id: Date { start }
    }

    /// Lowest, median and highest value per calendar unit.
    static func spread(_ values: [(date: Date, value: Double)], by unit: Calendar.Component,
                       calendar: Calendar = .current) -> [Spread] {
        Dictionary(grouping: values) { calendar.dateInterval(of: unit, for: $0.date)?.start ?? $0.date }
            .compactMap { start, rows in
                let numbers = rows.map(\.value)
                guard let low = numbers.min(), let high = numbers.max(),
                      let typical = Statistics.median(numbers) else { return nil }
                return Spread(start: start, low: low, typical: typical, high: high, count: rows.count)
            }
            .sorted { $0.start < $1.start }
    }

    struct Bin: Equatable, Identifiable, Sendable {
        let lower: Double
        let upper: Double
        let count: Int
        var id: Double { lower }
    }

    /// Counts in at most `limit` equal bins with round edges.
    static func distribution(_ values: [Double], limit: Int = 10) -> [Bin] {
        let finite = values.filter(\.isFinite)
        guard let low = finite.min(), let high = finite.max(), high > low, limit > 1 else { return [] }
        let steps = [0.1, 0.2, 0.5, 1, 2, 5, 10, 20, 50, 100]
        guard let step = steps.first(where: { (high / $0).rounded(.down) - (low / $0).rounded(.down) < Double(limit) })
        else { return [] }
        let first = Int((low / step).rounded(.down))
        let last = Int((high / step).rounded(.down))
        var counts = Array(repeating: 0, count: last - first + 1)
        for value in finite { counts[min(counts.count - 1, max(0, Int((value / step).rounded(.down)) - first))] += 1 }
        return counts.enumerated().map { index, count in
            Bin(lower: Double(first + index) * step, upper: Double(first + index + 1) * step, count: count)
        }
    }

    struct TemperatureBand: Equatable, Identifiable, Sendable {
        let lowerCelsius: Double
        let average: Double
        let count: Int
        var id: Double { lowerCelsius }
    }

    /// Mean consumption per band of outside temperature. A band needs two trips.
    static func consumptionByTemperature(_ points: [(temperature: Double, consumption: Double)],
                                         width: Double = 5) -> [TemperatureBand] {
        Dictionary(grouping: points) { ($0.temperature / width).rounded(.down) * width }
            .compactMap { lower, rows in
                guard rows.count >= 2 else { return nil }
                return TemperatureBand(lowerCelsius: lower,
                                       average: rows.reduce(0) { $0 + $1.consumption } / Double(rows.count),
                                       count: rows.count)
            }
            .sorted { $0.lowerCelsius < $1.lowerCelsius }
    }

    // MARK: - Charging

    struct HomePublicMonth: Equatable, Identifiable, Sendable {
        let month: Date
        let homeKwh: Double
        let publicKwh: Double
        var id: Date { month }
    }

    static func homeAndPublicEnergy(_ sessions: [HistoricalChargingSession],
                                    calendar: Calendar = .current) -> [HomePublicMonth] {
        Dictionary(grouping: sessions.filter { $0.energyDeliveredKwh > 0 }) { monthBucket($0.startedAt, calendar: calendar) }
            .map { month, rows in
                let home = rows.filter { $0.place == .home }.reduce(0) { $0 + $1.energyDeliveredKwh }
                let total = rows.reduce(0) { $0 + $1.energyDeliveredKwh }
                return HomePublicMonth(month: month, homeKwh: home, publicKwh: max(0, total - home))
            }
            .sorted { $0.month < $1.month }
    }

    struct PricedEnergy: Equatable, Identifiable, Sendable {
        let start: Date
        let end: Date
        let kwh: Double
        /// `nil` where no price covers the slot.
        let pricePerKwh: Double?
        var id: Date { start }
    }

    /// Energy per slot of `width` seconds. Power holds until the next sample, and a stretch
    /// longer than the curve's gap limit counts as unrecorded.
    static func pricedEnergy(curve: [ChargingCurvePoint], prices: [HomePricePoint],
                             width: TimeInterval = 900) -> [PricedEnergy] {
        var energy: [TimeInterval: Double] = [:]
        for (sample, next) in zip(curve, curve.dropFirst()) {
            guard let power = sample.powerKw, power > 0,
                  next.timestamp.timeIntervalSince(sample.timestamp) <= chargingCurveGapThreshold else { continue }
            var cursor = sample.timestamp.timeIntervalSince1970
            let end = next.timestamp.timeIntervalSince1970
            while cursor < end {
                let slot = (cursor / width).rounded(.down) * width
                let sliceEnd = min(end, slot + width)
                energy[slot, default: 0] += power * (sliceEnd - cursor) / 3_600
                cursor = sliceEnd
            }
        }
        return energy.keys.sorted().map { slot in
            let start = Date(timeIntervalSince1970: slot)
            let middle = start.addingTimeInterval(width / 2)
            return PricedEnergy(start: start, end: start.addingTimeInterval(width), kwh: energy[slot] ?? 0,
                                pricePerKwh: prices.first { $0.start <= middle && middle < $0.end }?.pricePerKwh)
        }
    }

    // MARK: - Battery

    struct LevelTime: Equatable, Sendable {
        var low: TimeInterval = 0
        var middle: TimeInterval = 0
        var high: TimeInterval = 0
        var total: TimeInterval { low + middle + high }
    }

    /// Time below 20 %, from 20 to 80 % and above 80 %. Each level holds until the next reading,
    /// for at most 12 hours.
    static func timeByLevel(_ levels: [VehicleMetricRecord]) -> LevelTime {
        var result = LevelTime()
        for (reading, next) in zip(levels, levels.dropFirst()) {
            let elapsed = next.timestamp.timeIntervalSince(reading.timestamp)
            guard let level = reading.value, elapsed > 0, elapsed <= 12 * 3_600 else { continue }
            if level < 20 { result.low += elapsed } else if level <= 80 { result.middle += elapsed } else { result.high += elapsed }
        }
        return result
    }

    struct HealthTrend: Equatable, Sendable {
        let start: Date
        let end: Date
        let startPct: Double
        let endPct: Double
        /// One standard deviation of the readings around the line.
        let deviation: Double
    }

    /// A straight line through the readings and how far they scatter around it. Needs four readings.
    static func healthTrend(_ records: [BatteryHealthRecord]) -> HealthTrend? {
        let ordered = records.sorted { $0.timestamp < $1.timestamp }
        guard ordered.count >= 4, let first = ordered.first, let last = ordered.last else { return nil }
        let points = ordered.map { (x: $0.timestamp.timeIntervalSince(first.timestamp) / 86_400, y: $0.stateOfHealthPct) }
        guard let fit = Statistics.linearRegression(points), let lastX = points.last?.x else { return nil }
        let squares = points.reduce(0) { $0 + pow($1.y - fit.value(at: $1.x), 2) }
        return HealthTrend(start: first.timestamp, end: last.timestamp, startPct: fit.value(at: 0),
                           endPct: fit.value(at: lastX), deviation: (squares / Double(points.count - 2)).squareRoot())
    }

    // MARK: - Cabin

    enum AirBand: Int, CaseIterable, Sendable {
        case good, moderate, poor

        init(index: Double) { self = index <= 50 ? .good : index <= 100 ? .moderate : .poor }
    }

    struct ClimateReading: Equatable, Sendable {
        let timestamp: Date
        let interiorCelsius: Double?
        let requestedCelsius: Double?
    }

    struct WarmUp: Equatable, Sendable {
        let startedAt: Date
        let minutes: Double
        let outsideCelsius: Double
    }

    /// How long the cabin took to come within a degree of its setpoint, for each run that began at
    /// least three degrees away. Readings are that close together only while the climate runs, so a
    /// gap over 20 minutes ends the run unmeasured. The outside temperature is the nearest one recorded within three
    /// hours; a run without one is left out.
    static func warmUps(_ readings: [ClimateReading], outside: [(date: Date, celsius: Double)]) -> [WarmUp] {
        let ordered = readings.sorted { $0.timestamp < $1.timestamp }
        var result: [WarmUp] = []
        var began: Date?
        var previous: Date?
        for reading in ordered {
            if let last = previous, reading.timestamp.timeIntervalSince(last) > 20 * 60 { began = nil }
            previous = reading.timestamp
            guard let inside = reading.interiorCelsius, let wanted = reading.requestedCelsius else { began = nil; continue }
            let distance = abs(inside - wanted)
            if let start = began {
                guard distance <= 1 else { continue }
                if let near = outside.min(by: { abs($0.date.timeIntervalSince(start)) < abs($1.date.timeIntervalSince(start)) }),
                   abs(near.date.timeIntervalSince(start)) <= 3 * 3_600 {
                    result.append(WarmUp(startedAt: start, minutes: reading.timestamp.timeIntervalSince(start) / 60,
                                         outsideCelsius: near.celsius))
                }
                began = nil
            } else if distance >= 3 {
                began = reading.timestamp
            }
        }
        return result
    }

    // MARK: - Coverage

    /// The hours of each day that hold a reading, for every day from the first to the last.
    static func recordedHours(_ timestamps: [Date], calendar: Calendar = .current) -> [(day: Date, hours: Set<Int>)] {
        var byDay: [Date: Set<Int>] = [:]
        for stamp in timestamps {
            byDay[calendar.startOfDay(for: stamp), default: []].insert(calendar.component(.hour, from: stamp))
        }
        guard var day = byDay.keys.min(), let last = byDay.keys.max() else { return [] }
        var result: [(Date, Set<Int>)] = []
        while day <= last {
            result.append((day, byDay[day] ?? []))
            guard let next = calendar.date(byAdding: .day, value: 1, to: day) else { break }
            day = calendar.startOfDay(for: next)
        }
        return result
    }
}
