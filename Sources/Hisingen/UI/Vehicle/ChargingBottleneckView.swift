import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct ChargingBottleneckView: View {
    let state: VehicleState
    let homeCharging: HomeChargingModel?

    @Environment(\.preferencesStore) private var preferences

    var body: some View {
        if let homeCharging {
            LiveChargingBottleneckView(state: state, model: homeCharging,
                                        meter: homeCharging.houseMeter, tibber: homeCharging.tibberLive)
        } else {
            TimelineView(.periodic(from: .now, by: 30)) { context in
                ChargingBottleneckDisclosure(reasons: ChargingBottleneck.evaluate(
                    state: state, allowsBatteryDiagnostics: preferences.features.contains(.batteryDiagnostics),
                    now: context.date
                ))
            }
        }
    }
}

@MainActor
private struct LiveChargingBottleneckView: View {
    let state: VehicleState
    @ObservedObject var model: HomeChargingModel
    @ObservedObject var meter: HouseMeterModel
    @ObservedObject var tibber: TibberLiveModel

    var body: some View {
        TimelineView(.periodic(from: .now, by: 30)) { context in
            ChargingBottleneckDisclosure(reasons: model.chargingBottlenecks(for: state, now: context.date))
        }
    }
}

private struct ChargingBottleneckDisclosure: View {
    let reasons: [ChargingBottleneck.Reason]

    var body: some View {
        if let first = reasons.first {
            DisclosureGroup {
                VStack(spacing: 3) {
                    ForEach(reasons) { reason in
                        KVRow(reason.label, reason.detail)
                    }
                }
                .padding(.top, 4)
            } label: {
                Text(first.summary)
                    .hisType(.label)
                    .foregroundStyle(HisingenTheme.inkMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .disclosureGroupStyle(WholeRowDisclosureStyle())
        }
    }
}

private extension ChargingBottleneck.Reason {
    var label: String {
        switch self {
        case .carLimit: return L10n.text("Charging current limit")
        case .chargerLimit: return L10n.format("%@ · %@", L10n.text("Charger"), L10n.text("Current Limit"))
        case .loadBalancing: return L10n.text("Held by load balancing")
        case .lowFuseHeadroom: return L10n.text("Main fuse")
        case .singlePhase: return L10n.text("Single phase")
        case .coldBattery: return L10n.text("Cold Battery")
        case .possibleDCTaper: return L10n.text("Possible DC taper")
        }
    }

    var detail: String {
        switch self {
        case .carLimit(let amps): return Format.amps(amps)
        case .chargerLimit(let amps): return L10n.format("%@ A", Format.number(amps))
        case .loadBalancing, .singlePhase: return L10n.text("Charger")
        case .lowFuseHeadroom(let available, let meter):
            let source = meter == .perific ? "Perific" : "Tibber"
            let amps = L10n.format("%@ A", Format.number(available))
            let headroom = L10n.format("%@ · %@", L10n.text("Available"), amps)
            return L10n.format("%@ · %@", headroom, source)
        case .coldBattery(let status): return status.displayName
        case .possibleDCTaper(let battery): return Format.percent(battery)
        }
    }

    var summary: String {
        switch self {
        case .carLimit, .chargerLimit: return L10n.format("%@ · %@", label, detail)
        case .lowFuseHeadroom: return L10n.format("%@ · %@", label, L10n.text("estimated"))
        default: return label
        }
    }
}
