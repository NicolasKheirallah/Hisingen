import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Inverter and home battery readings, with the sensors that supply them.
@MainActor
struct HomeEnergySourceSection: View {
    @ObservedObject var model: HomeChargingModel
    let pairing: HomeChargingPairing

    @State private var choices: [DiscoveredEntity] = []
    @State private var problem: String?

    var body: some View {
        DisclosureGroup(L10n.text("Inverter and home battery")) {
            VStack(alignment: .leading, spacing: 8) {
                TimelineView(.periodic(from: .now, by: 60)) { context in
                    VStack(alignment: .leading, spacing: 6) {
                        ForEach(model.energyReadings) { row($0, now: context.date) }
                    }
                }
                ForEach(HomeEnergySources.Role.allCases) { picker($0) }
                if let problem {
                    Text(problem).hisType(.label).foregroundStyle(HisingenTheme.semanticWarning)
                }
                Text(L10n.text("Choose power sensors in W or kW that count this direction as positive. Read only."))
                    .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
            }
            .fixedSize(horizontal: false, vertical: true)
            .padding(.top, 6)
            .task { await load() }
        }
        .disclosureGroupStyle(WholeRowDisclosureStyle())
        .hisType(.body)
    }

    private func row(_ reading: HomeEnergyReading, now: Date) -> some View {
        let stale = reading.isStale(now: now)
        return VStack(alignment: .leading, spacing: 1) {
            KVRow(reading.role.title, reading.valueText)
            Text(measured(reading, stale: stale))
                .hisType(.label)
                .foregroundStyle(stale ? HisingenTheme.semanticWarning : HisingenTheme.inkMuted)
        }
        .accessibilityElement(children: .combine)
    }

    private func measured(_ reading: HomeEnergyReading, stale: Bool) -> String {
        guard let date = reading.measuredAt else { return L10n.text("Time of reading unknown") }
        let time = date.formatted(date: .abbreviated, time: .shortened)
        return stale ? L10n.format("Old reading from %@", time) : L10n.format("Measured %@", time)
    }

    private func picker(_ role: HomeEnergySources.Role) -> some View {
        let selected = pairing.energySources?[role] ?? ""
        return SettingsRow(role.title) {
            Picker("", selection: Binding(
                get: { selected },
                set: { entity in
                    model.updatePairing { pairing in
                        var sources = pairing.energySources ?? HomeEnergySources()
                        sources[role] = entity
                        pairing.energySources = sources.entities.isEmpty ? nil : sources
                    }
                    model.refreshNow()
                })) {
                    Text(L10n.text("Not set")).tag("")
                    if !selected.isEmpty && !choices.contains(where: { $0.id == selected }) { Text(selected).tag(selected) }
                    ForEach(choices) { Text($0.id).tag($0.id) }
                }
                .labelsHidden()
                .controlSize(.small)
                .frame(maxWidth: 240)
                .accessibilityLabel(role.title)
        }
    }

    private func load() async {
        do {
            choices = try await model.energySourceChoices()
        } catch {
            problem = error.localizedDescription
        }
    }
}
