import Foundation

/// The text an owner can paste into the public compatibility issue. It is built from an allow
/// list, so a VIN, plate, name, position or account can never ride along.
enum CompatibilityReport {
    static func text(state: VehicleState, appVersion: String) -> String {
        var lines = [
            "Owner report (not verified by the maintainers)",
            "Brand: \(state.model.brand.displayName)",
            "Model: \(state.identity.modelName ?? "not reported")",
            "Model year: \(state.identity.modelYear ?? "not reported")",
            "Connection: \(state.providerReport?.channel.rawValue ?? "not reported")",
            "Hisingen version: \(appVersion)",
            "",
            "Capabilities as the app assessed them:"
        ]
        let profile = state.capabilityProfile
        lines += VehicleCapability.displayed.map { "- \($0.rawValue): \(profile.support(for: $0).rawValue)" }
        return lines.joined(separator: "\n") + "\n"
    }
}
