import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The house meter and Tibber's energy readout as a card for any tab. It draws the same views
/// Settings and the home charger card use, so a figure reads the same wherever it is placed.
@MainActor
struct HouseEnergyCard: View {
    let preferences: PreferencesStore
    @Environment(\.homeCharging) private var homeCharging

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "house", title: L10n.text("House Energy"), color: HisingenTheme.inkMuted)
                if let homeCharging {
                    HouseEnergyContent(model: homeCharging, preferences: preferences)
                } else {
                    HouseEnergyEmptyNote()
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .accessibilityElement(children: .contain)
        }
    }
}

private struct HouseEnergyEmptyNote: View {
    var body: some View {
        Text(L10n.text("Connect Tibber or a house meter in Settings, Connections."))
            .hisType(.label)
            .foregroundStyle(HisingenTheme.inkMuted)
            .fixedSize(horizontal: false, vertical: true)
    }
}

private struct HouseEnergyContent: View {
    @ObservedObject var model: HomeChargingModel
    @ObservedObject var meter: HouseMeterModel
    @StateObject private var energy: TibberEnergyModel

    init(model: HomeChargingModel, preferences: PreferencesStore) {
        self.model = model
        meter = model.houseMeter
        _energy = StateObject(wrappedValue: TibberEnergyModel(preferences: preferences))
    }

    var body: some View {
        if model.tibberHome == nil, !meter.isConnected {
            HouseEnergyEmptyNote()
        } else {
            HouseMeterLines(meter: meter, tibber: model.tibberLive, carKw: nil)
            if let home = model.tibberHome {
                TibberEnergySection(model: energy, currency: home.currency ?? "", showsTitle: false)
                    .id(home.id)
            }
        }
    }
}
