import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

// `HistoryDashboardView` – adding trips by hand or from Polestar's Journey Log, and opening the
// mileage log.

extension HistoryDashboardView {
    @ViewBuilder
    var tripEntryMenuItems: some View {
        Button(L10n.text("Add Trip…")) { tripEntry = .add }
        Button(L10n.text("Import Trips…")) { chooseJourneyLog() }
        if !snapshot.reportTrips.isEmpty {
            Button(L10n.text("Mileage Log…")) { showMileageLog = true }
        }
    }

    func tripEntrySheet(_ request: TripEntrySheet.Request) -> some View {
        var id: String?
        if case .edit(let trip) = request { id = trip.id }
        return TripEntrySheet(
            request: request, history: history, vin: state.identity.vin, unit: preferences.distanceUnit,
            details: id.flatMap { tripDetails[$0] } ?? TripDetails(),
            purpose: id.flatMap { snapshot.tripPurposes[$0] },
            expense: id.flatMap { logSettings.tripExpenses[$0] }, currencySymbol: preferences.currencySymbol,
            saveExpense: { trip, amount in updateLogSettings { $0.tripExpenses[trip] = amount } }, onChange: bumpRefresh)
    }

    var mileageLogSheet: some View {
        let hidden = preferences.hiddenTripIDs(for: state.identity.vin).subtracting(restoredTripIDs)
        return MileageLogSheet(
            history: history, preferences: preferences, vin: state.identity.vin, months: mileageReports,
            trips: snapshot.reportTrips.filter { !hidden.contains($0.id) },
            month: selectedMileageReport?.monthStart, onChange: bumpRefresh)
    }

    func chooseJourneyLog() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.commaSeparatedText, .plainText]
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.message = L10n.text("Choose a CSV file with a start, an end and a distance for each trip, such as one from Journey Log, another logbook app or Hisingen.")
        panel.begin { result in
            guard result == .OK, let url = panel.url else { return }
            readJourneyLog(url)
        }
    }

    private func readJourneyLog(_ url: URL) {
        let vin = state.identity.vin
        Task {
            let parsed: Result<JourneyLogImport, any Error> = await Task.detached(priority: .userInitiated) {
                Result {
                    let size = try url.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0
                    guard size <= 20_000_000 else { throw JourneyLogImport.Failure.notAJourneyLog }
                    let data = try Data(contentsOf: url)
                    guard let text = String(data: data, encoding: .utf8)
                        ?? String(data: data, encoding: .isoLatin1) else { throw JourneyLogImport.Failure.notAJourneyLog }
                    return try JourneyLogImport.parse(text, vin: vin)
                }
            }.value
            guard state.identity.vin == vin else { return }
            switch parsed {
            case .success(let log):
                pendingJourneys = log
            case .failure(let error):
                journeyImportMessage = switch error as? JourneyLogImport.Failure {
                case .notAJourneyLog: L10n.text("This file has no start, end and distance columns, so Hisingen cannot read trips from it.")
                case .noJourneys: L10n.text("No trips could be read from this file.")
                case nil: L10n.format("Could not read %@: %@", url.lastPathComponent, error.localizedDescription)
                }
            }
        }
    }

    func importPendingJourneys() {
        guard let log = pendingJourneys else { return }
        pendingJourneys = nil
        Task {
            guard let added = await history.importJourneys(log.journeys) else {
                journeyImportMessage = L10n.text("The trips could not be saved.")
                return
            }
            let known = log.journeys.count - added
            journeyImportMessage = known == 0
                ? L10n.format("Imported %d trips.", added)
                : L10n.format("Imported %d trips. %d were already here.", added, known)
            bumpRefresh()
        }
    }

    func journeyImportSummary(_ log: JourneyLogImport) -> String {
        let starts = log.journeys.map(\.trip.startedAt)
        let formatter = Format.dateFormatter
        var parts = [L10n.format("%d trips from %@ to %@, %@ in total.", log.journeys.count,
                                 formatter.string(from: starts.min() ?? Date()),
                                 formatter.string(from: starts.max() ?? Date()),
                                 Format.distance(km: log.totalKm, decimals: 0, unit: preferences.distanceUnit))]
        if log.skippedRows > 0 {
            parts.append(L10n.format("%d rows could not be read and are left out.", log.skippedRows))
        }
        parts.append(L10n.text("They replace the parts of detected trips they cover, so no distance counts twice."))
        return parts.joined(separator: " ")
    }
}
