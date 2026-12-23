import AppKit
import Foundation
import OSLog
import SwiftUI
@testable import HisingenDomain
@testable import HisingenSupport

/// What the plan sensor is called for a charger. The Home Assistant component builds the same
/// name from the same rule, so neither side has to ask the other.
enum HomeChargingPlanEntity {
    static func id(chargerID: String) -> String {
        "sensor.hisingen_home_charging_plan_\(slug(chargerID))"
    }

    static func slug(_ text: String) -> String {
        var result = ""
        for scalar in text.lowercased().unicodeScalars {
            let isAlphanumeric = (scalar.value >= 97 && scalar.value <= 122) || (scalar.value >= 48 && scalar.value <= 57)
            if isAlphanumeric { result.unicodeScalars.append(scalar) } else if !result.hasSuffix("_") { result.append("_") }
        }
        return result.trimmingCharacters(in: CharacterSet(charactersIn: "_"))
    }
}

enum HomeChargingPlanError: Error, Equatable, LocalizedError {
    case notPaired
    case componentNotInstalled
    case rejected(String)
    case unreachable
    /// Plans run inside Home Assistant; a charger read straight from its vendor has none.
    case needsHomeAssistant

    var errorDescription: String? {
        switch self {
        case .notPaired: return L10n.text("No charger is paired.")
        case .componentNotInstalled:
            return L10n.text("The Hisingen component is not installed in Home Assistant, so it cannot run a plan.")
        case .rejected(let message): return message
        case .unreachable: return L10n.text("Home Assistant could not be reached.")
        case .needsHomeAssistant:
            return L10n.text("Plans run inside Home Assistant. This charger is connected directly, so it offers status, Charge now, Pause and history.")
        }
    }
}

/// What one charger reported the last time it was read. Kept for the chargers that do not hold the
/// live connection, so a second charger shows its own state (aged by `lastContact`) instead of
/// disappearing or borrowing the first one's readings.
struct HomeChargingChargerSnapshot: Equatable, Sendable {
    var link: HomeChargingModel.Link
    var telemetry: HomeChargerTelemetry
    var lastContact: Date?
    var planStatus: HomeChargingPlanStatus?
    var sessionPeakKw: Double?
}

/// The optional Home Charging integration: a live connection to the reader's Home Assistant, one
/// or two paired chargers, commands acknowledged by the charger, the plan Home Assistant runs, and
/// the charger's sessions flowing into charging history.
///
/// Nothing here is required. With no pairing the model is inert, and when Home Assistant cannot be
/// reached the rest of the app keeps working from the vehicle's own data.
@MainActor
final class HomeChargingModel: ObservableObject {
    typealias Link = HomeChargingLink

    enum SyncState: Equatable {
        case idle
        case running
        case finished(HomeSessionSync.Summary)
        case failed(String)
    }

    @MainActor
    struct Dependencies {
        var transport: any HomeAssistantTransport = URLSessionHomeAssistantTransport()
        /// `nil` runs on polling alone, which is also what happens when the WebSocket cannot be opened.
        var socketConnector: (any HomeAssistantSocketConnecting)? = URLSessionSocketConnector()
        /// `nil` leaves Tibber's live stream off, which is also what happens when it cannot be opened.
        var tibberSocketConnector: (any TibberSocketConnecting)? = URLSessionTibberSocketConnector()
        var now: @Sendable () -> Date = { Date() }
        var wait: AsyncTimerLoop.Wait = AsyncTimerLoop.realWait
        var spotPrices: @Sendable (ElspotZone) async -> [ElectricityPricePoint] = { zone in
            await ElectricityPriceService.shared.cachedPoints(for: zone)
        }
        var timerPrices: @Sendable (ElspotZone) async -> [ElectricityPricePoint] = { zone in
            await PlannerPriceProvider.shared.prices(for: zone)
        }
        var observesWake = true
    }

    // MARK: Published state

    /// Every charger this install has paired, in the order they were added. One of them is the
    /// live connection; the others keep their last-known reading.
    @Published private(set) var pairings: [HomeChargingPairing] = []
    /// The last-known reading of chargers that are not the live one, so a second charger is still
    /// visible (with its age) while the first holds the connection.
    @Published private(set) var lastKnown: [String: HomeChargingChargerSnapshot] = [:]
    @Published private(set) var pairing: HomeChargingPairing?
    @Published private(set) var link: Link = .notConfigured
    @Published private(set) var telemetry = HomeChargerTelemetry() {
        didSet { if let pairing { noteFaults(telemetry, pairing: pairing) } }
    }
    /// Read from the store on first use; kept by `noteFaults`.
    @Published var faultLog = ChargerFaultLog()
    var drawnPhases: [String: (phases: [Int], at: Date)] = [:]
    /// Bumped when the saved timer hours change, so the drift row reads again.
    @Published var timerIntentRevision = 0
    @Published private(set) var lastContact: Date?
    @Published private(set) var command = HomeChargerCommandTracker()
    /// True when the last failed command broke off without an answer, so the charger may still act on it.
    private(set) var lastCommandMayHaveArrived = false
    @Published var planStatus: HomeChargingPlanStatus?
    @Published var planRecord: HomeChargingPlanRecord?
    @Published private(set) var capabilities = HomeChargingCapabilities()
    @Published var componentInstalled: Bool?
    /// Mapped entities the last read did not find: renamed or removed in Home Assistant.
    @Published private(set) var missingEntities: [String] = []
    /// Solar charging as the Home Assistant component reports it. Read only.
    @Published private(set) var solarStatus: HomeSolarStatus?
    @Published private(set) var syncState: SyncState = .idle
    /// The Tibber home that prices sessions, when the reader connected one.
    @Published private(set) var tibberHome: TibberHome?
    /// Why Tibber's prices could not be read on the last import, or `nil`.
    @Published private(set) var tibberProblem: String?
    /// What the grid company charges per kWh on top of Tibber's all-in price, for the planner, for the
    /// house-load costs and for sessions whose charger has no fee of its own.
    @Published private(set) var gridTariff: GridTariff = .none
    private var consumptionCache: (homeID: String, from: Date, fetchedAt: Date, hours: [TibberConsumptionHour])?
    private var productionCache: (homeID: String, from: Date, fetchedAt: Date, hours: [TibberProductionHour])?
    /// The last answer about household demand, kept even when there was none: the planner asks every
    /// minute, and a service that is down should not be asked that often.
    var plannerPeaks: (rule: MonthlyDemandPeaks.Rule, askedAt: Date, peaks: MonthlyDemandPeaks?)?
    @Published private(set) var lastNexBlueImport: HomeSessionSync.ImportReceipt?
    /// Bumped whenever a sync changed history, so the charging card reloads its sessions.
    @Published private(set) var historyRevision = 0
    @Published private var liveSessionPrices: SessionPriceSeries?
    /// Advances once a minute while connected so ages ("updated 14 min ago") and staleness keep
    /// moving. It is published, so a finer tick would redraw every observing view for no change on
    /// screen; the 15-second task still feeds the command observer the real time.
    @Published private(set) var clock = Date()

    /// Called with the provider's name when it refuses the saved login. Polling stops there and
    /// imports with it, which nothing on screen shows unless the charging card is open.
    var onSavedLoginRejected: ((String) -> Void)?
    private var savedLoginRejectionReported = false

    // MARK: Internals

    /// The optional Perific house meter. It lives beside the charger, not inside the pairing: it reads
    /// the whole house and needs no charger, no vehicle and no Home Assistant.
    let houseMeter: HouseMeterModel
    /// Tibber's live stream, when the connected home has a Pulse (or Watty) reader paired. It reads
    /// the house the Perific meter would, and the production a grid meter cannot see.
    let tibberLive: TibberLiveModel
    private let tibberSignIn = TibberSignIn()

    let preferences: PreferencesStore
    let database: VehicleDatabase
    let dependencies: Dependencies
    private(set) var store: HomeChargingStore
    private let logger = AppLog.logger("home-charging")

    private(set) var table: [String: HAEntityState] = [:]
    var client: HomeAssistantClient?
    private var directProvider: (any DirectChargerProvider)? {
        didSet {
            let provider = directProvider as? EaseeProvider
            if provider?.session !== houseMeter.easee?.session { houseMeter.easee = provider }
        }
    }
    private var easeeValues: [Int: String] = [:]
    private var easeeReadAt = Date.distantPast
    private var easeeChanges: [Int: Date] = [:]
    private var easeeStreaming = false
    private var secondaryDirectProviders: [String: any DirectChargerProvider] = [:]
    private let historyWriteQueue = DispatchQueue(label: "io.kheirallah.hisingen.home-charging.history", qos: .utility)
    private var socket: HomeAssistantSocket?
    private var loopTask: Task<Void, Never>?
    private var eventTask: Task<Void, Never>?
    private var clockTask: Task<Void, Never>?
    private var pollSleeper: Task<Void, Never>?
    private var syncTask: Task<Void, Never>?
    /// Reads the chargers that are not the live connection, so a second charger keeps its own
    /// state visible. It never opens a socket and never commands anything.
    private var secondaryPollTask: Task<Void, Never>?
    private var generation = 0
    private var sessionPeakKw: Double?
    private var liveChargingCost = LiveChargingCost()
    private var liveCostPairing: String?
    private var livePriceSettings: LivePriceSettings?
    private var livePriceTask: Task<Void, Never>?
    private var lastLivePriceAttempt: Date?

    private struct LivePriceSettings: Equatable {
        let home: TibberHome?
        let policy: ElectricityRatePolicy
        let spotZone: ElspotZone?
        let tariff: GridTariff
    }
    private var lastSyncAt: Date?
    private var syncInFlight = false
    private let nexBlueRefreshQueue = SerialAsyncQueue()
    private let easeeGrantQueue = SerialAsyncQueue()
    private var unsavedEaseeLogin: (replacing: VendorLogin, login: VendorLogin)?
    private var timerWriteInFlight = false
    private(set) var pairingRevision = 0
    private var wakeObserver: (any NSObjectProtocol)?
    private var sleepObserver: (any NSObjectProtocol)?
    private var eraseObserver: (any NSObjectProtocol)?

    static let pollInterval: TimeInterval = 60
    static let pendingPollInterval: TimeInterval = 10
    static let syncInterval: TimeInterval = 30 * 60

    init(preferences: PreferencesStore, database: VehicleDatabase, dependencies: Dependencies = Dependencies()) {
        self.preferences = preferences
        self.database = database
        self.dependencies = dependencies
        self.houseMeter = HouseMeterModel(preferences: preferences, dependencies: dependencies)
        self.tibberLive = TibberLiveModel(preferences: preferences, dependencies: dependencies)
        self.store = HomeChargingStore(defaults: preferences.d, keychain: preferences.keychain)
        self.faultLog = store.faultLog
        self.pairings = store.pairings
        self.pairing = self.pairings.first
        self.planRecord = self.pairings.first.flatMap { store.planRecord(for: $0) }
        self.tibberHome = store.tibberHome
        // A flat network fee saved by an earlier version becomes a flat tariff, once.
        if let saved = store.gridTariff {
            self.gridTariff = saved
        } else if store.tibberNetworkFeeOrePerKwh > 0 {
            let migrated = GridTariff.flat(orePerKwh: store.tibberNetworkFeeOrePerKwh)
            store.gridTariff = migrated
            self.gridTariff = migrated
        }
        self.lastNexBlueImport = store.nexBlueImport.flatMap { receipt in
            guard store.pairing?.source == .nexBlue, store.pairing?.chargerID == receipt.chargerID,
                  store.pairing?.vin == receipt.vin else { return nil }
            return receipt
        }
        if pairing != nil { link = .connecting }
        if tibberHome != nil { tibberLive.start() }
        eraseObserver = NotificationCenter.default.addObserver(
            forName: .homeChargingDataErased, object: nil, queue: .main
        ) { [weak self] _ in
            Task { @MainActor in self?.storeWasErased() }
        }
    }

    /// Settings erased the stored pairing (and perhaps the token) underneath a running model.
    private func storeWasErased() {
        guard store.pairing == nil else { return }
        stop()
        pairingRevision &+= 1
        tibberHome = store.tibberHome
        tibberLive.reset()
        pairings = store.pairings
        lastKnown = [:]
        liveCostPairing = nil
        liveChargingCost = LiveChargingCost()
        pairing = nil
        lastNexBlueImport = nil
        syncState = .idle
        planStatus = nil
        planRecord = nil
        telemetry = HomeChargerTelemetry()
        table = [:]
        link = .notConfigured
    }

    var isConfigured: Bool { pairing != nil }

    /// Whether the reader is signed in to the paired charger's service: the stored token for Home
    /// Assistant, the stored account login for a charger Hisingen talks to directly. A login the
    /// service has since rejected still counts, because the card then says so and where to fix it.
    var isSignedIn: Bool {
        guard let pairing else { return false }
        return pairing.source.isDirect ? store.hasCredentials(for: pairing.source) : store.hasToken
    }
    var hasToken: Bool { store.hasToken }
    var savedAddress: String? { store.address }

    /// The stored token, read only when the reader reconnects without typing a new one.
    func savedToken() -> String? { (try? store.token()) ?? nil }

    // MARK: - Lifecycle

    func start() {
        guard pairing != nil, loopTask == nil else { return }
        installWakeObserver()
        launchLoop()
        launchSecondaryPolls()
    }

    func stop() {
        if let pairing { publishSnapshot(for: pairing) }
        generation &+= 1
        invalidateLiveSessionPrices()
        secondaryPollTask?.cancel(); secondaryPollTask = nil
        loopTask?.cancel(); loopTask = nil
        eventTask?.cancel(); eventTask = nil
        easeeStreaming = false
        clockTask?.cancel(); clockTask = nil
        pollSleeper?.cancel(); pollSleeper = nil
        syncTask?.cancel(); syncTask = nil
        if let socket { Task { await socket.close() } }
        socket = nil
        client = nil
        directProvider = nil
        secondaryDirectProviders.removeAll()
        if let wakeObserver { NSWorkspace.shared.notificationCenter.removeObserver(wakeObserver) }
        wakeObserver = nil
        if let sleepObserver { NSWorkspace.shared.notificationCenter.removeObserver(sleepObserver) }
        sleepObserver = nil
        link = pairing == nil ? .notConfigured : .reconnecting
    }

    /// Reconnects from scratch and re-reads every reading: after the Mac wakes, and whenever the
    /// reader asks. The readings on screen keep their own timestamps until fresh ones arrive.
    func refreshNow() {
        guard pairing != nil else { return }
        if pairing?.source == .nexBlue { link = .reconnecting }
        generation &+= 1
        invalidateLiveSessionPrices()
        loopTask?.cancel(); loopTask = nil
        eventTask?.cancel(); eventTask = nil
        easeeStreaming = false
        pollSleeper?.cancel(); pollSleeper = nil
        if let socket { Task { await socket.close() } }
        socket = nil
        launchLoop()
        launchSecondaryPolls()
    }

    /// Nothing reads the clock, the sockets or the other chargers while the Mac sleeps.
    /// `refreshNow()` relaunches all of it when the Mac wakes.
    func suspendForSleep() {
        generation &+= 1
        clockTask?.cancel(); clockTask = nil
        loopTask?.cancel(); loopTask = nil
        eventTask?.cancel(); eventTask = nil
        easeeStreaming = false
        pollSleeper?.cancel(); pollSleeper = nil
        secondaryPollTask?.cancel(); secondaryPollTask = nil
        if let socket { Task { await socket.close() } }
        socket = nil
    }

    private func installWakeObserver() {
        guard dependencies.observesWake, wakeObserver == nil else { return }
        wakeObserver = NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.didWakeNotification, object: nil, queue: .main
        ) { [weak self] _ in
            Task { @MainActor in self?.refreshNow() }
        }
        sleepObserver = NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.willSleepNotification, object: nil, queue: .main
        ) { [weak self] _ in
            Task { @MainActor in self?.suspendForSleep() }
        }
    }

    private func launchLoop() {
        let current = generation
        if link == .notConfigured { link = .connecting }
        clockTask?.cancel()
        clockTask = Task { [weak self] in
            while !Task.isCancelled {
                try? await self?.dependencies.wait(15)
                guard let self, !Task.isCancelled else { return }
                self.tick()
            }
        }
        loopTask = Task { [weak self] in await self?.runLoop(generation: current) }
    }

    private func tick() {
        let now = dependencies.now()
        if Int(now.timeIntervalSince1970 / 60) != Int(clock.timeIntervalSince1970 / 60) { clock = now }
        command.observe(telemetry, now: now)
    }

    // MARK: - Connection loop

    private func runLoop(generation current: Int) async {
        if let pairing, pairing.source.isDirect {
            await runDirectLoop(generation: current, pairing: pairing)
            return
        }
        var backoff: TimeInterval = 2
        while !Task.isCancelled, current == generation {
            guard let pairing, let client = makeClient(for: pairing) else {
                link = pairing == nil ? .notConfigured : .unauthorized
                return
            }
            self.client = client
            do {
                if link != .live { link = .connecting }
                try await refreshStates(client: client, pairing: pairing)
                link = .live
                backoff = 2
                await openSocket(pairing: pairing, generation: current)
                await loadComponentInfo()
                try await poll(generation: current) {
                    try await refreshStates(client: client, pairing: pairing)
                    guard current == generation, !Task.isCancelled else { return }
                    link = .live
                    if socket == nil && !command.isPending { await openSocket(pairing: pairing, generation: current) }
                }
            } catch HomeAssistantError.unauthorized {
                link = .unauthorized
                tick()
                return
            } catch is CancellationError {
                return
            } catch let error as HomeAssistantError {
                link = lastContact == nil ? .unreachable(error.localizedDescription) : .reconnecting
                tick()
                logger.notice("Home Assistant unavailable: kind=\(error.logKind, privacy: .public) transient=\(error.isTransient, privacy: .public) details: \(String(describing: error), privacy: .private)")
            } catch {
                link = .reconnecting
                tick()
            }
            guard !Task.isCancelled, current == generation else { return }
            try? await dependencies.wait(backoff)
            backoff = min(backoff * 2, 60)
        }
    }

    private func poll(generation current: Int, read: () async throws -> Void) async throws {
        while !Task.isCancelled, current == generation {
            if shouldSyncSessions() { syncTask = Task { await syncAndReprice() } }
            let interval: TimeInterval
            if command.isPending {
                interval = Self.pendingPollInterval
            } else if socket != nil || easeeStreaming {
                // WebSocket is live; keep a 5-minute safety-net poll instead of 60s REST fan-out.
                interval = Self.secondaryPollInterval
            } else {
                interval = Self.pollInterval
            }
            await sleepForPoll(interval)
            guard !Task.isCancelled, current == generation else { return }
            try await read()
        }
    }

    private func sleepForPoll(_ interval: TimeInterval) async {
        let wait = dependencies.wait
        let sleeper = Task<Void, Never> { _ = try? await wait(interval) }
        pollSleeper = sleeper
        await sleeper.value
    }

    func nudgePoll() { pollSleeper?.cancel() }

    /// The loop for a charger read straight from its vendor: one read a minute (every ten seconds
    /// while a command waits), the same freshness and confirmation rules as the Home Assistant path.
    private func runDirectLoop(generation current: Int, pairing: HomeChargingPairing) async {
        var backoff: TimeInterval = 2
        while !Task.isCancelled, current == generation {
            guard let provider = directProvider ?? makeDirectProvider(for: pairing) else {
                link = .unauthorized
                return
            }
            directProvider = provider
            do {
                if link != .live { link = .connecting }
                try await readDirect(provider: provider, pairing: pairing)
                if let easee = provider as? EaseeProvider, dependencies.transport is URLSessionHomeAssistantTransport {
                    startEaseeStream(easee, pairing: pairing, generation: current)
                }
                backoff = 2
                defer {
                    if current == generation {
                        eventTask?.cancel()
                        eventTask = nil
                        easeeStreaming = false
                    }
                }
                try await poll(generation: current) {
                    try await readDirect(provider: provider, pairing: pairing)
                }
            } catch DirectChargerError.unauthorized {
                link = .unauthorized
                tick()
                logger.error("\(pairing.source.providerName, privacy: .public) refused the saved login; polling and imports stop until the reader signs in again")
                if !savedLoginRejectionReported {
                    savedLoginRejectionReported = true
                    onSavedLoginRejected?(pairing.source.providerName)
                }
                return
            } catch is CancellationError {
                return
            } catch let error as DirectChargerError {
                link = lastContact == nil ? .unreachable(error.localizedDescription) : .reconnecting
                tick()
                logger.notice("\(pairing.source.providerName, privacy: .public) unavailable: kind=\(error.logKind, privacy: .public) transient=\(error.isTransient, privacy: .public) details: \(String(describing: error), privacy: .private)")
                if case .rateLimited(let retryAfter) = error {
                    let delay = retryAfter.flatMap { $0.isFinite && $0 > 0 ? $0 : nil } ?? Self.pollInterval
                    backoff = max(backoff, min(delay, 86_400))
                }
            } catch {
                link = .reconnecting
                tick()
            }
            guard !Task.isCancelled, current == generation else { return }
            try? await dependencies.wait(backoff)
            backoff = min(backoff * 2, 120)
        }
    }

    private func startEaseeStream(_ provider: EaseeProvider, pairing: HomeChargingPairing, generation current: Int) {
        eventTask?.cancel()
        eventTask = Task { [weak self] in
            var delay = 2
            while !Task.isCancelled {
                do {
                    let token = try await provider.session.currentToken()
                    try Task.checkCancellation()
                    try await EaseeSignalR.listen(serial: pairing.chargerID, token: token) { [weak self] id, value, stamp in
                        guard let self, self.generation == current, !Task.isCancelled else { return }
                        self.easeeStreaming = true
                        let now = self.dependencies.now()
                        guard stamp > self.easeeReadAt, stamp <= now.addingTimeInterval(60),
                              stamp > self.easeeChanges[id, default: .distantPast] else { return }
                        self.easeeChanges[id] = stamp
                        self.easeeValues[id] = value
                        self.telemetry = EaseeProvider.telemetry(values: self.easeeValues, now: self.easeeReadAt, changes: self.easeeChanges)
                        self.lastContact = now
                        self.clock = now
                        self.trackSessionPeak()
                        self.trackLiveChargingCost(for: pairing, now: now)
                        self.publishSnapshot(for: pairing)
                    }
                } catch {
                    guard !Task.isCancelled, self?.generation == current else { return }
                    if self?.easeeStreaming == true {
                        self?.easeeStreaming = false
                        self?.nudgePoll()
                        delay = 2
                    }
                    try? await Task.sleep(for: .seconds(delay))
                    delay = min(delay * 2, 120)
                }
            }
        }
    }

    private func readDirect(provider: any DirectChargerProvider, pairing: HomeChargingPairing) async throws {
        let now = dependencies.now()
        let fresh: HomeChargerTelemetry
        if let easee = provider as? EaseeProvider {
            var values = try await easee.observations(chargerID: pairing.chargerID)
            try Task.checkCancellation()
            guard now >= easeeReadAt || eventTask == nil else { return }
            if eventTask == nil { easeeChanges.removeAll() }
            easeeChanges = easeeChanges.filter { $0.value > now }
            for id in easeeChanges.keys { values[id] = easeeValues[id] }
            easeeValues = values
            easeeReadAt = now
            fresh = EaseeProvider.telemetry(values: values, now: now, changes: easeeChanges)
        } else {
            fresh = try await provider.telemetry(chargerID: pairing.chargerID, now: now)
        }
        try Task.checkCancellation()
        telemetry = fresh
        lastContact = now
        link = .live
        savedLoginRejectionReported = false
        clock = now
        trackSessionPeak()
        trackLiveChargingCost(for: pairing, now: now)
        command.observe(telemetry, now: now)
        publishSnapshot(for: pairing)
    }

    private func makeDirectProvider(for pairing: HomeChargingPairing) -> (any DirectChargerProvider)? {
        if pairing.source == .nexBlue {
            let store = store
            guard let token = try? store.nexBlueRefreshToken(), !token.isEmpty else { return nil }
            return nexBlueProvider()
        }
        return savedProvider(for: pairing.source)
    }

    /// A provider that signs in from the saved login, or `nil` when none is saved.
    private func savedProvider(for source: ChargerSource) -> (any DirectChargerProvider)? {
        guard let login = (try? store.login(for: source)) ?? nil else { return nil }
        if source == .easee { return easeeProvider() }
        guard case .password(let credentials) = login, credentials.isComplete else { return nil }
        return DirectChargerProviders.make(source, credentials: credentials, transport: dependencies.transport)
    }

    /// An Easee provider that works from whatever login is saved when it needs a token. A password
    /// left by an earlier version is used once and replaced with the refresh token it earns. Grants
    /// run one at a time because each refresh token works once.
    private func easeeProvider() -> EaseeProvider {
        let queue = easeeGrantQueue
        return EaseeProvider(transport: dependencies.transport, now: dependencies.now) { [weak self] transport in
            try await queue.run { [weak self] in
                guard let self else { throw CancellationError() }
                return try await self.easeeGrant(transport: transport)
            }
        }
    }

    private func easeeGrant(transport: any HomeAssistantTransport) async throws -> BearerSession.Token {
        guard let saved = try store.login(for: .easee) else { throw DirectChargerError.unauthorized }
        let current = unsavedEaseeLogin.flatMap { $0.replacing == saved ? $0.login : nil } ?? saved
        let grant = switch current {
        case .session(let session): try await EaseeProvider.refresh(session.token, transport: transport)
        case .password(let credentials): try await EaseeProvider.login(credentials, transport: transport)
        }
        let next = grant.login(username: current.username, otherwise: current)
        do {
            try store.replaceLogin(saved, with: next, for: .easee)
            unsavedEaseeLogin = nil
        } catch is KeychainError {
            // The saved token is spent. Until the Keychain takes the new one it lives here.
            unsavedEaseeLogin = (saved, next)
        }
        return grant.bearer
    }

    /// Signs in with a login the reader just typed and reads the chargers it reaches, saving
    /// nothing. The second value is what belongs in the Keychain once the caller accepts it.
    private func verifyLogin(_ credentials: DirectChargerCredentials, for source: ChargerSource)
    async throws -> (chargers: [DirectChargerSummary], login: VendorLogin) {
        let typed = VendorLogin.password(credentials)
        if source == .easee {
            let grant = try await EaseeProvider.login(credentials, transport: dependencies.transport)
            let provider = EaseeProvider(transport: dependencies.transport, now: dependencies.now, initialToken: grant.bearer) { _ in
                throw DirectChargerError.unauthorized
            }
            let username = credentials.username.trimmingCharacters(in: .whitespaces)
            return (try await provider.chargers(), grant.login(username: username, otherwise: typed))
        }
        guard let provider = DirectChargerProviders.make(source, credentials: credentials, transport: dependencies.transport) else {
            throw DirectChargerError.unauthorized
        }
        return (try await provider.chargers(), typed)
    }

    /// A NexBlue provider that signs in from the saved refresh token, so no password is held.
    private func nexBlueProvider() -> NexBlueProvider {
        let store = store
        let queue = nexBlueRefreshQueue
        return NexBlueProvider(transport: dependencies.transport, now: dependencies.now) { transport in
            // Every provider this model builds shares one stored refresh token, and each grant
            // rotates it. Grants run one after another, each starting from whatever token the
            // previous one stored, so two providers never present the same token.
            try await queue.run {
                guard let previous = try await store.nexBlueRefreshToken() else { throw DirectChargerError.unauthorized }
                let result = try await NexBlueProvider.refresh(previous, transport: transport)
                try await store.updateNexBlueRefreshToken(result.rotatedRefreshToken, previous: previous)
                return result.bearer
            }
        }
    }

    func makeClient(for pairing: HomeChargingPairing) -> HomeAssistantClient? {
        let address = store.address ?? pairing.baseURL
        guard case .success(let url) = HomeAssistantAddress.normalise(address),
              let token = (try? store.token()) ?? nil, !token.isEmpty else { return nil }
        return HomeAssistantClient(baseURL: url, token: token, transport: dependencies.transport)
    }

    private func trackedEntityIDs(_ pairing: HomeChargingPairing) -> [String] {
        pairing.entities.allEntityIDs + [HomeChargingPlanEntity.id(chargerID: pairing.chargerID),
                                          HomeSolarEntity.id(chargerID: pairing.chargerID)]
            + (pairing.energySources?.entityIDs ?? [])
    }

    private func refreshStates(client: HomeAssistantClient, pairing: HomeChargingPairing) async throws {
        let latest = try await fetchStates(client: client, pairing: pairing)
        for id in trackedEntityIDs(pairing) {
            if let state = latest[id] { apply(state) } else { table[id] = nil }
        }
        missingEntities = pairing.entities.allEntityIDs.filter { latest[$0] == nil }
        lastContact = dependencies.now()
        recompute()
    }

    /// One read of a charger's tracked entities, without touching the live connection's table. Used
    /// by the poll that keeps a second charger visible and by the live path itself.
    private func fetchStates(client: HomeAssistantClient,
                             pairing: HomeChargingPairing) async throws -> [String: HAEntityState] {
        let ids = trackedEntityIDs(pairing)
        let fetched = try await withThrowingTaskGroup(of: (String, HAEntityState?).self) { group -> [(String, HAEntityState?)] in
            for id in ids { group.addTask { (id, try await client.state(of: id)) } }
            var all: [(String, HAEntityState?)] = []
            for try await entry in group { all.append(entry) }
            return all
        }
        var latest: [String: HAEntityState] = [:]
        for (id, state) in fetched { if let state { latest[id] = state } }
        return latest
    }

    /// Opens the live socket for the run that asked for it. The handshake and the subscription are
    /// network round trips, and `stop()` or `refreshNow()` can retire the run during either. Each
    /// await is followed by the run's own check, and a socket that outlived its run is closed here:
    /// installing it would replace the newer run's socket, leaking that one, or leave a connection
    /// open after the reader disconnected.
    private func openSocket(pairing: HomeChargingPairing, generation current: Int) async {
        guard let connector = dependencies.socketConnector, client != nil else { return }
        if let previous = socket { socket = nil; await previous.close() }
        guard !Task.isCancelled, current == generation else { return }
        let address = store.address ?? pairing.baseURL
        guard case .success(let url) = HomeAssistantAddress.normalise(address), let token = (try? store.token()) ?? nil else { return }
        guard let opened = try? await HomeAssistantSocket.open(baseURL: url, token: token, connector: connector) else {
            // Polling carries on alone; the socket only makes updates arrive sooner.
            return
        }
        guard !Task.isCancelled, current == generation else { await opened.close(); return }
        let tracked = Set(trackedEntityIDs(pairing))
        guard let stream = try? await opened.stateChanges(entityIDs: tracked) else { await opened.close(); return }
        guard !Task.isCancelled, current == generation else { await opened.close(); return }
        socket = opened
        eventTask?.cancel()
        eventTask = Task { [weak self] in
            for await change in stream {
                guard tracked.contains(change.entityID) else { continue }
                await MainActor.run {
                    guard let self, self.generation == current else { return }
                    if let new = change.newState { self.apply(new) } else { self.table[change.entityID] = nil }
                    self.lastContact = self.dependencies.now()
                    self.recompute()
                }
            }
            await MainActor.run { [weak self] in
                // The socket ended; the poll loop keeps the readings alive and the next
                // reconnect opens a new one. Only this run's own socket is forgotten: a newer run
                // may already have installed its own.
                guard let self, self.socket === opened else { return }
                self.socket = nil
                self.nudgePoll()
            }
        }
    }

    private func apply(_ state: HAEntityState) {
        if let existing = table[state.entityID], let old = existing.freshestTimestamp,
           let new = state.freshestTimestamp, new < old { return }
        table[state.entityID] = state
    }

    private func recompute() {
        guard let pairing else { return }
        let now = dependencies.now()
        clock = now
        telemetry = HomeChargerTelemetry.make(from: table, map: pairing.entities)
        trackSessionPeak()
        trackLiveChargingCost(for: pairing, now: now)
        command.observe(telemetry, now: now)
        if let entity = table[HomeChargingPlanEntity.id(chargerID: pairing.chargerID)] {
            planStatus = HomeChargingPlanStatus(entity: entity)
        } else {
            planStatus = nil
        }
        solarStatus = HomeSolarStatus.updated(
            solarStatus, entity: table[HomeSolarEntity.id(chargerID: pairing.chargerID)], chargerID: pairing.chargerID)
        capabilities = HomeChargingCapabilities.evaluate(
            batterySensor: pairing.entities.vehicleBattery.flatMap { table[$0] },
            configured: pairing.entities.vehicleBattery != nil, now: now)
        let updated = HomeChargingOwnership.updated(planRecord, with: planStatus, now: now)
        if updated != planRecord {
            planRecord = updated
            store.setPlanRecord(updated, for: pairing)
        }
        publishSnapshot(for: pairing)
    }

    private func trackSessionPeak() {
        guard let status = telemetry.status?.value else { return }
        switch status {
        case .charging:
            if let power = telemetry.powerKw?.value {
                sessionPeakKw = max(sessionPeakKw ?? 0, power)
                recordChargerPower(power, at: telemetry.powerKw?.timestamp)
            }
        case .unplugged, .finished:
            sessionPeakKw = nil
        default:
            break
        }
    }

    private func livePriceSettings(for target: HomeChargingPairing) -> LivePriceSettings {
        let policy = preferences.electricityRatePolicy
        let home = store.tibberHome
        let canUseSwedishSpot = home == nil || home?.currency?.uppercased() == "SEK"
        let zone: ElspotZone? = canUseSwedishSpot && policy.isAutomatic && preferences.marketCountry.offersMarketPricing
            ? preferences.electricityPriceZone : nil
        let fee = target.networkFeeOrePerKwh
        return LivePriceSettings(home: home, policy: policy, spotZone: zone,
                                 tariff: fee > 0 ? .flat(orePerKwh: fee) : gridTariff)
    }

    private func invalidateLiveSessionPrices() {
        livePriceTask?.cancel()
        livePriceTask = nil
        liveSessionPrices = nil
        lastLivePriceAttempt = nil
    }

    private func trackLiveChargingCost(for target: HomeChargingPairing, now: Date) {
        if liveCostPairing != target.identity {
            liveCostPairing = target.identity
            liveChargingCost = LiveChargingCost()
            invalidateLiveSessionPrices()
        }
        let sessionID = liveChargingCost.sessionID
        liveChargingCost.observe(telemetry, now: now)
        let settings = livePriceSettings(for: target)
        if settings != livePriceSettings || sessionID != liveChargingCost.sessionID {
            invalidateLiveSessionPrices()
            livePriceSettings = settings
        }
        guard settings.home != nil || settings.spotZone != nil,
              let start = liveChargingCost.priceStart, start < now, now.timeIntervalSince(start) <= 48 * 3_600,
              livePriceTask == nil,
              lastLivePriceAttempt.map({ now.timeIntervalSince($0) >= 5 * 60 }) ?? true else { return }
        let requestedSession = liveChargingCost.sessionID
        let end = now.addingTimeInterval(15 * 60)
        lastLivePriceAttempt = now
        livePriceTask = Task { [weak self] in
            guard let self else { return }
            var series = await self.sessionPriceSeries(from: start, to: end)
            if series?.currency == nil, let zone = settings.spotZone, !Task.isCancelled {
                let points = await self.dependencies.spotPrices(zone)
                if var spot = SessionPriceSeries.spot(points, policy: settings.policy, from: start, to: end) {
                    spot.slots = spot.slots.map { slot in
                        var adjusted = slot
                        adjusted.pricePerKwh += settings.tariff.averageFeePerKwh(from: slot.start, to: slot.end)
                        return adjusted
                    }
                    series = spot
                }
            }
            guard !Task.isCancelled, self.pairing?.identity == target.identity,
                  self.liveChargingCost.sessionID == requestedSession else { return }
            self.livePriceTask = nil
            guard self.livePriceSettings(for: target) == settings, let series, series.currency != nil else { return }
            self.liveSessionPrices = series
        }
    }

    private func liveCostEstimate(for target: HomeChargingPairing) -> LiveChargingCost.Estimate? {
        guard liveCostPairing == target.identity, pairing?.identity == target.identity, link == .live else { return nil }
        let settings = livePriceSettings(for: target)
        let prices = settings == livePriceSettings ? liveSessionPrices : nil
        let fixed = settings.home == nil && !settings.policy.isAutomatic && !preferences.nightTariffEnabled
            ? preferences.electricityPricePerKwh : nil
        return liveChargingCost.estimate(prices: prices, fixedRate: fixed, fixedCurrency: preferences.currencySymbol)
    }

    /// Keeps what the charger itself reported, beside the car's own series, so the two can be
    /// laid over each other. Only a reading the charger timestamped, for a car this charger is
    /// paired to, and no more than once a minute.
    private func recordChargerPower(_ kilowatts: Double, at timestamp: Date?) {
        guard preferences.storeChargingHistory, let vin = pairing?.vin, !vin.isEmpty, let timestamp else { return }
        let db = database
        historyWriteQueue.async {
            db.history.recordChargerPower(vin: vin, kilowatts: kilowatts, timestamp: timestamp)
        }
    }

    // MARK: - More than one charger

    /// Reads the chargers that are not the live connection every few minutes. One connection keeps
    /// the sockets, the plan and the command feedback; the others stay visible with their own
    /// readings and their age, without a second stream of network traffic.
    static let secondaryPollInterval: TimeInterval = 5 * 60

    private func launchSecondaryPolls() {
        secondaryPollTask?.cancel()
        guard pairings.count > 1 else { secondaryPollTask = nil; return }
        secondaryPollTask = Task { [weak self] in
            while !Task.isCancelled {
                guard let self, !Task.isCancelled else { return }
                await self.pollOtherChargers()
                do { try await self.dependencies.wait(Self.secondaryPollInterval) } catch { return }
            }
        }
    }

    func pollOtherChargers() async {
        for candidate in pairings where candidate.identity != pairing?.identity {
            if let snapshot = try? await readSnapshot(for: candidate) {
                lastKnown[candidate.identity] = snapshot
            }
        }
    }

    private func readSnapshot(for candidate: HomeChargingPairing) async throws -> HomeChargingChargerSnapshot {
        let now = dependencies.now()
        if candidate.source.isDirect {
            let provider: any DirectChargerProvider
            if let cached = secondaryDirectProviders[candidate.identity] {
                provider = cached
            } else {
                guard let created = makeDirectProvider(for: candidate) else { throw DirectChargerError.unauthorized }
                secondaryDirectProviders[candidate.identity] = created
                provider = created
            }
            let telemetry = try await provider.telemetry(chargerID: candidate.chargerID, now: now)
            noteFaults(telemetry, pairing: candidate)
            return HomeChargingChargerSnapshot(
                link: .live, telemetry: telemetry, lastContact: now, planStatus: nil, sessionPeakKw: nil)
        }
        guard let client = makeClient(for: candidate) else { throw HomeAssistantError.unauthorized }
        let states = try await fetchStates(client: client, pairing: candidate)
        let telemetry = HomeChargerTelemetry.make(from: states, map: candidate.entities)
        noteFaults(telemetry, pairing: candidate)
        let plan = states[HomeChargingPlanEntity.id(chargerID: candidate.chargerID)]
            .flatMap { HomeChargingPlanStatus(entity: $0) }
        return HomeChargingChargerSnapshot(
            link: .live, telemetry: telemetry, lastContact: now, planStatus: plan, sessionPeakKw: nil)
    }

    /// Keeps the snapshot of the live charger current, so switching away and back does not lose its
    /// last reading.
    private func publishSnapshot(for active: HomeChargingPairing) {
        guard pairings.count > 1 else { return }
        lastKnown[active.identity] = HomeChargingChargerSnapshot(
            link: link, telemetry: telemetry, lastContact: lastContact,
            planStatus: planStatus, sessionPeakKw: sessionPeakKw)
    }

    /// What one charger last reported. The live charger answers from its published state; every
    /// other from the snapshot taken when it was last read.
    func snapshot(for target: HomeChargingPairing) -> HomeChargingChargerSnapshot? {
        if pairing?.identity == target.identity {
            return HomeChargingChargerSnapshot(
                link: link, telemetry: telemetry, lastContact: lastContact,
                planStatus: planStatus, sessionPeakKw: sessionPeakKw)
        }
        return lastKnown[target.identity]
    }

    func telemetry(for target: HomeChargingPairing) -> HomeChargerTelemetry {
        snapshot(for: target)?.telemetry ?? HomeChargerTelemetry()
    }

    func link(for target: HomeChargingPairing) -> Link {
        snapshot(for: target)?.link ?? .connecting
    }

    func lastContact(for target: HomeChargingPairing) -> Date? {
        snapshot(for: target)?.lastContact
    }

    func planStatus(for target: HomeChargingPairing) -> HomeChargingPlanStatus? {
        snapshot(for: target)?.planStatus
    }

    /// Which charger holds the live connection. Switching stops the old loop, publishes its last
    /// reading and connects the chosen one; a charger with no saved login stays unselected.
    @discardableResult
    func selectCharger(identity: String) -> Bool {
        guard let target = pairings.first(where: { $0.identity == identity }) else { return false }
        guard pairing?.identity != target.identity else { return true }
        stop()
        pairingRevision &+= 1
        pairing = target
        planRecord = store.planRecord(for: target)
        table = [:]
        telemetry = HomeChargerTelemetry()
        lastContact = nil
        planStatus = nil
        sessionPeakKw = nil
        if let known = lastKnown[target.identity] {
            telemetry = known.telemetry
            lastContact = known.lastContact
            planStatus = known.planStatus
            sessionPeakKw = known.sessionPeakKw
        }
        command = HomeChargerCommandTracker()
        link = .connecting
        lastSyncAt = nil
        syncState = .idle
        start()
        return true
    }

    /// Forgets one charger, keeping the others. The live connection moves to the next charger.
    func unpair(identity: String) {
        guard pairings.contains(where: { $0.identity == identity }) else { return }
        let wasLive = pairing?.identity == identity
        if wasLive { stop() }
        pairingRevision &+= 1
        store.removePairing(identity: identity)
        faultLog = store.faultLog
        pairings = store.pairings
        lastKnown.removeValue(forKey: identity)
        lastNexBlueImport = nil
        syncState = .idle
        guard wasLive else { return }
        pairing = nil
        planRecord = nil
        planStatus = nil
        telemetry = HomeChargerTelemetry()
        table = [:]
        lastContact = nil
        if let next = pairings.first {
            _ = selectCharger(identity: next.identity)
        } else {
            link = .notConfigured
        }
    }

    /// Whether a charger paired to this vehicle belongs on its card, and which one. A charger at
    /// the vehicle's saved location wins; otherwise the live one; otherwise the first that could
    /// show for the car.
    func chargingPairing(for state: VehicleState) -> HomeChargingPairing? {
        guard isSignedIn else { return nil }
        let candidates = pairings.filter { $0.isPaired(toVehicle: state.identity.vin) }
        if let located = candidates.first(where: { $0.isAtPairedLocation(state.chargeLocationPresence) }) {
            return located
        }
        if let live = candidates.first(where: { $0.identity == pairing?.identity }) { return live }
        return candidates.first
    }

    // MARK: - Setup

    /// Checks an address and token without saving either, and reports what Home Assistant holds.
    func testConnection(address: String, token: String) async -> Result<HomeAssistantDiscovery, HomeAssistantError> {
        guard case .success(let url) = HomeAssistantAddress.normalise(address) else { return .failure(.invalidAddress) }
        let client = HomeAssistantClient(baseURL: url, token: token.trimmingCharacters(in: .whitespacesAndNewlines),
                                         transport: dependencies.transport)
        do {
            try await client.ping()
            return .success(try await HomeChargerDiscovery.discover(using: client))
        } catch let error as HomeAssistantError {
            return .failure(error)
        } catch {
            return .failure(.unreachable(error.localizedDescription))
        }
    }

    func saveConnection(address: String, token: String) throws {
        let trimmed = token.trimmingCharacters(in: .whitespacesAndNewlines)
        guard case .success(let url) = HomeAssistantAddress.normalise(address) else { throw HomeAssistantError.invalidAddress }
        try store.saveToken(trimmed)
        store.address = url.absoluteString
    }

    func connectDirect(_ source: ChargerSource, credentials: DirectChargerCredentials) async throws -> [DirectChargerSummary] {
        guard credentials.isComplete else { throw DirectChargerError.unauthorized }
        if source == .nexBlue {
            let result = try await NexBlueProvider.signIn(credentials, transport: dependencies.transport)
            try Task.checkCancellation()
            try store.saveNexBlueRefreshToken(result.refreshToken)
            return result.chargers
        }
        let verified = try await verifyLogin(credentials, for: source)
        try Task.checkCancellation()
        try store.saveLogin(verified.login, for: source)
        return verified.chargers
    }

    func hasSavedCredentials(for source: ChargerSource) -> Bool { store.hasCredentials(for: source) }

    /// The chargers on an account that signed in earlier, read with the saved login. Signing in
    /// stores the login before a charger is paired, so a reader who leaves Settings between the two
    /// steps picks up here instead of typing the account again. `nil` when no login is saved.
    func resumeDirect(_ source: ChargerSource) async throws -> [DirectChargerSummary]? {
        guard source.isDirect, store.hasCredentials(for: source) else { return nil }
        if source == .nexBlue {
            guard let token = try store.nexBlueRefreshToken(), !token.isEmpty else { return nil }
            return try await nexBlueProvider().chargers()
        }
        return try await savedProvider(for: source)?.chargers()
    }

    /// Forgets a login that was saved before any charger was paired. A paired vendor keeps its login:
    /// the pairing needs it, and Remove Connection is the way out of that.
    func forgetDirectLogin(_ source: ChargerSource) throws {
        guard pairing?.source != source else { return }
        try store.deleteCredentials(for: source)
    }

    func savedUsername(for source: ChargerSource) async -> String? { await store.savedUsername(for: source) }

    /// New login for the existing pairing and a fresh start. For an account whose password changed.
    func replaceCredentials(_ credentials: DirectChargerCredentials) async throws {
        guard let pairing, pairing.source.isDirect, credentials.isComplete else { return }
        if pairing.source == .nexBlue {
            let result = try await NexBlueProvider.signIn(credentials, transport: dependencies.transport)
            try Task.checkCancellation()
            guard pairing == self.pairing else { return }
            guard result.chargers.contains(where: { $0.id == pairing.chargerID }) else {
                throw DirectChargerError.forbidden
            }
            try store.saveNexBlueRefreshToken(result.refreshToken)
        } else {
            // Verified first, so a mistyped password cannot take the place of a login that works.
            let verified = try await verifyLogin(credentials, for: pairing.source)
            try Task.checkCancellation()
            guard pairing == self.pairing else { return }
            guard verified.chargers.contains(where: { $0.id == pairing.chargerID }) else {
                throw DirectChargerError.forbidden
            }
            try store.saveLogin(verified.login, for: pairing.source)
        }
        directProvider = nil
        link = .connecting
        refreshNow()
        start()
    }

    var supportsPlans: Bool { pairing?.source.supportsPlans ?? false }

    // MARK: - Electricity supplier (Tibber)

    var hasTibberToken: Bool { store.hasTibberToken }

    /// Reads the homes a Tibber token can see, without saving anything.
    func testTibber(token: String) async -> Result<[TibberHome], DirectChargerError> {
        let trimmed = token.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return .failure(.unauthorized) }
        do {
            return .success(try await TibberClient(token: trimmed, transport: dependencies.transport).homes())
        } catch let error as DirectChargerError {
            return .failure(error)
        } catch {
            return .failure(.unreachable)
        }
    }

    func connectTibber(token: String, home: TibberHome) throws {
        try store.saveTibberToken(token.trimmingCharacters(in: .whitespacesAndNewlines))
        store.tibberHome = home
        tibberHome = home
        tibberProblem = nil
        tibberLive.reset()
        tibberLive.start()
        seedRegionIfUnset(for: home)
        // Sessions already imported were priced without it; the next import prices them again.
        lastSyncAt = nil
        if pairing != nil { Task { await syncAndReprice() } }
    }

    /// Reads the connected home again for the price area and grid company, which a home saved by an
    /// earlier version does not carry. Best effort: a failure keeps what is saved.
    func refreshTibberHome() async {
        guard let saved = store.tibberHome, let token = (try? store.tibberToken()) ?? nil, !token.isEmpty else { return }
        // Settings asks every time the card appears; Tibber is only worth asking while something is missing.
        guard saved.priceArea == nil || saved.gridCompany == nil || saved.mainFuseSize == nil else { return }
        guard let homes = try? await TibberClient(token: token, transport: dependencies.transport).homes(),
              let fresh = homes.first(where: { $0.id == saved.id }),
              store.tibberHome?.id == saved.id else { return }
        var updated = saved
        updated.priceArea = fresh.priceArea ?? saved.priceArea
        updated.gridCompany = fresh.gridCompany ?? saved.gridCompany
        updated.mainFuseSize = fresh.mainFuseSize ?? saved.mainFuseSize
        guard updated != store.tibberHome else { return }
        store.tibberHome = updated
        tibberHome = updated
    }

    /// Hourly whole-home consumption from Tibber's meter data for `[from, to]`, or `nil` when Tibber is
    /// not connected or does not answer. Tibber rate-limits, and the meter data moves once an hour, so
    /// one answer is reused for `consumptionCacheLifetime`.
    func houseConsumption(from: Date, to: Date) async -> [TibberConsumptionHour]? {
        guard let home = store.tibberHome, let token = (try? store.tibberToken()) ?? nil, !token.isEmpty else { return nil }
        let now = Date()
        if let cache = consumptionCache, cache.homeID == home.id, cache.from <= from,
           now.timeIntervalSince(cache.fetchedAt) < Self.consumptionCacheLifetime {
            return cache.hours.filter { $0.end > from && $0.start < to }
        }
        let client = TibberClient(token: token, transport: dependencies.transport)
        // Fetch the widest window the client reads, so a narrower period later is served from this.
        let widest = now.addingTimeInterval(-Double(TibberClient.consumptionPageSize * TibberClient.maximumConsumptionPages) * 3_600)
        let fetchFrom = min(from, widest)
        guard let hours = try? await client.consumption(homeID: home.id, from: fetchFrom, to: now.addingTimeInterval(3_600)),
              store.tibberHome?.id == home.id else { return nil }
        consumptionCache = (home.id, fetchFrom, now, hours)
        return hours.filter { $0.end > from && $0.start < to }
    }

    func demandPeaks(rule: MonthlyDemandPeaks.Rule, now: Date) async -> MonthlyDemandPeaks? {
        let calendar = ElectricityPriceService.stockholmCalendar
        guard let month = calendar.dateInterval(of: .month, for: now),
              let fortnight = calendar.date(byAdding: .day, value: -14, to: now) else { return nil }
        let from = min(month.start, fortnight)
        if let hours = await houseConsumption(from: from, to: now), !hours.isEmpty {
            return MonthlyDemandPeaks(hours: hours, rule: rule, now: now, calendar: calendar)
        }
        guard let hours = await houseMeter.hourlyImport(from: from, to: now), !hours.isEmpty else { return nil }
        return MonthlyDemandPeaks(hours: hours, rule: rule, now: now, calendar: calendar)
    }

    static let consumptionCacheLifetime: TimeInterval = 30 * 60

    /// Hourly production from the connected Tibber home's production metering point for `[from,
    /// to]`, or `nil` when Tibber is not connected or does not answer. Cached beside the
    /// consumption answer, because a completed hour never changes.
    func houseProduction(from: Date, to: Date) async -> [TibberProductionHour]? {
        guard let home = store.tibberHome, let token = (try? store.tibberToken()) ?? nil, !token.isEmpty else { return nil }
        let now = Date()
        if let cache = productionCache, cache.homeID == home.id, cache.from <= from,
           now.timeIntervalSince(cache.fetchedAt) < Self.consumptionCacheLifetime {
            return cache.hours.filter { $0.end > from && $0.start < to }
        }
        let client = TibberClient(token: token, transport: dependencies.transport)
        // Fetch the widest window the client reads, so a narrower period later is served from this.
        let widest = now.addingTimeInterval(-Double(TibberClient.productionPageSize * TibberClient.maximumProductionPages) * 3_600)
        let fetchFrom = min(from, widest)
        guard let hours = try? await client.production(homeID: home.id, from: fetchFrom, to: now.addingTimeInterval(3_600)),
              store.tibberHome?.id == home.id else { return nil }
        productionCache = (home.id, fetchFrom, now, hours)
        return hours.filter { $0.end > from && $0.start < to }
    }

    /// Whether any whole-house meter is connected, so the car-share rows have something to read.
    var hasHouseMeterSource: Bool { tibberHome != nil || houseMeter.isConnected }

    /// The car's share of the house's metered electricity. Tibber's hourly readings are used when
    /// they answer, because they carry what Tibber billed; otherwise the Perific meter's hourly
    /// import. The share says which one it came from. Production is Tibber's alone to report, so it
    /// rides along only with the Tibber share.
    func houseLoadShare(from: Date, to: Date, sessions: [HistoricalChargingSession]) async -> HouseLoadShare? {
        if let home = tibberHome, let hours = await houseConsumption(from: from, to: to),
           tibberHome?.id == home.id, !Task.isCancelled {
            let production = await houseProduction(from: from, to: to)
            guard !Task.isCancelled, tibberHome?.id == home.id else { return nil }
            if let share = HouseLoad.share(hours: hours, sessions: sessions, gridTariff: gridTariff,
                                           production: production ?? []) {
                return share
            }
        }
        guard houseMeter.isConnected, let hours = await houseMeter.hourlyImport(from: from, to: to),
              var share = HouseLoad.share(hours: hours, sessions: sessions) else { return nil }
        share.meter = .perific
        return share
    }

    /// `peakFeeFrom` is the day a changed power-peak rule applies from; earlier days keep the old one.
    func updateGridTariff(_ tariff: GridTariff, peakFeeFrom: Date = Date()) {
        let tariff = tariff.keepingPeakRules(of: gridTariff, from: tariff.region.calendar.startOfDay(for: peakFeeFrom))
        store.gridTariff = tariff
        gridTariff = tariff
    }

    /// Names the grid market from the home's own time zone, so the country picker is already answered
    /// for anyone whose home is where they say it is. It runs only while no tariff has been saved, so
    /// a setup the reader already made is never repriced behind their back.
    private func seedRegionIfUnset(for home: TibberHome) {
        guard store.gridTariff == nil,
              let region = GridTariffRegion.matching(timeZoneIdentifier: home.timeZone),
              region != gridTariff.region else { return }
        var seeded = gridTariff
        seeded.region = region
        updateGridTariff(seeded)
    }

    func disconnectTibber() throws {
        try store.clearTibber()
        consumptionCache = nil
        productionCache = nil
        tibberHome = nil
        tibberProblem = nil
        tibberLive.reset()
    }

    /// The connected Tibber home as the charging planner's price source, or `nil` when none is
    /// connected. Carries the home's currency and time zone so non-SEK Tibber homes stay active.
    func plannerTibberSource() -> PlannerPriceProvider.TibberSource? {
        guard let home = store.tibberHome,
              let fetch = tibberPriceSource() else { return nil }
        return PlannerPriceProvider.TibberSource(
            // The suffix drops the cached prices when the Data API is connected or removed.
            homeID: hasTibberGridPrices ? home.id + "|grid" : home.id,
            gridTariff: gridTariff,
            currency: home.priceCurrency,
            timeZoneIdentifier: home.timeZone,
            fetch: fetch
        )
    }

    /// Tibber's prices across a past session with the grid fee added, the same way the session sync
    /// prices it: a fee set on the paired charger wins over the grid tariff. `nil` when Tibber is not
    /// connected, does not answer, or has no slots that far back.
    func sessionPriceSeries(from start: Date, to end: Date) async -> SessionPriceSeries? {
        guard let fetch = tibberPriceSource(), end > start else { return nil }
        let currency = store.tibberHome?.priceCurrency
        let fee = pairing?.networkFeeOrePerKwh ?? 0
        let tariff = fee > 0 ? GridTariff.flat(orePerKwh: fee) : gridTariff
        guard var points = try? await fetch(start.addingTimeInterval(-900), end.addingTimeInterval(900)) else { return nil }
        // A fee typed on the paired charger still wins.
        if fee > 0 { points = points.map { var point = $0; point.gridPerKwh = nil; return point } }
        return SessionPriceSeries.tibber(points, gridTariff: tariff, contract: preferences.electricityRatePolicy.contract,
                                         currency: currency, from: start, to: end)
    }

    /// Tibber's own price source for a sync, or `nil` when none is connected.
    private func tibberPriceSource() -> (@Sendable (Date, Date) async throws -> [HomePricePoint])? {
        guard let home = store.tibberHome, let token = (try? store.tibberToken()) ?? nil, !token.isEmpty else { return nil }
        let client = TibberClient(token: token, transport: dependencies.transport)
        let homeID = home.id
        return { [weak self] from, to in
            var points = try await client.prices(homeID: homeID, from: from, to: to)
            // The Data API adds the grid company's and the state's part. Without it the tariff applies.
            guard let extra = try? await TibberDataClient.shared.prices(
                homeID: homeID, from: from, to: to,
                load: { [weak self] in self?.store.tibberDataCredentials() },
                save: { [weak self] in try self?.store.saveTibberDataCredentials($0) }) else { return points }
            let byStart = Dictionary(extra.map { ($0.start, $0) }, uniquingKeysWith: { first, _ in first })
            for index in points.indices {
                // An hourly slot takes the quarter that starts it.
                if let row = byStart[points[index].start], let grid = row.thirdParty {
                    points[index].gridPerKwh = grid
                }
            }
            return points
        }
    }

    var hasTibberGridPrices: Bool { store.tibberDataCredentials() != nil }

    /// Signs in with the reader's own Data API client and keeps it only if it returns grid prices.
    func connectTibberGridPrices(clientID: String, clientSecret: String) async throws {
        guard let home = tibberHome else { return }
        let id = clientID.trimmingCharacters(in: .whitespacesAndNewlines)
        let secret = clientSecret.trimmingCharacters(in: .whitespacesAndNewlines)
        let state = TibberDataClient.randomToken()
        let verifier = TibberDataClient.randomToken()
        let code = try await tibberSignIn.code(clientID: id, state: state, verifier: verifier)
        var credentials = try await TibberDataClient.shared.exchange(
            code: code, verifier: verifier, clientID: id, clientSecret: secret)
        let now = Date()
        let box = TibberCredentialBox(credentials)
        let rows = try await TibberDataClient.shared.prices(
            homeID: home.id, from: now.addingTimeInterval(-3_600), to: now,
            load: { box.value }, save: { box.value = $0 })
        guard rows.contains(where: { $0.thirdParty != nil }) else { throw TibberDataError.noPrices }
        credentials = box.value
        guard tibberHome?.id == home.id else { return }
        try store.saveTibberDataCredentials(credentials)
        tibberGridPricesChanged()
    }

    func disconnectTibberGridPrices() throws {
        tibberSignIn.cancel()
        try store.deleteTibberDataCredentials()
        tibberGridPricesChanged()
    }

    private func tibberGridPricesChanged() {
        objectWillChange.send()
        lastSyncAt = nil
        if pairing != nil { Task { await syncAndReprice() } }
    }

    private func entsoePriceSource() -> (@Sendable (Date, Date) async throws -> [HomePricePoint])? {
        guard let zone = preferences.europeanSpotZone else { return nil }
        let token = zone.isOctopusAgile ? "" : ((try? preferences.keychain.readENTSOEToken()) ?? nil) ?? ""
        guard zone.isOctopusAgile || !token.isEmpty else { return nil }
        let currency = preferences.currencySymbol
        return { from, to in
            guard let prices = await ENTSOEDayAheadClient.shared.prices(zone: zone, token: token, from: from, to: to),
                  HomeSessionPricer.matchesCurrency(prices.currency, symbol: currency) else {
                return []
            }
            return prices.points.map {
                HomePricePoint(start: $0.startDate, end: $0.endDate, pricePerKwh: $0.sekPerKwh)
            }
        }
    }

    /// Unpairs a direct charger and forgets its login. Signing in again is all it takes to come back.
    func signOutDirect() throws {
        guard let source = pairing?.source, source.isDirect else { return }
        try store.deleteCredentials(for: source)
        unpair()
    }

    func pair(_ newPairing: HomeChargingPairing) {
        stop()
        pairingRevision &+= 1
        if newPairing.source != .nexBlue || newPairing.chargerID != lastNexBlueImport?.chargerID ||
            newPairing.vin != lastNexBlueImport?.vin {
            lastNexBlueImport = nil
            store.nexBlueImport = nil
        }
        store.upsert(newPairing)
        pairings = store.pairings
        if newPairing.source == .homeAssistant { store.address = newPairing.baseURL }
        pairing = newPairing
        planRecord = store.planRecord(for: newPairing)
        table = [:]
        telemetry = HomeChargerTelemetry()
        lastContact = nil
        lastSyncAt = nil
        syncState = .idle
        command = HomeChargerCommandTracker()
        planStatus = nil
        link = .connecting
        start()
    }

    /// Saves a new token for the existing pairing and reconnects. For a token that was rejected or revoked.
    func replaceToken(_ token: String) throws {
        let trimmed = token.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        try store.saveToken(trimmed)
        link = .connecting
        refreshNow()
        start()
    }

    /// Saves a change to the live pairing that needs no reconnect.
    func updatePairing(_ change: (inout HomeChargingPairing) -> Void) {
        guard var current = pairing else { return }
        change(&current)
        store.upsert(current)
        pairings = store.pairings
        pairing = current
    }

    func updateNetworkFee(_ orePerKwh: Double) {
        guard var current = pairing else { return }
        current.networkFeeOrePerKwh = max(0, orePerKwh)
        store.upsert(current)
        pairings = store.pairings
        pairing = current
    }

    /// Unpairs. A plan Home Assistant is still running for this charger is cancelled first, best effort,
    /// so nothing keeps commanding a charger Hisingen no longer controls; the charger is left as it is.
    func unpairCancellingPlan() async {
        let revision = pairingRevision
        if let status = planStatus, !status.phase.isTerminal {
            try? await cancelPlan()
        }
        guard pairingRevision == revision else { return }
        unpair()
    }

    /// Removes the live charger; another pairing, if any, takes over the connection.
    func unpair() {
        guard let pairing else {
            stop()
            pairingRevision &+= 1
            store.clearPairing()
            pairings = []
            lastKnown = [:]
            link = .notConfigured
            return
        }
        unpair(identity: pairing.identity)
    }

    /// Everything Home Charging holds, the token included. History rows already written stay.
    /// Throws and keeps the pairing when a secret could not be deleted, so the button stays there to
    /// try again.
    func eraseEverything() throws {
        guard store.deleteAllCredentials() else { throw CredentialEraseError() }
        stop()
        pairingRevision &+= 1
        store.eraseAll()
        faultLog = ChargerFaultLog()
        houseMeter.forgetMeter()
        consumptionCache = nil
        gridTariff = .none
        tibberHome = nil
        tibberProblem = nil
        pairings = []
        lastKnown = [:]
        pairing = nil
        lastNexBlueImport = nil
        syncState = .idle
        planStatus = nil
        planRecord = nil
        telemetry = HomeChargerTelemetry()
        table = [:]
        link = .notConfigured
    }

    // MARK: - Where the card shows

    /// Whether the charger section belongs on this vehicle's card. The paired vehicle only. At the
    /// saved location it always shows; elsewhere only a dedicated charger that itself reports a cable.
    /// Never without a saved login.
    func shouldShow(for state: VehicleState) -> Bool {
        guard let target = chargingPairing(for: state) else { return false }
        return shows(target, for: state)
    }

    private func shows(_ target: HomeChargingPairing, for state: VehicleState) -> Bool {
        guard target.isPaired(toVehicle: state.identity.vin) else { return false }
        if target.isAtPairedLocation(state.chargeLocationPresence) { return true }
        if target.locationID == nil { return true }
        if target.isSharedCharger { return false }
        let evidence = telemetry(for: target).connectorEvidence(now: clock, vehicleConnection: nil)
        return evidence.connected == true && evidence.evidence == .confirmedByCharger
    }

    func cardInput(for state: VehicleState) -> HomeChargingCardInput? {
        guard let target = chargingPairing(for: state), shows(target, for: state) else { return nil }
        let name = state.identity.modelName ?? state.model.brand.displayName
        let reading = snapshot(for: target)
        let isLive = target.identity == pairing?.identity
        return HomeChargingCardInput(
            pairing: target, telemetry: reading?.telemetry ?? HomeChargerTelemetry(), now: clock,
            link: reading?.link ?? .connecting, lastContact: reading?.lastContact,
            vehicleName: name, vehicleBatteryPercent: state.energy.batteryPercentage,
            vehicleTargetPercent: state.energy.targetPercentage, vehicleConnection: state.energy.connection,
            plan: reading?.planStatus, command: isLive ? command.phase : .idle,
            vehicleFinish: state.estimatedChargingCompletion,
            currency: preferences.currencySymbol, sessionPeakKw: reading?.sessionPeakKw,
            // Always offered with the planner on: when the component is missing the editor says how to install it.
            canEditPlan: target.source.supportsPlans && preferences.features.contains(.smartChargingPlanner),
            sessionCost: liveCostEstimate(for: target)
        )
    }

    func chargingBottlenecks(for state: VehicleState, now: Date) -> [ChargingBottleneck.Reason] {
        let allowsDiagnostics = preferences.features.contains(.batteryDiagnostics)
        guard let target = chargingPairing(for: state), !target.isSharedCharger,
              let snapshot = snapshot(for: target), snapshot.link == .live else {
            return ChargingBottleneck.evaluate(state: state, allowsBatteryDiagnostics: allowsDiagnostics, now: now)
        }
        let charger = snapshot.telemetry
        let atPairedLocation = target.isAtPairedLocation(state.chargeLocationPresence)
            && state.hasFreshReading(.location, now: now)
        let matchingPower: Bool = {
            guard target.locationID == nil, let watts = state.energy.powerWatts, watts > 0,
                  case .charging(let chargerKw) = charger.activity(now: now) else { return false }
            let carKw = Double(watts) / 1_000
            return abs(carKw - chargerKw) <= max(0.5, carKw * 0.25)
        }()
        guard atPairedLocation || matchingPower else {
            return ChargingBottleneck.evaluate(state: state, allowsBatteryDiagnostics: allowsDiagnostics, now: now)
        }

        // The house meter is installation-wide. Keep its readings off ambiguous multi-site pairings.
        var house: ChargingBottleneck.HouseSupply?
        if atPairedLocation, pairings.allSatisfy({ $0.locationID == target.locationID }) {
            if houseMeter.isConnected {
                if let reading = houseMeter.reading, let rating = tibberHome?.mainFuseSize ?? gridTariff.fuseAmps {
                    house = .init(meter: .perific, observedAt: reading.observedAt, mainFuseAmps: rating,
                                  phaseCurrentsAmps: reading.phases.filter {
                                      $0.volts >= HomeChargerPhase.energisedVolts
                                  }.map(\.amps))
                }
            } else if let reading = tibberLive.reading, let rating = tibberHome?.mainFuseSize {
                house = .init(meter: .tibber, observedAt: reading.observedAt, mainFuseAmps: rating,
                              phaseCurrentsAmps: Array(reading.phaseCurrentsAmps.values))
            }
        }
        return ChargingBottleneck.evaluate(state: state, charger: charger, house: house,
                                           allowsBatteryDiagnostics: allowsDiagnostics, now: now)
    }

    /// Read by the vehicle-side scheduler: while Home Assistant owns a plan for this vehicle – on
    /// any of the paired chargers – it must not send commands.
    func ownsPlan(for vin: String) -> Bool {
        let now = dependencies.now()
        return pairings.contains { candidate in
            let record = candidate.identity == pairing?.identity
                ? (planRecord ?? store.planRecord(for: candidate))
                : store.planRecord(for: candidate)
            return HomeChargingOwnership.isHomeAssistantOwned(vin: vin, record: record, now: now)
        }
    }

    // MARK: - Charger commands

    /// Sends a start or pause through Home Assistant and keeps the card pending until the charger
    /// answers. With a plan active the plan service is used so the plan and the charger agree.
    func send(_ kind: HomeChargerCommandKind) async {
        guard let pairing else { return }
        guard !command.isPending, !timerWriteInFlight else { return }
        lastCommandMayHaveArrived = false
        let now = dependencies.now()
        if pairing.source.isDirect {
            await sendDirect(kind, pairing: pairing, now: now)
            return
        }
        guard let client else {
            command.begin(kind, now: now)
            command.rejected(reason: L10n.text("Hisingen is not connected to Home Assistant yet."), now: now)
            objectWillChange.send()
            return
        }
        if HomeChargerCommandTracker.alreadySatisfied(kind, telemetry: telemetry, now: now) {
            command.confirmedWithoutSending(kind, telemetry: telemetry, now: now)
            return
        }
        command.begin(kind, now: now)
        do {
            if let status = planStatus, !status.phase.isTerminal, planRecord?.endedAt == nil {
                let service = kind == .start ? "charge_now" : "pause_plan"
                _ = try await client.callService(domain: Self.componentDomain, service: service,
                                                 data: .object(["charger_id": .string(pairing.chargerID)]), returnResponse: true)
            } else {
                guard let entity = pairing.entities.chargingSwitch else {
                    command.rejected(reason: L10n.text("No charging switch is mapped for this charger."), now: dependencies.now())
                    return
                }
                _ = try await client.callService(domain: "switch", service: kind == .start ? "turn_on" : "turn_off",
                                                 data: .object(["entity_id": .string(entity)]))
            }
            command.accepted(now: dependencies.now())
            nudgePoll()
        } catch let error as HomeAssistantError {
            lastCommandMayHaveArrived = error.leavesCommandInDoubt
            command.rejected(reason: Self.reasonText(error), now: dependencies.now())
        } catch {
            lastCommandMayHaveArrived = true
            command.rejected(reason: error.localizedDescription, now: dependencies.now())
        }
        objectWillChange.send()
    }

    /// Commands one named charger, switching the live connection to it first when needed. The
    /// second charger is commanded on its own reading, never through the first one's state.
    ///
    /// Switching primes the connection with one read before the command goes out: the command
    /// tracker compares against that charger's own readings, and a Home Assistant command needs a
    /// client. A reader tapping a charger that has never connected still gets the same spoken
    /// rejection as before, because priming a failed connection leaves the client absent.
    func send(_ kind: HomeChargerCommandKind, for identity: String) async {
        guard let target = pairings.first(where: { $0.identity == identity }) else { return }
        if pairing?.identity != identity {
            guard selectCharger(identity: identity) else { return }
            if target.source.isDirect {
                if let provider = directProvider ?? makeDirectProvider(for: target) {
                    directProvider = provider
                    try? await readDirect(provider: provider, pairing: target)
                }
            } else if let client = client ?? makeClient(for: target) {
                self.client = client
                try? await refreshStates(client: client, pairing: target)
            }
        }
        await send(kind)
    }

    private func sendDirect(_ kind: HomeChargerCommandKind, pairing: HomeChargingPairing, now: Date) async {
        if kind == .start, telemetry.isDisabled?.value == true,
           telemetry.isFresh(telemetry.isDisabled, now: now) {
            command.begin(kind, now: now)
            command.rejected(reason: L10n.text("Charging is disabled on this charger."), now: now)
            objectWillChange.send()
            return
        }
        if pairing.source == .nexBlue,
           !HomeChargingCardInput.nexBlueControlsAvailable(link: link, telemetry: telemetry, now: now) {
            command.begin(kind, now: now)
            command.rejected(reason: L10n.text("Current charger status is required to send this command."), now: now)
            return
        }
        guard let provider = directProvider ?? makeDirectProvider(for: pairing) else {
            command.begin(kind, now: now)
            command.rejected(reason: L10n.format("Hisingen is not signed in to %@ yet.", pairing.source.providerName), now: now)
            objectWillChange.send()
            return
        }
        if HomeChargerCommandTracker.alreadySatisfied(kind, telemetry: telemetry, now: now) {
            command.confirmedWithoutSending(kind, telemetry: telemetry, now: now)
            return
        }
        command.begin(kind, now: now)
        let sentPhase = command.phase
        let revision = pairingRevision
        do {
            try await provider.send(kind, chargerID: pairing.chargerID, telemetry: telemetry)
            guard pairingRevision == revision, command.phase == sentPhase else { return }
            command.accepted(now: dependencies.now())
            nudgePoll()
        } catch let error as DirectChargerError {
            guard pairingRevision == revision, command.phase == sentPhase else { return }
            if pairing.source == .nexBlue {
                if error == .unauthorized {
                    link = .unauthorized
                } else if error.isTransient {
                    link = .reconnecting
                    nudgePoll()
                }
            }
            lastCommandMayHaveArrived = error.leavesCommandInDoubt
            command.rejected(reason: error.errorDescription ?? "", now: dependencies.now())
        } catch {
            guard pairingRevision == revision, command.phase == sentPhase else { return }
            lastCommandMayHaveArrived = true
            command.rejected(reason: error.localizedDescription, now: dependencies.now())
        }
        objectWillChange.send()
    }

    func dismissCommandResult() {
        command.dismiss()
        objectWillChange.send()
    }

    static func reasonText(_ error: HomeAssistantError) -> String {
        switch error {
        case .rejected(_, let message) where !message.isEmpty: return message
        default: return error.localizedDescription
        }
    }

    // MARK: - Zaptec installation

    private var zaptecUpdates: [UUID: Date] = [:]
    private var updatingZaptec = false

    func zaptecInstallation(chargerID: String) async throws -> ZaptecProvider.Installation {
        guard link == .live, pairing?.chargerID == chargerID, pairing?.source == .zaptec,
              let provider = directProvider as? ZaptecProvider else { throw DirectChargerError.chargerOffline }
        return try await provider.installation(chargerID: chargerID)
    }

    func updateZaptecInstallation(_ expected: ZaptecProvider.Installation, chargerID: String,
                                  amps: Int) async throws -> ZaptecProvider.Installation {
        guard link == .live, pairing?.chargerID == chargerID, pairing?.source == .zaptec,
              !updatingZaptec, !command.isPending, let provider = directProvider as? ZaptecProvider else {
            throw DirectChargerError.forbidden
        }
        let revision = pairingRevision
        updatingZaptec = true
        defer { updatingZaptec = false }
        let updated = try await provider.setAvailableCurrent(amps, expected: expected, chargerID: chargerID) {
            guard self.pairingRevision == revision, self.link == .live, !self.command.isPending else {
                throw DirectChargerError.forbidden
            }
            let now = self.dependencies.now()
            if let last = self.zaptecUpdates[expected.id], now.timeIntervalSince(last) < 900 {
                throw DirectChargerError.rateLimited(retryAfter: 900 - now.timeIntervalSince(last))
            }
            self.zaptecUpdates[expected.id] = now
        }
        nudgePoll()
        return updated
    }

    // MARK: - NexBlue timer

    private func nexBlueTimerConnection() throws -> (HomeChargingPairing, NexBlueProvider) {
        guard let pairing, pairing.source == .nexBlue, pairing.canControlSchedule else { throw NexBlueTimerError.changed }
        guard link == .live, let provider = directProvider as? NexBlueProvider else {
            throw DirectChargerError.unreachable
        }
        return (pairing, provider)
    }

    func readNexBlueSchedule() async throws -> NexBlueSchedule {
        let (pairing, provider) = try nexBlueTimerConnection()
        let revision = pairingRevision
        let schedule = try await provider.schedule(chargerID: pairing.chargerID)
        guard pairingRevision == revision, link == .live else { throw NexBlueTimerError.changed }
        return schedule
    }

    func previewNexBlueTimer(hours: Int) async throws -> NexBlueTimerPreview {
        let (pairing, provider) = try nexBlueTimerConnection()
        let revision = pairingRevision
        let zone = preferences.electricityPriceZone
        let schedule = try await provider.schedule(chargerID: pairing.chargerID)
        try schedule.checkAvailable()
        let prices = await dependencies.timerPrices(zone)
        guard pairingRevision == revision, link == .live, preferences.electricityPriceZone == zone else {
            throw NexBlueTimerError.changed
        }
        return try NexBlueTimerPreview.make(chargerID: pairing.chargerID, schedule: schedule, zone: zone,
                                           prices: prices, hours: hours, now: dependencies.now())
    }

    func saveNexBlueTimer(_ preview: NexBlueTimerPreview) async throws {
        let (pairing, provider) = try nexBlueTimerConnection()
        guard pairing.chargerID == preview.chargerID, !timerWriteInFlight, !command.isPending else {
            throw NexBlueTimerError.changed
        }
        timerWriteInFlight = true
        defer { timerWriteInFlight = false }
        let revision = pairingRevision
        try await provider.saveTimer(preview, now: dependencies.now) {
            self.pairingRevision == revision && self.link == .live && self.preferences.electricityPriceZone == preview.zone
        }
        rememberTimer([.init(preview.item)], zone: preview.schedule.timeZone, chargerID: preview.chargerID)
        nudgePoll()
    }

    func changeNexBlueTimer(chargerID: String, expected: NexBlueSchedule, index: Int, item: NexBlueScheduleItem?) async throws {
        let (pairing, provider) = try nexBlueTimerConnection()
        guard pairing.chargerID == chargerID, !timerWriteInFlight, !command.isPending else { throw NexBlueTimerError.changed }
        timerWriteInFlight = true
        defer { timerWriteInFlight = false }
        let revision = pairingRevision
        try await provider.changeTimer(chargerID: chargerID, expected: expected, index: index, item: item) {
            self.pairingRevision == revision && self.link == .live && !self.command.isPending
        }
        var items = expected.items
        if items.indices.contains(index) {
            if let item { items[index] = item } else { items.remove(at: index) }
        }
        rememberTimer(items.filter(\.enabled).map(HomeTimerIntent.Window.init), zone: expected.timeZone,
                      chargerID: chargerID)
        nudgePoll()
    }

    // MARK: - Easee night schedule

    private func easeeScheduleConnection() throws -> (HomeChargingPairing, EaseeProvider) {
        guard let pairing, pairing.source == .easee else { throw EaseeScheduleError.changed }
        guard link == .live, let provider = directProvider as? EaseeProvider else { throw DirectChargerError.unreachable }
        return (pairing, provider)
    }

    func readEaseeNightSchedule() async throws -> EaseeNightSchedule? {
        let (pairing, provider) = try easeeScheduleConnection()
        let revision = pairingRevision
        let schedule = try await provider.nightSchedule(chargerID: pairing.chargerID)
        guard pairingRevision == revision else { throw EaseeScheduleError.changed }
        return schedule
    }

    func saveEaseeNightSchedule(_ schedule: EaseeNightSchedule?, expected: EaseeNightSchedule?) async throws {
        let (pairing, provider) = try easeeScheduleConnection()
        guard !timerWriteInFlight, !command.isPending else { throw EaseeScheduleError.changed }
        timerWriteInFlight = true
        defer { timerWriteInFlight = false }
        let revision = pairingRevision
        try await provider.saveNightSchedule(schedule, expected: expected, chargerID: pairing.chargerID) {
            self.pairingRevision == revision && self.link == .live && !self.command.isPending
        }
        rememberTimer(schedule.map { [.init(startMinute: $0.startMinute, stopMinute: $0.stopMinute)] } ?? [],
                      zone: schedule?.timeZone ?? pairing.timeZone, chargerID: pairing.chargerID)
        nudgePoll()
    }

    // MARK: - Setup conflicts

    /// Home Assistant automations that reference the charger's switch. Best effort: it needs an
    /// administrator token and the `search/related` command, and returns nothing when either is missing.
    func automationsUsingCharger() async -> [String] {
        guard let pairing, let switchID = pairing.entities.chargingSwitch, let client else { return [] }
        let address = store.address ?? pairing.baseURL
        guard case .success(let url) = HomeAssistantAddress.normalise(address), let token = (try? store.token()) ?? nil,
              let connector = dependencies.socketConnector,
              let socket = try? await HomeAssistantSocket.open(baseURL: url, token: token, connector: connector) else { return [] }
        defer { Task { await socket.close() } }
        guard let related = try? await socket.command("search/related", fields: [
            "item_type": .string("entity"), "item_id": .string(switchID)
        ]), let ids = related.objectValue?["automation"]?.arrayValue?.compactMap(\.stringValue) else { return [] }
        var names: [String] = []
        for id in ids {
            let state = try? await client.state(of: id)
            if let state, state.state == "on" { names.append(state.friendlyName ?? id) }
        }
        return names
    }

    // MARK: - Session sync

    private func shouldSyncSessions() -> Bool {
        guard !syncInFlight, pairing != nil else { return false }
        guard let last = lastSyncAt else { return true }
        return dependencies.now().timeIntervalSince(last) >= Self.syncInterval
    }

    /// Imports the charger's completed sessions into charging history. Safe to call at any time.
    /// How far back the one-time re-price reaches: Tibber keeps about a month of prices, and a
    /// session older than that would be priced from a weaker source than it has now.
    static let repriceReach: TimeInterval = 30 * 86_400

    /// The regular import, then once per install a second pass over the NexBlue sessions already
    /// stored, so they are priced by when their energy flowed (the hourly readings) and not by the
    /// time the cable was in. A session already stored keeps its key, so the pass rewrites the cost.
    func syncAndReprice() async {
        await syncSessions()
        guard let pairing, pairing.source == .nexBlue, !store.nexBlueRepriced, preferences.storeChargingHistory,
              case .finished = syncState else { return }
        let now = dependencies.now()
        guard let earliest = database.charging.earliestWallboxStart(chargerID: pairing.chargerID) else {
            store.nexBlueRepriced = true
            return
        }
        let start = max(earliest.addingTimeInterval(-86_400), now.addingTimeInterval(-Self.repriceReach))
        await syncSessions(backfill: DateInterval(start: start, end: now), recordsReceipt: false)
        if case .finished = syncState { store.nexBlueRepriced = true }
    }

    /// `recordsReceipt` is false for the re-price, which rewrites costs and imports nothing new, so the
    /// range Settings reports as imported stays the reader's own.
    func syncSessions(backfill: DateInterval? = nil, recordsReceipt: Bool = true) async {
        guard let pairing, !syncInFlight else { return }
        let now = dependencies.now()
        if let backfill {
            guard pairing.source == .nexBlue, backfill.duration > 0,
                  backfill.duration <= Self.maxNexBlueBackfill, backfill.end <= now else { return }
        }
        let client = pairing.source.isDirect ? nil : client
        let direct = pairing.source.isDirect ? (directProvider ?? makeDirectProvider(for: pairing)) : nil
        guard client != nil || direct != nil else { return }
        let revision = pairingRevision
        let syncGeneration = generation
        syncInFlight = true
        syncState = .running
        defer { syncInFlight = false }
        let policy = preferences.electricityRatePolicy
        let spot = policy.isAutomatic ? await dependencies.spotPrices(preferences.electricityPriceZone) : []
        let environment = HomeSessionSync.Environment(
            client: client, pairing: pairing, ledger: database.charging,
            recordingEnabled: preferences.storeChargingHistory,
            fallback: HomeSessionPricer.Fallback(fixedPricePerKwh: preferences.electricityPricePerKwh, policy: policy,
                                                 spotPrices: spot, currency: preferences.currencySymbol),
            now: now, direct: direct, backfill: backfill,
            canWrite: { self.pairingRevision == revision && self.generation == syncGeneration && self.preferences.storeChargingHistory },
            tibberPrices: tibberPriceSource(),
            entsoePrices: entsoePriceSource(),
            defaultGridTariff: gridTariff)
        do {
            let summary = try await HomeSessionSync.run(environment)
            guard pairingRevision == revision, generation == syncGeneration else { return }
            tibberProblem = summary.tibberProblem
            let importedAt = dependencies.now()
            if backfill == nil { lastSyncAt = importedAt }
            if pairing.source == .nexBlue, recordsReceipt, !summary.skippedByPrivacy,
               let start = summary.windowStart, let end = summary.windowEnd {
                let receipt = HomeSessionSync.ImportReceipt(chargerID: pairing.chargerID, vin: pairing.vin,
                                                           importedAt: importedAt, range: DateInterval(start: start, end: end))
                store.nexBlueImport = receipt
                lastNexBlueImport = receipt
            }
            if summary.captureComponentAnswered { store.captureComponentSeen = true; componentInstalled = true }
            syncState = .finished(summary)
            if summary.changedRows > 0 { historyRevision += 1 }
        } catch is CancellationError {
            if pairingRevision == revision, generation == syncGeneration { syncState = .idle }
        } catch let error as HomeAssistantError {
            guard pairingRevision == revision, generation == syncGeneration else { return }
            syncState = .failed(Self.reasonText(error))
            logger.notice("Charger session sync failed: \(String(describing: error), privacy: .private)")
        } catch let error as DirectChargerError {
            guard pairingRevision == revision, generation == syncGeneration else { return }
            syncState = .failed(error.errorDescription ?? "")
            logger.notice("Charger session sync failed: \(String(describing: error), privacy: .private)")
        } catch {
            guard pairingRevision == revision, generation == syncGeneration else { return }
            syncState = .failed(error.localizedDescription)
        }
    }

    // MARK: - Sessions without a car

    /// One charger session, with the cars that charged during it.
    struct SessionReview: Identifiable, Equatable, Sendable {
        var session: HistoricalChargingSession
        /// Every car whose own charging overlaps, longest overlap first.
        var overlaps: [ObservedVehicleSession]
        var id: String { session.id }
        var isSettled: Bool {
            [ChargingSessionLedger.WallboxAttribution.ownerAssigned, ChargingSessionLedger.WallboxAttribution.ownerGuest]
                .contains(session.wallbox?.attribution)
        }
    }

    func sessionsForReview() async -> [SessionReview] {
        let ledger = database.charging
        return await Task.detached {
            ledger.wallboxSessionsForReview().map { session in
                let start = session.wallbox?.startedAt ?? session.startedAt
                let end = session.wallbox?.endedAt ?? session.endedAt ?? session.startedAt
                func overlap(_ car: ObservedVehicleSession) -> TimeInterval {
                    min(car.end, end).timeIntervalSince(max(car.start, start))
                }
                return SessionReview(session: session, overlaps: ledger.observedVehicleSessions(from: start, to: end)
                    .filter { overlap($0) > 0 }.sorted { overlap($0) > overlap($1) })
            }
        }.value
    }

    /// Stores whose charge it was. A `nil` car is a guest.
    func settleSession(_ id: String, vin: String?) {
        if database.charging.settleWallboxSession(rowID: id, vin: vin) { historyRevision += 1 }
    }

    func undoSettledSession(_ id: String) {
        if database.charging.undoWallboxSettlement(rowID: id) { historyRevision += 1 }
    }

    static let maxNexBlueBackfill: TimeInterval = 366 * 86_400

    var canBackfillNexBlue: Bool {
        pairing?.source == .nexBlue && preferences.storeChargingHistory && link == .live && syncState != .running
    }
}

extension Notification.Name {
    /// Posted after the Home Charging pairing or token was erased from storage.
    static let homeChargingDataErased = Notification.Name("io.kheirallah.hisingen.home-charging-erased")
}

private struct HomeChargingModelKey: EnvironmentKey {
    static let defaultValue: HomeChargingModel? = nil
}

extension EnvironmentValues {
    /// The optional Home Charging integration; `nil` when the app was built without one (previews, tests).
    var homeCharging: HomeChargingModel? {
        get { self[HomeChargingModelKey.self] }
        set { self[HomeChargingModelKey.self] = newValue }
    }
}

/// Holds a token rotated during the first read, before anything is saved.
@MainActor
private final class TibberCredentialBox {
    var value: TibberDataCredentials
    init(_ value: TibberDataCredentials) { self.value = value }
}
