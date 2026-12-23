import AppKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension EnvironmentValues {
    /// The result of the last remote command, so a control can let go of a value the car refused.
    @Entry var lastCommandFeedback: RemoteCommandFeedback?
}

/// Ends a draft on the car's new report, on a failed command, or when its wait runs out.
@MainActor
private struct CommandDraftSettling<Value: Hashable & Sendable>: ViewModifier {
    @Binding var draft: CommandDraft<Value>
    let reported: Value?
    let gate: ControlsCommandGate
    let identifier: String

    @Environment(\.lastCommandFeedback) private var feedback
    @State private var checks = 0

    func body(content: Content) -> some View {
        content
            .onChange(of: reported) { draft.reported() }
            .onChange(of: feedback?.id) {
                guard let feedback, feedback.commandIdentifier == identifier,
                      feedback.targetVIN.map({ $0.normalizedVIN == gate.state.identity.vin.normalizedVIN }) ?? true
                else { return }
                draft.resolve(succeeded: feedback.success)
            }
            .task(id: "\(draft.stage)|\(checks)") {
                guard let patience = draft.patience else { return }
                try? await Task.sleep(for: patience)
                if !Task.isCancelled { checks &+= 1 }
            }
            // Judged here and not in the task, which holds the gate it started with.
            .onChange(of: checks) { draft.expire(commandIsRunning: gate.remoteCommandInProgress) }
    }
}

extension View {
    func settles<Value: Hashable & Sendable>(
        _ draft: Binding<CommandDraft<Value>>, reported: Value?, gate: ControlsCommandGate, identifier: String
    ) -> some View {
        modifier(CommandDraftSettling(draft: draft, reported: reported, gate: gate, identifier: identifier))
    }
}

/// A slider that writes one setting to the car. The knob stays where the reader left it while the
/// command is on its way.
@MainActor
struct CommandSlider: View {
    let label: String
    /// Where the knob rests without a draft.
    let position: Int
    /// What the car has or is about to apply; nil when it has no value of its own.
    let current: Int?
    /// Said for a setting with no value to show.
    var unset = L10n.text("Vehicle default")
    let range: ClosedRange<Int>
    let step: Int
    let gate: ControlsCommandGate
    @Binding var draft: CommandDraft<Int>
    let format: (Int) -> String
    let command: (Int) -> RemoteCommand

    @Environment(\.preferencesStore) private var preferences
    @State private var dragging = false
    @State private var movedInDrag = false
    @State private var due = 0

    var body: some View {
        Slider(
            value: Binding(
                get: { Double(draft.value ?? position) },
                set: { value in
                    let rounded = Int(value.rounded())
                    movedInDrag = dragging
                    if rounded != draft.value ?? position { draft.edit(rounded) }
                }
            ),
            in: Double(range.lowerBound)...Double(range.upperBound),
            step: Double(step),
            onEditingChanged: { editing in
                dragging = editing
                if editing { movedInDrag = false } else if movedInDrag, Self.pointerIsInUse { commit() }
            }
        )
        .tint(HisingenTheme.accent)
        .accessibilityLabel(label)
        .accessibilityValue(draft.value.map(format) ?? current.map(format) ?? unset)
        .settles($draft, reported: current, gate: gate, identifier: command(position).identifier)
        // A press of an arrow key or a VoiceOver step begins and ends an edit of its own, so only the
        // last one is sent, once the reader has paused.
        .task(id: draft) {
            guard draft.stage == .editing else { return }
            try? await Task.sleep(for: LimitStepperCard.sendDelay)
            if !Task.isCancelled { due &+= 1 }
        }
        .onChange(of: due) { if !dragging { commit() } }
        .onDisappear {
            if preferences.vin.normalizedVIN == gate.state.identity.vin.normalizedVIN { commit() }
        }
    }

    /// The current event outlives the click it came from, so an old one does not count.
    private static var pointerIsInUse: Bool {
        guard let event = NSApplication.shared.currentEvent,
              [.leftMouseDown, .leftMouseDragged, .leftMouseUp].contains(event.type) else { return false }
        return ProcessInfo.processInfo.systemUptime - event.timestamp < 0.5
    }

    private func commit() {
        guard let value = draft.commit(over: current) else { return }
        gate.send(command(value))
    }
}
