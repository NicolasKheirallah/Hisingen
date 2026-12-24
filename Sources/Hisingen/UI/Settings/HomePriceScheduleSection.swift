import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Which prices Home Assistant plans from: Tibber, a price sensor, or fixed time bands.
@MainActor
struct HomePriceScheduleSection: View {
    @ObservedObject var model: HomeChargingModel
    let pairing: HomeChargingPairing

    private struct BandRow: Identifiable {
        let id = UUID()
        var start: String
        var end: String
        var price: String
    }

    @State private var choice = ""
    @State private var sensor = ""
    @State private var rows: [BandRow] = []
    @State private var sensors: [DiscoveredEntity] = []
    @State private var currency: String?
    @State private var problem: String?

    var body: some View {
        DisclosureGroup(L10n.text("Price source for plans")) {
            VStack(alignment: .leading, spacing: 8) {
                SettingsPickerRow(
                    L10n.text("Price source for plans"), selection: $choice,
                    options: ["", HomePriceSchedule.Kind.sensor.rawValue, HomePriceSchedule.Kind.bands.rawValue]
                ) { kind in
                    switch HomePriceSchedule.Kind(rawValue: kind) {
                    case nil: L10n.text("Tibber in Home Assistant")
                    case .sensor: L10n.text("Price sensor")
                    case .bands: L10n.text("Fixed time bands")
                    }
                }
                if choice == HomePriceSchedule.Kind.sensor.rawValue { sensorPicker }
                if choice == HomePriceSchedule.Kind.bands.rawValue { bandEditor }
                if let problem {
                    Text(problem).hisType(.label).foregroundStyle(HisingenTheme.semanticWarning)
                        .fixedSize(horizontal: false, vertical: true)
                }
                Button { save() } label: { Text(L10n.text("Save price source")).frame(minHeight: 24) }
                    .buttonStyle(.hisSecondary)
                    .disabled(draft == pairing.priceSchedule)
                Text(L10n.text("Used by the next plan you start. A running plan keeps its prices."))
                    .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .padding(.top, 6)
            .task { await loadChoices() }
        }
        .disclosureGroupStyle(WholeRowDisclosureStyle())
        .hisType(.body)
        .onAppear(perform: seed)
        .onChange(of: pairing.identity) { _, _ in seed() }
    }

    private var sensorPicker: some View {
        SettingsRow(L10n.text("Price sensor"),
                    detail: L10n.text("The sensor needs a price per kWh or MWh, a timestamp on every price and the currency Home Assistant uses."),
                    isDependent: true) {
            Picker("", selection: $sensor) {
                Text(L10n.text("Choose")).tag("")
                if !sensor.isEmpty && !sensors.contains(where: { $0.id == sensor }) { Text(sensor).tag(sensor) }
                ForEach(sensors) { Text($0.id).tag($0.id) }
            }
            .labelsHidden()
            .controlSize(.small)
            .frame(maxWidth: 240)
            .accessibilityLabel(L10n.text("Price sensor"))
        }
    }

    private var bandEditor: some View {
        VStack(alignment: .leading, spacing: 6) {
            ForEach($rows) { $row in
                HStack(spacing: 6) {
                    TextField("22:00", text: $row.start).hisField().frame(width: 70)
                        .accessibilityLabel(L10n.text("Start time"))
                    TextField("06:00", text: $row.end).hisField().frame(width: 70)
                        .accessibilityLabel(L10n.text("End time"))
                    TextField("0", text: $row.price).hisField().frame(width: 80)
                        .accessibilityLabel(L10n.text("Price per kWh"))
                    if let currency { Text(currency).hisType(.label).foregroundStyle(HisingenTheme.inkMuted) }
                    Spacer()
                    Button { rows.removeAll { $0.id == row.id } } label: {
                        Image(systemName: "minus.circle").frame(minWidth: 24, minHeight: 24)
                    }
                    .buttonStyle(.pressable)
                    .accessibilityLabel(L10n.text("Remove time band"))
                }
            }
            Button { rows.append(BandRow(start: "", end: "", price: "")) } label: {
                Text(L10n.text("Add time band")).frame(minHeight: 24)
            }
            .buttonStyle(.hisSecondary)
            Text(L10n.text("Home time. A band may run past midnight. Hours without a band count as unknown."))
                .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private var draft: HomePriceSchedule? {
        switch HomePriceSchedule.Kind(rawValue: choice) {
        case nil: return nil
        case .sensor: return HomePriceSchedule(kind: .sensor, entityID: sensor)
        case .bands:
            let bands = rows.map {
                HomePriceBand(start: $0.start.trimmingCharacters(in: .whitespaces),
                              end: $0.end.trimmingCharacters(in: .whitespaces),
                              price: Double($0.price.replacingOccurrences(of: ",", with: ".")
                                  .trimmingCharacters(in: .whitespaces)) ?? .nan)
            }
            return HomePriceSchedule(kind: .bands, bands: bands,
                                     currency: currency ?? pairing.priceSchedule?.currency)
        }
    }

    private func seed() {
        let saved = pairing.priceSchedule
        choice = saved?.kind.rawValue ?? ""
        sensor = saved?.entityID ?? ""
        currency = saved?.currency
        rows = (saved?.bands ?? []).map { BandRow(start: $0.start, end: $0.end, price: $0.price.formatted(.number.grouping(.never))) }
        problem = nil
    }

    private func loadChoices() async {
        guard let found = try? await model.priceScheduleChoices() else { return }
        sensors = found.sensors
        currency = found.currency ?? currency
    }

    private func save() {
        let schedule = draft
        if let found = schedule?.problem {
            problem = found.explanation
            return
        }
        problem = nil
        model.updatePairing { $0.priceSchedule = schedule }
    }
}
