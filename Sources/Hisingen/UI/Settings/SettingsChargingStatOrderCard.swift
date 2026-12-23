import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings → Tabs & Cards → Charging Card Rows. Starts from the order the card already draws, so
/// the first move changes one thing instead of asking the reader to build a list.
@MainActor
struct SettingsChargingStatOrderCard: View {
    let binder: PreferenceBinder

    private static let rows: [(id: String, title: String)] = [
        ("connection", "Charger Connection"), ("type", "Charging Type"), ("draw", "Current Draw"),
        ("limit", "Current Limit"), ("voltage", "Voltage"), ("target", "Charge Limit"),
        ("powerModule", "Power Module"), ("timeToTarget", "Time to Target"),
        ("timeToMinSoc", "Time to Minimum Level"), ("avgConsumption", "Avg Consumption"),
        ("avgSinceCharge", "Avg Since Last Charge"), ("energySinceCharge", "Energy Since Charge")
    ]

    private var saved: [String] { binder.preferences.chargingStatOrder }

    /// Rows a saved order has never heard of follow it, which is also how the card draws them.
    static func order(saved: [String]) -> [String] {
        let known = rows.map(\.id)
        return saved.filter(known.contains) + known.filter { !saved.contains($0) }
    }

    var body: some View {
        SettingsCard(L10n.text("Charging Card Rows"),
                     note: L10n.text("The order of the detail rows on the Charging card. Rows without a reading are left out there."),
                     accessory: {
            if !saved.isEmpty {
                Button(L10n.text("Reset")) { set([]) }
                    .buttonStyle(.hisSecondary)
                    .controlSize(.small)
            }
        }, content: {
            SettingsPickerRow(L10n.text("Charge level chart"), detail: binder.preferences.chargeLevelChartStyle.subtitle,
                              selection: binder(\.chargeLevelChartStyle, .presentation),
                              options: ChargeLevelChartStyle.allCases) { $0.title }
            SettingsReorderList(id: "charging-rows", items: Self.order(saved: saved), title: { id in
                L10n.text(Self.rows.first { $0.id == id }?.title ?? id)
            }, onReorder: set)
        })
    }

    private func set(_ order: [String]) {
        withAnimation(Motion.resolve(Motion.layout)) {
            binder.preferences.chargingStatOrder = order
            binder.bump()
        }
        binder.notify(.presentation)
    }
}
