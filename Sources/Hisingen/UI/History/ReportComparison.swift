import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

struct ComparisonDates: Equatable {
    var from: Date
    var through: Date

    func window(cadence: ReportCadence, calendar: Calendar = .current) -> ReportPeriod? {
        let start = calendar.startOfDay(for: from)
        let last = calendar.startOfDay(for: through)
        guard start <= last, let end = calendar.date(byAdding: .day, value: 1, to: last) else { return nil }
        return ReportPeriod(cadence: cadence, start: start, end: end)
    }

    func previous(calendar: Calendar = .current) -> Self? {
        let first = calendar.startOfDay(for: from)
        let last = calendar.startOfDay(for: through)
        guard first <= last, let days = calendar.dateComponents([.day], from: first, to: last).day,
              let start = calendar.date(byAdding: .day, value: -days - 1, to: first),
              let end = calendar.date(byAdding: .day, value: -1, to: first) else { return nil }
        return Self(from: start, through: end)
    }
}

@MainActor
struct ReportComparison: View {
    let history: HistoryWorkspace
    let fleet: FleetSnapshot
    let vin: String
    let cadence: ReportCadence
    @Environment(\.preferencesStore) private var preferences
    @Environment(\.dismiss) private var dismiss
    @AppStorage(PreferencesStore.privacyRedactionKey) private var redacted = false
    @FocusState private var focusedStart: Int?
    @State private var left: ComparisonDates
    @State private var right: ComparisonDates
    @State private var presetRevision = 0
    @State private var otherVIN: String
    @State private var result: Result?

    private struct Request: Equatable {
        let first: ComparisonDates
        let second: ComparisonDates
        let vehicle: String
    }

    private struct Result {
        let request: Request
        let first: PeriodReportInput
        let second: PeriodReportInput
    }

    init(history: HistoryWorkspace, fleet: FleetSnapshot, vin: String, period: ReportPeriod) {
        self.history = history
        self.fleet = fleet
        self.vin = vin
        cadence = period.cadence
        let current = ComparisonDates(from: period.start, through: min(Date(), period.end.addingTimeInterval(-1)))
        _left = State(initialValue: current)
        _right = State(initialValue: current.previous() ?? current)
        _otherVIN = State(initialValue: vin)
    }

    private var vehicles: [String] {
        [vin] + fleet.vehicles.filter { $0 != vin }
    }

    private var request: Request {
        Request(first: left, second: right, vehicle: otherVIN)
    }

    private func name(_ vehicle: String) -> String {
        let index = (vehicles.firstIndex(of: vehicle) ?? 0) + 1
        let fallback = L10n.format("Vehicle %d", index)
        guard !redacted else { return fallback }
        let nickname = preferences.vehicleNickname(for: vehicle)
        let title = nickname.isEmpty ? fleet.snapshot(for: vehicle)?.identity.modelName
            ?? fleet.cars.first(where: { $0.vin == vehicle })?.modelName : nickname
        guard let title, !title.isEmpty else { return fallback }
        return L10n.format("%@ · %@", fallback, title)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text(L10n.text("Compare periods")).hisType(.heading, weight: .semibold)
                    .accessibilityAddTraits(.isHeader)
                Spacer()
                Button(L10n.text("Done")) { dismiss() }.keyboardShortcut(.cancelAction)
            }
            ScrollView {
                VStack(alignment: .leading, spacing: 12) {
                    Text(name(vin)).hisType(.body, weight: .medium)
                    dates($left, period: 1)
                    Divider()
                    Picker(L10n.text("Vehicle"), selection: $otherVIN) {
                        ForEach(vehicles, id: \.self) { vehicle in
                            Text(name(vehicle)).tag(vehicle)
                        }
                    }
                    .disabled(vehicles.count == 1)
                    dates($right, period: 2)
                        .id(presetRevision)
                    HStack {
                        Button(L10n.text("Earlier period")) { applyPreset(left.previous() ?? left) }
                        Button(L10n.text("Same dates")) { applyPreset(left) }
                    }
                    Divider()
                    if !vehicles.contains(otherVIN) || vin.isEmpty {
                        Text(L10n.text("Data unavailable"))
                    } else if let result, result.request == request {
                        if result.first.incompleteHistory || result.second.incompleteHistory {
                            Label(L10n.text("Incomplete history"), systemImage: "exclamationmark.triangle")
                        } else {
                            comparison(result.first, result.second)
                        }
                    } else {
                        ProgressView().controlSize(.small)
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
        .padding(18)
        .frame(width: 480, height: 540)
        .task {
            await Task.yield()
            if !Task.isCancelled { focusedStart = 1 }
        }
        .task(id: request) { await load(request) }
    }

    private func applyPreset(_ range: ComparisonDates) {
        // AppKit can clamp the new start to the old end when both bounds change together.
        right = range
        presetRevision &+= 1
    }

    private func periodLabel(_ number: Int) -> String {
        L10n.format("%@ %@", L10n.text("Period"), Format.count(number))
    }

    private func dates(_ dates: Binding<ComparisonDates>, period: Int) -> some View {
        let label = periodLabel(period)
        return HStack {
            DatePicker(L10n.text("From"), selection: dates.from, in: ...dates.wrappedValue.through,
                       displayedComponents: .date)
                .focused($focusedStart, equals: period)
                .accessibilityLabel(L10n.format("%@, %@", label, L10n.text("From")))
            DatePicker(L10n.text("To"), selection: dates.through, in: dates.wrappedValue.from...max(Date(), dates.wrappedValue.from),
                       displayedComponents: .date)
                .accessibilityLabel(L10n.format("%@, %@", label, L10n.text("To")))
        }
    }

    private func load(_ query: Request) async {
        guard !vin.isEmpty, vehicles.contains(query.vehicle),
              let first = query.first.window(cadence: cadence),
              let second = query.second.window(cadence: cadence) else { return }
        try? await Task.sleep(for: .milliseconds(200))
        guard !Task.isCancelled else { return }
        let a = await history.periodReport(vin: vin, vehicleName: "", period: first, redacted: true)
        guard !Task.isCancelled else { return }
        let b = await history.periodReport(vin: query.vehicle, vehicleName: "", period: second, redacted: true)
        guard !Task.isCancelled, request == query else { return }
        result = Result(request: query, first: a, second: b)
    }

    private func comparison(_ a: PeriodReportInput, _ b: PeriodReportInput) -> some View {
        let none = L10n.text("Not reported")
        func energy(_ item: PeriodReportInput) -> String {
            item.charges.isEmpty ? none : Format.energyKwh(item.chargingEnergyKwh)
        }
        func perHundred(_ item: PeriodReportInput) -> String {
            item.costPerHundred.map { Format.currency($0, symbol: item.currencySymbol) } ?? none
        }
        func cost(_ item: PeriodReportInput) -> String {
            item.ownershipSubtotal.map { Format.currency($0, symbol: item.currencySymbol) } ?? none
        }
        func cell(_ metric: String, _ value: String, period: Int) -> some View {
            VStack(alignment: .leading, spacing: 0) {
                Text(value)
                    .accessibilityLabel(L10n.format("%@, %@", periodLabel(period), metric))
                    .accessibilityValue(value)
            }
            .accessibilityElement(children: .contain)
        }
        func row(_ metric: String, _ first: String, _ second: String) -> some View {
            GridRow {
                Text(metric).accessibilityHidden(true)
                cell(metric, first, period: 1)
                cell(metric, second, period: 2)
            }
        }
        func coverage(_ item: PeriodReportInput) -> String {
            item.costEntries == 0 ? none : "\(item.pricedEntries) / \(item.costEntries)"
        }
        return Grid(alignment: .leading, horizontalSpacing: 12, verticalSpacing: 10) {
            row(L10n.text("Vehicle"), name(vin), name(otherVIN))
                .hisType(.body, weight: .semibold)
            row(L10n.text("From"), Format.shortDate(date: left.from), Format.shortDate(date: right.from))
            row(L10n.text("To"), Format.shortDate(date: left.through), Format.shortDate(date: right.through))
            row(L10n.text("Trips"), Format.count(a.trips.count), Format.count(b.trips.count))
            row(L10n.text("Distance"), a.distanceText, b.distanceText)
            row(L10n.text("Charges"), Format.count(a.charges.count), Format.count(b.charges.count))
            row(L10n.text("Energy Delivered"), energy(a), energy(b))
            row(L10n.text("Entries with costs"), coverage(a), coverage(b))
            row(L10n.text("Known subtotal"), cost(a), cost(b))
            row(a.distanceUnit == .miles ? L10n.text("Cost per 100 mi") : L10n.text("Cost per 100 km"),
                perHundred(a), perHundred(b))
        }
        .hisType(.body)
        .monospacedDigit()
        .fixedSize(horizontal: false, vertical: true)
    }
}
