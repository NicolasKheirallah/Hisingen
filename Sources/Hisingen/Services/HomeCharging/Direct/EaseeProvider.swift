import Foundation
@testable import HisingenDomain

/// Easee's public cloud API (developer.easee.com), used with the owner's own Easee account.
///
/// A username and password are exchanged once for a one-hour bearer token and a single-use refresh
/// token, and each refresh returns the next one. Only the refresh token is saved. State comes
/// from the observations endpoint, commands from `/api/chargers/{id}/commands/...`, and finished
/// sessions from the charger's session list. Two limits shape the polling: observations allow 100
/// requests per five minutes, and the session endpoints 10 per hour.
struct EaseeProvider: DirectChargerProvider {
    static let endpoint = URL(string: "https://api.easee.com")!
    let source = ChargerSource.easee
    let sessionLookback: TimeInterval = 30 * 86_400

    let session: BearerSession
    private let baseURL: URL

    /// Observation IDs read on every poll (developer.easee.com, Charger Observation IDs).
    enum Observation {
        static let opMode = 109
        static let cableLocked = 103
        static let totalPowerKw = 120
        static let sessionEnergyKwh = 121
        static let lifetimeEnergyKwh = 124
        static let dynamicChargerCurrent = 48
        static let reasonForNoCurrent = 96
        static let connectedToCloud = 250
        static let cableRating = 104
        static let phaseMode = 38
        static let currentConnection = 141
        static let currents = [182: "T2", 183: "T3", 184: "T4", 185: "T5"]
        static let voltages = [194: "T2–T3", 195: "T2–T4", 196: "T2–T5", 197: "T3–T4", 198: "T3–T5", 199: "T4–T5"]
        static let all = [opMode, cableLocked, totalPowerKw, sessionEnergyKwh, lifetimeEnergyKwh,
                          dynamicChargerCurrent, reasonForNoCurrent, connectedToCloud,
                          cableRating, phaseMode, currentConnection] + currents.keys.sorted() + voltages.keys.sorted()
    }

    init(credentials: DirectChargerCredentials, transport: any HomeAssistantTransport,
         baseURL: URL = EaseeProvider.endpoint, now: @escaping @Sendable () -> Date = { Date() }) {
        self.baseURL = baseURL
        let grants = PasswordGrants()
        session = BearerSession(baseURL: baseURL, transport: transport, now: now) { transport in
            try await grants.token(credentials, baseURL: baseURL, transport: transport)
        }
    }

    init(transport: any HomeAssistantTransport, baseURL: URL = EaseeProvider.endpoint,
         now: @escaping @Sendable () -> Date = { Date() }, initialToken: BearerSession.Token? = nil,
         authenticate: @escaping BearerSession.Authenticate) {
        self.baseURL = baseURL
        session = BearerSession(baseURL: baseURL, transport: transport, now: now,
                                initialToken: initialToken, authenticate: authenticate)
    }

    // MARK: Sign in

    /// What a login or a refresh returns. The refresh token works once; the next grant needs the
    /// one that came with this answer.
    struct Grant: Sendable {
        var bearer: BearerSession.Token
        var refreshToken: String?

        /// The login to keep after this grant: the refresh token, or `fallback` when Easee sent none.
        func login(username: String, otherwise fallback: VendorLogin) -> VendorLogin {
            guard let refreshToken else { return fallback }
            return .session(VendorSession(username: username, token: refreshToken))
        }
    }

    /// A session that still holds the password: it refreshes while it can and signs in again when
    /// the refresh token is refused.
    private actor PasswordGrants {
        private var refreshToken: String?

        func token(_ credentials: DirectChargerCredentials, baseURL: URL,
                   transport: any HomeAssistantTransport) async throws -> BearerSession.Token {
            if let refreshToken {
                do {
                    return keep(try await EaseeProvider.refresh(refreshToken, baseURL: baseURL, transport: transport))
                } catch DirectChargerError.unauthorized {
                    self.refreshToken = nil
                }
            }
            try Task.checkCancellation()
            return keep(try await EaseeProvider.login(credentials, baseURL: baseURL, transport: transport))
        }

        private func keep(_ grant: Grant) -> BearerSession.Token {
            if let rotated = grant.refreshToken { refreshToken = rotated }
            return grant.bearer
        }
    }

    static func refresh(_ token: String, baseURL: URL = EaseeProvider.endpoint,
                        transport: any HomeAssistantTransport) async throws -> Grant {
        var request = try BearerSession.request(baseURL: baseURL, method: "POST", path: "/api/accounts/refresh_token")
        request.httpBody = try JSONSerialization.data(withJSONObject: ["refreshToken": token])
        return try await grant(request, transport: transport)
    }

    static func login(_ credentials: DirectChargerCredentials, baseURL: URL = EaseeProvider.endpoint,
                      transport: any HomeAssistantTransport) async throws -> Grant {
        var request = try BearerSession.request(baseURL: baseURL, method: "POST", path: "/api/accounts/login")
        request.httpBody = try JSONSerialization.data(withJSONObject: [
            "userName": credentials.username.trimmingCharacters(in: .whitespaces),
            "password": credentials.password
        ])
        return try await grant(request, transport: transport)
    }

    private static func grant(_ base: URLRequest, transport: any HomeAssistantTransport) async throws -> Grant {
        var request = base
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        let (data, response) = try await BearerSession.send(request, through: transport)
        switch response.statusCode {
        case 200..<300: break
        // A refused login is a wrong account or password however the vendor words it.
        case 400, 401, 403, 404: throw DirectChargerError.unauthorized
        default: try BearerSession.check(response, data: data)
        }
        guard let object = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let token = object["accessToken"] as? String, !token.isEmpty else {
            throw DirectChargerError.malformedResponse
        }
        return Grant(bearer: .init(value: token, lifetime: LooseJSON.double(object["expiresIn"]) ?? 3_600),
                     refreshToken: (object["refreshToken"] as? String).flatMap { $0.isEmpty ? nil : $0 })
    }

    // MARK: Chargers

    func chargers() async throws -> [DirectChargerSummary] {
        let data = try await session.data("GET", path: "/api/chargers")
        guard let list = (try? JSONSerialization.jsonObject(with: data)) as? [[String: Any]] else {
            throw DirectChargerError.malformedResponse
        }
        return list.compactMap { item in
            guard let id = item["id"] as? String, !id.isEmpty else { return nil }
            // An Equalizer (product code 1000) is a meter, not something that charges a car.
            if let code = LooseJSON.double(item["productCode"]), Int(code) == 1000 { return nil }
            return DirectChargerSummary(id: id, name: (item["name"] as? String) ?? id, siteName: nil, isOnline: nil)
        }
    }

    // MARK: Telemetry

    func telemetry(chargerID: String, now: Date) async throws -> HomeChargerTelemetry {
        Self.telemetry(values: try await observations(chargerID: chargerID), now: now)
    }

    func observations(chargerID: String) async throws -> [Int: String] {
        let ids = Observation.all.map(String.init).joined(separator: ",")
        let data = try await session.data("GET", path: "/state/\(Self.pathComponent(chargerID))/observations",
                                          query: [URLQueryItem(name: "ids", value: ids)])
        return try Self.observations(from: data)
    }

    /// Builds the telemetry from an observations answer.
    ///
    /// An observation carries the time the charger last changed it, which for a status that
    /// stays "disconnected" for a week is a week ago. That is not staleness. What the card needs
    /// is when the cloud last vouched for the value, so a reading is stamped with the time of the
    /// poll, provided the charger is online. A charger the cloud reports offline is `unavailable`.
    static func telemetry(from data: Data, now: Date) throws -> HomeChargerTelemetry {
        try telemetry(values: observations(from: data), now: now)
    }

    static func observations(from data: Data) throws -> [Int: String] {
        let parsed = try? JSONSerialization.jsonObject(with: data)
        // The documented answer wraps the list in `observations`; a bare list is read the same way.
        let rows: [[String: Any]]
        if let object = parsed as? [String: Any], let list = object["observations"] as? [[String: Any]] {
            rows = list
        } else if let list = parsed as? [[String: Any]] {
            rows = list
        } else {
            throw DirectChargerError.malformedResponse
        }
        var values: [Int: String] = [:]
        for row in rows {
            guard let id = LooseJSON.double(row["id"]).flatMap(Int.init(exactly:)) else { continue }
            values[id] = row["value"] as? String ?? (row["value"] as? NSNumber)?.stringValue
        }

        return values
    }

    static func telemetry(values: [Int: String], now: Date, changes: [Int: Date] = [:]) -> HomeChargerTelemetry {
        let statusTime = [Observation.opMode, Observation.connectedToCloud, Observation.reasonForNoCurrent,
                          Observation.dynamicChargerCurrent].compactMap { changes[$0] }.max() ?? now
        var telemetry = HomeChargerTelemetry()
        let opMode = LooseJSON.double(values[Observation.opMode]).flatMap(Int.init(exactly:))
        let cloud = LooseJSON.bool(values[Observation.connectedToCloud])
        guard let opMode else { return telemetry }

        if opMode == 0 || cloud == false {
            telemetry.status = HomeChargerReading(value: .unavailable, timestamp: statusTime)
            return telemetry
        }

        let reason = LooseJSON.double(values[Observation.reasonForNoCurrent]).flatMap(Int.init(exactly:))
        let dynamicCurrent = LooseJSON.double(values[Observation.dynamicChargerCurrent])
        let status = EaseeStatus.map(opMode: opMode, reasonForNoCurrent: reason, dynamicCurrentAmps: dynamicCurrent)
        telemetry.status = HomeChargerReading(value: status, timestamp: statusTime)
        if let power = LooseJSON.double(values[Observation.totalPowerKw]) {
            telemetry.powerKw = HomeChargerReading(value: max(0, power), timestamp: changes[Observation.totalPowerKw] ?? now)
        }
        if let energy = LooseJSON.double(values[Observation.sessionEnergyKwh]) {
            telemetry.sessionEnergyKwh = HomeChargerReading(value: max(0, energy), timestamp: changes[Observation.sessionEnergyKwh] ?? now)
        }
        if let lifetime = LooseJSON.double(values[Observation.lifetimeEnergyKwh]) {
            telemetry.lifetimeEnergyKwh = HomeChargerReading(value: max(0, lifetime), timestamp: changes[Observation.lifetimeEnergyKwh] ?? now)
        }
        if let dynamicCurrent {
            telemetry.currentLimitAmps = HomeChargerReading(value: dynamicCurrent, timestamp: changes[Observation.dynamicChargerCurrent] ?? now)
        }
        if let locked = LooseJSON.bool(values[Observation.cableLocked]) {
            telemetry.cableLocked = HomeChargerReading(value: locked, timestamp: changes[Observation.cableLocked] ?? now)
        }
        if let cable = LooseJSON.double(values[Observation.cableRating]), cable > 0 {
            telemetry.cableLimitAmps = HomeChargerReading(value: cable, timestamp: changes[Observation.cableRating] ?? now)
        }
        if let mode = Self.phaseMode(values[Observation.phaseMode]) {
            telemetry.phaseMode = HomeChargerReading(value: mode, timestamp: changes[Observation.phaseMode] ?? now)
        }
        if let network = Self.network(values[Observation.currentConnection]) {
            telemetry.network = HomeChargerReading(value: network, timestamp: changes[Observation.currentConnection] ?? now)
        }
        telemetry.chargingEnabled = HomeChargerReading(value: status.isChargingEnabled, timestamp: statusTime)
        func terminalReadings(_ names: [Int: String]) -> HomeChargerReading<[String: Double]>? {
            var readings: [String: Double] = [:]
            for (id, name) in names {
                if let value = LooseJSON.double(values[id]), value.isFinite, value >= 0 { readings[name] = value }
            }
            return readings.isEmpty ? nil : HomeChargerReading(value: readings, timestamp: names.keys.compactMap { changes[$0] }.max() ?? now)
        }
        telemetry.terminalCurrents = terminalReadings(Observation.currents)
        telemetry.terminalVoltages = terminalReadings(Observation.voltages)
        return telemetry
    }

    /// Observation 38, PHASE MODE: "phase mode ==1 --> one phase, phase mode==3 --> 3 phase"
    /// (developer.easee.com, Charger Observation Ids). No value for a charger that picks the
    /// phases itself is documented, so any other code reads as `nil` and the row stays off.
    static func phaseMode(_ value: Any?) -> HomeChargerPhaseMode? {
        switch LooseJSON.double(value).flatMap(Int.init(exactly:)) {
        case 1: return .singlePhase
        case 3: return .threePhase
        default: return nil
        }
    }

    /// Observation 141, CURRENT CONNECTION: "Radio access technology in use: 0 = cellular, 1 = wifi"
    /// (developer.easee.com, Charger Observation Ids).
    static func network(_ value: Any?) -> HomeChargerNetwork? {
        switch LooseJSON.double(value).flatMap(Int.init(exactly:)) {
        case 0: return .mobile
        case 1: return .wifi
        default: return nil
        }
    }

    // MARK: Commands

    func send(_ kind: HomeChargerCommandKind, chargerID: String, telemetry: HomeChargerTelemetry) async throws {
        let base = "/api/chargers/\(Self.pathComponent(chargerID))/commands"
        switch kind {
        case .pause:
            _ = try await session.data("POST", path: "\(base)/pause_charging")
        case .start:
            if telemetry.status?.value == .delayedStart {
                // A schedule is holding the start; this overrides it for the current session.
                _ = try await session.data("POST", path: "\(base)/override_schedule")
                return
            }
            do {
                // Clears the zero limit that a pause sets, which is what most "start" presses undo.
                _ = try await session.data("POST", path: "\(base)/resume_charging")
            } catch DirectChargerError.rejected {
                // A charger that wants authorisation answers a resume with a refusal; start it instead.
                _ = try await session.data("POST", path: "\(base)/start_charging")
            }
        }
    }

    // MARK: Sessions

    func sessions(chargerID: String, from: Date, to: Date) async throws -> [HomeChargingSessionCandidate] {
        let path = "/api/sessions/charger/\(Self.pathComponent(chargerID))/sessions/\(DirectChargerDates.format(from))/\(DirectChargerDates.format(to))"
        let data = try await session.data("GET", path: path)
        guard let list = (try? JSONSerialization.jsonObject(with: data)) as? [[String: Any]] else {
            throw DirectChargerError.malformedResponse
        }
        return Self.candidates(from: list, chargerID: chargerID)
    }

    static func candidates(from list: [[String: Any]], chargerID: String) -> [HomeChargingSessionCandidate] {
        list.compactMap { item in
            // A session that has not ended yet is picked up by a later import.
            guard LooseJSON.bool(item["isComplete"]) == true, let id = LooseJSON.double(item["id"]).map({ Int($0) }),
                  let kwh = LooseJSON.double(item["kiloWattHours"]), kwh >= HomeSessionReconstructor.minimumSessionKwh else { return nil }
            // The energy window is the better span for matching and pricing; the plug window is the fallback.
            guard let start = LooseJSON.date(item["firstEnergyTransferPeriodStarted"]) ?? LooseJSON.date(item["carConnected"]),
                  let end = LooseJSON.date(item["lastEnergyTransferPeriodEnd"]) ?? LooseJSON.date(item["carDisconnected"]),
                  end > start else { return nil }
            return HomeChargingSessionCandidate(
                key: HomeChargingSessionCandidate.vendorKey(chargerID: chargerID, sessionID: String(id)),
                keyKind: .vendorSessionID, chargerID: chargerID, startedAt: start, endedAt: end,
                energyKwh: kwh, energySource: "easee_session_api", measuredAt: end)
        }
    }

    static func pathComponent(_ text: String) -> String {
        text.addingPercentEncoding(withAllowedCharacters: .urlPathAllowed.subtracting(CharacterSet(charactersIn: "/"))) ?? text
    }
}

/// Easee's operating mode (observation 109) with the reason a connected car gets no current
/// (observation 96) and the dynamic limit (observation 48), folded into Hisingen's statuses.
enum EaseeStatus {
    /// ReasonForNoCurrent values that mean a load balancer is holding the charger back
    /// (developer.easee.com, Enumerations): circuit and fuse limits, the queue, and the
    /// circuit-level balancing codes.
    static let loadBalancingReasons: Set<Int> = [1, 2, 3, 4, 5, 6, 50, 51, 52]

    static func map(opMode: Int, reasonForNoCurrent: Int?, dynamicCurrentAmps: Double?) -> HomeChargerStatus {
        switch opMode {
        case 0: return .unavailable
        case 1: return .unplugged
        case 2:
            // Awaiting start: the car is connected and nothing is flowing. Why decides what it is.
            if let reason = reasonForNoCurrent {
                if loadBalancingReasons.contains(reason) { return .waitingForPower }
                if reason == 54 { return .delayedStart }
            }
            // A pause sets the dynamic limit to zero. The car is plugged in and held, not waiting for anyone.
            if let dynamicCurrentAmps, dynamicCurrentAmps <= 0 { return .pluggedIn }
            return .waitingForVehicle
        case 3: return .charging
        case 4: return .finished
        case 5: return .error
        case 6: return .waitingForVehicle
        case 7, 8: return .pluggedIn
        default: return .unrecognised("op_mode_\(opMode)")
        }
    }
}
