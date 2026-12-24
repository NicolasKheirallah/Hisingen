import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – the day timeline: every drive, charge, warning, change and command of the
// period in one list, a day at a time with the day's totals.

extension HistoryDashboardView {
    /// What the Timeline page lists. All is the day timeline; the others open that kind's own list,
    /// with its search, sorting and paging.
    enum TimelineFilter: String, CaseIterable, Hashable {
        case all, trips, charging, activity

        var title: String {
            switch self {
            case .all: L10n.text("All")
            case .trips: L10n.text("Trips")
            case .charging: L10n.text("Charging")
            case .activity: L10n.text("Activity")
            }
        }

        func shows(_ sectionID: String) -> Bool {
            switch sectionID {
            case "overview": true
            case "timeline": self == .all
            case "trips": self == .trips
            case "charging-sessions", "charging-curve": self == .charging
            default: self == .activity
            }
        }

        static func holding(_ sectionID: String) -> TimelineFilter {
            allCases.first { $0 != .all && $0.shows(sectionID) && sectionID != "overview" } ?? .all
        }
    }

    /// Days on one page of the timeline.
    static let timelineDaysPerPage = 7

    /// Choosing another period or car ends the focus, since the day belongs to the one it was set in.
    var focusedDay: Date? {
        get { dayFocus.flatMap { $0.scope == periodScopeKey ? $0.day : nil } }
        nonmutating set { dayFocus = newValue.map { ($0, periodScopeKey) } }
    }

    /// Opens the day a Spotlight result asked for, widening the period when the day is outside it.
    func openRequestedDay() {
        guard let target = LogDayRequest.shared.target, target.vin == state.identity.vin.normalizedVIN else { return }
        LogDayRequest.shared.target = nil
        if let range = activeRange, !range.contains(target.date) { period = .all }
        timelineFilter = .all
        focusedDay = Calendar.current.startOfDay(for: target.date)
        requestHistoryJump("timeline")
    }

    var spotlightKey: String {
        "\(state.identity.vin)_\(snapshotRevision)_\(logSettings.tripsInSpotlight)_\(preferences.privacyRedactionEnabled)"
            + "_\(preferences.hiddenTripIDs(for: state.identity.vin).count)_\(knownPlaces.hashValue)"
    }

    func publishTripsToSpotlight() {
        guard didInitialLoad, logSettings.tripsInSpotlight else { return }
        let hidden = preferences.hiddenTripIDs(for: state.identity.vin)
        let redacted = preferences.privacyRedactionEnabled
        TripSpotlight.replace(TripSpotlight.entries(
            for: snapshot.reportTrips.filter { !hidden.contains($0.id) }, vin: state.identity.vin,
            unit: preferences.distanceUnit) { redacted ? nil : tripEnds($0).route }, vin: state.identity.vin)
    }

    var derivedKey: String {
        let hidden = preferences.hiddenTripIDs(for: state.identity.vin).subtracting(restoredTripIDs)
        return "\(snapshotRevision)_\(hidden.sorted().joined(separator: ","))_\(sessionPendingDeletion?.id ?? "")_\(knownPlaces.hashValue)"
            + "_\(preferences.currencySymbol)_\(preferences.electricityRatePolicy)"
    }

    func loadDerived() async {
        guard didInitialLoad else { return }
        let input = LogDerived.Input(
            snapshot: snapshot, hiddenTripIDs: preferences.hiddenTripIDs(for: state.identity.vin).subtracting(restoredTripIDs),
            hiddenSessionID: sessionPendingDeletion?.id, range: activeRange, places: knownPlaces, details: tripDetails,
            rates: preferences.electricityRatePolicy, currency: preferences.currencySymbol, market: preferences.marketCountry)
        let derived = await Task.detached(priority: .userInitiated) { LogDerived.build(input) }.value
        guard !Task.isCancelled else { return }
        logDerived = derived
    }

    var timelineCard: some View {
        HistoryCardSurface {
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    HistorySectionHeading(symbol: "list.bullet.rectangle", title: L10n.text("Timeline"), color: HisingenTheme.ink)
                    Spacer()
                    Menu {
                        Button(L10n.text("Add Trip")) { tripEntry = .add }
                        Button(L10n.text("Add Session")) { beginAddingChargingSession() }
                        if state.powertrain.hasCombustionEngine {
                            Button(L10n.text("Add Fuel")) { showFuelSheet = true }
                        }
                    } label: {
                        Label(L10n.text("Add"), systemImage: "plus").hisType(.label, weight: .medium)
                    }
                    .menuStyle(.borderlessButton)
                    .fixedSize()
                }
                if let focusedDay {
                    HStack(spacing: 8) {
                        Text(L10n.format("Only %@", timelineDayTitle(focusedDay))).hisType(.label)
                        Button(L10n.text("Show all days")) { self.focusedDay = nil }
                            .buttonStyle(.hisSecondary)
                            .controlSize(.small)
                        Spacer()
                    }
                }
                PaginatedSection(items: focusedDay.map { day in logDerived.days.filter { $0.day == day } } ?? logDerived.days, pageSize: Self.timelineDaysPerPage,
                                 resetKeys: [periodScopeKey, "\(focusedDay?.timeIntervalSince1970 ?? 0)"],
                                 newerHelp: L10n.text("Show newer entries"), olderHelp: L10n.text("Show older entries"),
                                 emptyMessage: L10n.text("Nothing in this period")) { days, footer in
                    ForEach(days) { day in
                        timelineDay(day)
                        if day.id != days.last?.id { PanelRule() }
                    }
                    footer
                }
            }
        }
    }

    private func timelineDay(_ day: LogDay) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Text(timelineDayTitle(day.day))
                    .hisType(.body, weight: .semibold)
                    .foregroundStyle(HisingenTheme.ink)
                Spacer(minLength: 8)
                Text(timelineDayTotals(day))
                    .hisType(.label)
                    .monospacedDigit()
                    .foregroundStyle(HisingenTheme.inkMuted)
            }
            .accessibilityElement(children: .combine)
            .accessibilityAddTraits(.isHeader)
            ForEach(day.entries) { entry in
                timelineRow(entry).id(entry.id)
            }
        }
        .padding(.vertical, 2)
    }

    func timelineDayTitle(_ day: Date, now: Date = Date()) -> String {
        let calendar = Calendar.current
        if calendar.isDate(day, inSameDayAs: now) { return L10n.text("Today") }
        let sameYear = calendar.isDate(day, equalTo: now, toGranularity: .year)
        let style = Date.FormatStyle.dateTime.weekday(.wide).day().month(.wide).locale(L10n.displayLocale)
        return day.formatted(sameYear ? style : style.year())
    }

    private func timelineDayTotals(_ day: LogDay) -> String {
        var parts: [String] = []
        if day.distanceKm > 0 { parts.append(Format.distance(km: day.distanceKm, decimals: 0, unit: preferences.distanceUnit)) }
        if day.energyKwh > 0 { parts.append(L10n.format("%@ charged", Format.energyKwh(day.energyKwh))) }
        return parts.joined(separator: " · ")
    }

    @ViewBuilder
    private func timelineRow(_ entry: LogEntry) -> some View {
        switch entry {
        case .trip(let trip):
            tripRow(trip, inTimeline: true)
        case .charge(let session):
            chargingSessionButton(session, inTimeline: true)
        case .warning(let event):
            timelineLine(symbol: "exclamationmark.triangle", date: event.firstSeen, title: event.warning.displayName,
                         detail: event.clearedAt.map {
                             L10n.format("%@ · %@", L10n.text("Cleared"), Format.dateTimeFormatter.string(from: $0))
                         } ?? L10n.text("Still reported"),
                         tint: event.clearedAt == nil ? HisingenTheme.semanticWarning : HisingenTheme.inkMuted)
        case .change(let change):
            timelineLine(symbol: "clock.arrow.circlepath", date: change.timestamp, title: change.title, detail: change.summary)
        case .command(let record, let count):
            let outcome = auditOutcome(record.status)
            timelineLine(symbol: "command", date: record.executedAt, title: RemoteCommand.title(forIdentifier: record.command),
                         detail: count > 1 ? "\(outcome.label) · \(count)×" : outcome.label,
                         tint: record.status == "failed" ? HisingenTheme.semanticCritical : HisingenTheme.inkMuted)
        }
    }

    private func timelineLine(symbol: String, date: Date, title: String, detail: String,
                              tint: Color = HisingenTheme.inkMuted) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            HisSymbol(symbol)
                .hisType(.label)
                .foregroundStyle(tint)
                .frame(width: 16)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 1) {
                Text(title).hisType(.body).foregroundStyle(HisingenTheme.ink)
                Text(detail).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
            }
            .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 8)
            Text(Format.shortTime(date: date))
                .hisType(.label)
                .monospacedDigit()
                .foregroundStyle(HisingenTheme.inkMuted)
        }
        .padding(.vertical, 4)
        .accessibilityElement(children: .combine)
    }
}
