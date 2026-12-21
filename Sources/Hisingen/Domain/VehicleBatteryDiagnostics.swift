import Foundation
@testable import HisingenSupport

enum ChargerPowerState: String, Codable, Sendable {
    case unknown
    case noPower
    case initializing
    case available
    case powerAvailableNotActivated
    case providingPower
    case fault

    var displayName: String {
        switch self {
        case .unknown: return L10n.text("Unknown")
        case .noPower: return L10n.text("No power")
        case .initializing: return L10n.text("Initializing")
        case .available: return L10n.text("Available")
        case .powerAvailableNotActivated: return L10n.text("Power available, not charging")
        case .providingPower: return L10n.text("Providing power")
        case .fault: return L10n.text("Fault")
        }
    }
}


struct EnergyBreakdownItem: Codable, Equatable, Sendable {
    let wattHours: Double?
    let percentage: Double?

    init(wattHours: Double? = nil, percentage: Double? = nil) {
        self.wattHours = wattHours
        self.percentage = percentage
    }
}

struct EnergyBreakdownSnapshot: Codable, Equatable, Sendable {
    let driving: EnergyBreakdownItem?
    let climate: EnergyBreakdownItem?
    let battery: EnergyBreakdownItem?
    let other: EnergyBreakdownItem?

    init(
        driving: EnergyBreakdownItem? = nil,
        climate: EnergyBreakdownItem? = nil,
        battery: EnergyBreakdownItem? = nil,
        other: EnergyBreakdownItem? = nil
    ) {
        self.driving = driving
        self.climate = climate
        self.battery = battery
        self.other = other
    }

    var hasData: Bool {
        driving != nil || climate != nil || battery != nil || other != nil
    }
}

/// Energy use per trip period from the C3 battery service: the Wh and percentage breakdowns
/// of the manual trip meter, the automatic trip and the period since the last charge.
struct EnergyBreakdownByPeriod: Codable, Equatable, Sendable {
    var manualTrip: EnergyBreakdownSnapshot? = nil
    var automaticTrip: EnergyBreakdownSnapshot? = nil
    var sinceCharge: EnergyBreakdownSnapshot? = nil

    var hasData: Bool {
        [manualTrip, automaticTrip, sinceCharge].contains { $0?.hasData == true }
    }
}

/// Cold-battery state from battery field 30 (`ColdBatteryStatus`). Unspecified is not a case:
/// it means the car did not report a state, so it is stored as nil.
enum ColdBatteryStatus: String, Codable, Equatable, Sendable {
    case normal = "NORMAL"
    case coldPredicted = "COLD_PREDICTED"
    case coldAndLowSOCPredicted = "COLD_AND_LOW_SOC_PREDICTED"
    case cold = "COLD"
    case coldAndLowSOC = "COLD_AND_LOW_SOC"

    var displayName: String {
        switch self {
        case .normal: return L10n.text("Normal")
        case .coldPredicted: return L10n.text("Cold predicted")
        case .coldAndLowSOCPredicted: return L10n.text("Cold and low charge predicted")
        case .cold: return L10n.text("Cold")
        case .coldAndLowSOC: return L10n.text("Cold and low charge")
        }
    }

    /// Cold states that can slow charging. The predicted states are a forecast, not a current
    /// reading, so they do not raise the warning.
    var limitsCharging: Bool { self == .cold || self == .coldAndLowSOC }
}

/// Who last set a charge target or amperage limit (`source` on the wire, kept raw in
/// `BatteryDiagnostics.targetSource` / `limitSource`).
enum ChargeSettingSource: Equatable, Sendable {
    /// Set remotely through the backend (`RCS`).
    case remote
    /// Set from the Polestar app (`APP`).
    case app

    init?(wireToken: String?) {
        switch wireToken?.uppercased() {
        case "RCS": self = .remote
        case "APP": self = .app
        default: return nil
        }
    }
}

struct BatteryDiagnostics: Codable, Equatable, Sendable {
    let timeToTargetMinutes: Int?
    let timeToMinimumSOCMinutes: Int?
    /// Time to reach the distance goal configured in the car (`estimatedChargingTimeMinutesToTargetDistance`).
    /// Deliberately separate from `timeToTargetMinutes`, which means time to the target state
    /// of charge; the two wire estimates describe different goals.
    var timeToTargetDistanceMinutes: Int? = nil
    var chargerPowerState: ChargerPowerState
    let averageConsumption: Double?
    let averageConsumptionSinceCharge: Double?
    /// Average consumption over the automatic (per-drive) trip period. `Double?` so older
    /// persisted snapshots without the key still decode.
    var averageConsumptionAutomatic: Double? = nil
    let energyUsedSinceChargeWh: Double?
    var energyUsedManualTripWh: Double? = nil
    var energyUsedAutomaticTripWh: Double? = nil
    /// Undecoded wire fields the battery service sent, captured raw by the provider layer
    /// and surfaced in the battery-diagnostics card. Empty for Volvo and for snapshots
    /// persisted before capture existed.
    var unknownWireFields: [VehicleRawWireField] = []
    var energyBreakdown: EnergyBreakdownSnapshot? = nil
    /// Per-period energy use from C3 battery fields 20–25. `nil` when the car sent none.
    var energyBreakdownByPeriod: EnergyBreakdownByPeriod? = nil
    var powerLimitKw: Double? = nil
    var energyAvailableKwh: Double? = nil
    var energyAvailableIncreaseKwh: Double? = nil
    var batteryPreconditioningStatus: String? = nil
    var batteryPreconditioningStartedAt: Date? = nil
    var batteryPreconditioningUnavailableReason: String? = nil
    var batteryPreconditioningEndsAt: Date? = nil
    /// Cold-battery state (C3 battery field 30). `nil` when the car does not report one.
    var coldBatteryStatus: ColdBatteryStatus? = nil
    var isBidirectionalChargingEnabled: Bool? = nil
    var isOptimizedChargingEnabled: Bool? = nil
    var availableOptimizedCharging: String? = nil
    /// Charge target the backend has queued but the vehicle has not confirmed yet
    /// (`TargetSocState.pendingTargetSoc`). `nil` when nothing is queued.
    var pendingTargetPercentage: Int? = nil
    /// Amperage limit queued but not yet applied by the vehicle (`AmpLimitState.pendingAmpLimit`).
    var pendingLimitAmps: Int? = nil
    /// Who last set the charge target (`TargetSocValue.source`), kept as the raw wire token.
    var targetSource: String? = nil
    /// Who last set the amperage limit (`AmpLimitValue.source`), raw wire token.
    var limitSource: String? = nil

    init(
        timeToTargetMinutes: Int?,
        timeToMinimumSOCMinutes: Int?,
        timeToTargetDistanceMinutes: Int? = nil,
        chargerPowerState: ChargerPowerState,
        averageConsumption: Double?,
        averageConsumptionSinceCharge: Double?,
        averageConsumptionAutomatic: Double? = nil,
        energyUsedSinceChargeWh: Double?,
        energyUsedManualTripWh: Double? = nil,
        energyUsedAutomaticTripWh: Double? = nil,
        unknownWireFields: [VehicleRawWireField] = [],
        energyBreakdown: EnergyBreakdownSnapshot? = nil,
        energyBreakdownByPeriod: EnergyBreakdownByPeriod? = nil,
        powerLimitKw: Double? = nil,
        energyAvailableKwh: Double? = nil,
        energyAvailableIncreaseKwh: Double? = nil,
        batteryPreconditioningStatus: String? = nil,
        batteryPreconditioningEndsAt: Date? = nil,
        coldBatteryStatus: ColdBatteryStatus? = nil,
        isBidirectionalChargingEnabled: Bool? = nil,
        isOptimizedChargingEnabled: Bool? = nil,
        availableOptimizedCharging: String? = nil,
        pendingTargetPercentage: Int? = nil,
        pendingLimitAmps: Int? = nil,
        targetSource: String? = nil,
        limitSource: String? = nil
    ) {
        self.timeToTargetMinutes = timeToTargetMinutes
        self.timeToMinimumSOCMinutes = timeToMinimumSOCMinutes
        self.timeToTargetDistanceMinutes = timeToTargetDistanceMinutes
        self.chargerPowerState = chargerPowerState
        self.averageConsumption = averageConsumption
        self.averageConsumptionSinceCharge = averageConsumptionSinceCharge
        self.averageConsumptionAutomatic = averageConsumptionAutomatic
        self.energyUsedSinceChargeWh = energyUsedSinceChargeWh
        self.energyUsedManualTripWh = energyUsedManualTripWh
        self.energyUsedAutomaticTripWh = energyUsedAutomaticTripWh
        self.unknownWireFields = unknownWireFields
        self.energyBreakdown = energyBreakdown
        self.energyBreakdownByPeriod = energyBreakdownByPeriod
        self.powerLimitKw = powerLimitKw
        self.energyAvailableKwh = energyAvailableKwh
        self.energyAvailableIncreaseKwh = energyAvailableIncreaseKwh
        self.batteryPreconditioningStatus = batteryPreconditioningStatus
        self.batteryPreconditioningEndsAt = batteryPreconditioningEndsAt
        self.coldBatteryStatus = coldBatteryStatus
        self.isBidirectionalChargingEnabled = isBidirectionalChargingEnabled
        self.isOptimizedChargingEnabled = isOptimizedChargingEnabled
        self.availableOptimizedCharging = availableOptimizedCharging
        self.pendingTargetPercentage = pendingTargetPercentage
        self.pendingLimitAmps = pendingLimitAmps
        self.targetSource = targetSource
        self.limitSource = limitSource
    }

    private enum CodingKeys: String, CodingKey {
        case timeToTargetMinutes, timeToMinimumSOCMinutes, timeToTargetDistanceMinutes, chargerPowerState
        case averageConsumption, averageConsumptionSinceCharge, averageConsumptionAutomatic
        case energyUsedSinceChargeWh, unknownWireFields
        case energyUsedManualTripWh, energyUsedAutomaticTripWh
        case energyBreakdown, energyBreakdownByPeriod, powerLimitKw, energyAvailableKwh
        case batteryPreconditioningStartedAt, batteryPreconditioningUnavailableReason
        case energyAvailableIncreaseKwh, batteryPreconditioningStatus, batteryPreconditioningEndsAt
        case coldBatteryStatus
        case isBidirectionalChargingEnabled, isOptimizedChargingEnabled, availableOptimizedCharging
        case pendingTargetPercentage, pendingLimitAmps, targetSource, limitSource
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        timeToTargetMinutes = try c.decodeIfPresent(Int.self, forKey: .timeToTargetMinutes)
        timeToMinimumSOCMinutes = try c.decodeIfPresent(Int.self, forKey: .timeToMinimumSOCMinutes)
        timeToTargetDistanceMinutes = try c.decodeIfPresent(Int.self, forKey: .timeToTargetDistanceMinutes)
        chargerPowerState = try c.decode(ChargerPowerState.self, forKey: .chargerPowerState)
        averageConsumption = try c.decodeIfPresent(Double.self, forKey: .averageConsumption)
        averageConsumptionSinceCharge = try c.decodeIfPresent(Double.self, forKey: .averageConsumptionSinceCharge)
        averageConsumptionAutomatic = try c.decodeIfPresent(Double.self, forKey: .averageConsumptionAutomatic)
        energyUsedSinceChargeWh = try c.decodeIfPresent(Double.self, forKey: .energyUsedSinceChargeWh)
        energyUsedManualTripWh = try c.decodeIfPresent(Double.self, forKey: .energyUsedManualTripWh)
        energyUsedAutomaticTripWh = try c.decodeIfPresent(Double.self, forKey: .energyUsedAutomaticTripWh)
        unknownWireFields = try c.decodeIfPresent([VehicleRawWireField].self, forKey: .unknownWireFields) ?? []
        energyBreakdown = try c.decodeIfPresent(EnergyBreakdownSnapshot.self, forKey: .energyBreakdown)
        energyBreakdownByPeriod = try c.decodeIfPresent(EnergyBreakdownByPeriod.self, forKey: .energyBreakdownByPeriod)
        coldBatteryStatus = try c.decodeIfPresent(ColdBatteryStatus.self, forKey: .coldBatteryStatus)
        powerLimitKw = try c.decodeIfPresent(Double.self, forKey: .powerLimitKw)
        energyAvailableKwh = try c.decodeIfPresent(Double.self, forKey: .energyAvailableKwh)
        energyAvailableIncreaseKwh = try c.decodeIfPresent(Double.self, forKey: .energyAvailableIncreaseKwh)
        batteryPreconditioningStatus = try c.decodeIfPresent(String.self, forKey: .batteryPreconditioningStatus)
        batteryPreconditioningStartedAt = try c.decodeIfPresent(Date.self, forKey: .batteryPreconditioningStartedAt)
        batteryPreconditioningUnavailableReason = try c.decodeIfPresent(String.self, forKey: .batteryPreconditioningUnavailableReason)
        batteryPreconditioningEndsAt = try c.decodeIfPresent(Date.self, forKey: .batteryPreconditioningEndsAt)
        isBidirectionalChargingEnabled = try c.decodeIfPresent(Bool.self, forKey: .isBidirectionalChargingEnabled)
        isOptimizedChargingEnabled = try c.decodeIfPresent(Bool.self, forKey: .isOptimizedChargingEnabled)
        availableOptimizedCharging = try c.decodeIfPresent(String.self, forKey: .availableOptimizedCharging)
        pendingTargetPercentage = try c.decodeIfPresent(Int.self, forKey: .pendingTargetPercentage)
        pendingLimitAmps = try c.decodeIfPresent(Int.self, forKey: .pendingLimitAmps)
        targetSource = try c.decodeIfPresent(String.self, forKey: .targetSource)
        limitSource = try c.decodeIfPresent(String.self, forKey: .limitSource)
    }

    /// Queued values that still differ from what the vehicle reports as current. The wire
    /// keeps a pending copy even after the car applies it (observed live: amp and pending
    /// amp both 20), so equality means "applied", not "queued".
    func unappliedTargetPercentage(current: Int?) -> Int? {
        guard let pendingTargetPercentage else { return nil }
        return pendingTargetPercentage == current ? nil : pendingTargetPercentage
    }

    func unappliedLimitAmps(current: Int?) -> Int? {
        guard let pendingLimitAmps else { return nil }
        return pendingLimitAmps == current ? nil : pendingLimitAmps
    }
}
