import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Builds the per-trip mileage log for a claim: pick a month, set the rate, fill in missing
/// addresses, export.
@MainActor
struct MileageLogSheet: View {
    let history: HistoryWorkspace
    let preferences: PreferencesStore
    let vin: String
    let months: [MonthlyMileageReport]
    let trips: [TripHistoryEntry]
    @State var month: Date?
    /// Called after addresses were stored, so the trip list can show them.
    let onChange: () -> Void

    @Environment(\.dismiss) private var dismiss
    @State private var includesPrivate = false
    @State private var rateText = ""
    @State private var chosenPreset: MileageRatePreset?
    @State private var log: MileageLogExport?
    @State private var revision = 0
    @State private var lookup: Task<Void, Never>?
    @State private var message: String?
    @State private var exportError: String?
    @State private var geocoder = ReverseGeocoder()
    @State private var acknowledged: Set<String> = []
    @State private var editing: TripHistoryEntry?
    @State private var confirmingExport = false

    private var unit: DistanceUnit { preferences.distanceUnit }

    private var lines: [MileageLogExport.Line] {
        (log?.lines ?? []).filter { includesPrivate || $0.purpose == .business }
    }

    /// Lines whose missing address can be found from a stored position.
    private var addressable: [MileageLogExport.Line] {
        lines.filter {
            ($0.details.startPlace.isEmpty && $0.startPlaceName == nil && $0.trip.startLatitude != nil && $0.trip.startLongitude != nil)
                || ($0.details.endPlace.isEmpty && $0.endPlaceName == nil && $0.trip.endLatitude != nil && $0.trip.endLongitude != nil)
        }
    }

    private var issues: [MileageCheck.Issue] {
        MileageCheck.issues(lines: log?.lines ?? [], exported: Set(lines.map(\.trip.id)))
    }

    private var openIssues: Int { issues.count { !acknowledged.contains($0.id) } }

    var body: some View {
        let rate = LoggedTripValidation.parse(rateText)
        let rateInvalid = !rateText.trimmingCharacters(in: .whitespaces).isEmpty && (rate ?? 0) <= 0
        let business = lines.filter { $0.purpose == .business }
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Mileage Log")).hisType(.heading, weight: .semibold)
            Picker(L10n.text("Month"), selection: $month) {
                Text(L10n.text("All months")).tag(Date?.none)
                ForEach(months) { report in
                    Text(report.monthStart.formatted(.dateTime.month(.wide).year().locale(L10n.displayLocale)))
                        .tag(Optional(report.monthStart))
                }
            }
            HistoryDashboardView.LabeledField(
                title: L10n.format("Rate per %@ (%@)", unit.suffix, preferences.currencySymbol), text: $rateText,
                reason: rateInvalid ? L10n.text("Enter a rate above zero, or leave it empty.") : nil)
            officialRates
            Toggle(L10n.text("Include private and unclassified trips"), isOn: $includesPrivate)
                .toggleStyle(.checkbox)
            Divider().opacity(HisingenTheme.dividerOpacity)
            if business.isEmpty {
                note(L10n.text("No business trips in this selection. Mark a trip as Business in the trip list first."))
            } else {
                KVRow(L10n.text("Business"), L10n.format("%d trips · %@", business.count,
                    Format.distance(km: business.reduce(0) { $0 + $1.trip.distanceKm }, decimals: 1, unit: unit)),
                      symbol: "briefcase")
                if let log, log.ratePerKm != nil {
                    KVRow(L10n.text("Amount"), Format.currency(log.totalAmount, symbol: log.currency), symbol: "banknote")
                }
            }
            if !issues.isEmpty {
                MileageIssueList(issues: issues, acknowledged: acknowledged, unit: unit,
                                 open: { editing = $0 },
                                 setAcknowledged: { issue, accepted in
                                     history.setMileageIssue(issue.id, acknowledged: accepted, vin: vin)
                                     acknowledged = history.acknowledgedMileageIssues(for: vin)
                                 })
            }
            if !addressable.isEmpty, !preferences.privacyRedactionEnabled {
                HStack(spacing: 8) {
                    Button(L10n.format("Look Up %d Addresses", addressable.count)) { lookUpAddresses() }
                        .buttonStyle(.hisSecondary)
                        .controlSize(.small)
                        .disabled(lookup != nil)
                    if lookup != nil { ProgressView().controlSize(.small) }
                }
                note(L10n.text("The start and end positions of these trips are sent to Apple to find their addresses."))
            }
            if let message { note(message) }
            if let exportError {
                Text(exportError).hisType(.label, weight: .semibold).foregroundStyle(HisingenTheme.semanticCritical)
                    .fixedSize(horizontal: false, vertical: true)
            }
            note(L10n.text("Detected distances come from odometer readings. Check them, and what your tax authority requires, before you file a claim."))
            HStack {
                Spacer()
                Button(L10n.text("Close"), role: .cancel) { dismiss() }
                Button(L10n.text("Export CSV")) {
                    if openIssues > 0 { confirmingExport = true } else { export() }
                }
                    .buttonStyle(.hisProminent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(lines.isEmpty || rateInvalid || lookup != nil)
            }
        }
        .padding(16)
        .frame(width: 380)
        .onAppear {
            rateText = preferences.mileageRatePerKm.map {
                String(format: "%.2f", locale: L10n.displayLocale, $0 / unit.convert(km: 1.0))
            } ?? ""
        }
        .onChange(of: rateText) { storeRate() }
        .onDisappear { lookup?.cancel() }
        .task(id: "\(month?.timeIntervalSince1970 ?? 0)_\(revision)_\(tripsSignature)") { await reload() }
        .sheet(item: $editing) { trip in
            let line = log?.lines.first { $0.trip.id == trip.id }
            TripEntrySheet(
                request: .edit(trip), history: history, vin: vin, unit: unit,
                details: line?.details ?? TripDetails(), purpose: line?.purpose,
                onChange: {
                    revision &+= 1
                    onChange()
                })
        }
        .confirmationDialog(L10n.format("Export with %d findings not accepted?", openIssues),
                            isPresented: $confirmingExport) {
            Button(L10n.text("Export Anyway")) { export() }
            Button(L10n.text("Cancel"), role: .cancel) {}
        }
    }

    /// Rates for the selected month, or today's when every month is selected.
    private var presets: [MileageRatePreset] { MileageRatePreset.forMonth(month ?? Date()) }

    @ViewBuilder private var officialRates: some View {
        if !presets.isEmpty {
            Menu(L10n.text("Use an official rate")) {
                ForEach(presets) { preset in
                    Button(preset.title) {
                        chosenPreset = preset
                        rateText = String(format: "%.2f", locale: L10n.displayLocale, preset.rate(per: unit))
                    }
                }
            }
            .controlSize(.small)
            .fixedSize()
        }
        if let preset = chosenPreset {
            note(L10n.format("This rate is in %@. The log writes your currency symbol, %@, so check that they match.",
                             preset.currencyCode, preferences.currencySymbol))
            if let reduced = preset.reducedRate {
                note(L10n.format("Above %d %@ a year the official rate is %@. The log applies one rate to every trip.",
                                 reduced.above, preset.perMile ? "mi" : "km",
                                 String(format: "%.2f %@", locale: L10n.displayLocale, reduced.rate, preset.currencyCode)))
            }
            Link(L10n.text("Official source"), destination: preset.source).hisType(.caption)
        }
    }

    private func note(_ text: String) -> some View {
        Text(text).hisType(.label).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }

    private func storeRate() {
        let perUnit = LoggedTripValidation.parse(rateText)
        let perKm = perUnit.flatMap { $0 > 0 ? $0 * unit.convert(km: 1.0) : nil }
        guard perKm != preferences.mileageRatePerKm else { return }
        preferences.mileageRatePerKm = perKm
        revision &+= 1
    }

    /// Changes when an edit moves, lengthens or replaces a trip.
    private var tripsSignature: Double {
        trips.reduce(Double(trips.count)) { $0 + $1.distanceKm + $1.startedAt.timeIntervalSince1970 }
    }

    private func reload() async {
        acknowledged = history.acknowledgedMileageIssues(for: vin)
        let selected = trips.filter { trip in
            month.map { Calendar.current.isDate(trip.endedAt, equalTo: $0, toGranularity: .month) } ?? true
        }
        let loaded = await history.mileageLog(vin: vin, trips: selected)
        if !Task.isCancelled { log = loaded }
    }

    /// Apple limits how fast one app may ask, so a run stops at the first address it is refused
    /// and keeps the ones it has.
    private func lookUpAddresses() {
        let pending = Array(addressable.prefix(40))
        let geocoder = geocoder
        message = nil
        lookup = Task {
            var found = 0
            for line in pending {
                var details = line.details
                if details.startPlace.isEmpty, line.startPlaceName == nil, let lat = line.trip.startLatitude, let lon = line.trip.startLongitude {
                    guard let place = await geocoder.geocode(latitude: lat, longitude: lon) else { break }
                    details.startPlace = place
                }
                if details.endPlace.isEmpty, line.endPlaceName == nil, let lat = line.trip.endLatitude, let lon = line.trip.endLongitude {
                    guard let place = await geocoder.geocode(latitude: lat, longitude: lon) else { break }
                    details.endPlace = place
                }
                guard !Task.isCancelled, history.setTripDetails(details, tripID: line.trip.id, vin: vin) else { break }
                found += 1
            }
            if found < pending.count {
                message = L10n.format("Found addresses for %d of %d trips. Try again in a minute.", found, pending.count)
            }
            lookup = nil
            revision &+= 1
            if found > 0 { onChange() }
        }
    }

    private func export() {
        guard let log else { return }
        let content = MileageLogExport(lines: lines, ratePerKm: log.ratePerKm, currency: log.currency).csv()
        let period = month.map { $0.formatted(.iso8601.year().month()) } ?? "all"
        exportError = nil
        FileExport.save(content, type: .commaSeparatedText,
                        filename: "Hisingen-mileage-log-\(period)-\(vin.suffix(6)).csv", modal: true) { url, error in
            if let error {
                exportError = L10n.format("Could not write %@: %@", url.lastPathComponent, error.localizedDescription)
            }
        }
    }
}
