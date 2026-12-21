import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

extension EaseeNightSchedule {
    /// What the charger's schedule state holds: nothing, or a schedule in the form above. Anything the
    /// owner set up differently in the Easee app throws, so it is never overwritten.
    static func read(from data: Data) throws -> Self? {
        guard let state = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let active = (state["enabled"] as? String)?.lowercased() else { throw DirectChargerError.malformedResponse }
        guard active == "none" || active == "weekly" else { throw EaseeScheduleError.managedElsewhere }
        guard let weekly = state["weekly"] as? [String: Any] else {
            if active == "none" { return nil }
            throw DirectChargerError.malformedResponse
        }
        guard let periods = weekly["periods"] as? [[String: Any]], !periods.isEmpty else {
            if active == "none" { return nil }
            throw EaseeScheduleError.managedElsewhere
        }
        guard let zone = (weekly["timezone"] as? String).flatMap(TimeZone.init(identifier:)), periods.count == 7,
              let start = minute(periods[0]["startTime"]), let stop = minute(periods[0]["stopTime"]),
              let amps = LooseJSON.double(periods[0]["maximumAmps"]) else { throw EaseeScheduleError.managedElsewhere }
        let schedule = Self(startMinute: start, stopMinute: stop, maximumAmps: Int(amps), timeZone: zone, enabled: active == "weekly")
        var seen: Set<String> = []
        for period in periods {
            guard let first = (period["startDay"] as? String)?.lowercased(), let last = (period["stopDay"] as? String)?.lowercased(),
                  let index = days.firstIndex(of: first), last == days[(index + (schedule.crossesMidnight ? 1 : 0)) % 7],
                  minute(period["startTime"]) == start, minute(period["stopTime"]) == stop,
                  LooseJSON.double(period["maximumAmps"]) == amps else { throw EaseeScheduleError.managedElsewhere }
            seen.insert(first)
        }
        guard seen.count == 7, schedule.isValid else { throw EaseeScheduleError.managedElsewhere }
        return schedule
    }

    private static func minute(_ value: Any?) -> Int? {
        guard let parts = (value as? String)?.split(separator: ":"), parts.count >= 2, let hour = Int(parts[0]), let minute = Int(parts[1]),
              (0...23).contains(hour), (0...59).contains(minute) else { return nil }
        return hour * 60 + minute
    }
}

extension EaseeProvider {
    func nightSchedule(chargerID: String) async throws -> EaseeNightSchedule? {
        try EaseeNightSchedule.read(from: await session.data("GET", path: Self.schedulePath(chargerID)))
    }

    /// Writes the night schedule, or switches it off for `nil`, and reads the charger back before
    /// reporting success. `expected` is what the reader was looking at when they chose.
    func saveNightSchedule(_ schedule: EaseeNightSchedule?, expected: EaseeNightSchedule?, chargerID: String,
                           wait: @Sendable (TimeInterval) async throws -> Void = { try await Task.sleep(for: .seconds($0)) },
                           canWrite: @MainActor () -> Bool) async throws {
        if let schedule, !schedule.isValid { throw EaseeScheduleError.invalidTimes }
        guard try await nightSchedule(chargerID: chargerID) == expected, await canWrite() else { throw EaseeScheduleError.changed }
        let path = Self.schedulePath(chargerID) + "/weekly"
        do {
            if let schedule {
                _ = try await session.data("POST", path: path, jsonBody: try JSONSerialization.data(withJSONObject: schedule.body))
            } else {
                _ = try await session.data("POST", path: path + "/disable")
            }
        } catch let error as DirectChargerError {
            // An accepted write can still time out, so the read below decides what happened.
            switch error {
            case .unreachable, .malformedResponse: break
            case .rejected(let status, _) where status == 408 || status >= 500: break
            default: throw error
            }
        }
        // Easee answers "accepted" before the charger's state changes.
        for delay in [0, 1, 2, 4] as [TimeInterval] {
            if delay > 0 { try await wait(delay) }
            guard case .success(let saved) = await readResult(chargerID) else { continue }
            if let schedule {
                if saved == schedule { return }
            } else if saved?.enabled != true {
                return
            }
        }
        throw EaseeScheduleError.unconfirmed
    }

    private func readResult(_ chargerID: String) async -> Result<EaseeNightSchedule?, any Error> {
        do { return .success(try await nightSchedule(chargerID: chargerID)) } catch { return .failure(error) }
    }

    private static func schedulePath(_ chargerID: String) -> String {
        "/api/chargers/\(pathComponent(chargerID))/schedules"
    }
}
