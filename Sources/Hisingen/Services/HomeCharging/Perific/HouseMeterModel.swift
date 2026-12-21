import Foundation
@testable import HisingenDomain
@testable import HisingenSupport

/// The house meter: live whole-house power from a Perific monitor, today's import, and the hourly
/// import history that the car-share rows read when Tibber is not connected.
///
/// It is read only and optional. With no meter chosen the model is inert, and when Perific cannot be
/// reached the rest of the app keeps working. It never writes to Perific and never touches the
/// load balancer: Perific stays in charge of limiting the charger.
@MainActor
final class HouseMeterModel: ObservableObject {
    enum Link: Equatable, Sendable {
        case notConfigured
        case connecting
        case live
        case reconnecting
        case unreachable(String)
        case unauthorized
        /// The account answered but no longer lists the chosen meter.
        case meterMissing
    }

    @Published private(set) var meter: HouseMeter?
    @Published private(set) var link: Link = .notConfigured
    @Published private(set) var reading: HouseMeterReading?
    @Published private(set) var today: HouseMeterSpan?
    @Published private(set) var lastContact: Date?
    /// Ticks with each read so ages ("last read 4 min ago") keep moving.
    @Published private(set) var clock = Date()

    @Published var easee: EaseeProvider? {
        didSet {
            guard meter?.isEqualizer == true else { return }
            reading = nil
            lastContact = nil
            refreshNow()
        }
    }

    private let dependencies: HomeChargingModel.Dependencies
    private let store: HouseMeterStore
    private let logger = AppLog.logger("house-meter")
    private var client: PerificClient?
    private var loopTask: Task<Void, Never>?
    private var generation = 0
    private var lastTodayRead: Date?
    private struct History: Codable {
        let meterID: String
        let from: Date
        let through: Date
        let expiresAt: Date
        let hours: [TibberConsumptionHour]
    }
    private let disk: EnergyCache?
    private var hourlyCache: History?
    private var eraseObserver: (any NSObjectProtocol)?

    /// The meter reports about every ten seconds. Three reads a minute would add nothing the
    /// reader can see, and the cloud's rate limit is not published.
    static let pollInterval: TimeInterval = 30
    /// The day register usually answers today, and only its absence costs a history request.
    static let todayInterval: TimeInterval = 300

    init(preferences: PreferencesStore, dependencies: HomeChargingModel.Dependencies) {
        self.dependencies = dependencies
        self.store = HouseMeterStore(defaults: preferences.d, keychain: preferences.keychain)
        self.meter = store.meter
        disk = preferences.d === UserDefaults.standard ? EnergyCache("perific") : nil
        if let meter, !meter.isEqualizer, let saved = disk?.read(History.self), saved.meterID == meter.id {
            hourlyCache = saved
        }
        if meter != nil { link = .connecting }
        eraseObserver = NotificationCenter.default.addObserver(
            forName: .homeChargingDataErased, object: nil, queue: .main
        ) { [weak self] _ in
            Task { @MainActor in self?.storeWasErased() }
        }
    }

    var isConnected: Bool { meter != nil }
    var hasSavedCredentials: Bool { store.hasCredentials }
    func savedUsername() -> String? { ((try? store.login()) ?? nil)?.username }

    /// What the card and the settings readout show right now.
    func presentation(carKw: Double?) -> HouseMeterPresentation {
        HouseMeterPresentation.make(reading: reading, span: today, carKw: carKw, now: max(clock, dependencies.now()))
    }

    // MARK: Setup

    /// Signs in and lists the meters on the account. The login is saved only once it works.
    func connect(credentials: DirectChargerCredentials) async throws -> [HouseMeter] {
        guard credentials.isComplete else { throw DirectChargerError.unauthorized }
        let (session, meters) = try await openSession(credentials)
        try store.saveLogin(.session(session))
        return meters
    }

    func select(_ meter: HouseMeter) {
        stop()
        store.meter = meter
        self.meter = meter
        reading = nil
        today = nil
        lastContact = nil
        lastTodayRead = nil
        hourlyCache = nil
        disk?.clear()
        client = nil
        link = .connecting
        start()
    }

    /// A new login for the chosen meter, for an account whose password changed.
    func replaceCredentials(_ credentials: DirectChargerCredentials) async throws {
        guard let meter, credentials.isComplete else { return }
        let (session, meters) = try await openSession(credentials)
        guard meter == self.meter else { return }
        guard meters.contains(where: { $0.id == meter.id }) else { throw DirectChargerError.forbidden }
        try store.saveLogin(.session(session))
        client = nil
        stop()
        link = .connecting
        start()
    }

    private func openSession(_ credentials: DirectChargerCredentials) async throws -> (VendorSession, [HouseMeter]) {
        let session = try await PerificClient.openSession(credentials, transport: dependencies.transport, now: dependencies.now)
        let meters = try await PerificClient(session: session, transport: dependencies.transport, now: dependencies.now).meters()
        try Task.checkCancellation()
        return (session, meters)
    }

    /// Throws and stays connected when the token cannot be deleted.
    func disconnect() throws {
        if meter?.isEqualizer == true {
            store.meter = nil
        } else {
            try store.eraseAll()
        }
        forgetMeter()
    }

    func forgetMeter() {
        stop()
        meter = nil
        reading = nil
        today = nil
        lastContact = nil
        lastTodayRead = nil
        hourlyCache = nil
        disk?.clear()
        client = nil
        link = .notConfigured
    }

    private func storeWasErased() {
        guard store.meter == nil else { return }
        forgetMeter()
    }

    // MARK: Lifecycle

    func start() {
        guard meter != nil, loopTask == nil else { return }
        generation &+= 1
        let current = generation
        loopTask = Task { [weak self] in await self?.run(generation: current) }
    }

    func stop() {
        generation &+= 1
        loopTask?.cancel()
        loopTask = nil
        if meter != nil, link != .unauthorized { link = .reconnecting }
    }

    /// Restarts the loop so the next read happens now.
    func refreshNow() {
        guard meter != nil else { return }
        stop()
        start()
    }

    // MARK: Loop

    private func run(generation current: Int) async {
        var backoff: TimeInterval = 2
        while !Task.isCancelled, current == generation {
            guard let meter else {
                link = .notConfigured
                return
            }
            do {
                if link != .live { link = .connecting }
                if meter.isEqualizer {
                    guard let easee else {
                        link = .unauthorized
                        return
                    }
                    let fresh = try await easee.equalizerReading(id: meter.id)
                    guard current == generation, !Task.isCancelled else { return }
                    clock = dependencies.now()
                    reading = fresh
                    lastContact = clock
                    link = .live
                } else {
                    guard let client = try await readyClient() else {
                        if current == generation { link = .unauthorized }
                        return
                    }
                    guard current == generation else { return }
                    try await read(client: client, meter: meter)
                }
                backoff = 2
                try await dependencies.wait(Self.pollInterval)
            } catch DirectChargerError.unauthorized {
                guard current == generation else { return }
                link = .unauthorized
                return
            } catch is CancellationError {
                return
            } catch let error as DirectChargerError {
                guard current == generation else { return }
                link = lastContact == nil ? .unreachable(error.localizedDescription) : .reconnecting
                logger.notice("House meter unavailable: kind=\(error.logKind, privacy: .public) transient=\(error.isTransient, privacy: .public) details: \(String(describing: error), privacy: .private)")
                if case .rateLimited(let retryAfter) = error {
                    let delay = retryAfter.flatMap { $0.isFinite && $0 > 0 ? $0 : nil } ?? Self.pollInterval
                    backoff = max(backoff, min(delay, 86_400))
                }
            } catch {
                guard current == generation else { return }
                link = .reconnecting
            }
            guard !Task.isCancelled, current == generation else { return }
            try? await dependencies.wait(backoff)
            backoff = min(backoff * 2, 300)
        }
    }

    private func read(client: PerificClient, meter: HouseMeter) async throws {
        let now = dependencies.now()
        let fresh = try await client.latest(meterID: meter.id)
        try Task.checkCancellation()
        clock = now
        guard let fresh else {
            link = .meterMissing
            return
        }
        reading = fresh
        lastContact = now
        link = .live
        // The day packet makes today's figure free: it is the register at local midnight. Only a
        // meter without one, such as on its first day, falls back to the history.
        if let measured = HouseMeterHistory.today(fresh, in: meter.timeZone) {
            today = measured
            return
        }
        if lastTodayRead == nil || now.timeIntervalSince(lastTodayRead ?? now) >= Self.todayInterval {
            lastTodayRead = now
            await refreshToday(client: client, meter: meter, now: now)
        }
    }

    /// Today's import from the history, for a meter whose day packet is missing. A failure here
    /// leaves yesterday's figure for the next read and does not fail the live reading.
    private func refreshToday(client: PerificClient, meter: HouseMeter, now: Date) async {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = meter.timeZone
        let midnight = calendar.startOfDay(for: now)
        guard let points = try? await client.registers(meterID: meter.id, timeZone: meter.timeZone,
                                                       from: midnight.addingTimeInterval(-120), to: now),
              !Task.isCancelled else { return }
        today = HouseMeterHistory.span(points)
    }

    /// The client for the saved login, or `nil` when there is none. A login an earlier version saved
    /// is a password: it is exchanged for a token once, and the token takes its place.
    private func readyClient() async throws -> PerificClient? {
        if let client { return client }
        guard let login = (try? store.login()) ?? nil else { return nil }
        let session: VendorSession
        switch login {
        case .session(let saved):
            session = saved
        case .password(let credentials):
            guard credentials.isComplete else { return nil }
            session = try await PerificClient.openSession(credentials, transport: dependencies.transport, now: dependencies.now)
            try Task.checkCancellation()
            do {
                try store.replaceLogin(login, with: .session(session))
            } catch let error as KeychainError {
                logger.error("Perific token could not replace the saved password: \(String(describing: error), privacy: .private)")
            }
        }
        let ready = PerificClient(session: session, transport: dependencies.transport, now: dependencies.now)
        client = ready
        return ready
    }

    // MARK: History

    /// Whole-house hourly import for `[from, to]`, or `nil` when no meter is connected or Perific does
    /// not answer. Completed hours never change, so one answer is reused until the next hour has had
    /// time to be published.
    func hourlyImport(from: Date, to: Date) async -> [TibberConsumptionHour]? {
        guard let meter, !meter.isEqualizer else { return nil }
        let requestGeneration = generation
        guard let client = (try? await readyClient()) ?? nil else { return nil }
        let now = dependencies.now()
        let end = min(to, now)
        guard end > from else { return [] }
        let previous = hourlyCache
        if let previous, previous.from <= from, now < previous.expiresAt,
           previous.through >= end || previous.through >= meterHourStart(now, meter: meter) {
            return previous.hours.filter { $0.end > from && $0.start < end }
        }
        let overlap = previous.flatMap { $0.from <= from ? $0.hours.last?.end : nil }
        let start = max(from, (overlap ?? from).addingTimeInterval(-3600))
        guard let points = try? await client.hourlyRegisters(
            meterID: meter.id, timeZone: meter.timeZone, from: start, to: end
        ), !Task.isCancelled, generation == requestGeneration, self.meter?.id == meter.id else { return nil }
        let fresh = HouseMeterHistory.hourlyImport(points).filter { $0.end <= end }
        let prior = hourlyCache
        let retain = prior.map { $0.through >= from && $0.from <= end } ?? false
        let oldest = now.addingTimeInterval(-64 * 86400)
        var merged = [Date: TibberConsumptionHour]()
        if retain {
            for hour in prior?.hours ?? [] where hour.end > oldest { merged[hour.start] = hour }
        }
        for hour in fresh { merged[hour.start] = hour }
        let hours = merged.values.sorted { $0.start < $1.start }
        if !fresh.isEmpty {
            let history = History(meterID: meter.id, from: max(oldest, retain ? min(prior?.from ?? from, from) : from),
                                  through: retain ? max(prior?.through ?? end, end) : end,
                                  expiresAt: Self.hourlyCacheExpiry(after: now, in: meter.timeZone), hours: hours)
            hourlyCache = history
            if let disk {
                await Task.detached(priority: .utility) { disk.write(history) }.value
                // A meter change or an erase during the write must not leave the old hours on disk.
                if generation != requestGeneration {
                    disk.clear()
                    return nil
                }
            }
        }
        return hours.filter { $0.end > from && $0.start < end }
    }

    private func meterHourStart(_ now: Date, meter: HouseMeter) -> Date {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = meter.timeZone
        return calendar.dateInterval(of: .hour, for: now)?.start ?? now
    }

    /// When an answer read at `date` stops being useful: the next hour boundary plus two minutes
    /// for the cloud to publish the first minute of the new hour. Expiring at the boundary itself
    /// would reuse an answer that cannot yet hold the hour that just ended.
    static func hourlyCacheExpiry(after date: Date, in timeZone: TimeZone) -> Date {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = timeZone
        guard let hour = calendar.dateInterval(of: .hour, for: date) else { return date.addingTimeInterval(60) }
        return hour.end.addingTimeInterval(120)
    }
}
