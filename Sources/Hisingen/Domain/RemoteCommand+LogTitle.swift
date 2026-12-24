import Foundation
@testable import HisingenSupport

extension RemoteCommand {
    /// The name of a stored command. The log keeps only the identifier, so a setting reads without its value.
    static func title(forIdentifier identifier: String) -> String {
        switch identifier {
        case "start-climate": L10n.text("Start climate")
        case "stop-climate": L10n.text("Stop climate")
        case "start-engine": L10n.text("Start engine")
        case "stop-engine": L10n.text("Stop engine")
        case "start-precleaning": L10n.text("Start air cleaning")
        case "stop-precleaning": L10n.text("Stop air cleaning")
        case "lock": L10n.text("Lock vehicle")
        case "lock-reduced-guard": L10n.text("Lock with reduced guard")
        case "unlock": L10n.text("Unlock vehicle")
        case "unlock-trunk": L10n.text("Unlock trunk")
        case "open-tailgate": L10n.text("Open tailgate")
        case "close-tailgate": L10n.text("Close tailgate")
        case "open-windows": L10n.text("Open all windows")
        case "close-windows": L10n.text("Close all windows")
        case "flash-lights": L10n.text("Flash lights")
        case "honk-flash": L10n.text("Honk and flash")
        case "honk-horn": L10n.text("Honk horn")
        case "set-charge-target": L10n.text("Set charge limit")
        case "set-amp-limit": L10n.text("Set current limit")
        case "start-charge-override": L10n.text("Charge now (override schedule)")
        case "stop-charge-override": L10n.text("Resume charging schedule")
        case "set-charge-timer": L10n.text("Save charging schedule")
        case "set-climate-timer": L10n.text("Save climate timer")
        case "delete-climate-timer": L10n.text("Delete climate timer")
        case "schedule-ota": L10n.text("Schedule software installation")
        case "install-ota": L10n.text("Install vehicle software now")
        case "cancel-ota": L10n.text("Cancel software installation")
        case "create-charge-location": L10n.text("Save charge location")
        case "rename-charge-location": L10n.text("Rename charge location")
        case "set-location-amp-limit": L10n.text("Set location current limit")
        case "set-location-min-soc": L10n.text("Set location minimum charge level")
        case "set-location-optimised-charging": L10n.text("Change optimised charging at location")
        case "delete-charge-location": L10n.text("Delete saved charge location")
        default: identifier.replacingOccurrences(of: "-", with: " ").capitalized
        }
    }
}
