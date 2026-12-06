import Foundation
@testable import HisingenSupport

/// The plain values the vehicle report is written from. The Info tab fills this from the
/// live vehicle state and preferences, so the builder never touches a store, a panel or a
/// file, and both report formats answer one input.
struct VehicleReportInput: Sendable {
    var modelName: String?
    var modelYear: String?
    var vin: String
    var registrationNo: String?
    var internalVehicleIdentifier: String?
    var powertrainName: String
    /// The charging state as the report names it, or nil when the powertrain has no
    /// electric range: a nil here omits the Charging and Charge Target rows, as before.
    var chargingStateName: String?
    var chargeTargetPercent: Int?
    /// The "Last changed" note for a charge target the car set long ago, pre-computed by
    /// the Info tab from the same helper the charging card uses. The builder only appends
    /// it, so it stays independent of the UI.
    var chargeTargetNote: String?
    var odometerKm: Int?
    var distanceUnit: DistanceUnit
    var batteryPercent: Double?
    /// `VehicleState.primaryRangeKm` is an integer kilometre count; the report formats it.
    var rangeKm: Int?
    var exteriorPaint: String?
    var upholstery: String?
    var buildWeek: String?
    var pno34: String?
    var marketDelivery: String?
    var softwareVersion: String?
    var serviceDueInDays: Int?
    var inServiceDate: Date?
    var factoryWarrantyValidUntil: Date?
    var batteryEstimate: BatteryHealthEstimate?
    var parkingAddress: String?
    var latitude: Double?
    var longitude: Double?
    var dataTimestamp: Date
    var generatedAt: Date
    /// Screenshot privacy mode. When on, the VIN is masked to its last four characters, the
    /// registration and the parking address are left out, and the report says so. This is
    /// the same gate the panel's privacy-sensitive views follow.
    var redacted: Bool
}

/// Builds the vehicle report the Info tab offers: the same plain-text report Copy and
/// Export have written, and a PDF of the same rows for the share sheet. A report is easy
/// to paste or attach into an email or forum thread, so the screenshot-privacy switch
/// gates the VIN, registration and location in both formats.
enum VehicleReportBuilder {
    // MARK: - Text report

    static func textReport(_ input: VehicleReportInput) -> String {
        var lines: [String] = []
        func row(_ key: String, _ value: String?) {
            guard let value, !value.isEmpty else { return }
            lines.append("\(key): \(value)")
        }

        lines.append(L10n.text("Vehicle Report"))
        lines.append(String(repeating: "=", count: 44))
        row(L10n.text("Generated"), Format.dateTimeFormatter.string(from: input.generatedAt))
        row(L10n.text("Data From"), Format.relativeAge(since: input.dataTimestamp))
        if input.redacted {
            row(L10n.text("Privacy"), L10n.text("VIN, plate, and location redacted"))
        }
        lines.append("")

        row(L10n.text("Model"), [input.modelName, input.modelYear].compactMap { $0 }.joined(separator: " "))
        row(L10n.text("VIN"), input.redacted ? maskedVIN(input.vin) : input.vin)
        if !input.redacted { row(L10n.text("Registration"), input.registrationNo) }
        row(L10n.text("Vehicle ID"), input.internalVehicleIdentifier)
        row(L10n.text("Architecture"), input.powertrainName)
        if let odometer = input.odometerKm {
            row(L10n.text("Odometer"), Format.distance(km: odometer, grouped: true, unit: input.distanceUnit))
        }
        if let battery = input.batteryPercent {
            row(L10n.text("Battery"), String(format: "%.0f%%", locale: L10n.displayLocale, battery))
        }
        if let range = input.rangeKm {
            row(L10n.text("Range"), Format.distance(km: range, unit: input.distanceUnit))
        }
        if let charging = input.chargingStateName {
            row(L10n.text("Charging"), charging)
            if let target = input.chargeTargetPercent {
                var value = "\(target)%"
                if let note = input.chargeTargetNote {
                    value += " · " + note
                }
                row(L10n.text("Charge Target"), value)
            }
        }
        row(L10n.text("Exterior Paint"), input.exteriorPaint)
        row(L10n.text("Interior Trim"), input.upholstery)
        row(L10n.text("Factory Build Week"), input.buildWeek)
        row(L10n.text("Factory Spec (PNO34)"), input.pno34)
        row(L10n.text("Market Delivery"), input.marketDelivery)
        row(L10n.text("Backend-Reported Software"), input.softwareVersion)
        if let days = input.serviceDueInDays {
            row(L10n.text("Service Due"), L10n.format("in %d days", days))
        }
        if let inService = input.inServiceDate {
            row(L10n.text("In-Service Date"), Format.dateFormatter.string(from: inService))
        }
        if let warranty = input.factoryWarrantyValidUntil {
            row(L10n.text("Manufacturer Warranty"), Format.dateFormatter.string(from: warranty))
        }

        if let estimate = input.batteryEstimate {
            lines.append("")
            row(L10n.text("Calculated SoH"), String(format: "%.1f%%", locale: L10n.displayLocale, estimate.stateOfHealthPercent))
            row(L10n.text("Calculation Method"), L10n.text("Full-charge range estimate"))
            row(L10n.text("Last 100% calculation"), Format.dateTimeFormatter.string(from: estimate.recordedAt))
            row(L10n.text("Calculated Degradation"), String(format: "%.1f%%", locale: L10n.displayLocale, estimate.degradationPercent))
        }

        if !input.redacted {
            if let address = input.parkingAddress {
                lines.append("")
                row(L10n.text("Parking Address"), address)
            }
            if let latitude = input.latitude, let longitude = input.longitude {
                row(L10n.text("Coordinates"), String(format: "%.5f, %.5f", locale: L10n.displayLocale, latitude, longitude))
            }
        }

        lines.append("")
        lines.append(L10n.text("Generated by Hisingen. Calculated values are estimates, not vehicle telemetry."))
        return lines.joined(separator: "\n")
    }

    /// The VIN as the report may show it: masked to its last four characters under
    /// screenshot privacy, in full otherwise.
    static func maskedVIN(_ vin: String) -> String {
        String(repeating: "•", count: max(0, vin.count - 4)) + String(vin.suffix(4))
    }
}
