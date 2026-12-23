import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Solar charging as Home Assistant reports it. There is no control here on purpose.
@MainActor
struct HomeSolarStatusRows: View {
    @ObservedObject var model: HomeChargingModel
    let pairing: HomeChargingPairing

    @State private var rehearsal: [HomeSolarRehearsal]?
    @State private var problem: String?

    var body: some View {
        if let solar = model.solarStatus, solar.chargerID == pairing.chargerID, solar.isActive {
            let stale = solar.isStale(now: model.clock, isConnected: model.link == .live)
            VStack(alignment: .leading, spacing: 4) {
                if stale {
                    Text(solar.updatedAt.map {
                        L10n.format("Solar status is old. Last reported %@. The values below may no longer be true.",
                                    HomeChargingTime.dateTime($0, in: pairing.timeZone))
                    } ?? L10n.text("Solar status is old. The values below may no longer be true."))
                        .hisType(.label, weight: .medium).foregroundStyle(HisingenTheme.ink)
                        .fixedSize(horizontal: false, vertical: true)
                        .padding(9)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .hisNotice(HisingenTheme.semanticWarning)
                }
                KVRow(L10n.text("Charger controlled by"), solar.controllerText)
                KVRow(L10n.text("Solar status"), solar.stateText)
                KVRow(L10n.text("Meter reading age"), meterAge(solar), valueWarning: meterIsOld(solar))
                if let requested = solar.requestedAmps {
                    KVRow(L10n.text("Last requested current"), current(requested, at: solar.requestedAt))
                    if let accepted = solar.acceptedAmps, accepted != requested {
                        KVRow(L10n.text("Last accepted current"), "\(accepted) A", valueWarning: true)
                    }
                } else if let accepted = solar.acceptedAmps {
                    KVRow(L10n.text("Last accepted current"), "\(accepted) A")
                }
                Button { Task { await rehearse() } } label: {
                    Text(L10n.text("Rehearse a failure")).frame(minHeight: 24)
                }
                .buttonStyle(.hisSecondary)
                .disabled(model.link != .live)
                .accessibilityHint(L10n.text("Nothing is sent to the charger."))
                if let problem {
                    Text(problem).hisType(.label).foregroundStyle(HisingenTheme.semanticWarning)
                        .fixedSize(horizontal: false, vertical: true)
                }
                if let rehearsal { results(rehearsal) }
                if solar.mayRetainLimit || rehearsal?.contains(where: \.limitMayRemain) == true {
                    Text(solar.recoveryText)
                        .hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                        .textSelection(.enabled)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
        }
    }

    private func results(_ rows: [HomeSolarRehearsal]) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            ForEach(rows) { row in
                VStack(alignment: .leading, spacing: 1) {
                    Text(row.failureText).hisType(.body, weight: .medium).foregroundStyle(HisingenTheme.ink)
                    Text(row.fallbackText).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                    Text(row.limitText).hisType(.label)
                        .foregroundStyle(row.limitMayRemain ? HisingenTheme.semanticWarning : HisingenTheme.inkMuted)
                }
                .fixedSize(horizontal: false, vertical: true)
                .accessibilityElement(children: .combine)
            }
        }
    }

    private func rehearse() async {
        problem = nil
        do {
            rehearsal = try await model.rehearseSolarFailure()
        } catch {
            rehearsal = nil
            problem = error.localizedDescription
        }
    }

    private func meterIsOld(_ solar: HomeSolarStatus) -> Bool {
        solar.meterReportedAt.map { model.clock.timeIntervalSince($0) > HomeSolarStatus.staleAfter } ?? true
    }

    private func meterAge(_ solar: HomeSolarStatus) -> String {
        guard let at = solar.meterReportedAt else { return L10n.text("Unknown") }
        return Format.shortDuration(minutes: max(0, Int(model.clock.timeIntervalSince(at) / 60)))
    }

    private func current(_ amps: Int, at date: Date?) -> String {
        guard let date else { return "\(amps) A" }
        return L10n.format("%@ at %@", "\(amps) A", HomeChargingTime.dateTime(date, in: pairing.timeZone))
    }
}
