import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Everything the reader sets up once for a car's Log: named places, trip rules, the monthly budget,
/// lease terms and public charging plans.
@MainActor
struct LogSetupSheet: View {
    let places: [NamedPlace]
    let preferences: PreferencesStore
    let odometerKm: Double?
    let showsElectric: Bool
    let save: (LogSettings) -> Void

    @Environment(\.dismiss) private var dismiss
    @State private var draft: LogSettings
    @State private var budget = ""
    @State private var hasLease: Bool
    @State private var leaseStart: Date
    @State private var leaseEnd: Date
    @State private var leaseDistance = ""
    @State private var leaseOdometer = ""
    @State private var leaseExcess = ""
    @State private var petrolPrice = ""
    @State private var petrolUse = ""
    @State private var planRows: [PlanRow] = []

    /// A charging plan while it is being typed.
    struct PlanRow: Identifiable, Equatable {
        var id = UUID().uuidString
        var network = ""
        var price = ""
        var regular = ""
        var fee = ""
    }

    init(settings: LogSettings, places: [NamedPlace], preferences: PreferencesStore, odometerKm: Double?,
         showsElectric: Bool, save: @escaping (LogSettings) -> Void) {
        self.places = places
        self.preferences = preferences
        self.odometerKm = odometerKm
        self.showsElectric = showsElectric
        self.save = save
        let now = Date()
        _draft = State(initialValue: settings)
        _hasLease = State(initialValue: settings.lease != nil)
        _leaseStart = State(initialValue: settings.lease?.startDate ?? now)
        _leaseEnd = State(initialValue: settings.lease?.endDate
                          ?? Calendar.current.date(byAdding: .year, value: 3, to: now) ?? now)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.text("Log Setup")).hisType(.heading, weight: .semibold)
            ScrollView {
                VStack(alignment: .leading, spacing: 18) {
                    rulesSection
                    PanelRule()
                    placesSection
                    if showsElectric {
                        PanelRule()
                        section(L10n.text("Monthly charging budget")) {
                            HistoryDashboardView.LabeledField(
                                title: L10n.format("Amount (%@)", preferences.currencySymbol), text: $budget,
                                reason: problem(budget, allowsEmpty: true))
                        }
                    }
                    PanelRule()
                    leaseSection
                    if showsElectric {
                        PanelRule()
                        section(L10n.text("Compare with a petrol car")) {
                            HStack(alignment: .top, spacing: 10) {
                                HistoryDashboardView.LabeledField(title: L10n.text("Petrol price per litre"), text: $petrolPrice,
                                                                  reason: problem(petrolPrice, allowsEmpty: true))
                                HistoryDashboardView.LabeledField(title: L10n.text("Litres per 100 km"), text: $petrolUse,
                                                                  reason: problem(petrolUse, allowsEmpty: true))
                            }
                        }
                        PanelRule()
                        plansSection
                    }
                    PanelRule()
                    section("Spotlight") {
                        Toggle(L10n.text("Find trips in Spotlight"), isOn: $draft.tripsInSpotlight).hisType(.body)
                        Text(L10n.text("The distance, date and named places of your trips go into Spotlight on this Mac. The list is renewed each time you open Log."))
                            .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                .padding(.trailing, 8)
            }
            .frame(maxHeight: 460)
            HStack {
                Spacer()
                Button(L10n.text("Cancel"), role: .cancel) { dismiss() }
                Button(L10n.text("Save")) { commit() }
                    .buttonStyle(.hisProminent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(!isValid)
            }
        }
        .padding(16)
        .frame(width: 440)
        .onAppear(perform: load)
    }

    private func section(_ title: String, @ViewBuilder content: () -> some View) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(title).hisType(.body, weight: .semibold).accessibilityAddTraits(.isHeader)
            content()
        }
    }

    private func explanation(_ text: String) -> some View {
        Text(text).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
            .fixedSize(horizontal: false, vertical: true)
    }

    // MARK: - Rules

    private var rulesSection: some View {
        section(L10n.text("Trip rules")) {
            explanation(L10n.text("A rule classifies trips you have not classified yourself. The first one that fits decides."))
            ForEach($draft.rules) { $rule in
                VStack(alignment: .leading, spacing: 6) {
                    HStack {
                        Picker(L10n.text("Purpose"), selection: $rule.purpose) {
                            ForEach(TripPurpose.allCases) { Text($0.displayName).tag($0) }
                        }
                        .labelsHidden()
                        .fixedSize()
                        Picker(L10n.text("Days"), selection: $rule.weekdays) {
                            Text(L10n.text("Any day")).tag(Set<Int>())
                            Text(L10n.text("Weekdays")).tag(Set(2...6))
                            Text(L10n.text("Weekends")).tag(Set([1, 7]))
                        }
                        .labelsHidden()
                        .fixedSize()
                        Spacer()
                        removeButton(L10n.text("Remove rule")) { draft.rules.removeAll { $0.id == rule.id } }
                    }
                    HStack(spacing: 6) {
                        hourPicker(L10n.text("From"), selection: $rule.fromHour)
                        hourPicker(L10n.text("To"), selection: $rule.toHour)
                        Picker(L10n.text("Place"), selection: $rule.place) {
                            Text(L10n.text("Any place")).tag("")
                            ForEach(placeNames(including: rule.place), id: \.self) { Text($0).tag($0) }
                        }
                        .labelsHidden()
                        .fixedSize()
                    }
                    if !rule.hasCondition {
                        Text(L10n.text("Choose days, hours or a place. A rule without any does nothing."))
                            .hisType(.label).foregroundStyle(HisingenTheme.semanticWarning)
                    }
                }
                .padding(.vertical, 4)
            }
            Button(L10n.text("Add Rule")) {
                draft.rules.append(TripRule(purpose: .business, weekdays: Set(2...6), fromHour: 7, toHour: 18))
            }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
        }
    }

    private func placeNames(including current: String) -> [String] {
        Set(places.map(\.name) + draft.places.map(\.name) + [current]).filter { !$0.isEmpty }.sorted()
    }

    private func hourPicker(_ title: String, selection: Binding<Int>) -> some View {
        Picker(title, selection: selection) {
            ForEach(0..<24, id: \.self) { Text(Format.clockTime(hour: $0)).tag($0) }
        }
        .fixedSize()
    }

    private func removeButton(_ title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) { Image(systemName: "minus.circle").hisType(.body) }
            .buttonStyle(.pressable)
            .help(title)
            .accessibilityLabel(title)
    }

    // MARK: - Places

    private var placesSection: some View {
        section(L10n.text("Named places")) {
            if draft.places.isEmpty {
                explanation(L10n.text("Open a trip in the Log to name where it started or ended."))
            }
            ForEach($draft.places) { $place in
                HStack {
                    TextField(L10n.text("Name"), text: $place.name).hisField().hisType(.body)
                    removeButton(L10n.text("Remove place")) { draft.places.removeAll { $0.id == place.id } }
                }
            }
        }
    }

    // MARK: - Lease

    private var leaseSection: some View {
        let unit = preferences.distanceUnit.suffix
        return section(L10n.text("Lease")) {
            Toggle(L10n.text("Track the distance my lease allows"), isOn: $hasLease).hisType(.body)
            if hasLease {
                DatePicker(L10n.text("Lease started"), selection: $leaseStart, displayedComponents: .date).hisType(.body)
                DatePicker(L10n.text("Lease ends"), selection: $leaseEnd, in: leaseStart..., displayedComponents: .date).hisType(.body)
                HistoryDashboardView.LabeledField(title: L10n.format("Distance allowed in total (%@)", unit),
                                                  text: $leaseDistance, reason: problem(leaseDistance))
                HistoryDashboardView.LabeledField(title: L10n.format("Odometer when it started (%@)", unit),
                                                  text: $leaseOdometer, reason: problem(leaseOdometer, allowsZero: true))
                HistoryDashboardView.LabeledField(title: L10n.format("Price per %@ over the limit, if any", unit),
                                                  text: $leaseExcess, reason: problem(leaseExcess, allowsEmpty: true))
            }
        }
    }

    // MARK: - Charging plans

    private var plansSection: some View {
        section(L10n.text("Public charging plans")) {
            explanation(L10n.text("Reports shows whether a plan paid for its fee, from the sessions whose place name contains the network. Recorded costs stay as they are."))
            ForEach($planRows) { $row in
                VStack(alignment: .leading, spacing: 6) {
                    HStack {
                        TextField(L10n.text("Network"), text: $row.network).hisField().hisType(.body)
                        removeButton(L10n.text("Remove plan")) { planRows.removeAll { $0.id == row.id } }
                    }
                    HStack(alignment: .top, spacing: 10) {
                        HistoryDashboardView.LabeledField(title: L10n.text("Price per kWh"), text: $row.price, reason: problem(row.price))
                        HistoryDashboardView.LabeledField(title: L10n.text("Without the plan"), text: $row.regular,
                                                          reason: problem(row.regular, allowsEmpty: true))
                        HistoryDashboardView.LabeledField(title: L10n.text("Monthly fee"), text: $row.fee,
                                                          reason: problem(row.fee, allowsZero: true))
                    }
                }
            }
            Button(L10n.text("Add Plan")) { planRows.append(PlanRow()) }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
        }
    }

    // MARK: - Reading and writing

    static func number(_ text: String) -> Double? {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }
        let formatter = NumberFormatter()
        formatter.locale = L10n.displayLocale
        formatter.numberStyle = .decimal
        return formatter.number(from: trimmed)?.doubleValue ?? Double(trimmed.replacingOccurrences(of: ",", with: "."))
    }

    private func problem(_ text: String, allowsEmpty: Bool = false, allowsZero: Bool = false) -> String? {
        if text.trimmingCharacters(in: .whitespaces).isEmpty { return allowsEmpty ? nil : L10n.text("Enter a number.") }
        guard let value = Self.number(text), value.isFinite, value > 0 || allowsZero && value == 0 else {
            return L10n.text("Enter a number.")
        }
        return nil
    }

    private var isValid: Bool {
        guard [budget, petrolPrice, petrolUse].allSatisfy({ problem($0, allowsEmpty: true) == nil }) else { return false }
        if hasLease {
            guard leaseEnd > leaseStart, problem(leaseDistance) == nil, problem(leaseOdometer, allowsZero: true) == nil,
                  problem(leaseExcess, allowsEmpty: true) == nil else { return false }
        }
        return planRows.allSatisfy {
            !$0.network.trimmingCharacters(in: .whitespaces).isEmpty && problem($0.price) == nil
                && problem($0.regular, allowsEmpty: true) == nil && problem($0.fee, allowsZero: true) == nil
        }
    }

    private func text(_ value: Double?, decimals: Int) -> String {
        value.map { String(format: "%.\(decimals)f", locale: L10n.displayLocale, $0) } ?? ""
    }

    private func load() {
        let unit = preferences.distanceUnit
        budget = text(draft.monthlyBudget, decimals: 0)
        leaseDistance = text(draft.lease.map { unit.convert(km: $0.allowedKm) }, decimals: 0)
        leaseOdometer = text(draft.lease.map { unit.convert(km: $0.startOdometerKm) } ?? odometerKm.map { unit.convert(km: $0) }, decimals: 0)
        leaseExcess = text(draft.lease?.excessPricePerKm.map { $0 / unit.convert(km: 1.0) }, decimals: 2)
        petrolPrice = text(draft.petrolPricePerLitre, decimals: 2)
        petrolUse = text(draft.petrolLitresPer100Km, decimals: 1)
        planRows = draft.chargingPlans.map {
            PlanRow(id: $0.id, network: $0.network, price: text($0.pricePerKwh, decimals: 2),
                    regular: text($0.regularPricePerKwh, decimals: 2), fee: text($0.monthlyFee, decimals: 2))
        }
    }

    private func commit() {
        guard isValid else { return }
        let perKm: Double = preferences.distanceUnit.convert(km: 1.0)
        var result = draft
        result.places = draft.places.filter { !$0.name.trimmingCharacters(in: .whitespaces).isEmpty }
        if showsElectric {
            result.monthlyBudget = Self.number(budget)
            result.petrolPricePerLitre = Self.number(petrolPrice)
            result.petrolLitresPer100Km = Self.number(petrolUse)
        }
        result.lease = hasLease ? LeaseTerms(
            startDate: leaseStart, endDate: leaseEnd, allowedKm: (Self.number(leaseDistance) ?? 0) / perKm,
            startOdometerKm: (Self.number(leaseOdometer) ?? 0) / perKm,
            excessPricePerKm: Self.number(leaseExcess).map { $0 * perKm }) : nil
        if showsElectric {
            result.chargingPlans = planRows.map {
                PublicChargingPlan(id: $0.id, network: $0.network.trimmingCharacters(in: .whitespaces),
                             pricePerKwh: Self.number($0.price) ?? 0, regularPricePerKwh: Self.number($0.regular),
                             monthlyFee: Self.number($0.fee) ?? 0)
            }
        }
        save(result)
        dismiss()
    }
}
