import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// The household cap the planner keeps under, with the month's highest hours to judge it by.
@MainActor
struct SettingsDemandPeaksCard: View {
    @ObservedObject var model: HomeChargingModel
    let binder: PreferenceBinder
    @State private var monthly: MonthlyDemandPeaks?

    private var preferences: PreferencesStore { binder.preferences }
    private static let caps: [Double] = [0, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 14, 16, 18, 20, 25, 30, 40, 50]

    private var caps: [Double] {
        let current = preferences.demandPlanCapKw
        return Self.caps.contains(current) ? Self.caps : (Self.caps + [current]).sorted()
    }

    var body: some View {
        SettingsCard(L10n.text("Monthly Demand Peaks")) {
            SettingsPickerRow(L10n.text("Demand rule"), detail: L10n.text("How your grid company picks the hours it bills."),
                              selection: binder(\.demandPeakRule), options: MonthlyDemandPeaks.Rule.allCases) { $0.label }
            SettingsPickerRow(
                L10n.text("Estimated household cap"),
                detail: L10n.text("The cap filters planned charging windows, automatic ones included, using past household demand. It does not control the charger."),
                selection: binder(\.demandPlanCapKw), options: caps) { $0 > 0 ? Format.powerKw($0) : L10n.text("Off") }
            if let monthly, !monthly.topThree.isEmpty {
                SettingsGroupHeading(L10n.text("Highest hours this month"))
                ForEach(monthly.topThree) { peak in
                    SettingsRow(Format.dateTimeFormatter.string(from: peak.start)) {
                        Text(Format.powerKw(peak.kw)).hisType(.body).monospacedDigit().foregroundStyle(HisingenTheme.ink)
                    }
                }
            }
        }
        .task(id: "\(preferences.demandPeakRule.rawValue)|\(model.tibberHome?.id ?? "")|\(model.houseMeter.meter?.id ?? "")") {
            let result = await model.demandPeaks(rule: preferences.demandPeakRule, now: .now)
            guard !Task.isCancelled else { return }
            monthly = result
        }
    }

    /// Without hourly readings there is nothing to rank and nothing for the planner to hold a cap against.
    static func isUseful(_ model: HomeChargingModel) -> Bool {
        model.tibberHome != nil || model.houseMeter.meter != nil
    }
}
