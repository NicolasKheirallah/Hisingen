import Foundation
@testable import HisingenSupport

enum TyrePosition: String, Codable, CaseIterable, Sendable {
    case frontLeft
    case frontRight
    case rearLeft
    case rearRight

    var displayName: String {
        switch self {
        case .frontLeft: return L10n.text("Front left")
        case .frontRight: return L10n.text("Front right")
        case .rearLeft: return L10n.text("Rear left")
        case .rearRight: return L10n.text("Rear right")
        }
    }
}

enum TyrePressureWarning: Int, Codable, Sendable {
    case unknown = 0
    case none = 1
    case veryLow = 2
    case low = 3
    case high = 4
    /// The tyre-pressure monitoring system reported a hardware problem (no sensor / system
    /// fault) rather than a pressure reading. Distinct from `.unknown`, which means "nothing
    /// was reported at all".
    case sensorFault = 5

    var displayName: String {
        switch self {
        case .unknown: return L10n.text("Unknown")
        case .none: return L10n.text("OK")
        case .veryLow: return L10n.text("Very low")
        case .low: return L10n.text("Low")
        case .high: return L10n.text("High")
        case .sensorFault: return L10n.text("Sensor fault")
        }
    }

    var needsAttention: Bool { self == .veryLow || self == .low || self == .high }
}

struct TyrePressure: Codable, Equatable, Sendable {
    let position: TyrePosition
    let kilopascals: Double?
    let warning: TyrePressureWarning
    var referenceKilopascals: Double? = nil

    init(
        position: TyrePosition,
        kilopascals: Double?,
        warning: TyrePressureWarning,
        referenceKilopascals: Double? = nil
    ) {
        self.position = position
        self.kilopascals = kilopascals
        self.warning = warning
        self.referenceKilopascals = referenceKilopascals
    }
}

enum VehicleWarning: String, Codable, CaseIterable, Sendable {
    case service
    case brakeFluid
    case engineCoolant
    case oil
    case washerFluid
    case exteriorLight
    case lowVoltageBattery
    case tyrePressure

    var displayName: String {
        switch self {
        case .service: return L10n.text("Service warning")
        case .brakeFluid: return L10n.text("Brake fluid")
        case .engineCoolant: return L10n.text("Engine coolant")
        case .oil: return L10n.text("Oil")
        case .washerFluid: return L10n.text("Washer fluid")
        case .exteriorLight: return L10n.text("Exterior light")
        case .lowVoltageBattery: return L10n.text("12 V battery")
        case .tyrePressure: return L10n.text("Tyre pressure")
        }
    }
}

struct VehicleHealthDetails: Codable, Equatable, Sendable {
    let tyres: [TyrePressure]
    let warnings: [VehicleWarning]
    /// Warning categories for which the provider returned an explicit status. A category can
    /// be reported without being present in `warnings` (for example `NO_WARNING`). Keeping
    /// this separate prevents an absent response from being displayed as a healthy reading.
    var reportedWarnings: [VehicleWarning]
    var lightFailures: [String]
    /// Nested health-light wire IDs the car reported as failing but this build has not
    /// named (Polestar can add lights past the named range, IDs above 41). Kept so the
    /// report stays visible, and rendered as a raw ID; it is a reported value, so it
    /// counts toward the reported warning, and never renders through the lamp-name
    /// mapping as if the bulb were named.
    var unnamedLightFailureIds: [Int] = []
    var unknownWireFields: [VehicleRawWireField]?

    init(
        tyres: [TyrePressure],
        warnings: [VehicleWarning],
        reportedWarnings: [VehicleWarning] = [],
        lightFailures: [String] = [],
        unnamedLightFailureIds: [Int] = [],
        unknownWireFields: [VehicleRawWireField]? = nil
    ) {
        self.tyres = tyres
        self.warnings = warnings
        self.reportedWarnings = reportedWarnings
        self.lightFailures = lightFailures
        self.unnamedLightFailureIds = unnamedLightFailureIds
        self.unknownWireFields = unknownWireFields
    }

    private enum CodingKeys: String, CodingKey {
        case tyres, warnings, reportedWarnings, lightFailures, unnamedLightFailureIds, unknownWireFields
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        tyres = try c.decode([TyrePressure].self, forKey: .tyres)
        warnings = try c.decode([VehicleWarning].self, forKey: .warnings)
        reportedWarnings = try c.decodeIfPresent([VehicleWarning].self, forKey: .reportedWarnings) ?? []
        lightFailures = try c.decodeIfPresent([String].self, forKey: .lightFailures) ?? []
        unnamedLightFailureIds = try c.decodeIfPresent([Int].self, forKey: .unnamedLightFailureIds) ?? []
        unknownWireFields = try c.decodeIfPresent([VehicleRawWireField].self, forKey: .unknownWireFields)
    }
}
