import Foundation
@testable import HisingenSupport

/// What an unattended path may send.
///
/// A schedule or a location trigger fires while nobody is at the Mac to answer a confirmation
/// sheet or a device-owner prompt, so the action it carries has to be one the vehicle service
/// would accept without either. That is exactly the routine tier: the same set
/// `CommandCoordinator` already runs silently for `.automation` origins. Anything a person has
/// to approve stays a tap in the Controls tab.
enum AutomationCommandPolicy {
    static func targetVIN(_ selectedVIN: String?, knownVINs: [String]) -> String? {
        let available = Set(knownVINs.map(\.normalizedVIN).filter { !$0.isEmpty })
        if let selected = selectedVIN?.normalizedVIN, !selected.isEmpty {
            return available.contains(selected) ? selected : nil
        }
        return available.count == 1 ? available.first : nil
    }

    /// Whether an unattended path may carry `command`. The check is on risk rather than an
    /// allowlist of cases, so a command a future provider adds at routine risk becomes
    /// schedulable without editing a table that would then disagree with the coordinator.
    static func allows(_ command: RemoteCommand) -> Bool {
        command.risk == .routine
    }

    static let chargeTargets = Array(stride(from: 50, through: 100, by: 10))
    static let chargeCurrents = [6, 8, 10, 13, 16]

    static func allowsFromRule(_ command: RemoteCommand, chargeValues: Bool) -> Bool {
        switch command {
        case .setChargeTarget(let target): return chargeValues && (50...100).contains(target)
        case .setAmpLimit(let amps): return chargeValues && (6...32).contains(amps)
        default: return allows(command)
        }
    }

    /// The actions offered when the reader builds a schedule or a trigger. Only the ones a
    /// reader actually plans around: locking, closing the windows, climate and cabin cleaning,
    /// and the charging override. Charge targets and timers are one-off settings, not events.
    static func choices() -> [RemoteCommand] {
        [
            .lock,
            .closeWindows,
            .startClimate(
                temperatureCelsius: 0, frontLeftSeat: .unspecified, frontRightSeat: .unspecified,
                rearLeftSeat: .unspecified, rearRightSeat: .unspecified, steeringWheel: .unspecified),
            .stopClimate,
            .startPreCleaning,
            .stopPreCleaning,
            .startChargingOverride,
            .stopChargingOverride,
        ].filter(allows)
    }

    /// Whether sending `command` a second time after an unclear failure does no harm. A failure
    /// can be a request the car already acted on (a timeout), so an unattended retry is only made
    /// for commands that end in the same state however many times they run. An allowlist rather
    /// than the risk class: a new routine command is not retried until someone has decided it can
    /// be.
    static func isSafeToRepeat(_ command: RemoteCommand) -> Bool {
        switch command {
        case .lock, .closeWindows, .startClimate, .stopClimate, .startPreCleaning, .stopPreCleaning,
             .startChargingOverride, .stopChargingOverride:
            return true
        default:
            return false
        }
    }

    /// The climate settings the reader saved for remote starts.
    struct SavedClimate: Equatable, Sendable {
        var temperatureCelsius: Float
        var frontLeftSeat: HeatingLevel
        var frontRightSeat: HeatingLevel
        var rearLeftSeat: HeatingLevel
        var rearRightSeat: HeatingLevel
        var steeringWheel: HeatingLevel

        /// The climate start these settings describe.
        var startCommand: RemoteCommand {
            .startClimate(
                temperatureCelsius: temperatureCelsius,
                frontLeftSeat: frontLeftSeat, frontRightSeat: frontRightSeat,
                rearLeftSeat: rearLeftSeat, rearRightSeat: rearRightSeat,
                steeringWheel: steeringWheel)
        }
    }

    /// The climate start a schedule or a trigger stores is a neutral template: no temperature and
    /// no heating. Sent as it is, the car would run on its own defaults and ignore the settings
    /// the reader saved, which the calendar preconditioning does use. A template becomes the
    /// saved settings here; a command that already names a temperature or a heating level is sent
    /// unchanged.
    static func resolved(_ command: RemoteCommand, saved: SavedClimate) -> RemoteCommand {
        guard case .startClimate(let temperature, let frontLeft, let frontRight,
                                 let rearLeft, let rearRight, let steeringWheel) = command,
              temperature == 0,
              [frontLeft, frontRight, rearLeft, rearRight, steeringWheel].allSatisfy({ $0 == .unspecified })
        else { return command }
        return saved.startCommand
    }
}
