import Foundation

enum SolarSurplusAdvisor {
    static let maximumForecastAge: TimeInterval = 60 * 60
    static let maximumParkedReadingAge: TimeInterval = 60 * 60
    static let maximumChargingReadingAge: TimeInterval = 15 * 60

    struct GridExport: Equatable, Sendable {
        enum Source: Equatable, Sendable {
            case tibber
            case perific
        }

        let kw: Double
        let source: Source
    }

    struct Battery: Equatable, Sendable {
        let percent: Double?
        let targetPercent: Double?
        let reportedAt: Date?
        let isCached: Bool
        let isCharging: Bool
    }

    struct PanelOutput: Equatable, Sendable {
        let start: Date
        let kw: Double
    }

    enum Advice: Equatable, Sendable {
        case alreadyCharging
        case coversPlannedDraw
        case belowPlannedDraw
    }

    enum Result: Equatable, Sendable {
        case needsBattery
        case chargeLimitReached
        case needsGridExport
        case needsForecast
        case available(GridExport, PanelOutput, Advice, nextStrongerHour: PanelOutput?)
    }

    static func gridExport(tibber: TibberLiveMeasurement?, perific: HouseMeterReading?, now: Date) -> GridExport? {
        if let tibber, isCurrent(tibber.observedAt, now: now, limit: TibberLiveMeasurement.staleAfter),
           let productionW = tibber.productionW, productionW.isFinite, productionW >= 0,
           tibber.powerW.isFinite, tibber.powerW >= 0 {
            // A+ and A- come from the same frame. Never subtract readings from different meters.
            let net = max(0, productionW - tibber.powerW)
            return GridExport(kw: net / 1_000, source: .tibber)
        }
        if let perific, !perific.phases.isEmpty, perific.netWatts.isFinite,
           isCurrent(perific.observedAt, now: now, limit: HouseMeterReading.staleAfter) {
            return GridExport(kw: perific.exportKw, source: .perific)
        }
        return nil
    }

    static func matches(_ place: SolarForecastPlace, home: ChargeLocationSnapshot) -> Bool {
        guard let latitude = home.latitude, let longitude = home.longitude,
              (-90...90).contains(latitude), (-180...180).contains(longitude),
              (-90...90).contains(place.latitude), (-180...180).contains(place.longitude) else { return false }
        if case .saved(let id, _, _, _) = place, id != home.id { return false }
        return ChargeLocationPresence.distanceMeters(latitude, longitude, place.latitude, place.longitude)
            <= ChargeLocationPresence.matchRadiusMeters
    }

    static func evaluate(
        battery: Battery, drawKw: Double, grid: GridExport?, array: SolarArray, forecast: SolarForecast?, now: Date
    ) -> Result {
        let batteryAge = battery.isCharging ? maximumChargingReadingAge : maximumParkedReadingAge
        guard !battery.isCached, let reportedAt = battery.reportedAt, isCurrent(reportedAt, now: now, limit: batteryAge),
              let percent = battery.percent, (0...100).contains(percent),
              let target = battery.targetPercent, (1...100).contains(target) else { return .needsBattery }
        guard percent < target else { return .chargeLimitReached }
        guard let grid else { return .needsGridExport }
        guard drawKw.isFinite, drawKw > 0, let forecast, let fetchedAt = forecast.fetchedAt,
              isCurrent(fetchedAt, now: now, limit: maximumForecastAge),
              let currentHour = forecast.points.first(where: { $0.start <= now && now < $0.end }),
              let current = output(for: currentHour, array: array) else { return .needsForecast }

        let advice: Advice
        if battery.isCharging {
            advice = .alreadyCharging
        } else if min(grid.kw, current.kw) >= drawKw {
            advice = .coversPlannedDraw
        } else {
            advice = .belowPlannedDraw
        }
        let next = advice == .belowPlannedDraw
            ? forecast.upcoming(after: now).lazy
                .filter { $0.start >= currentHour.end }
                .compactMap { output(for: $0, array: array) }
                .first(where: { $0.kw > current.kw && $0.kw >= drawKw })
            : nil
        return .available(grid, current, advice, nextStrongerHour: next)
    }

    static func isCurrent(_ date: Date, now: Date, limit: TimeInterval) -> Bool {
        (0...limit).contains(now.timeIntervalSince(date))
    }

    private static func output(for point: SolarForecastPoint, array: SolarArray) -> PanelOutput? {
        guard let tilted = point.tiltedWattsPerSquareMeter, tilted.isFinite, tilted >= 0 else { return nil }
        let estimate = array.estimatedKw(tiltedWattsPerSquareMeter: tilted)
        return estimate.isFinite ? PanelOutput(start: point.start, kw: estimate) : nil
    }
}
