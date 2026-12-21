import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SettingsDemandPeaksCard: View {
    @ObservedObject var model: HomeChargingModel
    let preferences: PreferencesStore
    @State private var rule = MonthlyDemandPeaks.Rule.distinctDays
    @State private var capKw = 0.0
    @State private var monthly: MonthlyDemandPeaks?

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 10) {
                CardHeader(symbol: "chart.bar", title: L10n.text("Monthly Demand Peaks"),
                           color: HisingenTheme.semanticWarning)
                Picker(L10n.text("Demand rule"), selection: $rule) {
                    ForEach(MonthlyDemandPeaks.Rule.allCases) { Text($0.label).tag($0) }
                }
                if let monthly, !monthly.topThree.isEmpty {
                    ForEach(monthly.topThree) { peak in
                        KVRow(Format.dateTimeFormatter.string(from: peak.start), Format.powerKw(peak.kw))
                    }
                } else {
                    Text(L10n.text("No completed meter hours available.")).hisCaptionLeading()
                }
                Stepper(value: $capKw, in: 0...100, step: 1) {
                    KVRow(L10n.text("Estimated household cap"), capKw > 0 ? Format.powerKw(capKw) : L10n.text("Off"))
                }
                Text(L10n.text("The cap filters planned charging windows, automatic ones included, using past household demand. It does not control the charger."))
                    .hisCaptionLeading()
            }
        }
        .onAppear {
            rule = preferences.demandPeakRule
            capKw = preferences.demandPlanCapKw
        }
        .onChange(of: rule) { _, value in preferences.demandPeakRule = value }
        .onChange(of: capKw) { _, value in preferences.demandPlanCapKw = value }
        .task(id: "\(rule.rawValue)|\(model.tibberHome?.id ?? "")|\(model.houseMeter.meter?.id ?? "")") {
            monthly = nil
            let result = await model.demandPeaks(rule: rule, now: .now)
            guard !Task.isCancelled else { return }
            monthly = result
        }
    }
}
