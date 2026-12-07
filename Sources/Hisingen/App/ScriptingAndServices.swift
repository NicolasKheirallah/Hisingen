import AppKit
import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// Shared formatting helper used by both AppleScript commands and macOS Services so both
/// surfaces read the same snapshot and respect Screenshot Privacy Mode.
@MainActor
enum VehicleScriptingBridge {
    static func statusSummary(vehicleQuery: String?, preferences: PreferencesStore = .shared) -> String {
        guard let state = AutomationHandoff.snapshot(for: vehicleQuery)?.0 else {
            return L10n.text("No vehicle data is available yet.")
        }
        let name = preferences.formattedVehicleTitle(
            vin: state.identity.vin,
            modelName: state.identity.modelName,
            modelYear: state.identity.modelYear,
            registrationNo: state.identity.registrationNo,
            fallbackBrand: state.model.brand
        )
        var parts: [String] = [name]
        if let pct = state.energy.batteryPercentage {
            parts.append(String(format: "%.0f%%", locale: L10n.displayLocale, pct))
        }
        if let km = state.energy.rangeKm {
            let unit = preferences.distanceUnit
            parts.append("\(unit.convert(km: km)) \(unit.suffix)")
        }
        if state.isCharging {
            parts.append(L10n.text("Charging"))
        }
        if let locked = state.exteriorStatus?.isLocked {
            parts.append(locked ? L10n.text("Locked") : L10n.text("Unlocked"))
        }
        return parts.joined(separator: " · ")
    }
}

/// AppleScript command: `tell application "Hisingen" to vehicle status [vehicle "…"]`
@objc(HisingenVehicleStatusScriptCommand)
final class HisingenVehicleStatusScriptCommand: NSScriptCommand {
    override func performDefaultImplementation() -> Any? {
        let query = evaluatedArguments?["vehicle"] as? String
        if Thread.isMainThread {
            return MainActor.assumeIsolated {
                VehicleScriptingBridge.statusSummary(vehicleQuery: query)
            }
        }
        return DispatchQueue.main.sync {
            MainActor.assumeIsolated {
                VehicleScriptingBridge.statusSummary(vehicleQuery: query)
            }
        }
    }
}

/// AppleScript command: `tell application "Hisingen" to refresh vehicle`
@objc(HisingenRefreshScriptCommand)
final class HisingenRefreshScriptCommand: NSScriptCommand {
    override func performDefaultImplementation() -> Any? {
        let run: @MainActor () -> String = {
            guard let refresh = AutomationHandoff.refreshAction else {
                return L10n.text("Hisingen is still launching. Try again in a moment.")
            }
            refresh()
            return L10n.text("Refresh requested – Hisingen is fetching the latest vehicle data.")
        }
        if Thread.isMainThread {
            return MainActor.assumeIsolated { run() }
        }
        return DispatchQueue.main.sync {
            MainActor.assumeIsolated { run() }
        }
    }
}

/// AppleScript command: `tell application "Hisingen" to send vehicle command "lock" [vehicle "…"]`
/// Routes every command through `CommandLineCommandTable.parse` and `AutomationHandoff.send`
/// so capability checks, authorization, and confirmation rules are never bypassed.
@objc(HisingenSendCommandScriptCommand)
final class HisingenSendCommandScriptCommand: NSScriptCommand {
    override func performDefaultImplementation() -> Any? {
        guard let rawCommand = directParameter as? String else {
            return L10n.text("Specify a vehicle command name.")
        }
        let tokens = rawCommand.split(whereSeparator: \.isWhitespace).map(String.init)
        guard let name = tokens.first else {
            return L10n.text("Specify a vehicle command name.")
        }
        let vehicleQuery = evaluatedArguments?["vehicle"] as? String
        let positionalArgs = Array(tokens.dropFirst())
        suspendExecution()
        // Cocoa scripting runs the command on the main thread and the task only touches it there.
        nonisolated(unsafe) let scriptCommand = self
        Task { @MainActor in
            let command: RemoteCommand
            do {
                let operands = CommandLineOperands(positionals: positionalArgs)
                command = try CommandLineCommandTable.command(
                    identifiedBy: name,
                    operands: operands,
                    defaults: CommandLineDefaults(
                        climateTemperatureCelsius: PreferencesStore.shared.remoteClimateTemperature
                    )
                )
            } catch let error as CommandLineUsageError {
                scriptCommand.resumeExecution(withResult: error.message)
                return
            } catch {
                scriptCommand.resumeExecution(withResult: error.localizedDescription)
                return
            }
            let message = await AutomationHandoff.send(
                command,
                vehicle: vehicleQuery,
                preferences: .shared,
                origin: .deepLink
            )
            scriptCommand.resumeExecution(withResult: message)
        }
        return nil
    }
}

/// macOS Services provider (`NSServices` in Info.plist) allowing any macOS app to insert
/// the current vehicle status summary via the system Services menu.
@MainActor
final class HisingenServicesProvider: NSObject {
    @objc func insertVehicleStatus(
        _ pboard: NSPasteboard,
        userData: String?,
        error: AutoreleasingUnsafeMutablePointer<NSString?>
    ) {
        let summary = VehicleScriptingBridge.statusSummary(vehicleQuery: nil)
        pboard.clearContents()
        pboard.setString(summary, forType: .string)
    }
}
