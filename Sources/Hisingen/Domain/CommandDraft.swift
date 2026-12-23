import Foundation

/// A value the reader has chosen for the car and that the car has not reported back yet.
///
/// A control that follows the reading alone jumps back to the old value while the command is on its
/// way. One that keeps the choice for good shows a setting the car refused. The draft holds the choice
/// until the car reports a new value, the command fails, or nothing is heard of it.
struct CommandDraft<Value: Hashable & Sendable>: Hashable, Sendable {
    enum Stage: Hashable, Sendable {
        case idle
        /// Being chosen; nothing has been sent.
        case editing
        /// Handed to the command channel, no result yet.
        case sent
        /// The service took it. The car's own report is still to come.
        case accepted
    }

    private(set) var value: Value?
    private(set) var stage = Stage.idle

    mutating func edit(_ value: Value) {
        self.value = value
        stage = .editing
    }

    /// The value to send, or nil when it is what the car already has or is about to apply.
    mutating func commit(over current: Value?) -> Value? {
        guard stage == .editing, let value else { return nil }
        guard value != current else {
            clear()
            return nil
        }
        stage = .sent
        return value
    }

    mutating func resolve(succeeded: Bool) {
        guard stage == .sent else { return }
        if succeeded { stage = .accepted } else { clear() }
    }

    /// The wait for this stage ran out. A command that is still running keeps its draft.
    mutating func expire(commandIsRunning: Bool) {
        switch stage {
        case .sent: if !commandIsRunning { clear() }
        case .accepted: clear()
        case .idle, .editing: break
        }
    }

    /// The car reported a new value. It answers what was sent, but a reader still moving the control
    /// has not chosen yet, and dropping the draft would lose the value they let go of.
    mutating func reported() {
        if stage != .editing { clear() }
    }

    mutating func clear() {
        value = nil
        stage = .idle
    }

    /// How long to wait before ``expire(commandIsRunning:)``. A command refused before it was sent
    /// never reports a result, so `sent` is asked again every few seconds.
    var patience: Duration? {
        switch stage {
        case .idle, .editing: nil
        case .sent: .seconds(3)
        case .accepted: .seconds(120)
        }
    }
}
