import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

struct LogFilter: Codable, Equatable, Hashable {
    enum Category: String, Codable, CaseIterable {
        case all, trips, charging, commands, activity

        var title: String {
            switch self {
            case .all: L10n.text("All")
            case .trips: L10n.text("Trips")
            case .charging: L10n.text("Charging")
            case .commands: L10n.text("Commands")
            case .activity: L10n.text("Observed Changes")
            }
        }
    }

    var category: Category = .all
    var text = ""

    var title: String {
        text.isEmpty ? category.title : L10n.format("%@ · %@", category.title, text)
    }

    var normalized: Self {
        Self(category: category, text: text.trimmingCharacters(in: .whitespacesAndNewlines))
    }

    static func folded(_ text: String) -> String {
        text.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: L10n.displayLocale)
    }

    var matcher: (Category, String) -> Bool {
        let terms = Self.folded(text).split(whereSeparator: \.isWhitespace).map(String.init)
        return { kind, label in
            (category == .all || category == kind) && terms.allSatisfy { label.contains($0) }
        }
    }

    func matches(category kind: Category, content: String) -> Bool {
        matcher(kind, Self.folded(content))
    }
}

extension PreferencesStore {
    private static let logFilterKey = "vehicle_log_filters_v1"

    func logFilters(for vin: String) -> [LogFilter] {
        let key = vin.normalizedVIN
        guard !privacyRedactionEnabled, !key.isEmpty, let data = d.dictionary(forKey: Self.logFilterKey)?[key] as? Data else { return [] }
        return (try? JSONDecoder().decode([LogFilter].self, from: data)) ?? []
    }

    func setLogFilter(_ filter: LogFilter, saved: Bool, for vin: String) {
        let key = vin.normalizedVIN
        let value = filter.normalized
        guard !key.isEmpty, value != LogFilter(), !privacyRedactionEnabled else { return }
        var filters = logFilters(for: key).filter { $0 != value }
        if saved { filters.insert(value, at: 0) }
        if filters.isEmpty {
            Self.removeDictionaryEntry(Self.logFilterKey, vin: key, from: d)
        } else if let data = try? JSONEncoder().encode(filters) {
            var values = d.dictionary(forKey: Self.logFilterKey) ?? [:]
            values[key] = data
            d.set(values, forKey: Self.logFilterKey)
        }
    }
}

struct LogMatch: Identifiable {
    let category: LogFilter.Category
    let key: String
    let date: Date
    let detail: String
    var id: String { category.rawValue + "|" + key }
}

@MainActor
private struct SearchPrivacyScope<Content: View>: View {
    @AppStorage(PreferencesStore.privacyRedactionKey) private var redacted = false
    @ViewBuilder let content: (Bool) -> Content

    var body: some View {
        content(redacted).id(redacted)
    }
}

@MainActor
struct LogSearchControl: View {
    let vin: String
    let truncated: Bool
    let loading: Bool
    let entries: (Bool) -> [LogMatch]
    /// The period the entries come from, named in the sheet: nothing outside it is searched.
    var scope = ""
    let canOpen: (LogFilter.Category) -> Bool
    let open: (LogMatch) -> Void
    @Environment(\.preferencesStore) private var store
    @State private var showLogSearch = false

    var body: some View {
        Button {
            showLogSearch = true
        } label: {
            HeaderIcon(symbol: "magnifyingglass")
        }
        .buttonStyle(.pressable)
        .help(L10n.text("Search Log"))
        .accessibilityLabel(L10n.text("Search Log"))
        .keyboardShortcut("f", modifiers: .command)
        .sheet(isPresented: $showLogSearch) {
            SearchPrivacyScope { redacted in
                LogSearchSheet(vin: vin, truncated: truncated, loading: loading,
                               entries: loading ? [] : entries(redacted),
                               scope: scope, canOpen: canOpen) { entry in
                    guard redacted == store.privacyRedactionEnabled else { return }
                    open(entry)
                    showLogSearch = false
                }
                .id(vin)
            }
            .defaultAppStorage(store.d)
        }
    }
}

extension HistoryDashboardView {
    var logSearchButton: some View {
        LogSearchControl(vin: state.identity.vin, truncated: snapshot.completeSince != nil,
                         loading: isLoading || loadedLifetimeKey != lifetimeLoadKey,
                         entries: { logEntries(redacted: $0) },
                         scope: periodTitle,
                         canOpen: { category in
                             usesPages && draws(.historyTimeline) || category == .charging && draws(.historyChargingCurve)
                         },
                         open: { openLogEntry($0) })
    }

    /// Opens an entry on its day in the timeline. A layout without the timeline opens a charge's curve.
    private func openLogEntry(_ match: LogMatch) {
        if match.category == .charging {
            guard chargingSessions.contains(where: { $0.id == match.key }) else { return }
            selectedSessionID = match.key
        }
        if match.category == .trips { expandedTripIDs.insert(match.key) }
        if usesPages, draws(.historyTimeline) {
            focusedDay = Calendar.current.startOfDay(for: match.date)
            timelineFilter = .all
            requestHistoryJump("timeline")
        } else {
            sessionFilter = nil
            sessionSearchText = ""
            sectionGroup = .charging
            requestHistoryJump("charging-curve")
        }
    }

    private func logEntries(redacted: Bool) -> [LogMatch] {
        let hidden = preferences.hiddenTripIDs(for: state.identity.vin).subtracting(restoredTripIDs)
        var rows: [LogMatch] = []
        for trip in snapshot.trips where !hidden.contains(trip.id) {
            var detail = Format.distance(km: trip.distanceKm, decimals: 1, unit: preferences.distanceUnit)
            if let purpose = snapshot.tripPurposes[trip.id] { detail += " · " + purpose.displayName }
            if !redacted {
                if let route = tripEnds(trip).route { detail += " · " + route }
                if let note = tripDetails[trip.id]?.note, !note.isEmpty { detail += " · " + note }
            }
            rows.append(LogMatch(category: .trips, key: trip.id, date: trip.endedAt, detail: detail))
        }
        for session in chargingSessions {
            let energy = session.wallbox?.energyKwh ?? session.energyDeliveredKwh
            var fields = [energy.isFinite && energy > 0 ? Format.energyKwh(energy) : L10n.text("Data unavailable")]
            if session.wallbox != nil { fields.append(L10n.text("Charger Energy")) }
            if !redacted {
                if let place = session.locationName, !place.isEmpty { fields.append(place) }
                if let note = sessionNotes[session.id], !note.isEmpty { fields.append(note) }
            }
            rows.append(LogMatch(category: .charging, key: session.id, date: session.startedAt,
                                 detail: fields.joined(separator: " · ")))
        }
        for record in commands {
            let action = RemoteCommand.title(forIdentifier: record.command)
            rows.append(LogMatch(category: .commands, key: record.id, date: record.executedAt,
                                 detail: L10n.format("%@ · %@", action, auditOutcome(record.status).label)))
        }
        for change in snapshot.activities {
            rows.append(LogMatch(category: .activity, key: change.id, date: change.timestamp,
                                 detail: L10n.format("%@ · %@", change.title, change.summary)))
        }
        return rows.sorted { $0.date == $1.date ? $0.id < $1.id : $0.date > $1.date }
    }
}

@MainActor
struct LogSearchSheet: View {
    let vin: String
    let truncated: Bool
    let loading: Bool
    let index: [(entry: LogMatch, label: String)]
    let scope: String
    let canOpen: (LogFilter.Category) -> Bool
    let open: (LogMatch) -> Void
    @Environment(\.preferencesStore) private var store
    @Environment(\.dismiss) private var dismiss
    @State private var filter = LogFilter()
    @State private var saved: [LogFilter] = []

    @FocusState private var focused: Bool

    init(vin: String, truncated: Bool, loading: Bool, entries: [LogMatch], scope: String = "",
         canOpen: @escaping (LogFilter.Category) -> Bool, open: @escaping (LogMatch) -> Void) {
        self.vin = vin
        self.truncated = truncated
        self.loading = loading
        self.scope = scope
        self.canOpen = canOpen
        self.open = open
        let formatter = Format.dateTimeFormatter
        index = entries.map { entry in
            let text = [entry.category.title, formatter.string(from: entry.date), entry.detail]
            return (entry, LogFilter.folded(text.joined(separator: " ")))
        }
    }

    var body: some View {
        let match = filter.matcher
        let matches = index.filter { match($0.entry.category, $0.label) }
        return VStack(alignment: .leading, spacing: 12) {
            HStack {
                TextField(L10n.text("Search Log"), text: $filter.text)
                    .focused($focused)
                    .onSubmit {
                        guard matches.count == 1, let entry = matches.first?.entry, canOpen(entry.category) else { return }
                        open(entry)
                    }
                Button(L10n.text("Done")) { dismiss() }.keyboardShortcut(.cancelAction)
            }
            HStack {
                Picker(L10n.text("History section category"), selection: $filter.category) {
                    ForEach(LogFilter.Category.allCases, id: \.self) { Text($0.title).tag($0) }
                }
                .labelsHidden()
                Spacer()
                if !store.privacyRedactionEnabled && !vin.isEmpty {
                    if !saved.isEmpty {
                        Menu(L10n.text("Saved filters")) {
                            ForEach(saved, id: \.self) { value in
                                Button(value.title) { filter = value }
                            }
                        }
                        .fixedSize()
                    }
                    let exists = saved.contains(filter.normalized)
                    Button(exists ? L10n.text("Delete") : L10n.text("Save")) {
                        store.setLogFilter(filter, saved: !exists, for: vin)
                        saved = store.logFilters(for: vin)
                    }
                    .disabled(filter.normalized == LogFilter())
                    .accessibilityValue(filter.normalized.title)
                }
            }
            if truncated && !loading { Text(L10n.text("Incomplete history")).hisType(.label) }
            if loading {
                ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                HStack(spacing: 6) {
                    Text(L10n.format("%d shown", matches.count))
                    if !scope.isEmpty {
                        Text("· " + L10n.format("Only the chosen period is searched: %@", scope))
                            .foregroundStyle(HisingenTheme.inkMuted)
                    }
                }
                .hisType(.label)
            }
            if !loading && matches.isEmpty {
                ContentUnavailableView(L10n.text("No matching records"), systemImage: "magnifyingglass")
            } else if !loading {
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 10) {
                        ForEach(matches, id: \.entry.id) { item in
                            let entry = item.entry
                            let title = L10n.format("%@ · %@", entry.category.title, Format.dateTimeFormatter.string(from: entry.date))
                            if canOpen(entry.category) {
                                NavigationRow(title: title, detail: entry.detail) { open(entry) }
                            } else {
                                VStack(alignment: .leading, spacing: 3) {
                                    Text(title).hisType(.body, weight: .medium)
                                    Text(entry.detail).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                                }
                                .accessibilityElement(children: .combine)
                            }
                            Divider()
                        }
                    }
                }
            }
        }
        .padding(18)
        .frame(width: 460, height: 480)
        .onAppear {
            saved = store.logFilters(for: vin)
            focused = true
        }
    }
}
