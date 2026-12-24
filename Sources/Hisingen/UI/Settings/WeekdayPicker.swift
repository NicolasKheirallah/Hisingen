import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Seven day marks in the reader's own week order. An empty set means every day and draws every
/// mark as chosen; at least one day always stays on.
@MainActor
struct WeekdayPicker: View {
    let title: String
    @Binding var days: Set<Int>
    var calendar: Calendar = .current

    private var chosen: Set<Int> { days.isEmpty ? Set(1...7) : days }

    var body: some View {
        HStack(spacing: 2) {
            ForEach(Self.order(calendar), id: \.self) { day in mark(day) }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(title)
    }

    private func mark(_ day: Int) -> some View {
        let isOn = chosen.contains(day)
        let isLast = isOn && chosen.count == 1
        let name = Self.names(\.standaloneWeekdaySymbols)[day - 1]
        return Button {
            days = Self.toggled(day, in: days)
        } label: {
            Text(Self.names(\.veryShortStandaloneWeekdaySymbols)[day - 1])
                .hisType(.label, weight: isOn ? .semibold : .regular)
                .foregroundStyle(isOn ? HisingenTheme.canvas : HisingenTheme.inkMuted)
                .frame(minWidth: 22, minHeight: 22)
                .background(isOn ? HisingenTheme.ink : Color.clear)
                .overlay { Rectangle().strokeBorder(isOn ? HisingenTheme.ink : HisingenTheme.hairline, lineWidth: 1) }
                .contentShape(Rectangle())
        }
        .buttonStyle(.pressable)
        .help(isLast ? L10n.text("At least one day stays on.") : name)
        .accessibilityLabel(name)
        .accessibilityHint(isLast ? L10n.text("At least one day stays on.") : "")
        .accessibilityAddTraits(isOn ? .isSelected : [])
    }

    /// The set after pressing `day`. All seven is stored as empty.
    static func toggled(_ day: Int, in days: Set<Int>) -> Set<Int> {
        var result = days.isEmpty ? Set(1...7) : days
        if !result.contains(day) {
            result.insert(day)
        } else if result.count > 1 {
            result.remove(day)
        }
        return result.count == 7 ? [] : result
    }

    static func order(_ calendar: Calendar) -> [Int] {
        (0..<7).map { (calendar.firstWeekday - 1 + $0) % 7 + 1 }
    }

    private static func names(_ path: KeyPath<DateFormatter, [String]?>) -> [String] {
        let formatter = DateFormatter()
        formatter.locale = L10n.displayLocale
        return formatter[keyPath: path] ?? []
    }

    /// "Every day", "Weekdays", "Weekends" or the days by name, in week order.
    static func summary(_ days: Set<Int>, calendar: Calendar = .current) -> String {
        if days.isEmpty || days.count == 7 { return L10n.text("Every day") }
        if days == Set(2...6) { return L10n.text("Weekdays") }
        if days == [1, 7] { return L10n.text("Weekends") }
        let names = names(\.shortStandaloneWeekdaySymbols)
        return order(calendar).filter(days.contains).map { names[$0 - 1] }.joined(separator: ", ")
    }
}
