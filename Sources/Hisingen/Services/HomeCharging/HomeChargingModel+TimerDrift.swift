import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// The paired charger's timer as read back, with the hours the reader last saved.
struct HomeTimerCheck: Equatable, Sendable {
    var intent: HomeTimerIntent
    var drift: HomeTimerDrift
    var easee: EaseeNightSchedule?
    var nexBlue: NexBlueSchedule?

    /// Whether writing the saved hours back can fix it. A NexBlue charger's zone is its own setting,
    /// and Hisingen only edits a timer slot that already exists.
    var canRepair: Bool {
        switch drift {
        case .matches, .unverified: return false
        case .zoneDiffers: return easee != nil
        case .hoursDiffer:
            return easee != nil || (intent.windows.count == 1 && nexBlue?.items.count == 1)
        }
    }
}

extension HomeChargingModel {
    /// Reads the live charger's timer and compares it with the saved hours. `nil` when nothing was
    /// saved from this Mac. Never writes.
    func checkTimerDrift() async -> HomeTimerCheck? {
        guard let pairing, let intent = store.timerIntent(chargerID: pairing.chargerID) else { return nil }
        var check = HomeTimerCheck(intent: intent, drift: .unverified)
        var stored: [HomeTimerIntent.Window]?
        var zone: TimeZone?
        if pairing.source == .easee {
            if let schedule = try? await readEaseeNightSchedule() {
                check.easee = schedule
                stored = schedule.enabled ? [.init(startMinute: schedule.startMinute, stopMinute: schedule.stopMinute)] : []
                zone = schedule.timeZone
            }
        } else if let schedule = try? await readNexBlueSchedule() {
            check.nexBlue = schedule
            stored = schedule.items.filter(\.enabled).map(HomeTimerIntent.Window.init)
            zone = schedule.timeZone
        }
        check.drift = HomeTimerDrift.compare(intent, stored: stored, storedZone: zone,
                                             homeZone: pairing.timeZone, now: dependencies.now())
        return check
    }

    /// Writes the saved hours back. Call only after the reader has confirmed.
    func repairTimer(_ check: HomeTimerCheck) async throws {
        guard check.canRepair, let window = check.intent.windows.first,
              let zone = TimeZone(identifier: check.intent.timeZoneIdentifier) else { return }
        if let current = check.easee {
            var schedule = current
            schedule.startMinute = window.startMinute
            schedule.stopMinute = window.stopMinute
            schedule.timeZone = zone
            schedule.enabled = true
            try await saveEaseeNightSchedule(schedule, expected: current)
        } else if let schedule = check.nexBlue, var item = schedule.items.first {
            item.startHour = window.startMinute / 60
            item.startMinute = window.startMinute % 60
            item.stopHour = window.stopMinute / 60
            item.stopMinute = window.stopMinute % 60
            item.enabled = true
            try await changeNexBlueTimer(chargerID: check.intent.chargerID, expected: schedule, index: 0, item: item)
        }
    }

    /// Takes the charger's hours as the intended ones, or forgets them when it has none.
    func acceptStoredTimer(_ check: HomeTimerCheck) {
        if let schedule = check.easee {
            rememberTimer(schedule.enabled ? [.init(startMinute: schedule.startMinute, stopMinute: schedule.stopMinute)] : [],
                          zone: schedule.timeZone, chargerID: check.intent.chargerID)
        } else if let schedule = check.nexBlue {
            rememberTimer(schedule.items.filter(\.enabled).map(HomeTimerIntent.Window.init),
                          zone: schedule.timeZone, chargerID: check.intent.chargerID)
        }
    }

    func rememberTimer(_ windows: [HomeTimerIntent.Window], zone: TimeZone, chargerID: String) {
        store.setTimerIntent(
            windows.isEmpty ? nil : HomeTimerIntent(chargerID: chargerID, windows: windows,
                                                    timeZoneIdentifier: zone.identifier),
            chargerID: chargerID)
        timerIntentRevision &+= 1
    }
}
