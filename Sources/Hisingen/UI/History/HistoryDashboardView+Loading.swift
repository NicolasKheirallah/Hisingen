import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

extension HistoryDashboardView {
    // MARK: - Loading

    /// Deliberately built from the *inputs* that define the window, not from `activeRange` –
    /// a day-based period's bounds derive from `Date()`, and folding that into the key would
    /// make `.task(id:)` re-fire on every render. "Now" only needs to move the window when the
    /// user refreshes or new telemetry arrives, both of which bump `refreshToken`.
    var periodLoadKey: String {
        let custom = period == .custom
            ? "\(customRangeStart.timeIntervalSince1970)_\(customRangeEnd.timeIntervalSince1970)"
            : ""
        return "\(state.identity.vin)_\(period.rawValue)_\(custom)_\(refreshToken)_\(dataToken)"
    }

    /// What the reader is looking at, without the data tokens: a list goes back to its first page
    /// when the period changes, not each time the car reports.
    var periodScopeKey: String {
        period == .custom ? "\(state.identity.vin)_\(customRangeStart)_\(customRangeEnd)" : "\(state.identity.vin)_\(period.rawValue)"
    }

    var lifetimeLoadKey: String { "\(state.identity.vin)_\(refreshToken)" }

    // MARK: - Data identities for chart animation

    /// Identity of the period-scoped snapshot: counts plus the newest row timestamps change
    /// exactly when a reload delivers different data, so charts animate when the data lands
    /// rather than on the load key (which flips before the async query returns).
    var periodDataKey: String {
        let air = snapshot.airQualityRecords
        return "t\(snapshot.trips.count).\(snapshot.trips.first?.endedAt.timeIntervalSince1970 ?? 0)" +
            "_s\(snapshot.chargingSessions.count).\(snapshot.chargingSessions.first?.startedAt.timeIntervalSince1970 ?? 0)" +
            "_r\(snapshot.telemetryRecords.count).\(snapshot.telemetryRecords.first?.timestamp.timeIntervalSince1970 ?? 0)" +
            "_a\(air.count).\(air.last?.timestamp.timeIntervalSince1970 ?? 0)" +
            "_y\(tyreRecords.count).\(tyreRecords.first?.timestamp.timeIntervalSince1970 ?? 0)" +
            "_w\(warningEvents.count).\(warningEvents.first?.clearedAt?.timeIntervalSince1970 ?? 0)"
    }

    /// Identity of the lifetime series (battery health, all-time odometer, fuel, cabin
    /// climate) that only reload on `lifetimeLoadKey`.
    var lifetimeDataKey: String {
        "b\(batteryHealthRecords.count).\(batteryHealthRecords.first?.timestamp.timeIntervalSince1970 ?? 0)" +
            "_o\(allTimeTelemetryRecords.count).\(allTimeTelemetryRecords.first?.timestamp.timeIntervalSince1970 ?? 0)" +
            "_f\(fuelEntries.count).\(fuelEntries.first?.date.timeIntervalSince1970 ?? 0)" +
            "_c\(cabinClimateRecords.count).\(cabinClimateRecords.last?.timestamp.timeIntervalSince1970 ?? 0)"
    }

    /// Identity of the selected session's loaded samples – covers both the session switch
    /// and the async sample load landing.
    var sessionCurveKey: String {
        "\(selectedSessionID ?? "")_\(selectedSessionSamples.count)" +
            "_\(selectedSessionSamples.first?.timestamp.timeIntervalSince1970 ?? 0)"
    }

    var tripPresentationKey: String {
        let hidden = preferences.hiddenTripIDs(for: state.identity.vin).subtracting(restoredTripIDs)
        return "\(snapshotRevision)_\(locale.identifier)_\(tripSort.rawValue)_\(tripFilterText)_\(hidden.sorted().joined(separator: ","))_\(snapshot.tripPurposes.hashValue)"
    }

    var sessionPresentationKey: String {
        "\(snapshotRevision)_\(sessionPendingDeletion?.id ?? "")_\(locale.identifier)_\(preferences.privacyRedactionEnabled)_\(sessionSearchText.trimmingCharacters(in: .whitespacesAndNewlines))_\(String(describing: sessionFilter))"
    }

    var sessionCurveLoadKey: String {
        "\(selectedSession?.id ?? "")_\(overlayPreviousSession)_\(periodDataKey)"
    }

    /// Repeats the missing-price scan only when a different set of sessions is loaded.
    var spotCostKey: String { "\(state.identity.vin)_\(didInitialLoad)_\(chargingSessions.count)" }

    /// Full reload (manual refresh, fuel edits).
    func bumpRefresh() { refreshToken &+= 1 }

    /// Period-scoped reload only (fresh telemetry arrived).
    func bumpDataToken() { dataToken &+= 1 }

    /// The shortest time between two reloads that new readings cause. A charging car on the live
    /// stream can report every few seconds, and each reload reruns every query of the period.
    static let readingReloadInterval: TimeInterval = 30

    static func readingReloadDelay(lastLoad: Date, now: Date) -> TimeInterval {
        min(readingReloadInterval, max(0, readingReloadInterval - now.timeIntervalSince(lastLoad)))
    }

    /// Restarted by each new reading. The wait counts from the last load, so a steady stream of
    /// readings cannot postpone the reload.
    func reloadForNewReading() async {
        guard let load = lastDataLoad, load.reading != state.dataTimestamp else { return }
        do { try await Task.sleep(for: .seconds(Self.readingReloadDelay(lastLoad: load.startedAt, now: Date()))) }
        catch { return }
        guard lastDataLoad?.reading != state.dataTimestamp else { return }
        bumpDataToken()
    }

    /// Row cap for the period-scoped queries. "All" is generous but still bounded so a
    /// long-lived database can't stall the tab; the other periods rarely approach it. Trips
    /// are additionally capped inside `loadDashboardData`; trip derivation itself enforces a
    /// fixed telemetry-row ceiling.
    var rowCap: Int { period == .all ? 10_000 : 3_000 }

    /// Above what any period holds in practice, so distance, cost and comparisons are complete.
    var tripCap: Int { 10_000 }

    func loadDashboardData() async {
        isLoading = true
        lastDataLoad = (state.dataTimestamp, Date())

        let lifetimeKey = lifetimeLoadKey
        let query = HistoryWorkspace.DashboardQuery(
            vin: state.identity.vin, range: activeRange,
            rowCap: rowCap, tripCap: tripCap,
            capacityKwh: history.usableCapacityKwh(vin: state.identity.vin, state: state),
            hasElectricRange: state.powertrain.hasElectricRange,
            hasCombustionEngine: state.powertrain.hasCombustionEngine,
            ratePolicy: preferences.electricityRatePolicy)

        let loaded = await history.dashboard(matching: query,
                                             loadLifetime: loadedLifetimeKey != lifetimeKey,
                                             keeping: lifetime)

        // A load cancelled by a newer key must not clear the loading flag the replacement
        // already set, so the flags reset only on the success path.
        guard !Task.isCancelled else { return }
        if !didInitialLoad, let initialChargingSessionID, period != .all,
           !loaded.dashboard.storeUnreadable,
           !loaded.dashboard.chargingSessions.contains(where: {
               $0.id.caseInsensitiveCompare(initialChargingSessionID) == .orderedSame
           }) {
            period = .all
            return
        }
        isLoading = false
        didInitialLoad = true
        snapshot = loaded.dashboard
        snapshotRevision &+= 1
        lifetime = loaded.lifetime
        presentation = loaded.presentation
        if loadedLifetimeKey != lifetimeKey { loadedLifetimeKey = lifetimeKey }
        // Reloads arrive on their own while the car reports, so an open trip stays open.
        expandedTripIDs.formIntersection(loaded.dashboard.reportTrips.map(\.id))
        sessionNotes = loaded.dashboard.sessionNotes
        tripDetails = loaded.dashboard.tripDetails
        applyTripRules()
        refreshSearchLabels()
        let hidden = preferences.hiddenTripIDs(for: query.vin).subtracting(restoredTripIDs)
        hiddenTripRows = loaded.dashboard.reportTrips.filter { hidden.contains($0.id) }
        // `selectedSession` resolves to nil on its own when the remembered id isn't in the
        // current range, so the curve card just hides; the saved preference is kept so the
        // curve reappears if the range later includes that session again.
    }

    func refreshSearchLabels() {
        let formatter = Format.dateTimeFormatter
        let showsPlaces = !preferences.privacyRedactionEnabled
        let places = knownPlaces
        tripDateStrings = Dictionary(snapshot.reportTrips.map { trip in
            var words = [formatter.string(from: trip.startedAt), formatter.string(from: trip.endedAt)]
            if let purpose = snapshot.tripPurposes[trip.id] { words.append(purpose.displayName) }
            if showsPlaces {
                let ends = TripEnds(trip, details: tripDetails[trip.id], places: places)
                words += [ends.start, ends.end, tripDetails[trip.id]?.note].compactMap { $0 }
            }
            return (trip.id, words.joined(separator: " "))
        },
                                     uniquingKeysWith: { first, _ in first })
        sessionLabelStrings = Dictionary(chargingSessions.map { ($0.id, sessionLabel($0)) },
                                         uniquingKeysWith: { first, _ in first })
    }

    func loadSessionCurves() async {
        let selection = selectedSession
        if selection?.id != loadedSessionCurveID {
            selectedSessionSamples = []
            selectedSessionChargerPower = []
            selectedSessionCurvePoints = []
            previousSessionCurve = []
            loadedSessionCurveID = nil
        }
        guard let session = selection else { return }
        let previous = overlayPreviousSession
            ? chargingSessions.drop(while: { $0.id != session.id }).dropFirst().first
            : nil
        let curves = await history.sessionCurves(for: session, overlaying: previous)
        guard !Task.isCancelled else { return }
        selectedSessionSamples = curves.samples
        selectedSessionChargerPower = curves.chargerPower
        selectedSessionCurvePoints = curves.current
        previousSessionCurve = curves.previous
        loadedSessionCurveID = session.id
    }

    /// Tibber's slots with the grid fee when Tibber is connected and still holds them (about a
    /// month back), otherwise the market price for the reader's zone from the local price cache.
    func loadSessionPrices() async {
        guard let session = selectedSession else {
            selectedSessionPrices = nil
            loadedSessionPricesID = nil
            return
        }
        if loadedSessionPricesID != session.id { selectedSessionPrices = nil }
        let start = session.wallbox?.startedAt ?? session.startedAt
        let end = session.wallbox?.endedAt ?? session.endedAt ?? Date()
        var series = await homeCharging?.sessionPriceSeries(from: start, to: end)
        if series == nil {
            let zone = preferences.electricityPriceZone
            let calendar = ElectricityPriceService.stockholmCalendar
            var points: [ElectricityPricePoint] = []
            var day = calendar.startOfDay(for: start)
            // A session spans a day or two, so this asks for at most a couple of day files.
            while day <= end {
                points = await ElectricityPriceService.shared.historicalPrices(zone: zone, day: day)
                guard let next = calendar.date(byAdding: .day, value: 1, to: day) else { break }
                day = next
            }
            series = SessionPriceSeries.spot(points, policy: preferences.electricityRatePolicy, from: start, to: end)
        }
        guard !Task.isCancelled, selectedSession?.id == session.id else { return }
        selectedSessionPrices = series
        loadedSessionPricesID = session.id
    }

    func loadTripPresentation() async {
        if !tripFilterText.isEmpty {
            do { try await Task.sleep(for: .milliseconds(140)) } catch { return }
        }
        let source = snapshot.trips
        let hidden = preferences.hiddenTripIDs(for: state.identity.vin).subtracting(restoredTripIDs)
        let search = tripFilterText
        let sort = tripSort
        let dates = tripDateStrings
        let reportTrips = snapshot.reportTrips
        let purposes = snapshot.tripPurposes
        let loaded = await Task.detached(priority: .userInitiated) {
            HistoryTripPresentation.build(
                from: source, reportTrips: reportTrips, purposes: purposes, hidden: hidden, searchText: search,
                sort: sort, dateStrings: dates
            )
        }.value
        guard !Task.isCancelled else { return }
        tripPresentation = loaded
        hiddenTripRows = snapshot.reportTrips.filter { hidden.contains($0.id) }
    }

    func loadSessionPresentation() async {
        let search = sessionSearchText.trimmingCharacters(in: .whitespacesAndNewlines)
        if !search.isEmpty {
            do { try await Task.sleep(for: .milliseconds(140)) } catch { return }
        }
        let sessions = chargingSessions
        let labels = sessionLabelStrings
        let filter = sessionFilter
        let unknownLocation = L10n.text("Unknown location")
        let loaded = await Task.detached(priority: .userInitiated) {
            let names: [String: String]
            if case .place? = filter { names = HistoryInsights.groupedChargingLocationNames(sessions) }
            else { names = [:] }
            let matches = sessions.filter { session in
                (filter?.contains(session, groupedLocation: names[session.id] ?? unknownLocation) ?? true)
                    && (search.isEmpty || (labels[session.id] ?? "").localizedCaseInsensitiveContains(search))
            }
            return filter == .peakPower ? matches.sorted { $0.peakPowerKw > $1.peakPowerKw } : matches
        }.value
        guard !Task.isCancelled else { return }
        filteredSessionRows = loaded
    }
}
