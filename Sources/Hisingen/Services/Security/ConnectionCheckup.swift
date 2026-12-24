import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// One read-only look at everything Hisingen is connected to. Each problem carries only the fix
/// that fits it, and the fix opens that service's own settings, so repairing one account leaves
/// the other cars, settings and history alone.
struct ConnectionCheckup: Equatable, Sendable {
    enum Fix: Equatable, Sendable {
        /// Sign in to this brand again, with everything else left as it is.
        case signIn(VehicleBrand)
        case homeCharging
        case houseMeter
        case electricitySupplier
        case electricityRate
        /// Nothing to change here: the service has to recover, or never offered this.
        case wait
    }

    struct Item: Equatable, Identifiable, Sendable {
        let id: String
        let title: String
        let detail: String
        /// Nil when the service works.
        var fix: Fix?
    }

    var items: [Item]
    var checkedAt: Date

    var problems: Int { items.count { $0.fix != nil } }

    static func account(_ brand: VehicleBrand, result: ConnectionCheck) -> Item {
        let fix: Fix?
        if result.success {
            fix = nil
        } else {
            switch result.failureKind {
            case .transient: fix = .wait
            case .invalidCredentials, .interactiveChallenge, .sessionExpired, .signingFlowChanged, .unspecified, nil:
                fix = .signIn(brand)
            }
        }
        return Item(id: "account-\(brand.rawValue)", title: brand.displayName, detail: result.message, fix: fix)
    }

    /// Groups the failed services by cause. Only a missing permission has a fix the owner can make.
    static func services(_ failures: [ProviderServiceFailure], brand: VehicleBrand) -> [Item] {
        Dictionary(grouping: failures, by: \.cause)
            .sorted { $0.key.rawValue < $1.key.rawValue }
            .map { cause, failures in
                let names = Array(Set(failures.map { L10n.text($0.label) })).sorted().joined(separator: ", ")
                return Item(id: "services-\(cause.rawValue)", title: names, detail: cause.explanation,
                            fix: cause == .missingPermission ? .signIn(brand) : .wait)
            }
    }

    static func charger(_ link: HomeChargingLink, status: String) -> Item? {
        guard link != .notConfigured else { return nil }
        let fix: Fix? = switch link {
        case .live, .notConfigured: nil
        case .connecting, .reconnecting: .wait
        case .unreachable, .unauthorized: .homeCharging
        }
        return Item(id: "charger", title: L10n.text("Home Charging"), detail: status, fix: fix)
    }

    static func meter(_ link: HouseMeterModel.Link, status: String) -> Item? {
        guard link != .notConfigured else { return nil }
        let fix: Fix? = switch link {
        case .live, .notConfigured: nil
        case .connecting, .reconnecting: .wait
        case .unreachable, .unauthorized, .meterMissing: .houseMeter
        }
        return Item(id: "meter", title: L10n.text("House Meter"), detail: status, fix: fix)
    }

    static func prices(_ prices: PlannerPrices, now: Date) -> Item {
        let title = L10n.text("Electricity prices")
        if let problem = prices.tibberProblem {
            return Item(id: "prices", title: title, detail: problem, fix: .electricitySupplier)
        }
        guard let end = prices.points.map(\.endDate).max(), end > now else {
            return Item(id: "prices", title: title, detail: L10n.text("There are no prices for the coming hours."),
                        fix: .electricityRate)
        }
        return Item(id: "prices", title: title,
                    detail: L10n.format("Prices reach %@.", Format.dateTimeFormatter.string(from: end)), fix: nil)
    }
}
