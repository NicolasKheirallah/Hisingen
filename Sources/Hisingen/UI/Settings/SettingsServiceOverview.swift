import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SettingsServiceOverview: View {
    @ObservedObject var model: HomeChargingModel
    @ObservedObject var meter: HouseMeterModel
    let open: (SettingsDestination) -> Void

    static func chargerStatus(_ link: HomeChargingLink, direct: Bool) -> String {
        switch link {
        case .notConfigured: L10n.text("Not set up")
        case .connecting: L10n.text("Connecting")
        case .live: L10n.text("Connected")
        case .reconnecting: L10n.text("Reconnecting")
        case .unreachable: L10n.text("Unreachable")
        case .unauthorized: direct ? L10n.text("Sign-in rejected") : L10n.text("Token rejected")
        }
    }

    static func meterStatus(_ link: HouseMeterModel.Link) -> String {
        switch link {
        case .notConfigured: L10n.text("Not set up")
        case .connecting: L10n.text("Connecting")
        case .live: L10n.text("Connected")
        case .reconnecting: L10n.text("Reconnecting")
        case .unreachable: L10n.text("Unreachable")
        case .unauthorized: L10n.text("Sign-in refused")
        case .meterMissing: L10n.text("This account no longer lists the meter")
        }
    }

    private var supplier: String {
        if model.tibberProblem != nil { return L10n.text("Unavailable") }
        return model.tibberHome == nil ? L10n.text("Not set up") : L10n.text("Saved")
    }

    var body: some View {
        SettingsCard(L10n.text("Connected Services"), accessory: {
            if model.isSignedIn || meter.meter != nil {
                Button(L10n.text("Refresh")) {
                    if model.isSignedIn { model.refreshNow() }
                    if meter.meter != nil { meter.refreshNow() }
                }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .disabled(model.link == .connecting || meter.link == .connecting)
            }
        }, content: {
            service(.homeCharging, Self.chargerStatus(model.link, direct: model.pairing?.source.isDirect == true),
                    contact: model.lastContact)
            service(.houseMeter, Self.meterStatus(meter.link), contact: meter.lastContact)
            service(.electricitySupplier, supplier)
        })
    }

    private func service(_ target: SettingsDestination, _ status: String, contact: Date? = nil) -> some View {
        let detail = contact.map { L10n.format("%@ · %@", status, Format.dateTimeFormatter.string(from: $0)) } ?? status
        return NavigationRow(title: target.title, detail: detail) { open(target) }.settingsNavigationRow()
    }
}
