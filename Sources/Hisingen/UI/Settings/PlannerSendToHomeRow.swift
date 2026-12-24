import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Moves the planner's current times to Home Assistant, so they run while this Mac sleeps.
@MainActor
struct PlannerSendToHomeRow: View {
    @ObservedObject var model: HomeChargingModel
    let vin: String

    @State private var isWorking = false
    @State private var problem: String?

    @ViewBuilder
    var body: some View {
        if model.macPlanCharger(for: vin) != nil {
            if model.ownsPlan(for: vin) {
                SettingsRow(L10n.text("Home Assistant"),
                            detail: L10n.text("Home Assistant is running this car’s plan. This Mac sends no start or stop."),
                            isDependent: true) {
                    button(L10n.text("Cancel Home Assistant Plan")) { try await model.cancelPlan() }
                }
            } else {
                SettingsRow(L10n.text("Home Assistant"),
                            detail: L10n.text("Home Assistant can run these times while this Mac sleeps. Later price changes do not move them."),
                            isDependent: true) {
                    button(L10n.text("Send Plan to Home Assistant")) { try await model.sendMacPlan(vin: vin) }
                }
            }
            if let problem {
                InlineValidationLabel(message: problem)
                    .padding(.leading, SettingsMetrics.dependentInset)
                    .padding(.vertical, 6)
            }
        }
    }

    private func button(_ title: String, _ action: @escaping () async throws -> Void) -> some View {
        Button(title) {
            Task {
                isWorking = true
                defer { isWorking = false }
                problem = nil
                do { try await action() } catch { problem = error.localizedDescription }
            }
        }
        .buttonStyle(.hisSecondary)
        .controlSize(.small)
        .disabled(isWorking || model.link != .live)
    }
}
