import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension HomeChargingModel {
    /// The household cap that applies to this car now: a Swedish home, the car paired with the home
    /// charger, and a fresh position there. `nil` elsewhere, because the house meter says nothing then.
    func plannerCapKw(for state: VehicleState, now: Date = Date()) -> Double? {
        guard preferences.marketCountry == .sweden, shouldShow(for: state),
              let pairing = chargingPairing(for: state), pairing.isAtPairedLocation(state.chargeLocationPresence),
              state.hasFreshReading(.location, now: now) else { return nil }
        let cap = preferences.demandPlanCapKw
        return cap > 0 ? cap : nil
    }

    func plannerPowerLimit(for state: VehicleState, now: Date = Date()) async -> ChargingPowerLimit? {
        guard let cap = plannerCapKw(for: state, now: now) else { return nil }
        let rule = preferences.demandPeakRule
        if let last = plannerPeaks, last.rule == rule, (0 ..< 600).contains(now.timeIntervalSince(last.askedAt)) {
            return ChargingPowerLimit(capKw: cap, peaks: last.peaks)
        }
        let peaks = await demandPeaks(rule: rule, now: now)
        plannerPeaks = (rule, now, peaks)
        return ChargingPowerLimit(capKw: cap, peaks: peaks)
    }
}
