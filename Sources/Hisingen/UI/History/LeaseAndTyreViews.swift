import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

struct LeaseRecordView: View {
    let history: HistoryWorkspace
    let context: OwnershipContext

    @Environment(\.preferencesStore) private var preferences
    @State private var terms: LeaseTerms?
    @State private var start = Date()
    @State private var end = Date()
    @State private var startOdometer = ""
    @State private var allowance = ""
    @State private var rate = ""
    @State private var currency = ""
    @State private var newEnd = Date()
    @State private var extra = ""

    private var unit: DistanceUnit { preferences.distanceUnit }

    var body: some View {
        if let terms { summary(terms) }
        DatePicker(L10n.text("Lease start"), selection: $start, displayedComponents: .date)
        DatePicker(L10n.text("Lease end"), selection: $end, displayedComponents: .date)
        HistoryDashboardView.LabeledField(title: L10n.format("Odometer at start (%@)", unit.suffix), text: $startOdometer)
        HistoryDashboardView.LabeledField(title: L10n.format("Allowance for the whole lease (%@)", unit.suffix), text: $allowance)
        HistoryDashboardView.LabeledField(title: L10n.format("Excess cost per %@", unit.suffix), text: $rate)
        HistoryDashboardView.LabeledField(title: L10n.text("Currency code"), text: $currency)
        Button(L10n.text("Save")) { save() }
            .buttonStyle(.hisSecondary)
            .disabled(draft == nil)
            .task(id: context.vin) { reload() }
        if terms != nil {
            DatePicker(L10n.text("Extended to"), selection: $newEnd, displayedComponents: .date)
            HistoryDashboardView.LabeledField(title: L10n.format("Extra allowance (%@)", unit.suffix), text: $extra)
            Button(L10n.text("Add extension")) { extend() }
                .buttonStyle(.hisSecondary)
                .disabled(OwnershipInput.km(extra, unit: unit) == nil)
        }
    }

    @ViewBuilder
    private func summary(_ terms: LeaseTerms) -> some View {
        if let status = terms.status(latest: context.latest) {
            KVRow(L10n.text("Driven"), L10n.format("%@ of %@", distance(status.usedKm),
                                                   distance(terms.effectiveAllowanceKm)))
            if let projected = status.projectedKm, let excess = status.projectedExcessKm,
               let cost = status.projectedExcessCost {
                KVRow(L10n.text("Projected at lease end"), distance(projected))
                KVRow(L10n.text("Projected excess"), L10n.format("%@ · %@", distance(excess),
                    TripExtra.format(cost, currencyCode: terms.currencyCode)),
                      valueWarning: excess > 0)
            }
            Text(L10n.format("Based on the odometer reading of %@.", Format.shortDate(date: status.readingDate)))
                .ownershipNote()
        } else {
            Text(L10n.text("No odometer reading inside the lease yet.")).ownershipNote()
        }
    }

    private func distance(_ km: Double) -> String { Format.distance(km: km, decimals: 0, unit: unit) }

    private var draft: LeaseTerms? {
        guard end > start, let startKm = OwnershipInput.km(startOdometer, unit: unit),
              let allowanceKm = OwnershipInput.km(allowance, unit: unit), allowanceKm > 0,
              let perUnit = OwnershipInput.number(rate), perUnit >= 0,
              let code = TripExtra.normalizedCurrency(currency) else { return nil }
        return LeaseTerms(start: start, end: end, startOdometerKm: startKm, allowanceKm: allowanceKm,
                          excessRatePerKm: perUnit * unit.convert(km: 1.0), currencyCode: code,
                          extensions: terms?.extensions ?? [])
    }

    private func save() {
        guard let draft else { return }
        history.database.saveOwnershipRecord(draft, kind: .lease, id: "lease", vin: context.vin)
        reload()
    }

    private func extend() {
        guard var updated = terms, let km = OwnershipInput.km(extra, unit: unit) else { return }
        updated.extensions.append(.init(newEnd: newEnd, extraKm: km))
        history.database.saveOwnershipRecord(updated, kind: .lease, id: "lease", vin: context.vin)
        extra = ""
        reload()
    }

    private func reload() {
        terms = history.database.ownershipRecords(LeaseTerms.self, kind: .lease, vin: context.vin).first
        guard let terms else { return }
        start = terms.start
        end = terms.end
        newEnd = terms.effectiveEnd
        startOdometer = OwnershipInput.text(km: terms.startOdometerKm, unit: unit)
        allowance = OwnershipInput.text(km: terms.allowanceKm, unit: unit)
        rate = Format.number(terms.excessRatePerKm / unit.convert(km: 1.0), decimals: 2)
        currency = terms.currencyCode
    }
}

struct TyreSetsView: View {
    let history: HistoryWorkspace
    let context: OwnershipContext

    @Environment(\.preferencesStore) private var preferences
    @State private var sets: [TyreSet] = []
    @State private var name = ""
    @State private var season: TyreSet.Season = .summer
    @State private var storage: [String: String] = [:]
    @State private var interval: [String: String] = [:]
    @State private var tread: [String: String] = [:]

    private var unit: DistanceUnit { preferences.distanceUnit }
    private var odometer: Double? { context.latest?.km }

    var body: some View {
        ForEach(sets) { set in
            row(set)
            Divider().opacity(HisingenTheme.dividerOpacity)
        }
        if odometer == nil {
            Text(L10n.text("Fitting and rotating need an odometer reading from the car.")).ownershipNote()
        }
        HistoryDashboardView.LabeledField(title: L10n.text("New tyre set"), text: $name)
        Picker(L10n.text("Season"), selection: $season) {
            ForEach(TyreSet.Season.allCases) { Text(title($0)).tag($0) }
        }
        Button(L10n.text("Add tyre set")) {
            write(TyreSet(name: name.trimmingCharacters(in: .whitespaces), season: season))
            name = ""
        }
        .buttonStyle(.hisSecondary)
        .disabled(name.trimmingCharacters(in: .whitespaces).isEmpty)
        .task(id: context.vin) { reload() }
    }

    private func title(_ season: TyreSet.Season) -> String {
        switch season {
        case .summer: return L10n.text("Summer")
        case .winter: return L10n.text("Winter")
        case .allSeason: return L10n.text("All season")
        }
    }

    @ViewBuilder
    private func row(_ set: TyreSet) -> some View {
        Text(L10n.format("%@ · %@", set.name, title(set.season))).hisType(.caption, weight: .semibold)
        KVRow(L10n.text("Distance on the car"),
              Format.distance(km: set.distanceKm(currentKm: odometer), decimals: 0, unit: unit))
        if let latest = set.readings.max(by: { $0.date < $1.date }) {
            KVRow(L10n.text("Latest tread"), L10n.format("%@ mm", Format.number(latest.treadMm, decimals: 1)))
        }
        if let wear = set.wearMmPer10000Km(currentKm: odometer) {
            KVRow(L10n.format("Wear per %@", Format.distance(km: 10_000, decimals: 0, unit: unit)),
                  L10n.format("%@ mm", Format.number(wear, decimals: 2)))
        }
        if let used = set.consumption(trips: context.trips) {
            KVRow(L10n.text("Consumption on this set"), L10n.format("%@ (%d trips)",
                preferences.energyConsumptionUnit.format(kwhPer100Km: used.kwhPer100Km), used.trips))
        }
        if set.rotationIsDue(currentKm: odometer) {
            Text(L10n.text("Rotation is due.")).hisType(.micro, weight: .semibold)
                .foregroundStyle(HisingenTheme.semanticWarning)
        }
        HStack {
            Button(set.isFitted ? L10n.text("Take off") : L10n.text("Fit")) { fitOrRemove(set) }
            Button(L10n.text("Rotated today")) {
                guard let odometer else { return }
                var updated = set
                updated.rotate(at: Date(), km: odometer)
                write(updated)
            }
            .disabled(!set.isFitted)
            Button(L10n.text("Delete"), role: .destructive) {
                history.database.deleteOwnershipRecord(kind: .tyreSet, id: set.id, vin: context.vin)
                reload()
            }
            .accessibilityLabel(L10n.format("Delete tyre set %@", set.name))
        }
        .buttonStyle(.pressable)
        .disabled(odometer == nil)
        HistoryDashboardView.LabeledField(title: L10n.text("Stored at"), text: binding($storage, set.id, set.storage))
        HistoryDashboardView.LabeledField(title: L10n.format("Rotate every (%@)", unit.suffix),
            text: binding($interval, set.id, OwnershipInput.text(km: set.rotationIntervalKm, unit: unit)))
        HistoryDashboardView.LabeledField(title: L10n.text("Tread measured today (mm)"),
                                          text: binding($tread, set.id, ""))
        Button(L10n.text("Save")) { saveDetails(set) }
            .buttonStyle(.pressable)
    }

    private func binding(_ values: Binding<[String: String]>, _ id: String, _ fallback: String) -> Binding<String> {
        Binding(get: { values.wrappedValue[id] ?? fallback }, set: { values.wrappedValue[id] = $0 })
    }

    /// Fitting one set takes the others off at the same reading.
    private func fitOrRemove(_ set: TyreSet) {
        guard let odometer else { return }
        var updated = set
        if set.isFitted {
            updated.remove(at: Date(), km: odometer)
        } else {
            for var other in sets where other.isFitted {
                other.remove(at: Date(), km: odometer)
                write(other)
            }
            updated.fit(at: Date(), km: odometer)
        }
        write(updated)
    }

    private func saveDetails(_ set: TyreSet) {
        var updated = set
        if let text = storage[set.id] { updated.storage = text }
        if let text = interval[set.id] { updated.rotationIntervalKm = OwnershipInput.km(text, unit: unit) }
        if let text = tread[set.id], let mm = OwnershipInput.number(text), mm > 0, mm < 20, let odometer {
            updated.readings.append(.init(date: Date(), km: odometer, treadMm: mm))
            tread[set.id] = ""
        }
        write(updated)
    }

    private func write(_ set: TyreSet) {
        history.database.saveOwnershipRecord(set, kind: .tyreSet, id: set.id, vin: context.vin)
        reload()
    }

    private func reload() {
        sets = history.database.ownershipRecords(TyreSet.self, kind: .tyreSet, vin: context.vin)
            .sorted { $0.name.localizedCaseInsensitiveCompare($1.name) == .orderedAscending }
    }
}
