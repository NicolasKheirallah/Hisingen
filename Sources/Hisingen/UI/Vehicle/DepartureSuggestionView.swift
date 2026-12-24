import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Weekday departure times read from recorded trips. Nothing changes until one is accepted.
@MainActor
struct DepartureSuggestionView: View {
    let vin: String
    var database = VehicleDatabase.shared
    @Environment(\.preferencesStore) private var preferences

    @State private var suggestions: [DepartureSuggestion]?
    @State private var accepted = 0

    var body: some View {
        DisclosureGroup(L10n.text("Departure times from your trips")) {
            VStack(alignment: .leading, spacing: 6) {
                if let suggestions, suggestions.isEmpty {
                    Text(L10n.text("No weekday has three morning departures in the last eight weeks."))
                        .hisCaptionLeading()
                }
                ForEach(suggestions ?? []) { row($0) }
            }
            .padding(.top, 4)
            .task(id: vin) { await load() }
        }
        .hisType(.caption)
    }

    private func row(_ suggestion: DepartureSuggestion) -> some View {
        let _ = accepted
        let name = Calendar.current.standaloneWeekdaySymbols[suggestion.weekday - 1]
        let time = Format.clockTime(hour: suggestion.minuteOfDay / 60, minute: suggestion.minuteOfDay % 60)
        let dates = suggestion.samples.map { $0.formatted(.dateTime.day().month().hour().minute()) }.joined(separator: ", ")
        let inUse = preferences.plannerReadyByMinute != nil
            && preferences.plannerWeekdayReadyBy[suggestion.weekday] == suggestion.minuteOfDay
        return VStack(alignment: .leading, spacing: 2) {
            HStack {
                Text(L10n.format("%@ at %@", name, time))
                Spacer()
                Button(L10n.text(inUse ? "In use" : "Use")) {
                    if preferences.plannerReadyByMinute == nil {
                        // Turning Ready By on for one day must not give the others a departure.
                        preferences.plannerWeekdayReadyBy = Dictionary(uniqueKeysWithValues: (1...7).map { ($0, -1) })
                        preferences.plannerReadyByMinute = suggestion.minuteOfDay
                    }
                    preferences.plannerWeekdayReadyBy[suggestion.weekday] = suggestion.minuteOfDay
                    accepted += 1
                }
                .buttonStyle(.hisSecondary)
                .disabled(inUse)
                .accessibilityLabel(L10n.format("Use %@ as Ready By on %@", time, name))
            }
            Text(L10n.format("%d departures: %@", suggestion.samples.count, dates))
                .hisCaptionLeading()
        }
    }

    private func load() async {
        let database = database
        let vin = vin
        let starts = await Task.detached { database.history.derivedTrips(for: vin, limit: 500).map(\.startedAt) }.value
        suggestions = DepartureSuggestion.make(tripStarts: starts, now: Date())
    }
}
