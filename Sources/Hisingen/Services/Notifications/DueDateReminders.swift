import Foundation
import UserNotifications
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
protocol DueReminderCenter: AnyObject {
    func pendingIdentifiers() async -> [String]
    func add(_ request: UNNotificationRequest) async throws
    func remove(identifiers: [String])
}

@MainActor
final class SystemDueReminderCenter: DueReminderCenter {
    func pendingIdentifiers() async -> [String] {
        await UNUserNotificationCenter.current().pendingNotificationRequests().map(\.identifier)
    }
    func add(_ request: UNNotificationRequest) async throws {
        try await UNUserNotificationCenter.current().add(request)
    }
    func remove(identifiers: [String]) {
        UNUserNotificationCenter.current().removePendingNotificationRequests(withIdentifiers: identifiers)
        UNUserNotificationCenter.current().removeDeliveredNotifications(withIdentifiers: identifiers)
    }
}

/// Keeps the scheduled notifications equal to the stored due dates. The identifier is derived
/// from car and kind, so running this any number of times leaves one reminder per date.
@MainActor
enum DueDateReminders {
    static func sync(_ dates: [VehicleDueDate], enabled: Bool, center: any DueReminderCenter,
                     now: Date = Date(), calendar: Calendar = .current) async {
        let planned: [(VehicleDueDate, Date)] = enabled ? dates.compactMap { due in
            due.reminderDate(now: now, calendar: calendar).map { (due, $0) }
        } : []
        let wanted = Set(planned.map(\.0.id))
        let stale = await center.pendingIdentifiers()
            .filter { $0.hasPrefix(VehicleDueDate.reminderPrefix) && !wanted.contains($0) }
        if !stale.isEmpty { center.remove(identifiers: stale) }
        for (due, fireDate) in planned {
            let content = UNMutableNotificationContent()
            content.title = L10n.format("%@ is due", due.kind.title)
            content.body = L10n.format("Due on %@.", Format.shortDate(date: due.dueDate))
            content.sound = .default
            let parts = calendar.dateComponents([.year, .month, .day, .hour, .minute], from: fireDate)
            let request = UNNotificationRequest(
                identifier: due.id, content: content,
                trigger: UNCalendarNotificationTrigger(dateMatching: parts, repeats: false))
            try? await center.add(request)
        }
    }

    /// The app's own pass. Only a bundled app may touch the notification center, and the demo
    /// car never schedules anything.
    static func syncStored(database: VehicleDatabase, preferences: PreferencesStore) async {
        guard Bundle.main.bundleURL.pathExtension == "app" else { return }
        let dates = database.dueDates().filter { $0.vin != DemoMode.vin }
        let enabled = preferences.features.contains(.notifications) && !preferences.isDemoMode
        if enabled, !dates.isEmpty {
            _ = try? await UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound])
        }
        await sync(dates, enabled: enabled, center: SystemDueReminderCenter())
    }
}
