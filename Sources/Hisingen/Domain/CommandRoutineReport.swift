import Foundation

/// What is known about one step after a run.
enum CommandRoutineStepResult: Equatable, Sendable {
    /// A later reading from the car showed the effect.
    case observed
    /// The provider accepted the command. Nothing has shown the effect yet.
    case sent
    /// The request failed after it may have reached the car.
    case uncertain(reason: String)
    /// The command was refused before it reached the car.
    case notSent(reason: String)
    /// The run ended before this step.
    case skipped

    /// Whether a new run may offer this step. A sent or uncertain step may already have acted.
    var canRunAgain: Bool {
        switch self {
        case .notSent, .skipped: return true
        case .observed, .sent, .uncertain: return false
        }
    }
}

struct CommandRoutineStepReport: Equatable, Sendable {
    let command: RemoteCommand
    var result: CommandRoutineStepResult = .skipped
    /// The receipt that can still prove a sent step.
    var receiptID: UUID?
}

/// How a routine run ended and how far it got.
struct CommandRoutineReport: Equatable, Sendable {
    enum Outcome: Equatable, Sendable {
        /// The owner declined the start confirmation. Nothing was sent.
        case declined
        case completed
        /// A step cannot run on this car now, so nothing was sent.
        case blocked(stepIndex: Int, reason: String)
        /// A step did not send, so the steps after it were never attempted.
        case stopped(stepIndex: Int, reason: String)
        /// A step was sent, but the car did not confirm it, so the steps after it were not sent.
        case unconfirmed(stepIndex: Int, reason: String)
        /// The owner stopped the run before this step.
        case cancelled(stepIndex: Int)
    }

    let routine: CommandRoutine
    let vin: String
    var outcome: Outcome
    var steps: [CommandRoutineStepReport]

    var routineName: String { routine.name }
    var totalSteps: Int { steps.count }
    /// The steps the provider accepted, in the order they were sent.
    var sentSteps: [RemoteCommand] {
        steps.filter { $0.result == .sent || $0.result == .observed }.map(\.command)
    }
    /// Whether any step may have reached the car.
    var mayHaveActed: Bool { steps.contains { !$0.result.canRunAgain } }
}
