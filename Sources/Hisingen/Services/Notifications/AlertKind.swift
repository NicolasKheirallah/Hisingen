import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// The alerts a reader can switch on, and the one place that says which posted notice belongs to
/// which of them.
enum AlertKind: String, CaseIterable, Sendable {
    case chargingStarted, chargingComplete, chargingProblem, lowBattery, slowCharging, plugIn, cable
    case warnings, openings, evening, rain
    case climate, software, service, convenience, stale
    case plannerWindow, plannerPrices, priceThreshold
    case dailySummary

    /// Notices that answer something the reader just did, or that are about sign-in, have no
    /// switch and return nil.
    init?(identifier: String) {
        if identifier.hasPrefix("hisingen.price-alert.") { self = .priceThreshold; return }
        if identifier.hasPrefix("hisingen.notice.charging-anomaly.") { self = .slowCharging; return }
        switch identifier {
        case "hisingen.daily-summary": self = .dailySummary; return
        case Self.plannerWindowIdentifier: self = .plannerWindow; return
        case Self.plannerPricesIdentifier: self = .plannerPrices; return
        default: break
        }
        let parts = identifier.split(separator: ".")
        guard parts.count == 3, parts[0] == "hisingen" else { return nil }
        switch parts[2] {
        case "started": self = .chargingStarted
        case "completed": self = .chargingComplete
        case "fault", "interrupted": self = .chargingProblem
        case "slow-charging": self = .slowCharging
        case "plugin-reminder": self = .plugIn
        case "cable-connected", "cable-disconnected": self = .cable
        case "vehicle-warnings", "alarm": self = .warnings
        case "openings-left-open": self = .openings
        case "evening-unlocked": self = .evening
        case "rain-windows", "rain-ahead-windows": self = .rain
        case "climate-started", "climate-stopped", "climate-warning": self = .climate
        case "software": self = .software
        case "service-due": self = .service
        case "usage-convenience": self = .convenience
        case "stale-telemetry": self = .stale
        case let name where name.hasPrefix("low-"): self = .lowBattery
        default: return nil
        }
    }

    var title: String {
        switch self {
        case .chargingStarted: L10n.text("Charging Started")
        case .chargingComplete: L10n.text("Charging Complete")
        case .chargingProblem: L10n.text("Charging interrupted")
        case .lowBattery: L10n.text("Low Battery Warning")
        case .slowCharging: L10n.text("Unusually Slow Charging")
        case .plugIn: L10n.text("Plug-in reminder")
        case .cable: L10n.text("Charging cable")
        case .warnings: L10n.text("Vehicle warnings & alarm")
        case .openings: L10n.text("Open Door or Window")
        case .evening: L10n.text("Evening Unlocked Reminder")
        case .rain: L10n.text("Rain Alert (Windows Open)")
        case .climate: L10n.text("Climate start & stop")
        case .software: L10n.text("Software updates")
        case .service: L10n.text("Service Due Soon")
        case .convenience: L10n.text("Left in convenience mode")
        case .stale: L10n.text("Stale Vehicle Data")
        case .plannerWindow: L10n.text("Notify When the Cheap Window Opens")
        case .plannerPrices: L10n.text("Notify When Tomorrow's Prices Arrive")
        case .priceThreshold: L10n.text("Price Threshold Alert")
        case .dailySummary: L10n.text("Daily summary")
        }
    }

    static let plannerWindowIdentifier = "hisingen.planner.window"
    static let plannerPricesIdentifier = "hisingen.planner.prices"

    /// Whether the alert makes a sound unless the reader says otherwise. Mirrors the urgency its
    /// notice is posted with.
    var soundsByDefault: Bool {
        switch self {
        case .chargingProblem, .lowBattery, .warnings, .openings, .evening, .rain, .convenience: true
        default: false
        }
    }

    /// Whether the alert arrives during quiet hours unless the reader says otherwise.
    var bypassesQuietHoursByDefault: Bool {
        switch self {
        case .warnings, .openings, .evening, .rain: true
        default: false
        }
    }

    /// The switch that turns this alert on.
    @MainActor var isEnabled: ReferenceWritableKeyPath<PreferencesStore, Bool> {
        switch self {
        case .chargingStarted: \.notifyChargingStarted
        case .chargingComplete: \.notifyChargingComplete
        case .chargingProblem: \.notifyChargingProblem
        case .lowBattery: \.notifyLowBattery
        case .slowCharging: \.notifySlowCharging
        case .plugIn: \.notifyPlugInReminder
        case .cable: \.notifyChargerConnection
        case .warnings: \.notifyVehicleWarnings
        case .openings: \.notifyOpeningsLeftOpen
        case .evening: \.notifyEveningUnlocked
        case .rain: \.notifyRainWithWindowsOpen
        case .climate: \.notifyClimateChanges
        case .software: \.notifySoftwareUpdates
        case .service: \.notifyServiceDue
        case .convenience: \.notifyUsageModeConvenience
        case .stale: \.notifyStaleTelemetry
        case .plannerWindow: \.notifyPlannerWindowStart
        case .plannerPrices: \.notifyPlannerPricesPublished
        case .priceThreshold: \.notifyPriceThreshold
        case .dailySummary: \.notifyDailySummary
        }
    }
}

/// Where one alert goes. A nil field follows the default for that alert.
struct AlertDelivery: Equatable, Sendable {
    var mac: Bool?
    var sound: Bool?
    var phone: Bool?
    var quietHours: Bool?

    var isDefault: Bool { self == AlertDelivery() }
}

/// A ready-made set of alerts. `Custom` is what the picker shows when nothing here matches.
enum AlertPreset: String, CaseIterable, Sendable {
    case essential, recommended, everything

    var title: String {
        switch self {
        case .essential: L10n.text("Essential")
        case .recommended: L10n.text("Recommended")
        case .everything: L10n.text("Everything")
        }
    }

    /// A price alert needs a level the reader types, so no preset turns it on.
    static let choosable = AlertKind.allCases.filter { $0 != .priceThreshold }

    var alerts: Set<AlertKind> {
        switch self {
        case .essential:
            [.chargingComplete, .chargingProblem, .lowBattery, .warnings, .openings, .evening, .rain]
        case .recommended:
            Set(Self.choosable).subtracting([.convenience, .plannerPrices, .dailySummary])
        case .everything:
            Set(Self.choosable)
        }
    }
}

extension PreferencesStore {
    static let deliveryKey = "notify_delivery_v1"

    func alertDelivery(for kind: AlertKind) -> AlertDelivery {
        let all: [String: [String: Bool]]? = map(Self.deliveryKey)
        guard let stored = all?[kind.rawValue] else { return AlertDelivery() }
        return AlertDelivery(mac: stored["mac"], sound: stored["sound"],
                             phone: stored["phone"], quietHours: stored["quiet"])
    }

    /// Where an alert really goes: the reader's choice, minus a phone that is switched off. It is
    /// never nowhere, because the Mac takes over when the phone cannot have it.
    func alertPlaces(for delivery: AlertDelivery, mayGoToPhone: Bool = true) -> (mac: Bool, phone: Bool) {
        let phone = mayGoToPhone && phoneAlertsEnabled && !isDemoMode && delivery.phone != false
        return (mac: delivery.mac != false || !phone, phone: phone)
    }

    func setAlertDelivery(_ delivery: AlertDelivery, for kind: AlertKind) {
        var all: [String: [String: Bool]] = map(Self.deliveryKey) ?? [:]
        let fields: [String: Bool?] = ["mac": delivery.mac, "sound": delivery.sound,
                                       "phone": delivery.phone, "quiet": delivery.quietHours]
        all[kind.rawValue] = delivery.isDefault ? nil : fields.compactMapValues { $0 }
        if all.isEmpty { d.removeObject(forKey: Self.deliveryKey) } else { d.set(all, forKey: Self.deliveryKey) }
    }

    /// The preset the current switches match, or nil for a mix of the reader's own.
    var alertPreset: AlertPreset? {
        let on = Set(AlertPreset.choosable.filter { self[keyPath: $0.isEnabled] })
        return AlertPreset.allCases.first { $0.alerts == on }
    }

    func applyAlertPreset(_ preset: AlertPreset) {
        for kind in AlertPreset.choosable { self[keyPath: kind.isEnabled] = preset.alerts.contains(kind) }
    }

    // MARK: Limits

    private func bounded(_ key: String, fallback: Int, range: ClosedRange<Int>) -> Int {
        min(max(d.object(forKey: key) as? Int ?? fallback, range.lowerBound), range.upperBound)
    }

    /// Charging below this power counts as slow.
    var slowChargingWatts: Int {
        get { bounded("notify_slow_charging_watts", fallback: 2_000, range: 500...50_000) }
        set { d.set(newValue, forKey: "notify_slow_charging_watts") }
    }
    var slowChargingMinutes: Int {
        get { bounded("notify_slow_charging_minutes", fallback: 15, range: 5...120) }
        set { d.set(newValue, forKey: "notify_slow_charging_minutes") }
    }
    var serviceDueDays: Int {
        get { bounded("notify_service_due_days", fallback: 30, range: 1...180) }
        set { d.set(newValue, forKey: "notify_service_due_days") }
    }
    var serviceDueKm: Int {
        get { bounded("notify_service_due_km", fallback: 1_000, range: 100...10_000) }
        set { d.set(newValue, forKey: "notify_service_due_km") }
    }
    var convenienceModeMinutes: Int {
        get { bounded("notify_usage_convenience_minutes", fallback: 30, range: 5...180) }
        set { d.set(newValue, forKey: "notify_usage_convenience_minutes") }
    }

    // MARK: Quiet hours and snooze

    /// Minutes after midnight. The hour keys predate minutes and stay the source for the hour, so
    /// an older build still reads a usable window.
    var quietHoursStartMinuteOfDay: Int {
        get { quietHoursStartHour * 60 + bounded("notify_quiet_hours_start_minute", fallback: 0, range: 0...59) }
        set {
            quietHoursStartHour = newValue / 60
            d.set(newValue % 60, forKey: "notify_quiet_hours_start_minute")
        }
    }
    var quietHoursEndMinuteOfDay: Int {
        get { quietHoursEndHour * 60 + bounded("notify_quiet_hours_end_minute", fallback: 0, range: 0...59) }
        set {
            quietHoursEndHour = newValue / 60
            d.set(newValue % 60, forKey: "notify_quiet_hours_end_minute")
        }
    }
    /// Weekdays a quiet window starts on. Empty is every day.
    var quietHoursWeekdays: Set<Int> {
        get { Set((d.array(forKey: "notify_quiet_hours_days") as? [Int] ?? []).filter { (1...7).contains($0) }) }
        set { d.set(newValue.count == 7 ? [] : newValue.sorted(), forKey: "notify_quiet_hours_days") }
    }
    var quietHours: QuietHours? {
        guard quietHoursEnabled else { return nil }
        return QuietHours(startMinute: quietHoursStartMinuteOfDay, endMinute: quietHoursEndMinuteOfDay,
                          weekdays: quietHoursWeekdays)
    }

    /// Outside the `notify_` prefix on purpose: a pause on this Mac must not travel in a settings
    /// file and silence another one.
    var alertsSnoozedUntil: Date? {
        get { (d.object(forKey: "alerts_snoozed_until") as? Date).flatMap { $0 > Date() ? $0 : nil } }
        set { d.set(newValue, forKey: "alerts_snoozed_until") }
    }

    /// When a held alert should arrive, or nil when nothing holds alerts back now.
    func alertsHeldUntil(now: Date = Date(), calendar: Calendar = .current) -> Date? {
        [quietHours?.end(covering: now, calendar: calendar),
         alertsSnoozedUntil.flatMap { $0 > now ? $0 : nil }].compactMap { $0 }.max()
    }
}
