import AppKit
@testable import HisingenDomain
@testable import HisingenSupport

extension Notifier {
    /// Shared with the daily summary so both report the same threshold.
    nonisolated static func serviceDueSoon(
        _ service: ServiceSnapshot, withinDays days: Int = 30, withinKm distance: Int = 1_000
    ) -> Bool {
        service.serviceWarning
            || (service.daysToService.map { $0 <= days } ?? false)
            || (service.distanceToServiceKm.map { $0 <= distance } ?? false)
    }

    func checkServiceDue(current: VehicleState) {
        guard preferences.notifyServiceDue, current.hasFreshReading(.health) else { return }
        let due = Self.serviceDueSoon(
            current.maintenance.service, withinDays: preferences.serviceDueDays, withinKm: preferences.serviceDueKm)
        // The was-due flag persists across launches: without it, staying due re-fired
        // the banner on every relaunch because the in-memory previous state was empty.
        let wasDue = serviceDueByVIN[current.identity.vin] ?? false
        if serviceDueByVIN[current.identity.vin] != due {
            serviceDueByVIN[current.identity.vin] = due
            defaults.set(serviceDueByVIN, forKey: "notifier_service_due_v1")
        }
        guard due, !wasDue else { return }
        var details: [String] = []
        if let days = current.maintenance.service.daysToService { details.append(L10n.format("%d days", days)) }
        if let km = current.maintenance.service.distanceToServiceKm { details.append(Format.distance(km: km, unit: preferences.distanceUnit)) }
        postNotice(identifier: "hisingen.\(current.identity.vin).service-due", thread: "hisingen.service.\(current.identity.vin)",
                   title: L10n.text("Vehicle service due soon"),
                   body: privateBody(details.isEmpty ? L10n.text("Open Hisingen for details.") : details.joined(separator: " · ")),
                   subtitle: displayName(for: current), vin: current.identity.vin,
                   urgency: .background, category: Self.vehicleAlertCategoryID,
                   incident: ["service-due"])
    }

    /// Once per rotation interval of the fitted tyre set. The latch is the last rotation's
    /// odometer, so recording a rotation arms the next reminder.
    func checkTyreRotation(current: VehicleState) {
        guard preferences.notifyServiceDue, current.hasFreshReading(.odometer),
              let odometer = current.maintenance.odometerKm else { return }
        let vin = current.identity.vin
        for set in stateStore.database.ownershipRecords(TyreSet.self, kind: .tyreSet, vin: vin)
        where set.isFitted && set.rotationIsDue(currentKm: Double(odometer)) {
            let key = "notifier_tyre_rotation_\(set.id)"
            let latch = "\(set.rotationKm.max() ?? 0)"
            guard defaults.string(forKey: key) != latch else { continue }
            defaults.set(latch, forKey: key)
            postNotice(identifier: "hisingen.\(vin).tyre-rotation", thread: "hisingen.service.\(vin)",
                       title: L10n.text("Tyre rotation is due"), body: privateBody(set.name),
                       subtitle: displayName(for: current), vin: vin,
                       urgency: .background, category: Self.vehicleAlertCategoryID)
        }
    }
}
