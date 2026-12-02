import Foundation

struct ParkedChargeLossDetector {
    private enum Activity: Equatable {
        case standby
        case cabinClimate
        case batteryConditioning
        case cabinAndBattery
    }

    private struct Observation {
        let date: Date
        let battery: Double
        let odometer: Int
        let activity: Activity
        let outdoorCelsius: Double?
    }
    private struct Window {
        let start: Observation
        var last: Observation
    }
    private var windows: [String: Window] = [:]

    mutating func reset(vin: String? = nil) {
        if let vin { windows.removeValue(forKey: vin) } else { windows.removeAll() }
    }

    mutating func ingest(_ state: VehicleState) -> VehicleActivity? {
        guard state.hasFreshReading(.battery, now: state.freshness.fetchedAt),
              state.hasFreshReading(.odometer, now: state.freshness.fetchedAt),
              state.hasFreshReading(.charging, now: state.freshness.fetchedAt),
              let date = state.reportedDate(for: .battery), let battery = state.energy.batteryPercentage,
              battery.isFinite, (0...100).contains(battery), let odometer = state.maintenance.odometerKm,
              odometer >= 0, state.energy.connection == .disconnected,
              state.energy.chargingState == .idle || state.energy.chargingState == .complete,
              state.fuelSystem.isEngineRunning != true else {
            reset(vin: state.identity.vin)
            return nil
        }
        guard let activity = activity(in: state) else {
            reset(vin: state.identity.vin)
            return nil
        }
        let observation = Observation(date: date, battery: battery, odometer: odometer,
                                      activity: activity, outdoorCelsius: weatherTemperature(in: state))
        guard var window = windows[state.identity.vin] else {
            windows[state.identity.vin] = Window(start: observation, last: observation)
            return nil
        }
        guard date > window.last.date else { return nil }
        guard date.timeIntervalSince(window.last.date) <= 20 * 60,
              observation.activity == window.last.activity,
              odometer == window.last.odometer, battery <= window.last.battery else {
            windows[state.identity.vin] = Window(start: observation, last: observation)
            return nil
        }
        window.last = observation
        windows[state.identity.vin] = window
        let minimumDuration: TimeInterval = observation.activity == .standby ? 30 * 60 : 10 * 60
        guard date.timeIntervalSince(window.start.date) >= minimumDuration else { return nil }
        windows[state.identity.vin] = Window(start: observation, last: observation)
        guard window.start.battery - battery >= 1 else { return nil }
        let subject: String = switch observation.activity {
        case .standby: isCooling(from: window.start, to: observation) ? "coldSoak" : "battery"
        case .cabinClimate: "cabinPreconditioning"
        case .batteryConditioning: "batteryPreconditioning"
        case .cabinAndBattery: "cabinAndBatteryPreconditioning"
        }
        return VehicleActivity(vin: state.identity.vin, timestamp: date, kind: .parkedChargeLoss,
                               subject: subject, before: String(window.start.battery), after: String(battery),
                               intervalStart: window.start.date)
    }

    private func activity(in state: VehicleState) -> Activity? {
        let diagnostics = state.energy.diagnostics
        let status = diagnostics?.batteryPreconditioningStatus?.uppercased()
        let isConditioning = status == "MANUAL_PRECONDITIONING_STATUS_ON"
            && (diagnostics?.batteryPreconditioningEndsAt.map { $0 > state.freshness.fetchedAt } ?? true)
        if state.isClimateActive, !state.hasFreshReading(.climateStatus, now: state.freshness.fetchedAt) { return nil }
        if isConditioning, state.freshness.retainedDataCategories.contains(.batteryDiagnostics) { return nil }
        switch (state.isClimateActive, isConditioning) {
        case (true, true): return .cabinAndBattery
        case (true, false): return .cabinClimate
        case (false, true): return .batteryConditioning
        case (false, false): return .standby
        }
    }

    private func weatherTemperature(in state: VehicleState) -> Double? {
        guard !state.freshness.retainedDataCategories.contains(.vehicleWeather),
              let weather = state.weather, let timestamp = weather.timestamp,
              abs(state.freshness.fetchedAt.timeIntervalSince(timestamp)) <= 20 * 60,
              let temperature = weather.temperatureCelsius, temperature.isFinite else { return nil }
        return temperature
    }

    private func isCooling(from start: Observation, to end: Observation) -> Bool {
        guard let initial = start.outdoorCelsius, let final = end.outdoorCelsius else { return false }
        return final <= 5 && initial - final >= 5
    }
}
