import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Edits a time of day held as minutes after midnight. The reader types it, steps it with the arrow
/// keys or picks a whole hour. The system's time field stays at one size however large the text is.
struct ClockTimePicker: View {
    let label: String
    @Binding var minuteOfDay: Int

    @Environment(\.preferencesStore) private var preferences
    @State private var text = ""
    @FocusState private var focused: Bool
    /// Which set of values the field was opened on. After an undo or an import, what is still typed
    /// here belongs to the values that were replaced.
    @State private var openedOn: Int?

    private var shown: String { Self.text(for: minuteOfDay) }

    var body: some View {
        HStack(spacing: 6) {
            HisTextField("", text: $text, label: label)
                .focused($focused)
                .monospacedDigit()
                .multilineTextAlignment(.trailing)
                .frame(width: (AppTimeFormat.current == .twentyFourHour ? 46 : 70) * preferences.textSize.scale)
                .onSubmit(save)
                .onKeyPress(.upArrow) { step(by: 15) }
                .onKeyPress(.downArrow) { step(by: -15) }
            Menu {
                ForEach(0..<24, id: \.self) { hour in
                    Button(Self.text(for: hour * 60)) { minuteOfDay = hour * 60 }
                }
            } label: {
                Image(systemName: "chevron.up.chevron.down")
                    .hisType(.micro)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .frame(width: 24, height: 24)
                    .contentShape(Rectangle())
            }
            .menuStyle(.button)
            .buttonStyle(.pressable)
            .menuIndicator(.hidden)
            .fixedSize()
            .accessibilityLabel(L10n.format("%@: %@", label, L10n.text("Whole hours")))
        }
        .onAppear {
            text = shown
            openedOn = preferences.settingsHistory.replacements
        }
        // What is being typed stays as typed while it already says the new time.
        .onChange(of: minuteOfDay) { if Self.minuteOfDay(from: text) != minuteOfDay { text = shown } }
        .onChange(of: focused) { _, isFocused in if !isFocused { save() } }
        // A click on a button or a switch leaves the focus here, so a whole time counts at once and a
        // shorter one after a pause.
        .onChange(of: text) { if Self.isWhole(text) { store() } }
        .task(id: text) {
            try? await Task.sleep(for: .milliseconds(800))
            if !Task.isCancelled { store() }
        }
        .onDisappear { if openedOn == preferences.settingsHistory.replacements { store() } }
    }

    /// Keeps a valid time and leaves the text as it is.
    private func store() {
        if let minute = Self.minuteOfDay(from: text), minute != minuteOfDay { minuteOfDay = minute }
    }

    /// Anything that is not a time goes back to the saved one.
    private func save() {
        guard let minute = Self.minuteOfDay(from: text) else {
            text = shown
            return
        }
        set(minute)
    }

    private func step(by minutes: Int) -> KeyPress.Result {
        let start = Self.minuteOfDay(from: text) ?? minuteOfDay
        set((start + minutes + 1_440) % 1_440)
        return .handled
    }

    private func set(_ minute: Int) {
        if minute != minuteOfDay { minuteOfDay = minute }
        text = Self.text(for: minute)
    }

    static func text(for minute: Int) -> String { Format.clockTime(hour: minute / 60, minute: minute % 60) }

    /// "7:30" and "0730" cannot be the start of a longer time, but "7" and "123" can, and on a
    /// 12-hour clock so can anything still without its half of the day.
    static func isWhole(_ text: String, format: AppTimeFormat = .current) -> Bool {
        guard format == .twentyFourHour || text.contains(where: \.isLetter) else { return false }
        let digits = text.filter(\.isNumber).count
        return digits == 4 || (digits == 3 && text.split { !$0.isNumber }.count == 2)
    }

    /// Reads "7", "730", "7:30", "07.30" and "7:30 PM", and whatever ``text(for:)`` writes.
    static func minuteOfDay(from text: String) -> Int? {
        let typed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        let groups = typed.split { !$0.isNumber }.map(String.init)
        var hour: Int, minute = 0
        switch (groups.count, groups.first?.count ?? 0) {
        case (1, 1...2): hour = Int(groups[0]) ?? 99
        case (1, 3...4): (hour, minute) = (Int(groups[0].dropLast(2)) ?? 99, Int(groups[0].suffix(2)) ?? 99)
        case (2, 1...2) where groups[1].count == 2: (hour, minute) = (Int(groups[0]) ?? 99, Int(groups[1]) ?? 99)
        default: return nil
        }
        func letters(_ text: String) -> String { text.lowercased().filter(\.isLetter) }
        var calendar = Calendar(identifier: .gregorian)
        calendar.locale = L10n.clockLocale
        let half = letters(typed)
        let isMorning = [letters(calendar.amSymbol), "am", "a"].contains(half)
        let isAfternoon = [letters(calendar.pmSymbol), "pm", "p"].contains(half)
        guard half.isEmpty || isMorning || isAfternoon else { return nil }
        if isAfternoon || isMorning {
            guard (1...12).contains(hour) else { return nil }
            hour = hour % 12 + (isAfternoon ? 12 : 0)
        }
        guard (0..<24).contains(hour), (0..<60).contains(minute) else { return nil }
        return hour * 60 + minute
    }
}
