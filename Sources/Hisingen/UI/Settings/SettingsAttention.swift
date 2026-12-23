import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// One thing that keeps something the reader turned on from working, and the page that fixes it.
struct SettingsAttention: Identifiable, Equatable {
    enum Kind: String {
        case signIn, refresh, notifications, calendar, charger, houseMeter, supplier, sharing, otherMac, update

        /// News rather than a fault.
        var isNews: Bool { self == .otherMac || self == .update }
    }

    let kind: Kind
    let title: String
    var detail: String?
    let destination: SettingsDestination

    var id: String { kind.rawValue }

    /// Everything the list is decided from, so the rules can be tested without a window.
    struct Facts {
        var needsSignIn = false
        var brand = ""
        var refreshError: String?
        var wantsNotifications = false
        var notificationsDenied = false
        var wantsCalendar = false
        var calendarDenied = false
        var charger: HomeChargingLink = .notConfigured
        var chargerIsDirect = false
        var meter: HouseMeterModel.Link = .notConfigured
        var supplierProblem: String?
        var sharingFailed = false
        var otherMac: String?
        var newVersion: String?
    }

    /// Only faults the reader can act on. A service that is not set up, or is reconnecting by
    /// itself, is not one.
    @MainActor
    static func list(_ facts: Facts) -> [SettingsAttention] {
        var items: [SettingsAttention] = []
        if facts.needsSignIn {
            items.append(.init(kind: .signIn, title: L10n.format("Sign in to %@", facts.brand),
                               detail: L10n.text("The car cannot be read until you do."), destination: .account))
        } else if let error = facts.refreshError {
            items.append(.init(kind: .refresh, title: L10n.text("The last refresh failed"), detail: error, destination: .account))
        }
        switch facts.charger {
        case .unauthorized, .unreachable:
            items.append(.init(kind: .charger, title: L10n.text("The charger is not connected"),
                               detail: SettingsServiceOverview.chargerStatus(facts.charger, direct: facts.chargerIsDirect),
                               destination: .homeCharging))
        default: break
        }
        switch facts.meter {
        case .unauthorized, .unreachable, .meterMissing:
            items.append(.init(kind: .houseMeter, title: L10n.text("The house meter is not connected"),
                               detail: SettingsServiceOverview.meterStatus(facts.meter), destination: .houseMeter))
        default: break
        }
        if let problem = facts.supplierProblem {
            items.append(.init(kind: .supplier, title: L10n.text("Tibber prices are unavailable"), detail: problem,
                               destination: .electricitySupplier))
        }
        if facts.wantsNotifications, facts.notificationsDenied {
            items.append(.init(kind: .notifications, title: L10n.text("macOS blocks notifications from Hisingen"),
                               detail: L10n.text("Your alerts are on but cannot appear."), destination: .notifications))
        }
        if facts.wantsCalendar, facts.calendarDenied {
            items.append(.init(kind: .calendar, title: L10n.text("macOS blocks access to your calendars"),
                               detail: L10n.text("Calendar preconditioning cannot run."), destination: .automation))
        }
        if facts.sharingFailed {
            items.append(.init(kind: .sharing, title: L10n.text("Your settings are not shared"),
                               detail: L10n.text("The shared folder is missing or cannot be written to."), destination: .backup))
        }
        if let name = facts.otherMac {
            items.append(.init(kind: .otherMac, title: L10n.format("%@ has different settings", name),
                               detail: L10n.text("See what would change before you use them."), destination: .backup))
        }
        if let version = facts.newVersion {
            items.append(.init(kind: .update, title: L10n.format("Version %@ is available", version), destination: .updates))
        }
        return items
    }

    static func spoken(_ count: Int) -> String {
        count == 0 ? "" : count == 1 ? L10n.text("1 needs attention") : L10n.format("%d need attention", count)
    }

    static func counts(_ items: [SettingsAttention]) -> [SettingsSection: Int] {
        Dictionary(items.map { ($0.destination.section, 1) }, uniquingKeysWith: +)
    }
}
