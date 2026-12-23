import AppKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Lets a chart answer the keyboard and VoiceOver actions by moving its own scrub selection, so
/// the callout that a pointer shows is the one the keyboard shows.
///
/// Left and Right step through readings, Up and Down jump to the next or previous peak, G and
/// Shift-G to a missing interval, Home and End to the ends, and D asks for a date.
struct ChartKeyboardNavigation: ViewModifier {
    let readings: () -> [ChartReading]
    let spacing: ChartSpacing
    let source: String
    @Binding var selection: Date?

    @State private var choosingDate = false
    @State private var chosenDate = Date()

    private enum Move {
        case step(forward: Bool), peak(forward: Bool), gap(forward: Bool), end(last: Bool)
    }

    func body(content: Content) -> some View {
        content
            .focusable()
            .onKeyPress(keys: [.leftArrow, .rightArrow, .upArrow, .downArrow, .home, .end]) { press in
                // Modified arrows belong to the window.
                guard press.modifiers.isDisjoint(with: [.command, .option, .control]) else { return .ignored }
                switch press.key {
                case .leftArrow: move(.step(forward: false))
                case .rightArrow: move(.step(forward: true))
                case .upArrow: move(.peak(forward: true))
                case .downArrow: move(.peak(forward: false))
                case .home: move(.end(last: false))
                default: move(.end(last: true))
                }
                return .handled
            }
            .onKeyPress(characters: CharacterSet(charactersIn: "gGdD")) { press in
                guard press.modifiers.isDisjoint(with: [.command, .option, .control]) else { return .ignored }
                if press.characters.lowercased() == "d" {
                    askForDate()
                } else {
                    move(.gap(forward: !press.modifiers.contains(.shift)))
                }
                return .handled
            }
            .accessibilityAction(named: Text(L10n.text("Next reading"))) { move(.step(forward: true)) }
            .accessibilityAction(named: Text(L10n.text("Previous reading"))) { move(.step(forward: false)) }
            .accessibilityAction(named: Text(L10n.text("Next peak"))) { move(.peak(forward: true)) }
            .accessibilityAction(named: Text(L10n.text("Previous peak"))) { move(.peak(forward: false)) }
            .accessibilityAction(named: Text(L10n.text("Next missing interval"))) { move(.gap(forward: true)) }
            .accessibilityAction(named: Text(L10n.text("Previous missing interval"))) { move(.gap(forward: false)) }
            .accessibilityAction(named: Text(L10n.text("Choose date"))) { askForDate() }
            .popover(isPresented: $choosingDate) {
                VStack(alignment: .leading, spacing: 8) {
                    DatePicker(L10n.text("Date"), selection: $chosenDate, displayedComponents: [.date, .hourAndMinute])
                    Button(L10n.text("Show reading")) {
                        choosingDate = false
                        let navigator = ChartNavigator(readings(), spacing: spacing)
                        show(navigator.nearest(to: chosenDate), in: navigator)
                    }
                    .keyboardShortcut(.defaultAction)
                }
                .padding(12)
            }
    }

    private func askForDate() {
        chosenDate = selection ?? readings().map(\.date).max() ?? Date()
        choosingDate = true
    }

    private func move(_ move: Move) {
        let navigator = ChartNavigator(readings(), spacing: spacing)
        let current = selection.flatMap { navigator.nearest(to: $0) }
        switch move {
        case .step(let forward):
            show(navigator.step(from: current, forward: forward), in: navigator)
        case .peak(let forward):
            show(navigator.jump(to: navigator.peaks, from: current, forward: forward), in: navigator,
                 otherwise: L10n.text("No more peaks"))
        case .gap(let forward):
            show(navigator.jump(to: navigator.gaps, from: current, forward: forward), in: navigator,
                 otherwise: L10n.text("No more missing intervals"))
        case .end(let last):
            show(last ? navigator.readings.indices.last : navigator.readings.indices.first, in: navigator)
        }
    }

    private func show(_ index: Int?, in navigator: ChartNavigator, otherwise: String? = nil) {
        guard let index else {
            if let otherwise { announce(otherwise) }
            return
        }
        selection = navigator.readings[index].date
        announce(navigator.announcement(at: index, source: source))
    }

    private func announce(_ text: String) {
        AccessibilityNotification.Announcement(text).post()
    }
}

extension View {
    func chartKeyboardNavigation(selection: Binding<Date?>, source: String, spacing: ChartSpacing,
                                 readings: @escaping () -> [ChartReading]) -> some View {
        modifier(ChartKeyboardNavigation(readings: readings, spacing: spacing, source: source, selection: selection))
    }
}
