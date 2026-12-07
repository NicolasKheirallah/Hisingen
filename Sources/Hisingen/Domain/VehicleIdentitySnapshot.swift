import Foundation
@testable import HisingenSupport

struct VehicleIdentitySnapshot: Codable, Equatable, Sendable {
    var availability: VehicleAvailability
    /// When the availability frame was reported by the vehicle (wire field 1). `nil` when
    /// absent or in snapshots persisted before retention existed.
    var availabilityReportedAt: Date? = nil
    /// Undecoded availability wire fields, captured raw for future classification.
    var availabilityUnknownWireFields: [VehicleRawWireField]? = nil
    /// Premium VOC subscription state, from the Energy API. `nil` when the provider has no such
    /// resource (Polestar) or the read failed, which is distinct from a known lapse (`false`).
    var hasPremiumSubscription: Bool? = nil
    var modelName: String?
    var modelYear: String?
    var registrationNo: String?
    var vin: String
    var ownerFirstName: String?
    var externalColour: String?
    var gearbox: String?
    var structureWeek: String?
    var internalVehicleIdentifier: String?
    var pno34: String?
    var accountMarket: String?
    var upholstery: String?
    var steeringOrientation: String?
    var driveType: String?
    var enginePowerKw: Double?
    var grossWeightKg: Int?
    var numberOfSeats: Int?
    var numberOfDoors: Int? = nil
    var imageData: Data?
    var interiorImageData: Data?
    var usageMode: String?
    var unavailableReason: String?

    var usageModeDisplayName: String? {
        guard let usageMode else { return nil }
        let raw = usageMode.trimmingCharacters(in: .whitespacesAndNewlines).uppercased()
        let token = raw.hasPrefix("USAGE_MODE_") ? String(raw.dropFirst("USAGE_MODE_".count)) : raw
        switch token {
        case "", "0", "UNSPECIFIED": return nil
        case "ABANDONED": return L10n.text("Abandoned")
        case "INACTIVE": return L10n.text("Inactive")
        case "CONVENIENCE": return L10n.text("Convenience")
        case "ACTIVE": return L10n.text("Active")
        case "DRIVING": return L10n.text("Driving")
        case "ENGINE_ON": return L10n.text("Engine Running")
        case "ENGINE_OFF": return L10n.text("Engine Stopped")
        default: return L10n.format("Unrecognised state: %@", token.replacingOccurrences(of: "_", with: " ").capitalized)
        }
    }

    init(
        availability: VehicleAvailability,
        availabilityReportedAt: Date? = nil,
        availabilityUnknownWireFields: [VehicleRawWireField]? = nil,
        modelName: String? = nil,
        modelYear: String? = nil,
        registrationNo: String? = nil,
        vin: String,
        ownerFirstName: String? = nil,
        externalColour: String? = nil,
        gearbox: String? = nil,
        structureWeek: String? = nil,
        internalVehicleIdentifier: String? = nil,
        pno34: String? = nil,
        accountMarket: String? = nil,
        upholstery: String? = nil,
        steeringOrientation: String? = nil,
        driveType: String? = nil,
        enginePowerKw: Double? = nil,
        grossWeightKg: Int? = nil,
        numberOfSeats: Int? = nil,
        numberOfDoors: Int? = nil,
        imageData: Data? = nil,
        interiorImageData: Data? = nil,
        usageMode: String? = nil,
        unavailableReason: String? = nil,
        hasPremiumSubscription: Bool? = nil
    ) {
        self.availability = availability
        self.availabilityReportedAt = availabilityReportedAt
        self.availabilityUnknownWireFields = availabilityUnknownWireFields
        self.modelName = modelName
        self.modelYear = modelYear
        self.registrationNo = registrationNo
        self.vin = vin
        self.ownerFirstName = ownerFirstName
        self.externalColour = externalColour
        self.gearbox = gearbox
        self.structureWeek = structureWeek
        self.internalVehicleIdentifier = internalVehicleIdentifier
        self.pno34 = pno34
        self.accountMarket = accountMarket
        self.upholstery = upholstery
        self.steeringOrientation = steeringOrientation
        self.driveType = driveType
        self.enginePowerKw = enginePowerKw
        self.grossWeightKg = grossWeightKg
        self.numberOfSeats = numberOfSeats
        self.numberOfDoors = numberOfDoors
        self.imageData = imageData
        self.interiorImageData = interiorImageData
        self.usageMode = usageMode
        self.unavailableReason = unavailableReason
        self.hasPremiumSubscription = hasPremiumSubscription
    }

    /// Fills this snapshot's nil identity metadata from a richer source. Presence facts the
    /// portal owns (availability, usage mode, availability reason) never copy over, so a
    /// consumer-side placeholder cannot shadow fresher portal telemetry.
    func overlayingGaps(from source: VehicleIdentitySnapshot) -> VehicleIdentitySnapshot {
        var copy = self
        if copy.modelName == nil { copy.modelName = source.modelName }
        if copy.modelYear == nil { copy.modelYear = source.modelYear }
        if copy.registrationNo == nil { copy.registrationNo = source.registrationNo }
        if copy.ownerFirstName == nil { copy.ownerFirstName = source.ownerFirstName }
        if copy.structureWeek == nil { copy.structureWeek = source.structureWeek }
        if copy.internalVehicleIdentifier == nil { copy.internalVehicleIdentifier = source.internalVehicleIdentifier }
        if copy.pno34 == nil { copy.pno34 = source.pno34 }
        if copy.accountMarket == nil { copy.accountMarket = source.accountMarket }
        if copy.numberOfDoors == nil { copy.numberOfDoors = source.numberOfDoors }
        if copy.imageData == nil { copy.imageData = source.imageData }
        if copy.interiorImageData == nil { copy.interiorImageData = source.interiorImageData }
        return copy
    }
}
