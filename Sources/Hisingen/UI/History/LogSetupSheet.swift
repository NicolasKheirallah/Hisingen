import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The trip rules of one car's Log, and the way to the places they name.
@MainActor
struct LogSetupSheet: View {
    let places: [NamedPlace]
    let history: HistoryWorkspace
    let onPlacesChange: () -> Void
    let save: ([TripRule]) -> Void

    @Environment(\.dismiss) private var dismiss
    @State private var rules: [TripRule]
    @State private var placesRequest: PlacesSheet.Request?

    init(settings: LogSettings, places: [NamedPlace], history: HistoryWorkspace, onPlacesChange: @escaping () -> Void,
         save: @escaping ([TripRule]) -> Void) {
        self.places = places
        self.history = history
        self.onPlacesChange = onPlacesChange
        self.save = save
        _rules = State(initialValue: settings.rules)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Log Setup")).hisType(.heading, weight: .semibold)
            ScrollView { rulesSection.padding(.trailing, 8) }
                .frame(maxHeight: 460)
                .fixedSize(horizontal: false, vertical: true)
            PanelRule()
            HStack {
                explanation(L10n.text("Trips that start or end inside a place show its name. A removed place also turns off the rules that watch it."))
                Spacer(minLength: 8)
                Button(L10n.text("Named Places…")) { placesRequest = PlacesSheet.Request() }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
            }
            HStack {
                Spacer()
                Button(L10n.text("Cancel"), role: .cancel) { dismiss() }
                Button(L10n.text("Save")) {
                    save(rules)
                    dismiss()
                }
                .buttonStyle(.hisProminent)
                .keyboardShortcut(.defaultAction)
            }
        }
        .padding(16)
        .frame(width: 440)
        .sheet(item: $placesRequest) { PlacesSheet(request: $0, history: history, onChange: onPlacesChange) }
    }

    private func section(_ title: String, @ViewBuilder content: () -> some View) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(title).hisType(.body, weight: .semibold).accessibilityAddTraits(.isHeader)
            content()
        }
    }

    private func explanation(_ text: String) -> some View {
        Text(text).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
            .fixedSize(horizontal: false, vertical: true)
    }

    // MARK: - Rules

    private var rulesSection: some View {
        section(L10n.text("Trip rules")) {
            explanation(L10n.text("A rule classifies trips you have not classified yourself. The first one that fits decides."))
            ForEach($rules) { $rule in
                VStack(alignment: .leading, spacing: 6) {
                    HStack {
                        Picker(L10n.text("Purpose"), selection: $rule.purpose) {
                            ForEach(TripPurpose.allCases) { Text($0.displayName).tag($0) }
                        }
                        .labelsHidden()
                        .fixedSize()
                        Picker(L10n.text("Days"), selection: $rule.weekdays) {
                            Text(L10n.text("Any day")).tag(Set<Int>())
                            Text(L10n.text("Weekdays")).tag(Set(2...6))
                            Text(L10n.text("Weekends")).tag(Set([1, 7]))
                        }
                        .labelsHidden()
                        .fixedSize()
                        Spacer()
                        removeButton(L10n.text("Remove rule")) { rules.removeAll { $0.id == rule.id } }
                    }
                    HStack(spacing: 6) {
                        hourPicker(L10n.text("From"), selection: $rule.fromHour)
                        hourPicker(L10n.text("To"), selection: $rule.toHour)
                        Picker(L10n.text("Place"), selection: $rule.place) {
                            Text(L10n.text("Any place")).tag("")
                            ForEach(places) { Text($0.name).tag($0.id) }
                            if !rule.place.isEmpty, !places.contains(where: { $0.id == rule.place }) {
                                Text(L10n.text("Removed place")).tag(rule.place)
                            }
                        }
                        .labelsHidden()
                        .fixedSize()
                    }
                    if !rule.hasCondition {
                        Text(L10n.text("Choose days, hours or a place. A rule without any does nothing."))
                            .hisType(.label).foregroundStyle(HisingenTheme.semanticWarning)
                    }
                }
                .padding(.vertical, 4)
            }
            Button(L10n.text("Add Rule")) {
                rules.append(TripRule(purpose: .business, weekdays: Set(2...6), fromHour: 7, toHour: 18))
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
        }
    }

    private func hourPicker(_ title: String, selection: Binding<Int>) -> some View {
        Picker(title, selection: selection) {
            ForEach(0..<24, id: \.self) { Text(Format.clockTime(hour: $0)).tag($0) }
        }
        .fixedSize()
    }

    private func removeButton(_ title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) { Image(systemName: "minus.circle").hisType(.body) }
            .buttonStyle(.pressable)
            .help(title)
            .accessibilityLabel(title)
    }
}
