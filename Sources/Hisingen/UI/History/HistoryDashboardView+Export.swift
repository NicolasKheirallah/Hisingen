import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – what the export sheet offers and what each choice writes.

extension HistoryDashboardView {
    var exportSheet: some View {
        LogExportSheet(periodTitle: periodTitle, unavailable: { exportProblem($0, scope: $1) },
                       items: LogExportItem.allCases.filter { $0 != .fuel || state.powertrain.hasCombustionEngine }) { item, format, scope in
            runExport(item, as: format, scope: scope)
        }
    }

    /// The Log's newer dialogs, apart from the body so it stays quick to type-check.
    var exportAndReceiptDialogs: some View {
        Color.clear
            .sheet(isPresented: $showExportSheet) { exportSheet }
            .confirmationDialog(L10n.text("Remove this receipt?"), isPresented: Binding(
                get: { receiptPendingRemoval != nil }, set: { if !$0 { receiptPendingRemoval = nil } }
            ), presenting: receiptPendingRemoval) { session in
                Button(L10n.text("Remove Receipt"), role: .destructive) { removeReceipt(of: session) }
                Button(L10n.text("Cancel"), role: .cancel) {}
            } message: { _ in
                Text(L10n.text("The copy on this Mac is deleted. The file you chose it from is not touched."))
            }
    }

    private func exportProblem(_ item: LogExportItem, scope: HistoryWorkspace.ExportScope) -> String? {
        let nothing = L10n.text("Nothing in this period")
        switch item {
        case .trips: return scope == .selectedPeriod && aggregateTrips.isEmpty ? nothing : nil
        case .chargingSessions: return scope == .selectedPeriod && chargingSessions.isEmpty ? nothing : nil
        case .homeStatement: return chargingSessions.contains { $0.place == .home } ? nil : nothing
        case .sessionSamples:
            return selectedSession == nil || selectedSessionSamples.isEmpty
                ? L10n.text("Open a charging session with samples first.") : nil
        case .sessionPrices:
            return selectedSession == nil || selectedSessionPrices == nil || loadedSessionPricesID != selectedSession?.id
                ? L10n.text("Open a charging session with prices first.") : nil
        default: return storeUnreadable ? L10n.text("History could not be read") : nil
        }
    }

    private func runExport(_ item: LogExportItem, as format: LogExportItem.Format, scope: HistoryWorkspace.ExportScope) {
        func table(_ kind: HistoryWorkspace.ExportKind, _ name: String) {
            exportThroughWorkspace(kind, name: name, scope: scope, format: format == .xlsx ? .xlsx : .csv)
        }
        switch item {
        case .trips:
            if format == .pdf { saveDocument(tripsDocument) } else if format == .gpx { exportTripTracks(scope: scope) } else { table(.trips, "Trips") }
        case .chargingSessions:
            if format == .pdf { saveDocument(sessionsDocument) } else { table(.chargingSessions, "Charging-Sessions") }
        case .homeStatement:
            saveDocument(.chargingStatement(sessions: chargingSessions, details: documentDetails, currency: preferences.currencySymbol,
                                            policy: preferences.electricityRatePolicy, fallbackPrice: preferences.electricityPricePerKwh))
        case .summary: saveDocument(summaryDocument)
        case .sessionSamples: table(.sessionSamples, "Charging-Samples")
        case .sessionPrices:
            guard let series = selectedSessionPrices else { return }
            exportCSV(series.csv(currency: series.currency ?? ""), name: "Charging-Prices")
        case .batteryHealth: table(.batteryHealth, "Battery-Health")
        case .airQuality: table(.airQuality, "Air-Quality")
        case .cabinClimate: table(.cabinClimate, "Cabin-Climate")
        case .telemetry: table(.telemetry, "Telemetry")
        case .commands: table(.commandAudits, "Automation-Log")
        case .fuel: table(.fuelEntries, "Fuel")
        case .completedSessions: Task { await exportRecentChargingSessions() }
        case .backup:
            let includeCoordinates = preferences.persistLocationHistory
            Task {
                guard let data = await history.exportBackupJSON(includeCoordinates: includeCoordinates) else {
                    exportError = L10n.text("The backup could not be created.")
                    return
                }
                exportJSON(data, name: "Full-Backup")
            }
        }
    }

    // MARK: - Pages

    /// Under screenshot privacy the page carries no name for the car.
    var documentDetails: [String] {
        let name = preferences.vehicleNickname(for: state.identity.vin).trimmingCharacters(in: .whitespacesAndNewlines)
        let vehicle = preferences.privacyRedactionEnabled ? nil : (name.isEmpty ? state.identity.modelName : name)
        return [vehicle, periodTitle, L10n.format("Generated %@.", Format.dateTimeFormatter.string(from: Date()))].compactMap { $0 }
    }

    func saveDocument(_ document: LogDocument) {
        FileExport.save(document.pdfData(), type: .pdf, filename: document.fileName + ".pdf") { url, error in
            if let error {
                exportError = L10n.format("Could not write %@: %@", url.lastPathComponent, error.localizedDescription)
            }
        }
    }

    private var periodFigures: [(label: String, value: String)] {
        let trips = aggregateTrips
        var rows: [(label: String, value: String)] = [
            (label: L10n.text("Distance"), value: Format.distance(km: trips.reduce(0) { $0 + $1.distanceKm }, decimals: 1, unit: preferences.distanceUnit)),
            (label: L10n.text("Trips"), value: Format.count(trips.observed.count)),
            (label: L10n.text("Time driving"), value: Format.shortDuration(minutes: Int(trips.drivingTime / 60)))
        ]
        if !chargingSessions.isEmpty {
            rows.append((L10n.text("Charge Sessions"), Format.count(chargingSessions.count)))
            rows.append((L10n.text("Energy"), Format.energyKwh(chargingSessions.reduce(0) { $0 + $1.energyDeliveredKwh })))
            if let cost = aggregateChargingCost() {
                rows.append((L10n.text("Estimated Cost"), Format.currency(cost.amount, symbol: cost.currency)))
            }
        }
        if let average = HistoryInsights.averageEfficiency(of: efficiencyPoints) {
            rows.append((L10n.text("Average consumption"), preferences.energyConsumptionUnit.format(kwhPer100Km: average)))
        }
        return rows
    }

    private var summaryDocument: LogDocument {
        LogDocument(title: L10n.text("Period Summary"), details: documentDetails, sections: [.figures(nil, periodFigures)],
                    footnote: LogDocument.estimateNote, fileName: "Hisingen Summary")
    }

    private var tripsDocument: LogDocument {
        let trips = aggregateTrips.sorted { $0.startedAt < $1.startedAt }
        let redacted = preferences.privacyRedactionEnabled
        let distance = trips.reduce(0) { $0 + $1.distanceKm }
        return LogDocument(
            title: L10n.text("Trips"), details: documentDetails,
            sections: [.init(title: nil, columns: [
                .init(title: L10n.text("Started")), .init(title: L10n.text("Ended")), .init(title: L10n.text("Route")),
                .init(title: L10n.text("Purpose")), .init(title: L10n.text("Distance"), isNumber: true)
            ], rows: trips.map { trip in
                [Format.dateTimeFormatter.string(from: trip.startedAt), Format.shortTime(date: trip.endedAt),
                 redacted ? "" : tripEnds(trip).route ?? "", snapshot.tripPurposes[trip.id]?.displayName ?? "",
                 Format.distance(km: trip.distanceKm, decimals: 1, unit: preferences.distanceUnit)]
            }, total: [L10n.text("Total"), "", "", "", Format.distance(km: distance, decimals: 1, unit: preferences.distanceUnit)])],
            footnote: LogDocument.estimateNote, fileName: "Hisingen Trips")
    }

    private var sessionsDocument: LogDocument {
        let sessions = chargingSessions.sorted { $0.startedAt < $1.startedAt }
        let redacted = preferences.privacyRedactionEnabled
        let cost = aggregateChargingCost()
        return LogDocument(
            title: L10n.text("Charging Sessions"), details: documentDetails,
            sections: [.init(title: nil, columns: [
                .init(title: L10n.text("Started")), .init(title: L10n.text("Location")),
                .init(title: L10n.text("Energy"), isNumber: true), .init(title: L10n.text("Peak"), isNumber: true),
                .init(title: L10n.text("Cost"), isNumber: true)
            ], rows: sessions.map { session in
                let price = session.recordedCostAndCurrency(policy: preferences.electricityRatePolicy, fallbackCurrency: preferences.currencySymbol)
                return [Format.dateTimeFormatter.string(from: session.startedAt),
                        redacted ? session.place.displayName : session.locationName ?? session.place.displayName,
                        Format.energyKwh(session.energyDeliveredKwh), session.peakPowerKw > 0 ? Format.powerKw(session.peakPowerKw) : "–",
                        price.map { Format.currency($0.amount, symbol: $0.currency) } ?? "–"]
            }, total: [L10n.text("Total"), "", Format.energyKwh(sessions.reduce(0) { $0 + $1.energyDeliveredKwh }), "",
                       cost.map { Format.currency($0.amount, symbol: $0.currency) } ?? "–"])],
            footnote: LogDocument.estimateNote, fileName: "Hisingen Charging")
    }
}
