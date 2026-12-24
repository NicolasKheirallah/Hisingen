import Foundation
import Testing
import UserNotifications
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@MainActor
struct AlertDeliveryTests {
    private var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "Europe/Stockholm")!
        return calendar
    }

    private func date(_ day: Int, _ hour: Int, _ minute: Int = 0) -> Date {
        calendar.date(from: DateComponents(year: 2026, month: 6, day: day, hour: hour, minute: minute))!
    }

    @Test func aNightBelongsToTheDayItStartsOn() {
        // 5 June 2026 is a Friday.
        let friday = QuietHours(startMinute: 22 * 60 + 30, endMinute: 7 * 60 + 15, weekdays: [6])
        #expect(friday.end(covering: date(5, 22, 29), calendar: calendar) == nil)
        #expect(friday.end(covering: date(5, 22, 30), calendar: calendar) == date(6, 7, 15))
        #expect(friday.end(covering: date(6, 7, 14), calendar: calendar) == date(6, 7, 15))
        #expect(friday.end(covering: date(6, 7, 15), calendar: calendar) == nil)
        #expect(friday.end(covering: date(6, 23), calendar: calendar) == nil)
    }

    @Test func equalTimesAreNoWindow() {
        #expect(QuietHours(startMinute: 60, endMinute: 60).end(covering: date(5, 1), calendar: calendar) == nil)
    }

    @Test func theClockChangeKeepsThePickedEnd() {
        // Sweden moves to summer time on 29 March 2026, between 02:00 and 03:00.
        let start = calendar.date(from: DateComponents(year: 2026, month: 3, day: 28, hour: 23))!
        let end = calendar.date(from: DateComponents(year: 2026, month: 3, day: 29, hour: 7))!
        #expect(QuietHours(startMinute: 22 * 60, endMinute: 7 * 60).end(covering: start, calendar: calendar) == end)
    }

    @Test func snoozeAndQuietHoursHoldUntilTheLaterOne() {
        let scoped = ScopedPreferences(label: "AlertSnooze")
        #expect(scoped.store.alertsHeldUntil() == nil)
        let until = Date().addingTimeInterval(3_600)
        scoped.store.alertsSnoozedUntil = until
        #expect(scoped.store.alertsHeldUntil() == until)
        scoped.store.alertsSnoozedUntil = Date().addingTimeInterval(-1)
        #expect(scoped.store.alertsSnoozedUntil == nil)
    }

    @Test func postedNoticesFindTheirSwitch() {
        let expected: [(String, AlertKind?)] = [
            ("hisingen.YSMTEST.completed", .chargingComplete), ("hisingen.YSMTEST.fault", .chargingProblem),
            ("hisingen.YSMTEST.low-20", .lowBattery), ("hisingen.daily-summary", .dailySummary),
            ("hisingen.planner.window", .plannerWindow), ("hisingen.price-alert.SE3", .priceThreshold),
            ("hisingen.notice.charging-anomaly.1", .slowCharging), ("hisingen.notice.command", nil), ("other", nil)
        ]
        for (identifier, kind) in expected { #expect(AlertKind(identifier: identifier) == kind, "\(identifier)") }
    }

    @Test func everyAlertHasItsOwnSwitch() {
        #expect(Set(AlertKind.allCases.map(\.isEnabled)).count == AlertKind.allCases.count)
    }

    @Test func deliveryIsKeptPerAlertAndForgottenAtTheDefault() {
        let store = ScopedPreferences(label: "AlertDelivery").store
        var delivery = AlertDelivery()
        delivery.sound = false
        delivery.phone = true
        store.setAlertDelivery(delivery, for: .rain)
        #expect(store.alertDelivery(for: .rain) == delivery)
        #expect(store.alertDelivery(for: .warnings).isDefault)
        store.setAlertDelivery(AlertDelivery(), for: .rain)
        #expect(store.d.object(forKey: "notify_delivery_v1") == nil)
    }

    @Test func presetsMatchThemselvesAndNeverTurnOnThePriceAlert() {
        let store = ScopedPreferences(label: "AlertPresets").store
        #expect(store.alertPreset == .recommended)
        for preset in AlertPreset.allCases {
            store.applyAlertPreset(preset)
            #expect(store.alertPreset == preset)
            #expect(!store.notifyPriceThreshold)
        }
        store.notifyRainWithWindowsOpen = false
        #expect(store.alertPreset == nil)
    }

    @Test func weekdaysAlwaysKeepOneDay() {
        #expect(WeekdayPicker.toggled(2, in: []) == [1, 3, 4, 5, 6, 7])
        #expect(WeekdayPicker.toggled(2, in: [2]) == [2])
        #expect(WeekdayPicker.toggled(2, in: [1, 3, 4, 5, 6, 7]) == [])
        var monday = Calendar(identifier: .gregorian)
        monday.firstWeekday = 2
        #expect(WeekdayPicker.order(monday) == [2, 3, 4, 5, 6, 7, 1])
        #expect(WeekdayPicker.summary([1, 7]) == L10n.text("Weekends"))
    }

    // MARK: Posting

    private func phoneOnly(_ kind: AlertKind, in preferences: PreferencesStore) {
        preferences.phoneAlertsEnabled = true
        preferences.setAlertDelivery(AlertDelivery(mac: false, phone: true), for: kind)
    }

    private func sender(status: Int, _ transport: MockHomeAssistantTransport) throws -> PhoneAlertSender {
        transport.route({ _ in true }, { _ in .json("{}", status: status) })
        let sender = PhoneAlertSender(keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.\(UUID().uuidString)"),
                                      transport: transport)
        try sender.save(try .ntfy(server: "", topic: "topic", tokenText: ""))
        return sender
    }

    @Test func aPhoneAlertThatDoesNotArriveShowsOnTheMac() async throws {
        for (status, expectedOnMac) in [(200, 0), (500, 1)] {
            let harness = try NotificationTestHarness()
            let notifier = harness.makeNotifier()
            phoneOnly(.slowCharging, in: harness.preferences)
            let transport = MockHomeAssistantTransport()
            let sender = try sender(status: status, transport)
            notifier.phoneAlertSender = { sender }
            notifier.postNotice(identifier: "hisingen.notice.charging-anomaly.TEST", thread: "t", title: "Slow", body: "2 kW")
            for _ in 0..<200 where transport.requests.isEmpty { try await Task.sleep(for: .milliseconds(5)) }
            await harness.drainNotificationHops()
            #expect(transport.requests.count == 1)
            #expect(harness.dispatcher.added.count == expectedOnMac, "status \(status)")
        }
    }

    @Test func anAlertForAPhoneThatIsOffShowsOnTheMac() async throws {
        let harness = try NotificationTestHarness()
        let notifier = harness.makeNotifier()
        phoneOnly(.dailySummary, in: harness.preferences)
        harness.preferences.phoneAlertsEnabled = false
        notifier.postNotice(identifier: "hisingen.daily-summary", thread: "t", title: "Today", body: "")
        await harness.drainNotificationHops()
        #expect(harness.dispatcher.added.count == 1)
    }

    @Test func soundFollowsTheAlertThenTheMainSwitch() async throws {
        let harness = try NotificationTestHarness()
        let notifier = harness.makeNotifier()
        harness.preferences.notifySounds = true
        harness.preferences.setAlertDelivery(AlertDelivery(sound: true), for: .dailySummary)
        notifier.postNotice(identifier: "hisingen.daily-summary", thread: "t", title: "A", body: "")
        harness.preferences.notifySounds = false
        notifier.postNotice(identifier: "hisingen.daily-summary", thread: "t", title: "B", body: "")
        await harness.drainNotificationHops()
        #expect(harness.dispatcher.added.map { $0.content.sound != nil } == [true, false])
    }

    @Test func resumingDeliversWhatThePauseHeld() async throws {
        let harness = try NotificationTestHarness()
        let notifier = harness.makeNotifier()
        harness.preferences.alertsSnoozedUntil = Date().addingTimeInterval(3_600)
        notifier.postNotice(identifier: "hisingen.daily-summary", thread: "t", title: "Today", body: "")
        await harness.drainNotificationHops()
        let held = try #require(harness.dispatcher.added.first)
        #expect(held.trigger != nil)

        harness.dispatcher.pending = [held]
        await notifier.rescheduleHeldAlerts()
        await harness.drainNotificationHops()
        #expect(harness.dispatcher.added.count == 1, "nothing changed, so nothing moves")

        harness.preferences.alertsSnoozedUntil = nil
        await notifier.rescheduleHeldAlerts()
        for _ in 0..<200 where harness.dispatcher.added.count < 2 { try await Task.sleep(for: .milliseconds(5)) }
        let released = try #require(harness.dispatcher.added.last)
        #expect(released.identifier == held.identifier)
        #expect(released.trigger == nil)
    }

    @Test func theTestAlertIgnoresQuietHoursAndSaysWhenItIsBlocked() async throws {
        let harness = try NotificationTestHarness()
        harness.preferences.alertsSnoozedUntil = Date().addingTimeInterval(3_600)
        #expect(await harness.makeNotifier().sendTestNotification() == .shown)
        #expect(try #require(harness.dispatcher.added.first).trigger == nil)

        let blocked = Notifier(stateStore: harness.store, preferences: harness.preferences, defaults: harness.defaults,
                               dispatcher: harness.dispatcher, availableOverride: true, initialPermission: .denied,
                               configuresSystemIntegration: false)
        #expect(await blocked.sendTestNotification() == .blocked)
    }
}
