import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Where today's Data Portal calls went, and what another scheduled cadence would ask for.
struct DataPortalUsageBreakdown: View {
    @Environment(\.preferencesStore) private var preferences
    @State private var cadenceMinutes = 10

    var body: some View {
        let now = Date()
        let rows = PolestarDataPortalAPI.dailyUsage(on: now).rows
        let preview = DataPortalUsage.preview(
            cadence: TimeInterval(cadenceMinutes * 60),
            used: PolestarDataPortalAPI.dailyCallCount,
            secondsUntilReset: DataPortalQuotaGovernor.secondsUntilReset(now: now))
        DisclosureGroup(L10n.text("Where the calls went")) {
            VStack(alignment: .leading, spacing: 4) {
                if rows.isEmpty {
                    Text(L10n.text("No calls have been counted today."))
                        .hisType(.micro).foregroundStyle(.secondary)
                }
                ForEach(rows, id: \.self) { row in
                    HStack {
                        Text("\(carName(row.partition)) · \(row.cause.title)")
                        Spacer(minLength: 6)
                        Text(Format.count(row.calls)).monospacedDigit()
                    }
                    .hisType(.micro)
                    .accessibilityElement(children: .combine)
                }
                Picker(L10n.text("Preview scheduled reads every"), selection: $cadenceMinutes) {
                    ForEach([2, 5, 10, 30], id: \.self) { minutes in
                        Text(L10n.format("%d min", minutes)).tag(minutes)
                    }
                }
                .pickerStyle(.segmented)
                .controlSize(.small)
                Text(L10n.format("Until midnight UTC this asks for %d calls. %d fit in the allowance and %d are displaced.",
                                 preview.wantedReads, preview.fittingReads, preview.displacedReads))
                    .hisType(.micro).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .hisType(.micro)
    }

    private func carName(_ partition: String) -> String {
        guard partition != APILogPartitionKey.account.rawValue else { return L10n.text("Account") }
        let vin = preferences.knownVINs(for: .polestar)
            .first { APILogPartitionKey.vehicle($0).rawValue == partition }
        guard let vin else { return L10n.text("Other vehicle") }
        return preferences.formattedVehicleTitle(vin: vin, modelName: nil, modelYear: nil,
                                                 registrationNo: nil, fallbackBrand: .polestar)
    }
}
