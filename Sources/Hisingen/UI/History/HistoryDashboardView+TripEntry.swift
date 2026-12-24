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
        Button(L10n.text("Imported Files…")) { journeySheet = .batches }
        Button(L10n.text("Named Places…")) { placesRequest = PlacesSheet.Request() }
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
            purpose: id.flatMap { snapshot.tripPurposes[$0] }, onChange: bumpRefresh)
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
            let parsed: Result<JourneySheet.File, any Error> = await Task.detached(priority: .userInitiated) {
                Result {
                    let size = try url.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0
                    guard size <= 20_000_000 else { throw JourneyLogImport.Failure.notAJourneyLog }
                    let data = try Data(contentsOf: url)
                    // A spreadsheet's "Unicode text" export is UTF-16 with a byte order mark.
                    let marked = data.starts(with: [0xFF, 0xFE]) || data.starts(with: [0xFE, 0xFF])
                    let decoded = marked ? String(data: data, encoding: .utf16)
                        : String(data: data, encoding: .utf8) ?? String(data: data, encoding: .isoLatin1)
                    guard let text = decoded else { throw JourneyLogImport.Failure.notAJourneyLog }
                    return JourneySheet.File(name: url.lastPathComponent, text: text, vin: vin,
                                             log: try JourneyLogImport.parse(text, vin: vin))
                }
            }.value
            guard state.identity.vin == vin else { return }
            switch parsed {
            case .success(let file):
                journeySheet = .review(file)
            case .failure(let error):
                journeyImportMessage = switch error as? JourneyLogImport.Failure {
                case .notAJourneyLog: L10n.text("This file has no start, end and distance columns, so Hisingen cannot read trips from it.")
                case .noJourneys: L10n.text("No trips could be read from this file.")
                case nil: L10n.format("Could not read %@: %@", url.lastPathComponent, error.localizedDescription)
                }
            }
        }
    }

    @ViewBuilder
    func journeySheetView(_ sheet: JourneySheet) -> some View {
        switch sheet {
        case .review(let file):
            JourneyReviewSheet(history: history, file: file, unit: preferences.distanceUnit) { message in
                journeyImportMessage = message
                bumpRefresh()
            }
        case .batches:
            JourneyBatchSheet(history: history, vin: state.identity.vin, onChange: bumpRefresh)
        }
    }

    func tripCorrectionSheet(_ trip: TripHistoryEntry) -> some View {
        TripCorrectionSheet(
            history: history, trip: trip, unit: preferences.distanceUnit,
            hidden: preferences.hiddenTripIDs(for: state.identity.vin).subtracting(restoredTripIDs),
            onChange: bumpRefresh)
    }
}
