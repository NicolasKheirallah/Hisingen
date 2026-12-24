import AppKit
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// Settings → Notifications: whether Hisingen alerts at all, which alerts, and how they arrive.
@MainActor
struct SettingsNotificationsCard: View {
    let notificationPermission: NotificationPermission
    let state: VehicleState?
    let binder: PreferenceBinder
    var onOpen: ((SettingsDestination) -> Void)?

    @State private var testResult: (message: String, isError: Bool)?

    private var prefs: PreferencesStore { binder.preferences }
    private var isOn: Bool { prefs.features.contains(.notifications) }

    var body: some View {
        VStack(spacing: HisingenTheme.sectionSpacing) {
            mainCard
            Group {
                chargingCard
                securityCard
                carCard
                deliveryCard
            }
            // The master switch governs everything below it, and the dimming says so.
            .disabled(!isOn)
            .opacity(isOn ? 1 : 0.45)
        }
        .hisAnimation(Motion.stateChange, value: isOn)
        .hisAnimation(Motion.entrance, value: notificationPermission)
        .hisAnimation(Motion.layout, value: prefs.notifyDailySummary)
    }

    // MARK: On, off and pause

    private var mainCard: some View {
        SettingsCard(L10n.text("Notifications")) {
            if notificationPermission == .denied {
                SettingsNotice(
                    symbol: "bell.slash", title: L10n.text("Notifications Blocked in System Settings"),
                    detail: L10n.text("These toggles won't alert you until notifications are allowed for Hisingen."),
                    button: L10n.text("Open Settings")) {
                        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.notifications") {
                            NSWorkspace.shared.open(url)
                        }
                    }
                    .padding(.bottom, 6)
                    .transition(.hisDrop)
            }
            SettingsToggleRow(
                L10n.text("Notifications"), detail: L10n.text("Enable local alerts on this Mac"),
                isOn: Binding(get: { isOn }, set: { enabled in
                    var updated = prefs.features
                    updated.set(.notifications, enabled: enabled)
                    prefs.features = updated
                    binder.bump()
                    binder.notify(.features)
                }))
            Group {
                presetRow
                summaryRows
                snoozeRow
                mutedRow
                SettingsActionRow(title: L10n.text("Test alert"), detail: L10n.text("Shows how an alert looks and sounds with these settings."),
                                  button: L10n.text("Send"), action: sendTest)
                if let testResult { SettingsFeedbackLine(message: testResult.message, isError: testResult.isError) }
            }
            .disabled(!isOn)
            .opacity(isOn ? 1 : 0.45)
        }
    }

    private func sendTest() {
        Task {
            switch await Notifier.shared?.sendTestNotification() ?? .blocked {
            case .shown: testResult = (L10n.text("Sent. Look for it in the corner of the screen."), false)
            case .blocked: testResult = (L10n.text("macOS does not let Hisingen show alerts yet."), true)
            case .failed(let reason): testResult = (L10n.format("The alert was not shown: %@", reason), true)
            }
        }
    }

    /// Conditions that alerted and have not recovered, so the reader can see why nothing new arrives.
    @ViewBuilder
    private var openIncidentRows: some View {
        let incidents = AlertIncidents.load(from: prefs.d).list
        if !incidents.isEmpty {
            SettingsGroupHeading(L10n.text("Open Incidents"))
            SettingsNote(L10n.text("Each condition alerts once and again only after it has recovered."))
            ForEach(incidents.indices, id: \.self) { index in
                let incident = incidents[index]
                let nickname = prefs.vehicleNickname(for: incident.vin)
                let car = nickname.isEmpty ? prefs.activeBrand.displayName : nickname
                SettingsRow("\(car): \(incident.title)",
                            detail: L10n.format("Since %@ · %d repeats combined",
                                                Format.dateTimeFormatter.string(from: incident.opened), incident.repeats)) { EmptyView() }
            }
        }
    }

    private var presetRow: some View {
        SettingsRow(L10n.text("Alert set"), detail: presetDetail) {
            SettingsMenuPicker(L10n.text("Alert set"), selection: Binding<AlertPreset?>(
                get: { prefs.alertPreset },
                set: { preset in
                    guard let preset else { return }
                    prefs.applyAlertPreset(preset)
                    binder.bump()
                    binder.notify(.notifications)
                }),
                options: AlertPreset.allCases.map(Optional.some) + (prefs.alertPreset == nil ? [nil] : [])) {
                    $0?.title ?? L10n.text("Custom")
                }
        }
    }

    private var presetDetail: String {
        let count = AlertPreset.choosable.filter { prefs[keyPath: $0.isEnabled] }.count
        return L10n.format("%d of %d alerts on", count, AlertPreset.choosable.count)
    }

    private var snoozeRow: some View {
        let paused = prefs.alertsSnoozedUntil
        return SettingsRow(
            L10n.text("Pause alerts"),
            detail: paused.map { L10n.format("Paused until %@. Urgent alerts still arrive.", Format.dateTimeFormatter.string(from: $0)) }
                ?? (prefs.phoneAlertsEnabled
                    ? L10n.text("Holds alerts on this Mac for a while. Your phone still gets its copies, without sound.")
                    : L10n.text("Holds alerts for a while. Urgent ones still arrive."))) {
                    if paused != nil {
                        Button(L10n.text("Resume")) { snooze(until: nil) }
                            .buttonStyle(.hisSecondary)
                            .controlSize(.small)
                    } else {
                        SettingsMenu(L10n.text("Pause"), name: L10n.text("Pause alerts")) {
                            Button(L10n.text("For 1 hour")) { snooze(until: Date().addingTimeInterval(3_600)) }
                            Button(L10n.text("For 4 hours")) { snooze(until: Date().addingTimeInterval(4 * 3_600)) }
                            Button(L10n.text("Until tomorrow morning")) { snooze(until: Self.tomorrowMorning()) }
                        }
                    }
                }
    }

    private func snooze(until date: Date?) {
        prefs.alertsSnoozedUntil = date
        binder.bump()
        binder.notify(.notifications)
    }

    static func tomorrowMorning(after now: Date = Date(), calendar: Calendar = .current) -> Date {
        calendar.nextDate(after: now, matching: DateComponents(hour: 7, minute: 0), matchingPolicy: .nextTime)
            ?? now.addingTimeInterval(12 * 3_600)
    }

    @ViewBuilder
    private var mutedRow: some View {
        let count = prefs.mutedVINs.count
        if count > 0, let onOpen {
            NavigationRow(title: count == 1 ? L10n.text("1 vehicle is muted") : L10n.format("%d vehicles are muted", count),
                          detail: L10n.text("Its banners stay silent while its data keeps updating.")) { onOpen(.garage) }
                .padding(.vertical, SettingsMetrics.rowPadding)
        }
    }

    // MARK: Alerts

    private var chargingCard: some View {
        SettingsCard(L10n.text("heading.charging")) {
            alert(.chargingStarted, L10n.text("Alert when vehicle starts charging"))
            alert(.chargingComplete, L10n.text("Alert when the charge limit is reached"))
            alert(.chargingProblem, L10n.text("Alert if charging stops unexpectedly"))
            alert(.lowBattery, L10n.format("Alert at %@ or below", Format.percent(Double(prefs.lowBatteryThreshold))))
            if prefs.notifyLowBattery {
                limit(L10n.text("Low battery level"), \.lowBatteryThreshold,
                      Array(stride(from: 5, through: 50, by: 5))) { Format.percent(Double($0)) }
            }
            alert(.plugIn, L10n.format("Alert once at %d%% or below while unplugged and not charging", prefs.plugInReminderThreshold))
            if prefs.notifyPlugInReminder {
                limit(L10n.text("Plug-in battery threshold"), \.plugInReminderThreshold,
                      Array(stride(from: 10, through: 80, by: 10))) { Format.percent(Double($0)) }
                reminderRow
            }
            alert(.slowCharging, L10n.format("Alert below %@ for %d minutes while charging",
                                             Format.kilowatts(watts: prefs.slowChargingWatts), prefs.slowChargingMinutes))
            if prefs.notifySlowCharging {
                limit(L10n.text("Slow below"), \.slowChargingWatts,
                      [1_000, 1_500, 2_000, 3_000, 5_000, 7_000, 11_000, 22_000]) { Format.kilowatts(watts: $0) }
                limit(L10n.text("Slow for"), \.slowChargingMinutes, [5, 10, 15, 30, 60, 120]) { L10n.format("%d min", $0) }
            }
            alert(.cable, L10n.text("Notify when the cable connects or disconnects"))
        }
        .hisAnimation(Motion.layout, value: prefs.notifyLowBattery)
        .hisAnimation(Motion.layout, value: prefs.notifyPlugInReminder)
        .hisAnimation(Motion.layout, value: prefs.notifySlowCharging)
    }

    private var securityCard: some View {
        SettingsCard(L10n.text("Security & Weather")) {
            alert(.warnings, L10n.text("Alert for new service, tyre, light, 12 V, fluid, or alarm warnings"))
            alert(.openings, L10n.format("Alert after an opening has been left open for %d minutes", prefs.openingsAlertDelayMinutes))
            if prefs.notifyOpeningsLeftOpen {
                limit(L10n.text("Open-alert delay"), \.openingsAlertDelayMinutes, [5, 10, 15, 30, 60]) { L10n.format("%d min", $0) }
            }
            alert(.evening, L10n.format("Alert if parked and unlocked after %@", Format.clockTime(hour: prefs.eveningUnlockedStartHour)))
            if prefs.notifyEveningUnlocked {
                limit(L10n.text("Evening reminder starts"), \.eveningUnlockedStartHour, Array(18...23)) { Format.clockTime(hour: $0) }
            }
            alert(.rain, L10n.text("Alert if rain starts while windows or sunroof are open"))
        }
        .hisAnimation(Motion.layout, value: prefs.notifyOpeningsLeftOpen)
        .hisAnimation(Motion.layout, value: prefs.notifyEveningUnlocked)
    }

    private var carCard: some View {
        SettingsCard(L10n.text("Climate & Upkeep")) {
            alert(.climate, L10n.text("Notify when cabin climate starts or stops"))
            alert(.software, L10n.text("Alert when vehicle software becomes available or finishes installing"))
            alert(.service, L10n.format("Alert %d days or %@ ahead, or when the car asks for service", prefs.serviceDueDays,
                                        Format.distance(km: prefs.serviceDueKm, grouped: true, unit: prefs.distanceUnit)))
            if prefs.notifyServiceDue {
                limit(L10n.text("Days before service"), \.serviceDueDays, [7, 14, 30, 60, 90]) { L10n.format("%d days", $0) }
                limit(L10n.text("Distance before service"), \.serviceDueKm, [500, 1_000, 2_000, 3_000, 5_000]) {
                    Format.distance(km: $0, grouped: true, unit: prefs.distanceUnit)
                }
            }
            alert(.convenience, L10n.format("Alert after %d minutes to protect the 12 V battery", prefs.convenienceModeMinutes))
            if prefs.notifyUsageModeConvenience {
                limit(L10n.text("Convenience mode for"), \.convenienceModeMinutes, [10, 20, 30, 60, 120]) { L10n.format("%d min", $0) }
            }
            alert(.stale, L10n.text("Alert when the car has sent nothing new for longer than usual"))
        }
        .hisAnimation(Motion.layout, value: prefs.notifyServiceDue)
        .hisAnimation(Motion.layout, value: prefs.notifyUsageModeConvenience)
    }

    @ViewBuilder
    private var summaryRows: some View {
        alert(.dailySummary, L10n.text("Battery, range, charging, warnings, service and failed commands"))
        if prefs.notifyDailySummary {
            limit(L10n.text("Summary time"), \.dailySummaryHour, Array(0..<24)) { Format.clockTime(hour: $0) }
        }
    }

    // MARK: How alerts arrive

    private var deliveryCard: some View {
        SettingsCard(L10n.text("Delivery")) {
            SettingsToggleRow(L10n.text("Notification sounds"),
                              detail: L10n.text("Play sounds for alarms, warnings and charging problems"),
                              isOn: binder(\.notifySounds, .notifications))
            SettingsToggleRow(L10n.text("Private Notification Banners"),
                              detail: L10n.text("Hide license plate and battery % from lock screen"),
                              isOn: binder(\.privateNotificationDetails, .notifications))
            SettingsToggleRow(L10n.text("Quiet Hours"), detail: quietDetail,
                              isOn: binder(\.quietHoursEnabled, .notifications))
            if prefs.quietHoursEnabled { quietRows }
            openIncidentRows
            PhoneAlertRows(binder: binder)
        }
        .hisAnimation(Motion.layout, value: prefs.quietHoursEnabled)
        .hisAnimation(Motion.layout, value: prefs.phoneAlertsEnabled)
    }

    private var quietDetail: String {
        guard prefs.quietHoursEnabled else { return L10n.text("Delay non-urgent alerts until quiet hours end") }
        guard prefs.quietHoursStartMinuteOfDay != prefs.quietHoursEndMinuteOfDay else {
            return L10n.text("The start and end are the same, so nothing is held.")
        }
        return L10n.format("%@, starting %@", WeekdayPicker.summary(prefs.quietHoursWeekdays),
                           Self.clock(prefs.quietHoursStartMinuteOfDay))
    }

    private static func clock(_ minute: Int) -> String {
        Format.clockTime(hour: minute / 60, minute: minute % 60)
    }

    @ViewBuilder
    private var quietRows: some View {
        SettingsRow(L10n.text("Hours"), isDependent: true) {
            HStack(spacing: 8) {
                ClockTimePicker(label: L10n.text("Quiet hours start time"),
                                minuteOfDay: binder(\.quietHoursStartMinuteOfDay, .notifications))
                Text(L10n.text("to")).hisType(.label).foregroundStyle(HisingenTheme.inkMuted)
                ClockTimePicker(label: L10n.text("Quiet hours end time"),
                                minuteOfDay: binder(\.quietHoursEndMinuteOfDay, .notifications))
            }
        }
        SettingsRow(L10n.text("Quiet days"), detail: L10n.text("The day the quiet hours start."), isDependent: true) {
            WeekdayPicker(title: L10n.text("Quiet days"), days: binder(\.quietHoursWeekdays, .notifications))
        }
    }

    // MARK: Rows

    private func alert(_ kind: AlertKind, _ detail: String) -> some View {
        AlertRow(kind: kind, detail: detail, binder: binder)
    }

    private func limit(_ title: String, _ keyPath: ReferenceWritableKeyPath<PreferencesStore, Int>,
                       _ values: [Int], label: @escaping (Int) -> String) -> some View {
        let current = prefs[keyPath: keyPath]
        return SettingsPickerRow(
            title, isDependent: true, selection: binder(keyPath, .notifications),
            options: values.contains(current) ? values : (values + [current]).sorted(), label: label)
            .transition(.hisDrop)
    }

    /// Kept beside the Reminders integration rather than in `PreferencesStore`: the writer reads
    /// the same key from a background alert.
    private var reminderRow: some View {
        SettingsToggleRow(
            L10n.text("Also Add to Reminders"),
            detail: L10n.text("Write a Reminder through macOS Reminders each time the plug-in alert fires"),
            isDependent: true,
            isOn: Binding(
                get: { ReminderWriter.pluginAutomationEnabled(in: prefs.d) },
                set: { enabled in
                    ReminderWriter.setPluginAutomation(enabled, in: prefs.d)
                    binder.bump()
                    guard enabled else { return }
                    // EventKit asks for access only from a press like this one; a refusal turns the
                    // switch back off.
                    Task { @MainActor in
                        guard await !ReminderWriter.shared.requestAccessIfNeeded() else { return }
                        ReminderWriter.setPluginAutomation(false, in: prefs.d)
                        binder.bump()
                    }
                }))
            .transition(.hisDrop)
    }
}

/// One alert: its switch, and where it goes when it fires.
@MainActor
struct AlertRow: View {
    let kind: AlertKind
    let detail: String
    let binder: PreferenceBinder

    private var prefs: PreferencesStore { binder.preferences }

    var body: some View {
        let isOn = prefs[keyPath: kind.isEnabled]
        SettingsToggleRow(kind.title, detail: detail, isOn: binder(kind.isEnabled, .notifications)) {
            if isOn { deliveryMenu }
        }
    }

    private var delivery: AlertDelivery { prefs.alertDelivery(for: kind) }

    private var deliveryMenu: some View {
        SettingsMenu(summary, name: L10n.format("Delivery for %@", kind.title), value: summary) {
            Toggle(L10n.text("Show on this Mac"), isOn: prefs.phoneAlertsEnabled ? choice(\.mac, fallback: true) : .constant(true))
                // With the phone off as well the alert would go nowhere, which is what its own
                // switch is for.
                .disabled(!prefs.phoneAlertsEnabled || delivery.phone == false)
            Toggle(L10n.text("Play a sound"), isOn: choice(\.sound, fallback: kind.soundsByDefault))
                .disabled(!prefs.notifySounds || !prefs.alertPlaces(for: delivery).mac)
            Toggle(L10n.text("Send to phone"), isOn: choice(\.phone, fallback: true))
                .disabled(!prefs.phoneAlertsEnabled || delivery.mac == false)
            Toggle(L10n.text("Also during quiet hours"), isOn: choice(\.quietHours, fallback: kind.bypassesQuietHoursByDefault))
            if !delivery.isDefault {
                Divider()
                Button(L10n.text("Use Default Delivery")) { save(AlertDelivery()) }
            }
        }
    }

    /// Where the alert goes now, so the choice reads without opening the menu.
    private var summary: String {
        let places = prefs.alertPlaces(for: delivery)
        var parts: [String] = []
        if places.mac { parts.append(L10n.text("Mac")) }
        if places.mac, prefs.notifySounds, delivery.sound ?? kind.soundsByDefault { parts.append(L10n.text("Sound")) }
        if places.phone { parts.append(L10n.text("Phone")) }
        return parts.joined(separator: " · ")
    }

    private func choice(_ field: WritableKeyPath<AlertDelivery, Bool?>, fallback: Bool) -> Binding<Bool> {
        Binding(get: { delivery[keyPath: field] ?? fallback }, set: { value in
            var updated = delivery
            updated[keyPath: field] = value == fallback ? nil : value
            save(updated)
        })
    }

    private func save(_ delivery: AlertDelivery) {
        prefs.setAlertDelivery(delivery, for: kind)
        binder.bump()
        binder.notify(.notifications)
    }
}

/// The planner's own alerts and the price level.
@MainActor
struct SettingsPlannerAlertsCard: View {
    let binder: PreferenceBinder

    private var prefs: PreferencesStore { binder.preferences }
    private var isOn: Bool { prefs.features.contains(.notifications) }

    var body: some View {
        SettingsCard(L10n.text("Charging Planner Alerts")) {
            AlertRow(kind: .plannerWindow, detail: L10n.text("One banner per window, respecting quiet hours"), binder: binder)
            if prefs.notifyPlannerWindowStart {
                let current = prefs.plannerWindowLeadMinutes
                let standard = [0, 15, 30, 60]
                SettingsPickerRow(
                    L10n.text("Lead Time"), isDependent: true,
                    selection: binder(\.plannerWindowLeadMinutes, .notifications),
                    options: standard.contains(current) ? standard : (standard + [current]).sorted(), label: Self.lead)
                    .transition(.hisDrop)
            }
            AlertRow(kind: .plannerPrices,
                     detail: L10n.format("One daily banner after %@ with the cheapest hour", Format.clockTime(hour: 14, minute: 15)),
                     binder: binder)
            // A level only means something against a price that moves.
            if prefs.electricityRateMode == .automatic {
                AlertRow(kind: .priceThreshold,
                         detail: L10n.text("Alert when the current or next hour's price crosses a level you set"), binder: binder)
                if prefs.notifyPriceThreshold { thresholdRows }
            }
        }
        .disabled(!isOn)
        .opacity(isOn ? 1 : 0.45)
        .hisAnimation(Motion.layout, value: prefs.notifyPlannerWindowStart)
        .hisAnimation(Motion.layout, value: prefs.notifyPriceThreshold)
    }

    @ViewBuilder
    private var thresholdRows: some View {
        if let currency = prefs.priceAlertCurrency {
            let level = Binding(
                get: { prefs.priceAlertThresholdPerKwh(currency: currency) },
                set: { value in
                    prefs.setPriceAlertThresholdPerKwh(value, currency: currency)
                    binder.bump()
                    binder.notify(.notifications)
                })
            let title = L10n.format("Price level, %@/kWh", currency)
            SettingsRow(title, detail: level.wrappedValue > 0
                        ? L10n.text("Compared with the price you pay under Electricity settings. One alert per crossing, then quiet for the period above.")
                        : L10n.text("Enter a price level to start alerts."), isDependent: true) {
                TextField("", value: level, format: .number.locale(L10n.displayLocale).precision(.fractionLength(2)))
                    .hisField()
                    .frame(width: 76)
                    .multilineTextAlignment(.trailing)
                    .accessibilityLabel(title)
            }
            SettingsPickerRow(
                L10n.text("Quiet period"), isDependent: true, selection: binder(\.priceAlertQuietMinutes, .notifications),
                options: [15, 30, 60, 120, 180, 360, 720]) { L10n.format("%d min", $0) }
        } else {
            SettingsNote(L10n.text("Prices unavailable right now")).padding(.leading, SettingsMetrics.dependentInset)
        }
    }

    private static func lead(_ minutes: Int) -> String {
        switch minutes {
        case 0: L10n.text("When the window opens")
        case 60: L10n.text("1 hour before")
        default: L10n.format("%d minutes before", minutes)
        }
    }
}
