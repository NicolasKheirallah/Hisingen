import Foundation

enum ChargingBottleneck {
    struct HouseSupply: Equatable {
        enum Meter: Equatable { case perific, tibber }

        let meter: Meter
        let observedAt: Date
        let mainFuseAmps: Int
        let phaseCurrentsAmps: [Double]
    }

    enum Reason: Equatable, Identifiable {
        case carLimit(Int)
        case chargerLimit(Double)
        case loadBalancing
        case lowFuseHeadroom(availableAmps: Double, meter: HouseSupply.Meter)
        case singlePhase
        case coldBattery(ColdBatteryStatus)
        case possibleDCTaper(batteryPercentage: Double)

        enum Kind: Hashable {
            case carLimit, chargerLimit, loadBalancing, lowFuseHeadroom, singlePhase, coldBattery, possibleDCTaper
        }

        var id: Kind {
            switch self {
            case .carLimit: return .carLimit
            case .chargerLimit: return .chargerLimit
            case .loadBalancing: return .loadBalancing
            case .lowFuseHeadroom: return .lowFuseHeadroom
            case .singlePhase: return .singlePhase
            case .coldBattery: return .coldBattery
            case .possibleDCTaper: return .possibleDCTaper
            }
        }
    }

    /// Current and limit readings are rounded by the vehicle and EVSE, sometimes independently.
    private static let currentToleranceAmps = 1.0
    private static let lowFuseHeadroomAmps = 2.0
    private static let highChargePercent = 80.0

    static func evaluate(state: VehicleState, charger: HomeChargerTelemetry? = nil,
                         house: HouseSupply? = nil, allowsBatteryDiagnostics: Bool = true,
                         now: Date) -> [Reason] {
        let energy = state.energy
        guard state.hasFreshReading(.charging, now: now),
              !state.freshness.retainedDataCategories.contains(.chargingDetails),
              energy.connection != .disconnected, energy.connection != .fault else { return [] }

        let chargerActivity = charger.flatMap { charger -> HomeChargerActivity? in
            guard let status = charger.status, isFresh(status.timestamp, now: now) else { return nil }
            return charger.activity(now: now)
        }
        if energy.type != .dc, energy.type != .wireless, energy.connection == .connected, !state.isComplete,
           energy.chargingState != .scheduled, energy.chargingState != .fault,
           energy.chargingState != .discharging,
           chargerActivity == .waitingForPower, (energy.powerWatts ?? 0) <= 0 {
            return [.loadBalancing]
        }
        guard state.isCharging else { return [] }
        let freshBattery = state.hasFreshReading(.battery, now: now)
        let cold = allowsBatteryDiagnostics && freshBattery && !state.freshness.retainedDataCategories.contains(.batteryDiagnostics)
            ? energy.diagnostics?.coldBatteryStatus : nil

        if energy.type == .dc {
            var reasons: [Reason] = []
            if let cold, cold.limitsCharging { reasons.append(.coldBattery(cold)) }
            if freshBattery, let battery = energy.batteryPercentage, (highChargePercent...100).contains(battery) {
                reasons.append(.possibleDCTaper(batteryPercentage: battery))
            }
            return reasons
        }
        guard energy.type == .ac else { return [] }

        var limits: [(amps: Double, reason: Reason)] = []
        if let limit = energy.currentLimitAmps, let draw = energy.currentAmps,
           let reportedAt = energy.currentLimitReportedAt, isFresh(reportedAt, now: now),
           isAtLimit(draw: Double(draw), limit: Double(limit)) {
            limits.append((Double(limit), .carLimit(limit)))
        }
        var hasConfirmedSinglePhase = false
        var hasLiveHomeCharger = false
        if let charger, case .charging(let powerKw)? = chargerActivity,
           let power = charger.powerKw, isFresh(power.timestamp, now: now),
           powerKw >= HomeChargerTelemetry.zeroPowerThresholdKw {
            hasLiveHomeCharger = true
            let phases = charger.phases.flatMap { isFresh($0.timestamp, now: now) ? $0.value : nil } ?? []
            let activePhases = phases.filter { $0.volts >= HomeChargerPhase.energisedVolts && $0.amps >= 1 }
            if let limit = charger.currentLimitAmps, isFresh(limit.timestamp, now: now) {
                let phaseDraw = activePhases.map(\.amps).max()
                if let draw = phaseDraw ?? energy.currentAmps.map(Double.init), isAtLimit(draw: draw, limit: limit.value) {
                    limits.append((limit.value, .chargerLimit(limit.value)))
                }
            }
            if phases.count == 3, !activePhases.isEmpty {
                hasConfirmedSinglePhase = activePhases.count == 1
            } else if let phaseMode = charger.phaseMode, isFresh(phaseMode.timestamp, now: now) {
                hasConfirmedSinglePhase = phaseMode.value == .singlePhase && activePhases.count <= 1
            }
        }
        // At the same ceiling, show the car's setting before the charger's.
        var reasons = limits.enumerated().sorted {
            $0.element.amps == $1.element.amps ? $0.offset < $1.offset : $0.element.amps < $1.element.amps
        }.map(\.element.reason)
        if hasLiveHomeCharger, let house, house.mainFuseAmps > 0,
           isFresh(house.observedAt, now: now, maximumAge: HouseMeterReading.staleAfter),
           let highestDraw = house.phaseCurrentsAmps.filter(\.isFinite).map({ abs($0) }).max() {
            let available = max(0, Double(house.mainFuseAmps) - highestDraw)
            if available <= lowFuseHeadroomAmps {
                reasons.append(.lowFuseHeadroom(availableAmps: available, meter: house.meter))
            }
        }
        if hasConfirmedSinglePhase { reasons.append(.singlePhase) }
        if let cold, cold.limitsCharging { reasons.append(.coldBattery(cold)) }
        return reasons
    }

    private static func isFresh(_ timestamp: Date, now: Date, maximumAge: TimeInterval = 600) -> Bool {
        (-60...maximumAge).contains(now.timeIntervalSince(timestamp))
    }

    private static func isAtLimit(draw: Double, limit: Double) -> Bool {
        draw.isFinite && draw > 0 && limit.isFinite && limit > 0
            && abs(draw - limit) <= currentToleranceAmps
    }
}
