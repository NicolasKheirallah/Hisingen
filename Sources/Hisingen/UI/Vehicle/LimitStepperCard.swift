import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// A limit with a minus and a plus: Charge Limit and Current Limit on Now.
///
/// Presses change the figure on the card at once and reach the car as one command, sent after the
/// reader stops pressing. Each write can hold the command channel for half a minute, so sending
/// every press would lock the card after the first one.
@MainActor
struct LimitStepperCard: View {
    let symbol: String
    let name: String
    let range: ClosedRange<Int>
    let step: LimitStep
    /// The value the car reports, or nil when it has not reported one.
    let current: Int?
    /// A change the car has accepted and not applied yet. Presses continue from it.
    let queued: Int?
    let note: String?
    let age: String?
    let vin: String
    let entry: LimitEntry?
    let gate: ControlsCommandGate
    /// Whether the panel already says a refresh is needed, so the card does not repeat it.
    let refreshIsExplained: Bool
    let format: (Int) -> String
    let command: (Int) -> RemoteCommand

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.dynamicTypeSize) private var typeSize
    @Environment(\.preferencesStore) private var preferences
    @State private var draft: Int?
    @State private var phase = Phase.idle

    private enum Phase { case idle, waiting, due, sent, checking }

    /// Long enough for the next press, short enough to feel like the press did something.
    static let sendDelay: Duration = .milliseconds(1_200)

    private var base: Int? { draft ?? queued ?? current }
    private var probe: RemoteCommand { command(base ?? range.upperBound) }
    private var sending: Bool { gate.isSending(probe) }

    private var detail: String? {
        if sending { return L10n.text("Sending…") }
        if draft != nil { return L10n.text("Not sent yet") }
        let availability = gate.availability(probe)
        if availability != .available, !(refreshIsExplained && availability == .unavailableUntilRefresh) {
            return availability.shortReason
        }
        return note ?? age
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            VStack(alignment: .leading, spacing: 4) {
                HStack(alignment: .top, spacing: ControlCardMetrics.headSpacing) {
                    Text(name)
                        .hisType(.label)
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .fixedSize(horizontal: false, vertical: true)
                    Spacer(minLength: ControlCardMetrics.headGap)
                    if sending {
                        ProgressView().controlSize(.mini)
                    } else {
                        CardSymbol(name: symbol, kind: .still, waiting: false, color: HisingenTheme.inkMuted)
                    }
                }
                Text((draft ?? current).map(format) ?? L10n.text("Unavailable"))
                    .hisType(.title)
                    .foregroundStyle(HisingenTheme.ink)
                    .hisAdjustedValue(draft ?? current, reduceMotion: reduceMotion)
                if let detail {
                    Text(detail)
                        .hisType(.label)
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(name)
            .accessibilityValue([(draft ?? current).map(format) ?? L10n.text("Unavailable"), detail]
                .compactMap { $0 }.joined(separator: ", "))
            .accessibilityAdjustableAction { direction in
                switch direction {
                case .increment: change(to: next(.up))
                case .decrement: change(to: next(.down))
                @unknown default: break
                }
            }
            Spacer(minLength: 0)
            HStack(spacing: 6) {
                stepButton("minus", to: next(.down), label: next(.down).map { L10n.format("Lower to %@", format($0)) } ?? L10n.text("Minimum"))
                stepButton("plus", to: next(.up), label: next(.up).map { L10n.format("Raise to %@", format($0)) } ?? L10n.text("Maximum"))
                Spacer(minLength: 0)
                if let entry {
                    LimitEntryButton(entry: entry, isAvailable: gate.availability(probe).isAvailable,
                                     color: HisingenTheme.inkMuted, send: gate.send)
                }
            }
            .padding(.top, 6)
        }
        .multilineTextAlignment(.leading)
        .padding(ControlCardMetrics.padding)
        .frame(maxWidth: .infinity, minHeight: typeSize.isAccessibilitySize ? 56 : 96, maxHeight: .infinity,
               alignment: .topLeading)
        .background(HisingenTheme.palette.studioFill)
        .task(id: "\(draft ?? -1)|\(phase)") {
            switch phase {
            case .waiting:
                try? await Task.sleep(for: Self.sendDelay)
                if !Task.isCancelled { phase = .due }
            case .sent:
                // A command refused after dispatch never reports as running, so nothing would
                // clear the figure the reader asked for.
                try? await Task.sleep(for: .seconds(3))
                if !Task.isCancelled { phase = .checking }
            default: break
            }
        }
        // Sent from `onChange`, not from the task: the task holds the gate it started with, and
        // another command may have begun or ended since.
        .onChange(of: phase) { _, phase in
            if phase == .due { sendDraft() }
            if phase == .checking {
                if gate.remoteCommandInProgress { self.phase = .sent } else { reset() }
            }
        }
        .onChange(of: gate.remoteCommandInProgress) { _, busy in
            guard !busy else { return }
            if phase == .due { sendDraft() } else if phase == .sent || phase == .checking { reset() }
        }
        .onChange(of: vin) { reset() }
        .onDisappear {
            // Closing the panel keeps the change. Switching car must not: the command would go
            // to whichever car is active now.
            if phase == .waiting || phase == .due, preferences.vin.normalizedVIN == vin.normalizedVIN { sendDraft() }
            reset()
        }
    }

    private enum Direction { case up, down }

    private func next(_ direction: Direction) -> Int? {
        guard let base else { return nil }
        switch direction {
        case .up: return LimitStepping.raised(base, within: range, step: step)
        case .down: return LimitStepping.lowered(base, within: range, step: step)
        }
    }

    private func change(to value: Int?) {
        guard let value, gate.availability(command(value)).isAvailable else { return }
        draft = value
        phase = .waiting
    }

    private func reset() {
        draft = nil
        phase = .idle
    }

    private func sendDraft() {
        guard let draft else { return reset() }
        // Stepped back to where it started: there is nothing to tell the car.
        guard draft != queued ?? current else { return reset() }
        switch gate.availability(command(draft)) {
        case .available:
            phase = .sent
            gate.send(command(draft))
        case .unavailableWhileBusy:
            break
        default:
            reset()
        }
    }

    private func stepButton(_ symbol: String, to value: Int?, label: String) -> some View {
        let enabled = value.map { gate.availability(command($0)).isAvailable } ?? false
        return Button {
            change(to: value)
        } label: {
            Image(systemName: symbol)
                .hisSymbolSize(12)
                .foregroundStyle(enabled ? HisingenTheme.ink : HisingenTheme.inkMuted)
                .frame(minWidth: 34, minHeight: 28)
                .overlay(Rectangle().strokeBorder(enabled ? HisingenTheme.ink : HisingenTheme.hairline, lineWidth: 1))
                .contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
        .disabled(!enabled)
        .help(label)
        .accessibilityLabel(label)
    }
}
