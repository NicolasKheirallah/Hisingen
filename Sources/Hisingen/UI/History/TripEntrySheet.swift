import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Adds a trip by hand, edits one, or puts places and a note on a detected trip. A detected
/// trip's times and distance come from the car, so only its details are editable.
@MainActor
struct TripEntrySheet: View {
    enum Request: Identifiable {
        case add
        case edit(TripHistoryEntry)

        var id: String {
            switch self {
            case .add: "add"
            case .edit(let trip): trip.id
            }
        }
    }

    let request: Request
    let history: HistoryWorkspace
    let vin: String
    let unit: DistanceUnit
    let details: TripDetails
    let purpose: TripPurpose?
    var expense: Double? = nil
    var currencySymbol = ""
    var saveExpense: (_ tripID: String, _ amount: Double?) -> Void = { _, _ in }
    /// Called after something was stored.
    let onChange: () -> Void

    @Environment(\.dismiss) private var dismiss
    @State private var startedAt = Date().addingTimeInterval(-1_800)
    @State private var endedAt = Date()
    @State private var distance = ""
    @State private var startOdometer = ""
    @State private var endOdometer = ""
    @State private var draft = TripDetails()
    @State private var draftPurpose: TripPurpose?
    @State private var expenseText = ""
    @State private var original: LoggedTrip?
    @State private var touched = false
    @State private var failed = false
    @State private var confirmingDelete = false

    private var trip: TripHistoryEntry? { if case .edit(let trip) = request { trip } else { nil } }
    private var editsTrip: Bool { trip?.isLogged ?? true }

    private var validation: LoggedTripValidation {
        LoggedTripValidation.validate(distanceText: distance, startOdometerText: startOdometer,
                                      endOdometerText: endOdometer, startedAt: startedAt,
                                      endedAt: endedAt, unit: unit)
    }

    var body: some View {
        let validation = validation
        VStack(alignment: .leading, spacing: 12) {
            Text(trip == nil ? L10n.text("Add Trip") : L10n.text("Trip Details"))
                .hisType(.heading, weight: .semibold)
            if editsTrip {
                DatePicker(L10n.text("Started"), selection: $startedAt, displayedComponents: [.date, .hourAndMinute])
                DatePicker(L10n.text("Ended"), selection: $endedAt, displayedComponents: [.date, .hourAndMinute])
                if let reason = validation.datesReason { problem(reason) }
                HistoryDashboardView.LabeledField(
                    title: L10n.format("Distance (%@)", unit.suffix), text: $distance,
                    reason: touched ? validation.distanceReason : nil)
                HStack(alignment: .top, spacing: 12) {
                    HistoryDashboardView.LabeledField(title: L10n.format("Start odometer (%@)", unit.suffix), text: $startOdometer)
                    HistoryDashboardView.LabeledField(title: L10n.format("End odometer (%@)", unit.suffix), text: $endOdometer)
                }
                if let reason = validation.odometerReason { problem(reason) }
            } else if let trip {
                Text(L10n.format("%@ · %@", Format.dateTimeFormatter.string(from: trip.startedAt),
                                 Format.distance(km: trip.distanceKm, decimals: 1, unit: unit)))
                    .hisType(.caption).foregroundStyle(.secondary)
            }
            HistoryDashboardView.LabeledField(title: L10n.text("From"), text: $draft.startPlace)
            HistoryDashboardView.LabeledField(title: L10n.text("To"), text: $draft.endPlace)
            HistoryDashboardView.LabeledField(title: L10n.text("Reason for the trip"), text: $draft.note)
            HistoryDashboardView.LabeledField(
                title: L10n.format("Tolls and parking (%@)", currencySymbol), text: $expenseText,
                reason: expenseIsValid ? nil : L10n.text("Enter an amount, or leave it empty."))
            Text(L10n.text("Purpose")).hisType(.caption).foregroundStyle(.secondary)
            Picker(L10n.text("Purpose"), selection: $draftPurpose) {
                Text(L10n.text("Unclassified")).tag(TripPurpose?.none)
                ForEach(TripPurpose.allCases) { Text($0.displayName).tag(Optional($0)) }
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            if failed { problem(L10n.text("The entry could not be saved.")) }
            HStack {
                if trip != nil, editsTrip {
                    Button(L10n.text("Delete"), role: .destructive) { confirmingDelete = true }
                }
                Spacer()
                Button(L10n.text("Cancel"), role: .cancel) { dismiss() }
                Button(L10n.text("Save")) { save() }
                    .buttonStyle(.hisProminent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(editsTrip && !validation.isValid || !expenseIsValid)
            }
        }
        .padding(16)
        .frame(width: 380)
        .onAppear(perform: load)
        .onChange(of: [distance, startOdometer, endOdometer]) { touched = true }
        .confirmationDialog(L10n.text("Delete this trip?"), isPresented: $confirmingDelete) {
            Button(L10n.text("Delete"), role: .destructive) { delete() }
            Button(L10n.text("Cancel"), role: .cancel) {}
        } message: {
            Text(L10n.text("The trip and its notes are removed from this Mac."))
        }
    }

    private func problem(_ text: String) -> some View {
        Text(text).hisType(.label, weight: .semibold).foregroundStyle(HisingenTheme.semanticCritical)
            .fixedSize(horizontal: false, vertical: true)
    }

    private var expenseAmount: Double? {
        Double(expenseText.filter { !$0.isWhitespace }.replacingOccurrences(of: ",", with: ".")).flatMap { $0.isFinite && $0 >= 0 ? $0 : nil }
    }

    private var expenseIsValid: Bool {
        expenseText.trimmingCharacters(in: .whitespaces).isEmpty || expenseAmount != nil
    }

    private func load() {
        draft = details
        expenseText = expense.map { String(format: "%.2f", locale: L10n.displayLocale, $0) } ?? ""
        draftPurpose = purpose
        guard let trip, trip.isLogged, let stored = history.loggedTrip(id: trip.id, vin: vin) else { return }
        original = stored
        (startedAt, endedAt) = (stored.startedAt, stored.endedAt)
        distance = text(stored.distanceKm, decimals: 1)
        startOdometer = stored.startOdometerKm.map { text($0, decimals: 0) } ?? ""
        endOdometer = stored.endOdometerKm.map { text($0, decimals: 0) } ?? ""
    }

    private func text(_ km: Double, decimals: Int) -> String {
        String(format: "%.\(decimals)f", locale: L10n.displayLocale, unit.convert(km: km))
    }

    private func save() {
        let stored: Bool
        let tripID: String
        if editsTrip {
            guard validation.isValid, let distanceKm = validation.distanceKm else { return }
            var entry = LoggedTrip(
                id: original?.id ?? LoggedTrip.idPrefix + UUID().uuidString, vin: vin,
                startedAt: startedAt, endedAt: endedAt, distanceKm: distanceKm,
                startOdometerKm: validation.startOdometerKm, endOdometerKm: validation.endOdometerKm)
            if let original {
                // The form shows rounded figures, so an untouched one keeps its stored precision.
                if distance == text(original.distanceKm, decimals: 1) {
                    entry = LoggedTrip(
                        id: entry.id, vin: vin, startedAt: startedAt, endedAt: endedAt,
                        distanceKm: original.distanceKm, startOdometerKm: entry.startOdometerKm,
                        endOdometerKm: entry.endOdometerKm)
                }
                entry.averageConsumption = original.averageConsumption
                entry.startLatitude = original.startLatitude
                entry.startLongitude = original.startLongitude
                entry.endLatitude = original.endLatitude
                entry.endLongitude = original.endLongitude
                entry.source = original.source
            }
            tripID = entry.id
            stored = history.saveLoggedTrip(entry, details: draft, purpose: draftPurpose)
        } else if let trip {
            tripID = trip.id
            stored = history.setTripDetails(draft, tripID: trip.id, vin: vin)
                && history.setTripPurpose(draftPurpose, tripID: trip.id, vin: vin)
        } else {
            return
        }
        if stored { saveExpense(tripID, expenseAmount.flatMap { $0 > 0 ? $0 : nil }) }
        finish(stored)
    }

    private func delete() {
        guard let trip else { return }
        let deleted = history.deleteLoggedTrip(id: trip.id, vin: vin)
        if deleted { saveExpense(trip.id, nil) }
        finish(deleted)
    }

    private func finish(_ succeeded: Bool) {
        failed = !succeeded
        guard succeeded else { return }
        onChange()
        dismiss()
    }
}
