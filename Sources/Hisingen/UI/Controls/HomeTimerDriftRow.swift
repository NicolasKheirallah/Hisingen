import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Says whether the charger still holds the hours saved from this Mac.
@MainActor
struct HomeTimerDriftRow: View {
    @ObservedObject var model: HomeChargingModel
    /// Changes when a timer was edited, so the check runs again.
    let revision: Int

    @State private var check: HomeTimerCheck?
    @State private var confirmsRepair = false
    @State private var problem: String?
    @State private var repairs = 0

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            if let check {
                Text(message(check))
                    .hisType(.label)
                    .foregroundStyle(check.drift == .matches ? HisingenTheme.inkMuted : HisingenTheme.semanticWarning)
                if let problem {
                    Text(problem).hisType(.label).foregroundStyle(HisingenTheme.semanticCritical)
                }
                if check.drift != .matches, check.drift != .unverified {
                    HStack(spacing: 8) {
                        if check.canRepair {
                            Button(L10n.text("Restore Saved Hours")) { confirmsRepair = true }
                                .buttonStyle(.hisSecondary)
                        }
                        Button(L10n.text("Keep Charger Hours")) {
                            model.acceptStoredTimer(check)
                            repairs &+= 1
                        }
                        .buttonStyle(.hisSecondary)
                    }
                    .controlSize(.small)
                    .disabled(model.link != .live)
                }
            }
        }
        .fixedSize(horizontal: false, vertical: true)
        .task(id: "\(model.pairing?.identity ?? "")|\(model.link)|\(revision)|\(model.timerIntentRevision)|\(repairs)|\(NSTimeZone.default.identifier)") {
            check = model.link == .live ? await model.checkTimerDrift() : nil
        }
        .confirmationDialog(L10n.text("Write the saved hours to the charger?"),
                            isPresented: $confirmsRepair, titleVisibility: .visible) {
            Button(L10n.text("Restore Saved Hours")) { Task { await repair() } }
            Button(L10n.text("Cancel"), role: .cancel) {}
        } message: {
            Text(check.map { L10n.format("The charger timer will be set to %@.", $0.intent.hoursText) } ?? "")
        }
    }

    private func message(_ check: HomeTimerCheck) -> String {
        switch check.drift {
        case .matches:
            return L10n.format("Timer matches the saved hours %@.", check.intent.hoursText)
        case .hoursDiffer(let stored):
            guard !stored.isEmpty else {
                return L10n.format("The timer is off. Saved hours were %@.", check.intent.hoursText)
            }
            return L10n.format("The charger holds %@. Saved hours were %@.",
                               stored.map(\.text).joined(separator: ", "), check.intent.hoursText)
        case .zoneDiffers(let zone):
            return L10n.format("The timer runs on %@ time, which is not the home’s clock. Saved hours %@ were meant for %@.",
                               zone, check.intent.hoursText, check.intent.timeZoneIdentifier)
        case .unverified:
            return L10n.format("Timer unverified. It could not be read back, so %@ may not be what the charger holds.",
                               check.intent.hoursText)
        }
    }

    private func repair() async {
        guard let check else { return }
        problem = nil
        do {
            try await model.repairTimer(check)
        } catch {
            problem = error.localizedDescription
        }
        repairs &+= 1
    }
}
