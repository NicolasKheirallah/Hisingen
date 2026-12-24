import AppKit
import UserNotifications
@testable import HisingenDomain
@testable import HisingenSupport

extension Notifier {
    nonisolated static let testIdentifier = "hisingen.notice.test"

    enum TestOutcome: Equatable {
        case shown
        case blocked
        case failed(String)
    }

    /// Sample banner from Settings, private text and vehicle name included. The reader pressed a
    /// button to see it, so no quiet hours or pause holds it, and it shows over Settings itself.
    func sendTestNotification() async -> TestOutcome {
        guard available, authorized else { return .blocked }
        let vin = preferences.vin
        let content = UNMutableNotificationContent()
        content.title = L10n.text("Test notification")
        content.body = privateBody(L10n.text("This is how Hisingen alerts will look."))
        if !vin.isEmpty { content.subtitle = displayName(forVIN: vin) }
        content.threadIdentifier = "hisingen.notices"
        content.interruptionLevel = .active
        if preferences.notifySounds { content.sound = .default }
        do {
            try await dispatcher().add(UNNotificationRequest(identifier: Self.testIdentifier, content: content, trigger: nil))
            return .shown
        } catch {
            return .failed(error.localizedDescription)
        }
    }

    /// Vehicle display name for notification copy: user nickname when set, brand fallback.
    func displayName(for state: VehicleState) -> String {
        let nick = preferences.vehicleNickname(for: state.identity.vin)
        return nick.isEmpty ? state.model.brand.displayName : nick
    }

    func displayName(forVIN vin: String) -> String {
        let nick = preferences.vehicleNickname(for: vin)
        if !nick.isEmpty { return nick }
        if let state = previousStateByVIN[vin] { return state.model.brand.displayName }
        return preferences.activeBrand.displayName
    }

    func privateBody(_ detailed: String) -> String {
        preferences.privateNotificationDetails ? L10n.text("Open Hisingen for details.") : detailed
    }

    /// The planner's own banners, under identifiers that carry their switch's delivery choices.
    func notifyPlanner(_ kind: AlertKind, title: String, body: String) {
        postNotice(
            identifier: kind == .plannerPrices ? AlertKind.plannerPricesIdentifier : AlertKind.plannerWindowIdentifier,
            thread: "hisingen.notices", title: title, body: body
        )
    }

    /// Keyed by title so a repeat of the same notice replaces the banner already on screen
    /// instead of stacking a second copy.
    func notifyCommandNotice(title: String, body: String, subtitle: String? = nil) {
        postNotice(
            identifier: "hisingen.notice.command.\(title)",
            thread: "hisingen.notices",
            title: title,
            body: body,
            subtitle: subtitle
        )
    }

    /// A charger provider refused the saved login, so its readings and session imports have stopped.
    func notifyChargerSignInRequired(provider: String) {
        postNotice(
            identifier: "hisingen.charger-sign-in-required.\(provider)",
            thread: "hisingen.notices",
            title: L10n.format("%@ did not accept the saved login", provider),
            body: L10n.text("Sign in again in Settings."),
            urgency: .attention
        )
    }

    /// Sends the banner's text on to the reader's phone and calls `onFailure` when it did not arrive.
    private func copyToPhone(title: String, body: String, subtitle: String?, urgency: Urgency, isQuiet: Bool,
                             onFailure: @escaping @MainActor () -> Void) {
        let alert = PhoneAlert(title: subtitle.map { "\($0): \(title)" } ?? title, body: body,
                               isUrgent: urgency == .urgent, isQuiet: isQuiet || urgency == .background)
        let sender = phoneAlertSender()
        let logger = logger
        Task { @MainActor in
            do {
                try await sender.send(alert)
            } catch {
                logger.error("Phone alert failed: \(DiagnosticRedaction.describe(error), privacy: .public)")
                onFailure()
            }
        }
    }

    /// An alert waiting for quiet hours or a pause to end carries this, so a change to either can
    /// move it.
    static let heldKey = "held"

    private func trigger(until date: Date) -> UNCalendarNotificationTrigger {
        // Rounded up: a time already in the past would never fire.
        let end = Date(timeIntervalSinceReferenceDate: date.timeIntervalSinceReferenceDate.rounded(.up))
        return UNCalendarNotificationTrigger(
            dateMatching: Calendar.current.dateComponents([.year, .month, .day, .hour, .minute, .second], from: end),
            repeats: false)
    }

    /// Moves alerts already waiting to when they should arrive now. Resuming delivers them at once,
    /// and a longer pause keeps them back.
    func rescheduleHeldAlerts() async {
        let center = dispatcher()
        for request in await center.pendingNotificationRequests() where request.content.userInfo[Self.heldKey] != nil {
            let arrivesAnyway = AlertKind(identifier: request.identifier)
                .flatMap { preferences.alertDelivery(for: $0).quietHours } ?? false
            let until = arrivesAnyway ? nil : preferences.alertsHeldUntil()
            let next = until.map(trigger(until:))
            if let next, (request.trigger as? UNCalendarNotificationTrigger)?.dateComponents == next.dateComponents { continue }
            let content = (request.content.mutableCopy() as? UNMutableNotificationContent) ?? UNMutableNotificationContent()
            if next == nil { content.userInfo[Self.heldKey] = nil }
            deliver(UNNotificationRequest(identifier: request.identifier, content: content, trigger: next))
        }
    }

    /// The add hop is async in the system API; failures are logged rather than dropped silently –
    /// notification delivery is the primary anomaly channel.
    private func deliver(_ request: UNNotificationRequest) {
        Task { @MainActor [weak self] in
            guard let self else { return }
            do { try await self.dispatcher().add(request) }
            catch {
                self.logger.error("Notification \(request.identifier, privacy: .public) rejected: \(DiagnosticRedaction.describe(error), privacy: .public)")
            }
        }
    }

    func postNotice(identifier: String, thread: String, title: String,
                            body: String, subtitle: String? = nil, vin: String? = nil,
                            urgency: Urgency = .info, category: String? = nil,
                            respectQuietHours: Bool = true, incident: [String] = []) {
        // Every banner funnels through here, so the Notifications switch covers the notice
        // entry points too, not only the telemetry path that checks it before calling in.
        guard preferences.features.contains(.notifications) else { return }
        // A repeat of a condition that has not recovered joins its incident instead of alerting again.
        if let vin, !incident.isEmpty {
            var incidents = AlertIncidents.load(from: defaults)
            let isNew = incidents.admit(vin: vin, conditions: incident, title: title)
            incidents.save(to: defaults)
            guard isNew else { return }
        }
        let content = UNMutableNotificationContent()
        content.title = title
        content.body = body
        if let subtitle { content.subtitle = subtitle }
        content.threadIdentifier = thread
        if let category { content.categoryIdentifier = category }
        if let vin { content.userInfo = ["vin": vin] }
        let kind = AlertKind(identifier: identifier)
        let delivery = kind.map(preferences.alertDelivery(for:)) ?? AlertDelivery()
        // Answers to a button pressed at this Mac stay here.
        let mayGoToPhone = kind != nil || !identifier.hasPrefix("hisingen.notice.")
        let places = preferences.alertPlaces(for: delivery, mayGoToPhone: mayGoToPhone)
        if (delivery.sound ?? urgency.playsSound) && preferences.notifySounds { content.sound = .default }
        content.interruptionLevel = urgency == .urgent ? .timeSensitive
            : (urgency == .background ? .passive : .active)

        // Hold until the quiet window or the pause ends rather than dropping the notice.
        let arrivesAnyway = delivery.quietHours ?? urgency.bypassesQuietHours
        let heldUntil = respectQuietHours && !arrivesAnyway ? preferences.alertsHeldUntil() : nil
        if heldUntil != nil { content.userInfo[Self.heldKey] = true }
        let request = UNNotificationRequest(identifier: identifier, content: content,
                                            trigger: heldUntil.map(trigger(until:)))
        if places.phone {
            copyToPhone(title: title, body: body, subtitle: subtitle, urgency: urgency, isQuiet: heldUntil != nil) { [weak self] in
                // Nothing else would show an alert meant only for the phone.
                if !places.mac { self?.deliver(request) }
            }
        }
        if places.mac { deliver(request) }
    }
}
