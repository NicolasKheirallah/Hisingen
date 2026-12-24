import Foundation
@testable import HisingenSupport

/// A move of the Charging Planner from one device to another that has not happened yet. The previous
/// device keeps the plan until the move is safe.
struct PlanHandover: Equatable, Sendable {
    var target: PlannerExecutor
    var requestedAt: Date

    /// After this long the reader decides.
    static let timeout: TimeInterval = 10 * 60

    /// What was read back from the device that is to take over.
    struct Destination: Equatable, Sendable {
        /// The device's own timer or schedule is on, so it may start charging by itself.
        var hasOwnSchedule: Bool
    }

    enum Blocker: Equatable, Sendable {
        /// A window the previous device started is still running, or its end is unconfirmed.
        case previousStillOwns
        case destinationUnreadable
        case destinationHasSchedule
    }

    enum Decision: Equatable, Sendable {
        case complete
        case wait(Blocker)
        /// Only the reader can resolve it: keep the previous device, or switch anyway.
        case needsReader(Blocker)
    }

    func decide(previousOwns: Bool, destination: Destination?, now: Date) -> Decision {
        let blocker: Blocker
        if previousOwns {
            blocker = .previousStillOwns
        } else if let destination {
            guard destination.hasOwnSchedule else { return .complete }
            return .needsReader(.destinationHasSchedule)
        } else {
            blocker = .destinationUnreadable
        }
        return now.timeIntervalSince(requestedAt) >= Self.timeout ? .needsReader(blocker) : .wait(blocker)
    }

    static func text(for blocker: Blocker) -> String {
        switch blocker {
        case .previousStillOwns: return L10n.text("The previous device has not confirmed that its window ended.")
        case .destinationUnreadable: return L10n.text("The new device has sent no current reading.")
        case .destinationHasSchedule: return L10n.text("The new device has a schedule of its own and may start by itself.")
        }
    }
}

/// A planner window whose end this Mac slept through, so nobody knows whether the device stopped.
struct UnconfirmedPlanStop: Equatable, Sendable {
    var executor: PlannerExecutor
    var windowEnd: Date
}
