import Foundation

/// A named, ordered sequence of Remote Commands sent to the selected vehicle one after another.
struct CommandRoutine: Codable, Equatable, Identifiable, Sendable {
    var id: UUID
    var name: String
    var steps: [RemoteCommand]
    /// Positions of the steps whose effect the car must confirm before the next step is sent.
    var confirmedSteps: Set<Int>

    init(id: UUID = UUID(), name: String, steps: [RemoteCommand], confirmedSteps: Set<Int> = []) {
        self.id = id
        self.name = name
        self.steps = steps
        self.confirmedSteps = confirmedSteps
    }

    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        id = try values.decode(UUID.self, forKey: .id)
        name = try values.decode(String.self, forKey: .name)
        steps = try values.decode([RemoteCommand].self, forKey: .steps)
        // Routines saved before a step could wait have no such key.
        confirmedSteps = try values.decodeIfPresent(Set<Int>.self, forKey: .confirmedSteps) ?? []
    }

    /// Whether the run holds after this step. Nothing follows the last step, so it never holds.
    func waits(after index: Int) -> Bool {
        confirmedSteps.contains(index) && index < steps.count - 1
    }

    /// The same routine with only the chosen steps, in their original order.
    func keeping(_ indices: Set<Int>) -> CommandRoutine {
        let kept = steps.indices.filter(indices.contains)
        return CommandRoutine(
            id: id, name: name, steps: kept.map { steps[$0] },
            confirmedSteps: Set(kept.enumerated().filter { confirmedSteps.contains($0.element) }.map(\.offset)))
    }

    /// Steps the owner must approve once, when the routine starts. Anything above routine risk
    /// qualifies: unlocking, opening windows or the tailgate, starting the engine, honking.
    var stepsNeedingConfirmation: [RemoteCommand] {
        steps.filter { $0.risk != .routine }
    }

    /// Whether every step may be sent with nobody there to approve it.
    var runsUnattended: Bool { !steps.isEmpty && steps.allSatisfy(AutomationCommandPolicy.allows) }

    /// Such a step needs its own permission when a rule starts the routine.
    var changesChargeValues: Bool {
        steps.contains {
            switch $0 {
            case .setChargeTarget, .setAmpLimit: return true
            default: return false
            }
        }
    }

    /// The commands a routine can contain. Honk, flash, software installs, timers and charge
    /// locations stay out: they are one-off actions, not part of a sequence the reader would
    /// repeat. The charge targets are the common settings; anything else is a single command away.
    static func stepChoices(engineRuntimeMinutes: Int) -> [RemoteCommand] {
        let climate = RemoteCommand.startClimate(
            temperatureCelsius: 0, frontLeftSeat: .unspecified, frontRightSeat: .unspecified,
            rearLeftSeat: .unspecified, rearRightSeat: .unspecified, steeringWheel: .unspecified)
        let charge = stride(from: 50, through: 100, by: 10).map { RemoteCommand.setChargeTarget($0) }
        return [climate, .stopClimate, .startPreCleaning, .stopPreCleaning,
                .lock, .unlock, .openWindows, .closeWindows, .openTailgate, .closeTailgate,
                .startEngine(runtimeMinutes: engineRuntimeMinutes), .stopEngine] + charge
    }
}
