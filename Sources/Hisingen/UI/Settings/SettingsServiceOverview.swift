import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SettingsServiceOverview: View {
    @ObservedObject var model: HomeChargingModel
    @ObservedObject var meter: HouseMeterModel
    var brands: [VehicleBrand] = []
    var activeBrand: VehicleBrand = .polestar
    var failures: [ProviderServiceFailure] = []
    var zone: ElspotZone = .se3
    var testAccount: ((VehicleBrand) async -> ConnectionCheck)? = nil
    var signIn: (VehicleBrand) -> Void = { _ in }
    let open: (SettingsDestination) -> Void
    var phoneAlerts = false
    @State private var checkup: ConnectionCheckup?
    @State private var isChecking = false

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

    static func needsAttention(_ link: HomeChargingLink) -> Bool {
        switch link {
        case .unauthorized, .unreachable: true
        default: false
        }
    }

    static func needsAttention(_ link: HouseMeterModel.Link) -> Bool {
        switch link {
        case .unauthorized, .unreachable, .meterMissing: true
        default: false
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
            // Services that need attention come first.
            ForEach(rows.filter(\.problem) + rows.filter { !$0.problem }) { row in
                NavigationRow(title: row.title, detail: detail(row)) { open(row.target) }.settingsNavigationRow()
            }
            if let testAccount {
                SettingsRow(L10n.text("Check Connections"),
                            detail: L10n.text("Reads from each connected service once. Nothing is changed or sent to the car.")) {
                    Button(isChecking ? L10n.text("Checking…") : L10n.text("Check")) { Task { await check(testAccount) } }
                        .buttonStyle(.hisSecondary)
                        .controlSize(.small)
                        .disabled(isChecking)
                        .accessibilityLabel(L10n.text("Check Connections"))
                }
            }
            if let checkup { result(checkup).padding(.vertical, 8) }
        })
    }

    private struct Row: Identifiable {
        let target: SettingsDestination
        let status: String
        var contact: Date? = nil
        var problem = false
        var name: String? = nil
        var title: String { name ?? target.title }
        var id: SettingsDestination { target }
    }

    private var rows: [Row] {
        [Row(target: .homeCharging, status: Self.chargerStatus(model.link, direct: model.pairing?.source.isDirect == true),
             contact: model.lastContact, problem: Self.needsAttention(model.link)),
         Row(target: .electricitySupplier, status: supplier, problem: model.tibberProblem != nil),
         Row(target: .houseMeter, status: Self.meterStatus(meter.link), contact: meter.lastContact,
             problem: Self.needsAttention(meter.link)),
         Row(target: .notifications, status: phoneAlerts ? L10n.text("On") : L10n.text("Off"), name: L10n.text("Phone Alerts"))]
    }

    private func check(_ testAccount: (VehicleBrand) async -> ConnectionCheck) async {
        isChecking = true
        defer { isChecking = false }
        var items: [ConnectionCheckup.Item] = []
        for brand in brands { items.append(ConnectionCheckup.account(brand, result: await testAccount(brand))) }
        items += ConnectionCheckup.services(failures, brand: activeBrand)
        items += [
            ConnectionCheckup.charger(model.link, status: Self.chargerStatus(model.link, direct: model.pairing?.source.isDirect == true)),
            ConnectionCheckup.meter(meter.link, status: Self.meterStatus(meter.link)),
        ].compactMap { $0 }
        items.append(ConnectionCheckup.prices(await PlannerPriceProvider.shared.resolve(zone: zone), now: Date()))
        checkup = ConnectionCheckup(items: items, checkedAt: Date())
    }

    private func result(_ checkup: ConnectionCheckup) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(checkup.problems == 0
                 ? L10n.format("Everything answered at %@.", Format.dateTimeFormatter.string(from: checkup.checkedAt))
                 : L10n.format("Problems found: %d. Checked %@.", checkup.problems,
                               Format.dateTimeFormatter.string(from: checkup.checkedAt)))
                .hisType(.body)
            ForEach(checkup.items) { item in
                VStack(alignment: .leading, spacing: 4) {
                    Label(item.title, systemImage: item.fix == nil ? "checkmark.circle" : "exclamationmark.triangle")
                        .hisType(.body)
                        .foregroundStyle(item.fix == nil ? HisingenTheme.ink : HisingenTheme.semanticWarning)
                    Text(item.detail)
                        .hisType(.label)
                        .foregroundStyle(HisingenTheme.inkMuted)
                        .fixedSize(horizontal: false, vertical: true)
                    if let fix = item.fix { fixButton(fix) }
                }
            }
        }
    }

    @ViewBuilder
    private func fixButton(_ fix: ConnectionCheckup.Fix) -> some View {
        switch fix {
        case .signIn(let brand):
            Button(L10n.format("Sign in to %@ again", brand.displayName)) { signIn(brand) }
                .buttonStyle(.hisSecondary)
                .controlSize(.small)
                .help(L10n.text("Your other cars, settings and history stay as they are."))
        case .homeCharging: settingsButton(.homeCharging)
        case .houseMeter: settingsButton(.houseMeter)
        case .electricitySupplier: settingsButton(.electricitySupplier)
        case .electricityRate: settingsButton(.electricity)
        case .wait: EmptyView()
        }
    }

    private func settingsButton(_ target: SettingsDestination) -> some View {
        Button(L10n.format("Open %@", target.title)) { open(target) }
            .buttonStyle(.hisSecondary)
            .controlSize(.small)
    }

    private func detail(_ row: Row) -> String {
        let status = row.problem ? L10n.format("%@ · %@", L10n.text("Needs Attention"), row.status) : row.status
        return row.contact.map { L10n.format("%@ · %@", status, Format.dateTimeFormatter.string(from: $0)) } ?? status
    }
}
