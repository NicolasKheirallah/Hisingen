import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct SettingsServiceOverview: View {
    @ObservedObject var model: HomeChargingModel
    @ObservedObject var meter: HouseMeterModel
    let provider: String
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
        VStack(alignment: .leading, spacing: 10) {
            Text(L10n.text("Connected Services"))
                .hisType(.body, weight: .medium)
                .foregroundStyle(HisingenTheme.ink)
                .accessibilityAddTraits(.isHeader)
            // Services that need attention come first.
            ForEach(rows.sorted { $0.problem && !$1.problem }) { row in
                service(row.target, row.status, contact: row.contact, problem: row.problem)
            }
            HStack(spacing: 8) {
                if let testAccount {
                    Button(isChecking ? L10n.text("Checking…") : L10n.text("Check Connections")) {
                        Task { await check(testAccount) }
                    }
                    .disabled(isChecking)
                    .help(L10n.text("Reads from each connected service once. Nothing is changed or sent to the car."))
                }
                if model.isSignedIn || meter.meter != nil {
                    Button(L10n.text("Refresh")) {
                        if model.isSignedIn { model.refreshNow() }
                        if meter.meter != nil { meter.refreshNow() }
                    }
                    .disabled(model.link == .connecting || meter.link == .connecting)
                }
            }
            if let checkup { result(checkup) }
        }
    }

    private struct Row: Identifiable {
        let target: SettingsDestination
        let status: String
        var contact: Date? = nil
        var problem = false
        var id: SettingsDestination { target }
    }

    private var rows: [Row] {
        [Row(target: .homeCharging, status: Self.chargerStatus(model.link, direct: model.pairing?.source.isDirect == true),
             contact: model.lastContact, problem: Self.needsAttention(model.link)),
         Row(target: .electricitySupplier, status: supplier, problem: model.tibberProblem != nil),
         Row(target: .houseMeter, status: Self.meterStatus(meter.link), contact: meter.lastContact,
             problem: Self.needsAttention(meter.link)),
         Row(target: .electricity, status: provider),
         Row(target: .notifications, status: phoneAlerts ? L10n.text("Saved") : L10n.text("Not set up"))]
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
                .hisType(.label, weight: .medium)
            ForEach(checkup.items) { item in
                VStack(alignment: .leading, spacing: 4) {
                    Label(item.title, systemImage: item.fix == nil ? "checkmark.circle" : "exclamationmark.triangle")
                        .hisType(.label, weight: .medium)
                        .foregroundStyle(item.fix == nil ? HisingenTheme.ink : HisingenTheme.semanticWarning)
                    Text(item.detail)
                        .hisType(.caption)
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
        Button(L10n.format("Open %@", target.title)) { open(target) }.controlSize(.small)
    }

    private func service(_ target: SettingsDestination, _ status: String, contact: Date? = nil,
                         problem: Bool = false) -> some View {
        let status = problem ? L10n.format("%@ · %@", L10n.text("Needs Attention"), status) : status
        let detail = contact.map { L10n.format("%@ · %@", status, Format.dateTimeFormatter.string(from: $0)) } ?? status
        return NavigationRow(title: target.title, detail: detail) { open(target) }
    }
}
