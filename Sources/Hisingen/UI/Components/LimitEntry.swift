import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// What a limit card needs to let the reader type a value instead of stepping to it.
struct LimitEntry {
    let title: String
    let unit: String
    let range: ClosedRange<Int>
    /// What the next command would change: a queued value when there is one, otherwise the reported one.
    let current: Int?
    let rangeText: String
    let command: (Int) -> RemoteCommand
}

/// A small edit button at the foot of a limit card. The card itself is one button that steps the limit,
/// so typing sits beside it, never inside it: this is a separate control with its own label, focus
/// stop and popover. The field takes digits only, shows the range the car allows, and Save stays off
/// until the number is inside it.
struct LimitEntryButton: View {
    let entry: LimitEntry
    let isAvailable: Bool
    let color: Color
    let send: (RemoteCommand) -> Void

    @State private var presented = false

    var body: some View {
        Button {
            presented = true
        } label: {
            Image(systemName: "square.and.pencil")
                .hisSymbolSize(13)
                .frame(minWidth: 24, minHeight: 24)
                .contentShape(Rectangle())
                .foregroundStyle(color)
        }
        .buttonStyle(.pressable)
        .disabled(!isAvailable)
        .help(L10n.text("Type a value"))
        .accessibilityLabel(L10n.text("Type a value"))
        .accessibilityValue(entry.title)
        .popover(isPresented: $presented, arrowEdge: .bottom) {
            LimitEntryForm(entry: entry, send: send) { presented = false }
        }
    }
}

struct LimitEntryForm: View {
    let entry: LimitEntry
    let send: (RemoteCommand) -> Void
    let close: () -> Void

    @State private var text: String
    @FocusState private var focused: Bool

    init(entry: LimitEntry, send: @escaping (RemoteCommand) -> Void, close: @escaping () -> Void) {
        self.entry = entry
        self.send = send
        self.close = close
        _text = State(initialValue: entry.current.map(String.init) ?? "")
    }

    private var value: Int? { LimitStepping.entry(text, within: entry.range) }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(entry.title)
                .hisType(.subhead)
                .foregroundStyle(HisingenTheme.inkMuted)
            VStack(alignment: .leading, spacing: 4) {
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    TextField("", text: $text)
                        .textFieldStyle(.plain)
                        .hisType(.displaySmall)
                        .monospacedDigit()
                        .frame(width: 72)
                        .focused($focused)
                        .onSubmit(commit)
                        .onChange(of: text) { _, new in
                            let digits = String(new.filter { $0 >= "0" && $0 <= "9" }.prefix(3))
                            if digits != new { text = digits }
                        }
                        .accessibilityLabel(entry.title)
                    Text(entry.unit)
                        .hisType(.body)
                        .foregroundStyle(HisingenTheme.inkMuted)
                }
                PanelRule()
            }
            Text(entry.rangeText)
                .hisType(.label)
                .foregroundStyle(HisingenTheme.inkMuted)
            HStack(spacing: 8) {
                Button(L10n.text("Cancel"), action: close)
                    .buttonStyle(.hisSecondary)
                    .keyboardShortcut(.cancelAction)
                Button(L10n.text("Save"), action: commit)
                    .buttonStyle(.hisProminent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(value == nil)
            }
        }
        .padding(16)
        .frame(width: 240)
        .onAppear { focused = true }
    }

    private func commit() {
        guard let value else { return }
        close()
        if value != entry.current { send(entry.command(value)) }
    }
}
