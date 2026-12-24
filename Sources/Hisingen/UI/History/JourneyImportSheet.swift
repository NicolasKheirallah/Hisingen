import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The two Journey Log sheets: reviewing a file before it is stored, and reversing an earlier one.
enum JourneySheet: Identifiable {
    struct File: Equatable, Sendable {
        let name: String
        let text: String
        let vin: String
        let log: JourneyLogImport
    }

    case review(File)
    case batches

    var id: String {
        switch self {
        case .review(let file): "review-\(file.name)"
        case .batches: "batches"
        }
    }
}

/// Sets every row of a file against the inferred trips before any of them is stored.
@MainActor
struct JourneyReviewSheet: View {
    let history: HistoryWorkspace
    let file: JourneySheet.File
    let unit: DistanceUnit
    let onFinish: (String) -> Void

    @Environment(\.dismiss) private var dismiss
    @State private var monthFirst = false
    @State private var rows: [JourneyReconciliation.Row]?
    @State private var included: Set<String> = []
    @State private var inferred: [TripHistoryEntry]?
    @State private var logged: [LoggedTrip] = []
    @State private var saving = false

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Import these trips?")).hisType(.heading, weight: .semibold)
            if file.log.skippedRows > 0 {
                note(L10n.format("%d rows could not be read and are left out.", file.log.skippedRows))
            }
            if file.log.dateOrderIsAmbiguous {
                Picker(L10n.text("Dates in this file"), selection: $monthFirst) {
                    Text(L10n.text("Day first")).tag(false)
                    Text(L10n.text("Month first")).tag(true)
                }
                .pickerStyle(.segmented)
                note(L10n.text("These dates read both ways. Check that the trips below fall on the right days."))
            }
            if let rows {
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 8) {
                        ForEach(rows) { row($0) }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .frame(height: min(280, CGFloat(rows.count) * 48))
            } else {
                ProgressView().controlSize(.small)
            }
            note(L10n.text("They replace the parts of detected trips they cover, so no distance counts twice."))
            HStack {
                Spacer()
                Button(L10n.text("Cancel"), role: .cancel) { dismiss() }
                Button(L10n.format("Import %d Trips", included.count)) { save() }
                    .buttonStyle(.hisProminent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(included.isEmpty || saving)
            }
        }
        .padding(16)
        .frame(width: 420)
        .task { await load() }
        .onChange(of: monthFirst) { compare() }
    }

    private func row(_ row: JourneyReconciliation.Row) -> some View {
        let trip = row.journey.trip
        return Toggle(isOn: Binding(
            get: { included.contains(row.id) },
            set: { if $0 { included.insert(row.id) } else { included.remove(row.id) } }
        )) {
            VStack(alignment: .leading, spacing: 2) {
                Text(L10n.format("%@ · %@", Format.dateTimeFormatter.string(from: trip.startedAt),
                                 Format.distance(km: trip.distanceKm, decimals: 1, unit: unit)))
                    .hisType(.caption, weight: .semibold)
                note(Self.describe(row.status, unit: unit))
            }
        }
        .toggleStyle(.checkbox)
        .disabled(row.status == .alreadyImported)
    }

    static func describe(_ status: JourneyReconciliation.Status, unit: DistanceUnit) -> String {
        switch status {
        case .alreadyImported: L10n.text("Already imported.")
        case .overlapsEntry: L10n.text("Covers the same time as a trip you already added.")
        case .matches(let km, let differs):
            differs
                ? L10n.format("The car's readings give %@ for this time.", Format.distance(km: km, decimals: 1, unit: unit))
                : L10n.text("Agrees with the car's readings.")
        case .withoutReadings: L10n.text("Driven while no readings were recorded.")
        case .new: L10n.text("No inferred trip at this time.")
        }
    }

    private func load() async {
        let first = file.log.journeys.map(\.trip.startedAt).min() ?? Date()
        // A day-first file read month first can move a date by months, so compare from a year earlier.
        let loaded = await history.reconciliationBase(vin: file.vin, since: first.addingTimeInterval(-366 * 86_400))
        logged = loaded.logged
        inferred = loaded.inferred
        if file.log.dateOrderIsAmbiguous,
           let other = try? JourneyLogImport.parse(file.text, vin: file.vin, monthFirst: true),
           JourneyReconciliation.prefersMonthFirst(dayFirst: file.log.journeys, monthFirst: other.journeys,
                                                   inferred: loaded.inferred) {
            monthFirst = true
        }
        compare()
    }

    private func compare() {
        guard let inferred else { return }
        let log = monthFirst
            ? (try? JourneyLogImport.parse(file.text, vin: file.vin, monthFirst: true)) ?? file.log
            : file.log
        let compared = JourneyReconciliation.rows(log.journeys, inferred: inferred, logged: logged)
        rows = compared
        included = Set(compared.filter(\.includedByDefault).map(\.id))
    }

    private func save() {
        let journeys = (rows ?? []).filter { included.contains($0.id) }.map(\.journey)
        saving = true
        Task {
            let added = await history.importJourneys(journeys, fileName: file.name)
            onFinish(added.map { L10n.format("Imported %d trips.", $0) } ?? L10n.text("The trips could not be saved."))
            dismiss()
        }
    }

    private func note(_ text: String) -> some View {
        Text(text).hisType(.micro).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }
}

/// Lists earlier imports and removes the trips of one of them.
@MainActor
struct JourneyBatchSheet: View {
    let history: HistoryWorkspace
    let vin: String
    let onChange: () -> Void

    @Environment(\.dismiss) private var dismiss
    @State private var batches: [VehicleHistoryLedger.ImportBatch] = []
    @State private var reversing: VehicleHistoryLedger.ImportBatch?
    @State private var failed = false

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Imported Files")).hisType(.heading, weight: .semibold)
            if batches.isEmpty {
                Text(L10n.text("No imported trips are stored for this car."))
                    .hisType(.micro).foregroundStyle(.secondary)
            } else {
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 8) {
                        ForEach(batches) { row($0) }
                    }
                }
                .frame(height: min(240, CGFloat(batches.count) * 44))
            }
            if failed {
                Text(L10n.text("The entry could not be saved."))
                    .hisType(.micro, weight: .semibold).foregroundStyle(HisingenTheme.semanticCritical)
            }
            HStack {
                Spacer()
                Button(L10n.text("Close"), role: .cancel) { dismiss() }
            }
        }
        .padding(16)
        .frame(width: 380)
        .onAppear { batches = history.importBatches(for: vin) }
        .confirmationDialog(
            L10n.text("Remove the trips from this import?"),
            isPresented: Binding(get: { reversing != nil }, set: { if !$0 { reversing = nil } }),
            presenting: reversing
        ) { batch in
            Button(L10n.text("Remove"), role: .destructive) { reverse(batch) }
            Button(L10n.text("Cancel"), role: .cancel) {}
        } message: { batch in
            Text(L10n.format("%d trips are removed from this Mac, with the notes and classifications on them.",
                             batch.tripCount))
        }
    }

    private func row(_ batch: VehicleHistoryLedger.ImportBatch) -> some View {
        HStack {
            VStack(alignment: .leading, spacing: 2) {
                Text(batch.fileName.isEmpty ? L10n.text("Journey Log") : batch.fileName)
                    .hisType(.caption, weight: .semibold)
                    .lineLimit(1)
                Text(L10n.format("%@ · %d trips", Format.dateTimeFormatter.string(from: batch.importedAt), batch.tripCount))
                    .hisType(.micro).foregroundStyle(.secondary)
            }
            Spacer()
            Button(L10n.text("Remove…")) { reversing = batch }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
        }
    }

    private func reverse(_ batch: VehicleHistoryLedger.ImportBatch) {
        failed = !history.reverseImportBatch(id: batch.id, vin: vin)
        batches = history.importBatches(for: vin)
        if !failed { onChange() }
    }
}
