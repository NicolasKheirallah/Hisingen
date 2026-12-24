import Foundation
import OSLog
@testable import HisingenDomain
@testable import HisingenSupport


actor VolvoAPI {
    private enum TokenRequestFailure: Error {
        case deadRefreshToken
    }
    nonisolated let brand: VehicleBrand = .volvo
    let logger = AppLog.logger("volvo-api")


    /// Which Volvo ID system the configured client belongs to; see `VolvoIdentityProvider`.
    var identityProvider: VolvoIdentityProvider { VolvoIdentityProvider(clientID: clientID) }
    private let apiBaseURL = URL(string: "https://api.volvocars.com")!


    /// What the authorization request registers and the token request repeats. One definition,
    /// shared with the callback gate that refuses every other redirect (`VolvoCallback`).
    let redirectURI = VolvoCallback.hostedRedirectURL


    /// Pure telemetry reads plus what vehicle discovery needs. Every published Volvo
    /// application is granted these automatically, so this is the guaranteed-safe floor a
    /// scope cascade falls back to.
    static let coreReadScopes = [
        "openid",
        "conve:battery_charge_level", "conve:brake_status", "conve:diagnostics_engine_status",
        "conve:diagnostics_workshop", "conve:doors_status", "conve:engine_status",
        "conve:fuel_status", "conve:lock_status", "conve:odometer_status",
        "conve:trip_statistics", "conve:tyre_status", "conve:vehicle_relation",
        "conve:warnings", "conve:windows_status", "energy:capability:read", "energy:state:read"
    ]

    /// Command-adjacent scopes: listing/checking commands and remote climate. Standard for a
    /// published app, but a re-approval lapse on the application makes the identity provider
    /// reject the whole authorization with `invalid_scope`, so the cascade can drop these
    /// while keeping telemetry.
    static let commandReadScopes = [
        "conve:commands", "conve:command_accessibility", "conve:climatization_start_stop"
    ]

    static let readScopes = coreReadScopes + commandReadScopes

    /// Volvo gates these behind per-application approval. Settings exposes an explicit opt-in;
    /// only then does the next OAuth sign-in request them, so an unapproved application does
    /// not break an otherwise valid read-only authorization.
    static let restrictedScopes = [
        "conve:lock", "conve:unlock", "conve:engine_start_stop", "conve:honk_flash",
        "location:read"
    ]

    /// Ordered widest → narrowest for the `invalid_scope` fallback cascade.
    enum ScopeTier: Int, CaseIterable {
        case full       // readScopes + restrictedScopes (when the preference wants them)
        case standard   // readScopes only – telemetry + remote climate, no lock/unlock/locate
        case core       // coreReadScopes only – telemetry, no remote controls at all
    }

    /// The bounded sign-in attempt sequence: full, full without `location:read`, standard,
    /// core. Each step is one browser round trip, and the list is fixed so a caller can
    /// neither loop forever nor retry a tier that cannot narrow further. Tests pin both.
    static let signInCascade: [(tier: ScopeTier, dropsLocation: Bool)] = [
        (.full, false), (.full, true), (.standard, false), (.core, false)
    ]

    /// The restricted scope list for one sign-in request. `dropsLocation` removes
    /// `location:read` for the cascade's middle step: it is the scope developer applications
    /// most often lack approval for, and Volvo rejects the whole authorization over that one
    /// missing scope, so retrying without it keeps lock/unlock, engine and honk/flash alive.
    /// Pure so tests can pin the cascade's scope lists without a network round trip.
    static func restrictedScopeList(wanted: Bool, dropsLocation: Bool) -> [String] {
        guard wanted else { return [] }
        guard dropsLocation else { return restrictedScopes }
        return restrictedScopes.filter { $0 != "location:read" }
    }

    /// Parses a token response's `scope` echo (space-separated) into the granted set. Pure.
    static func parseGrantedScopes(_ raw: String?) -> Set<String> {
        guard let raw else { return [] }
        return Set(raw.split(whereSeparator: { $0 == " " || $0 == "\t" || $0 == "\n" }).map(String.init))
    }

    /// Whether `scope` is in the recorded grant set; see `VolvoScopeGrants.hasGranted`.
    static func hasGranted(_ scope: String, in granted: Set<String>) -> Bool? {
        VolvoScopeGrants.hasGranted(scope, in: granted)
    }

    /// Whether the session's recorded grant set answers `scope`. Nil with nothing recorded.
    func hasGranted(_ scope: String) async -> Bool? {
        let granted = await MainActor.run { preferences.volvoGrantedScopes }
        return Self.hasGranted(scope, in: Set(granted))
    }

    /// The restricted scope a remote command's dispatch needs; see `VolvoScopeGrants`.
    static func requiredScope(for command: RemoteCommand) -> String? {
        VolvoScopeGrants.requiredScope(for: command)
    }

    /// Persists the scope set this token actually carries. Both the authorization-code
    /// exchange and every refresh flow through `requestToken`, so this is the one place the
    /// recorded set tracks the live session. A response without a `scope` echo leaves the
    /// previous record untouched rather than wiping it with unknowns.
    private func recordGrantedScopes(_ raw: String?) async {
        let granted = Self.parseGrantedScopes(raw)
        guard !granted.isEmpty else { return }
        // The array is the per-scope gate's answer; the timestamp is the inspector's evidence
        // of when the echo was last observed. One write keeps them from disagreeing.
        await MainActor.run {
            preferences.recordVolvoGrantedScopes(granted.sorted(), at: Date())
        }
    }


    var clientID: String?
    var clientSecret: String?
    var vccApiKey: String?


    var session: URLSession
    /// The session token lifecycle: renewal margin, the grant cooldown that collapses the
    /// telemetry fan-out into one grant, single-flight, rotate-on-use persistence, and
    /// dead-grant classification. It stays private because it is confined to this actor:
    /// `accessToken` stays readable because the telemetry extensions read it directly, and
    /// `refreshToken` stays writable because `restoreSession` seeds it from the Keychain before
    /// forcing a grant.
    private let tokens: TokenLifecycle
    var accessToken: String? { tokens.accessToken }
    var refreshToken: String? {
        get { tokens.refreshToken }
        set { tokens.refreshToken = newValue }
    }
    /// PKCE sign-in flow state. The flow validates the redirect callback against the pending
    /// values before consuming them, so a stray or forged callback cannot kill the genuine
    /// sign-in; `invalid_scope` stays retryable at a narrower scope tier.
    var authorizationFlow = AuthorizationFlow<VolvoError>(
        rejected: .authenticationRequired(.callbackRejected),
        oauthError: { code, description in
            VolvoError.permissionDenied(
                operation: code == "invalid_scope" ? "invalid_scope" : (description ?? code))
        }
    )
    let keychain: KeychainStore
    let imageCache: CarImageCache
    let preferences: PreferencesStore

    var cars: [CarSummary] = []
    var selectedVIN: String?
    /// Bumped by `resetSession()`; long-running discovery captures it on entry and discards
    /// results if a reset interleaved (same rationale as the Polestar epoch guard).
    var sessionEpoch = 0
    var vehicleDetailsCache: [String: VolvoVehicleDetailsDTO] = [:]
    var optionalTelemetryCache: [String: CapabilityCacheEntry] = [:]
    /// In-flight optional telemetry tasks keyed by `"\(vin)|\(key)"` so concurrent reads
    /// coalesce onto one HTTP request instead of re-entering the actor and firing duplicates.
    var optionalTelemetryFlights: [String: (id: UUID, task: Task<any Sendable, Error>)] = [:]
    var weatherCache: [String: (latitude: String, longitude: String, epoch: Int, weather: VehicleWeather)] = [:]
    /// The car's `/commands` list per VIN. Kept apart from `optionalTelemetryCache` because this
    /// list decides whether lock, climate, engine and honk/flash are offered at all: it has its
    /// own age rule and it survives a failed refresh instead of answering "no list".
    var commandListCache: [String: AdvertisedCommandList] = [:]
    /// Where the durable per-endpoint stand-downs live: one owner for both providers, so an
    /// erase reaches them and a test can inject one over an in-memory database.
    let backoffs: ProviderBackoffStore
    var remoteCommandsInFlight: Set<String> = []
    var carImageData: [String: Data] = [:]
    var interiorImageData: [String: Data] = [:]

    /// How old the car's advertised command list may be before it is refreshed again. Shorter
    /// than the display-oriented optional-telemetry TTLs because this list is what dims or
    /// offers a control: a list that changed with a software update or a re-granted subscription
    /// must not keep a supported command looking unsupported for an hour. Long enough that the
    /// ten-requests-per-minute command budget is never the reason a refresh is skipped.
    static let commandListFreshnessWindow: TimeInterval = 15 * 60

    /// The car's advertised command names, with the moment the provider confirmed them.
    struct AdvertisedCommandList: Sendable {
        let names: Set<String>
        let fetchedAt: Date
        /// The last refresh failed, so these are the last known names rather than current ones.
        /// The probe carries this to the capability answer so the app can say so.
        let isStale: Bool

        func isFresh(within window: TimeInterval) -> Bool {
            !isStale && Date().timeIntervalSince(fetchedAt) < window
        }
    }

    /// Volvo caps the invocation/command endpoints at 10 requests/minute per Volvo ID + client.
    /// `dispatchCommand` spaces its POSTs at least this far apart so a burst of taps waits
    /// locally instead of drawing an HTTP 429, which Volvo can escalate to a longer lockout.
    static let minCommandInterval: TimeInterval = 6
    var nextCommandDispatchAt: Date?
    /// In-actor 429 cooldown so sibling `async let` requests short-circuit instead of compounding a lockout.
    var rateLimitedUntil: Date?

    @MainActor
    init(keychain: KeychainStore = .app, imageCache: CarImageCache = CarImageCache.shared) {
        self.init(keychain: keychain, imageCache: imageCache, preferences: .shared)
    }

    init(keychain: KeychainStore = .app, imageCache: CarImageCache = CarImageCache.shared,
         preferences: PreferencesStore, backoffs: ProviderBackoffStore = ProviderBackoffStore()) {
        self.keychain = keychain
        self.imageCache = imageCache
        self.preferences = preferences
        self.backoffs = backoffs
        self.tokens = TokenLifecycle(
            policy: .init(renewalMargin: Self.tokenRenewalMargin(lifetime:),
                          minimumRegrantInterval: 10),
            providerName: "Volvo",
            logger: AppLog.logger("volvo-api"),
            persist: { try keychain.saveVolvoSessionToken($0) },
            sharedStore: keychain.sharedOAuthSessionStore(for: .volvoSession),
            isDeadGrant: { error in
                if case TokenRequestFailure.deadRefreshToken = error { return true }
                return false
            }
        )
        session = Self.makeSession()
    }


    /// Volvo's client credentials are not part of the shared interface, so assembling them is
    /// this adapter's own business: a caller restores a session the same way for either brand.
    func prepareSession() async throws {
        // `PreferencesStore` is MainActor-backed; this adapter is not.
        let configuredClientID = await MainActor.run { preferences.volvoClientID }
        let clientID = configuredClientID.isEmpty ? BuiltinVolvoSecrets.clientID : configuredClientID
        let secret = (try keychain.readVolvoClientSecret()) ?? BuiltinVolvoSecrets.clientSecret
        let apiKey = (try keychain.readVolvoApiKey()) ?? BuiltinVolvoSecrets.vccApiKey
        guard !clientID.isEmpty, !secret.isEmpty, !apiKey.isEmpty else {
            throw VehicleServiceError.authenticationRequired(provider: .volvo, reason: .noStoredSession)
        }
        configure(clientID: clientID, clientSecret: secret, vccApiKey: apiKey)
    }

    func configure(clientID: String, clientSecret: String, vccApiKey: String) {
        self.clientID = clientID.trimmingCharacters(in: .whitespacesAndNewlines)
        self.clientSecret = clientSecret.trimmingCharacters(in: .whitespacesAndNewlines)
        self.vccApiKey = vccApiKey.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    var isConfigured: Bool {
        !(clientID?.isEmpty ?? true) && !(clientSecret?.isEmpty ?? true) && !(vccApiKey?.isEmpty ?? true)
    }

    func dispatchCommand(_ command: RemoteCommand, vin: String, accessToken: String) async throws -> RemoteCommandResult {
        // The endpoint name and the names the car advertises come from one table, so the
        // capability the UI shows and the path this posts to cannot drift apart.
        guard let commandName = VolvoCommandCatalog.endpoint(for: command) else {
            throw RemoteCommandError.unsupported
        }
        var bodyData = "{}".data(using: .utf8)
        if case .startEngine(let runtimeMinutes) = command {
            bodyData = "{\"runtimeMinutes\": \(max(1, min(15, runtimeMinutes)))}".data(using: .utf8)
        }
        guard let vccApiKey else { throw VolvoError.appNotConfigured }

        try await throttleCommandDispatch()

        var request = URLRequest(url: try apiURL(
            path: "/connected-vehicle/v2/vehicles/\(Self.encodePathComponent(vin))/commands/\(commandName)"
        ))
        request.httpMethod = "POST"
        request.setValue("Bearer \(accessToken)", forHTTPHeaderField: "Authorization")
        request.setValue(vccApiKey, forHTTPHeaderField: "vcc-api-key")
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = bodyData
        let data: Data
        let response: HTTPURLResponse
        do {
            (data, response) = try await perform(request, operation: "command: \(commandName)",
                                                 scope: .vehicle(vin))
        } catch VolvoError.network(let urlError) where !Self.commandNeverLeftTheMac(urlError) {
            // A timeout or a dropped connection can land after Volvo already acted. Reporting it
            // as a plain network failure reads as "nothing happened" and invites a second send.
            throw VolvoError.commandOutcomeUnknown(operation: commandName)
        }
        if let failure = VolvoError.httpFailure(statusCode: response.statusCode, retryAfter: ServiceResponseClassifier.retryAfter(from: response), operation: commandName) {
            if let detail = try? JSONDecoder.volvo.decode(VolvoCommandErrorDTO.self, from: data),
               let text = detail.text {
                // Only a genuine 403 becomes permissionDenied. Letting the body's detail text
                // replace the typed failure reclassified a 401 (needs re-authentication) and
                // a 429 (rate limit, Retry-After) as account-permission problems.
                if case .permissionDenied = failure {
                    throw VolvoError.permissionDenied(operation: "\(commandName) (\(text))")
                }
                logger.error("""
                    Volvo command \(commandName, privacy: .public) failed \
                    (HTTP \(response.statusCode, privacy: .public)): \(DiagnosticRedaction.redact(text), privacy: .private)
                    """)
            }
            // A 5xx does not say whether the vehicle acted; every 4xx is a refusal before it did.
            if case .server = failure { throw VolvoError.commandOutcomeUnknown(operation: commandName) }
            // 422 is Volvo understanding the request and declining it for this vehicle or state.
            // Its own reason is the useful message; "rejected the request" sends the reader to
            // Settings for a problem Settings cannot fix.
            if response.statusCode == 422,
               let detail = try? JSONDecoder.volvo.decode(VolvoCommandErrorDTO.self, from: data),
               let text = detail.text {
                throw RemoteCommandError.rejected(text)
            }
            throw failure
        }
        guard let envelope = try? JSONDecoder.volvo.decode(
            VolvoEnvelope<VolvoCommandResponseDTO>.self, from: data
        ), let payload = envelope.data else {
            // Volvo answered 2xx, so it accepted the request. An unreadable body is not a refusal.
            throw VolvoError.commandOutcomeUnknown(operation: commandName)
        }
        if let failureReason = payload.failureReason {
            throw RemoteCommandError.rejected(payload.text.map { "\(failureReason) (\($0))" } ?? failureReason)
        }
        if payload.readyToUnlock == true {
            let message = payload.readyToUnlockUntil.map {
                L10n.format("Vehicle is ready to unlock for %d seconds. Open a door or the trunk to complete unlocking.", $0)
            } ?? L10n.text("Vehicle is ready to unlock. Open a door or the trunk to complete unlocking.")
            return RemoteCommandResult(
                outcome: .delivered,
                message: message
            )
        }
        if let outcome = payload.outcome {
            return RemoteCommandResult(outcome: outcome, message: payload.text)
        }
        // Connected Vehicle API v2 commands are synchronous and Volvo removed the old sent-
        // command status endpoints. Never poll /commands/{id}; it is not part of v2.
        return RemoteCommandResult(outcome: .accepted, message: payload.text)
    }

    /// URL errors raised before the request left the Mac, so the command cannot have run. Any
    /// other transport error (a timeout, a lost connection, a cancelled request) may have
    /// happened after Volvo received it.
    private static func commandNeverLeftTheMac(_ error: URLError) -> Bool {
        switch error.code {
        case .notConnectedToInternet, .dataNotAllowed, .internationalRoamingOff,
             .cannotFindHost, .dnsLookupFailed, .cannotConnectToHost,
             .secureConnectionFailed, .serverCertificateUntrusted, .serverCertificateHasBadDate,
             .serverCertificateHasUnknownRoot, .serverCertificateNotYetValid,
             .appTransportSecurityRequiresSecureConnection, .badURL, .unsupportedURL:
            return true
        default:
            return false
        }
    }

    /// Serialises command POSTs to at most one per `minCommandInterval`. Concurrent callers
    /// chain: each reserves the next slot and sleeps until it, so a rapid lock→unlock still
    /// stays inside Volvo's 10 requests/minute command-endpoint quota.
    private func throttleCommandDispatch() async throws {
        let now = Date()
        let previous = nextCommandDispatchAt
        let earliest = max(now, previous ?? .distantPast)
        let reserved = earliest.addingTimeInterval(Self.minCommandInterval)
        nextCommandDispatchAt = reserved
        let wait = earliest.timeIntervalSince(now)
        guard wait > 0 else { return }
        logger.info("Delaying Volvo command \(String(format: "%.1f", wait), privacy: .public)s to respect the 10/min command limit")
        do {
            try await Task.sleep(nanoseconds: UInt64(wait * 1_000_000_000))
        } catch {
            // A cancelled wait never sends its POST, so give the slot back. Skip the rollback if a
            // later caller has already chained onto this reservation.
            if nextCommandDispatchAt == reserved { nextCommandDispatchAt = previous }
            throw error
        }
    }

    /// VINs arrive from the server and land in request paths; percent-encode the segment
    /// (the DataPortal encodes the same way) so a crafted value cannot rewrite the path.
    static func encodePathComponent(_ raw: String) -> String {
        raw.addingPercentEncoding(withAllowedCharacters: .alphanumerics.union(CharacterSet(charactersIn: "-._"))) ?? raw
    }

    /// The path embeds server-supplied data (the VIN), so a malformed value must fail the
    /// request instead of trapping at a force-unwrap. The resolved URL must stay on the
    /// API host: a value that smuggles a scheme or host change fails here, not on the wire.
    private func apiURL(path: String) throws -> URL {
        let clean = path.hasPrefix("/") ? String(path.dropFirst()) : path
        guard let url = URL(string: clean, relativeTo: apiBaseURL),
              url.scheme == apiBaseURL.scheme, url.host == apiBaseURL.host else {
            throw VolvoError.invalidResponse(operation: path)
        }
        return url.absoluteURL
    }

    func discoverVehicles(preferredVIN: String?) async throws {
        let requestEpoch = sessionEpoch
        let savedVIN: String? = if let preferredVIN, !preferredVIN.isEmpty {
            preferredVIN
        } else {
            await MainActor.run { preferences.vin(for: .volvo) }
        }
        do {
            let list: [VolvoVehicleSummaryDTO] = try await getList("/connected-vehicle/v2/vehicles",
                                                                   scope: .account)
            var summaries: [CarSummary] = []
            for entry in list {
                let details: VolvoVehicleDetailsDTO?
                do {
                    details = try await vehicleDetails(vin: entry.vin)
                } catch {
                    // Request-level failures abort discovery below rather than producing a placeholder title.
                    if Self.isRequestLevelFailure(error) { throw error }
                    details = nil
                }
                let model = details?.descriptions?.model
                let year = details?.modelYear.map(String.init)
                let title = [model, year]
                    .compactMap { $0 }.joined(separator: " · ")
                summaries.append(CarSummary(
                    vin: entry.vin,
                    title: title.isEmpty ? entry.vin : title,
                    modelName: model,
                    modelYear: year,
                    registrationNo: nil
                ))
            }
            if summaries.isEmpty, let vin = savedVIN, !vin.isEmpty {
                let nickname = await MainActor.run { preferences.vehicleNickname(for: vin) }
                summaries.append(CarSummary(vin: vin, title: nickname.isEmpty ? "Volvo" : nickname))
            }
            guard sessionEpoch == requestEpoch else { return }
            cars = summaries
            let selected = (savedVIN != nil) ? (cars.first(where: { $0.vin == savedVIN }) ?? cars.first) : cars.first
            selectedVIN = selected?.vin
        } catch {
            // Only provider-specific gaps may degrade to the saved-VIN fallback list.
            // Swallowing an auth failure or an outage here fabricated a one-car garage
            // titled "Volvo" and hid the real problem behind plausible-looking data.
            // Error descriptions can embed request paths (which contain VINs), so they are
            // logged private rather than public.
            logger.warning("Volvo vehicle discovery degraded to stored VIN: \(String(describing: error), privacy: .private)")
            if Self.isRequestLevelFailure(error) { throw error }
            if let vin = savedVIN, !vin.isEmpty {
                let nickname = await MainActor.run { preferences.vehicleNickname(for: vin) }
                guard sessionEpoch == requestEpoch else { return }
                cars = [CarSummary(vin: vin, title: nickname.isEmpty ? "Volvo" : nickname)]
                selectedVIN = vin
            } else {
                cars = []
                selectedVIN = nil
            }
        }
    }

    func vehicleDetails(vin: String) async throws -> VolvoVehicleDetailsDTO {
        if let cached = vehicleDetailsCache[vin] { return cached }
        let details: VolvoVehicleDetailsDTO = try await get("/connected-vehicle/v2/vehicles/\(Self.encodePathComponent(vin))",
                                                            scope: .vehicle(vin))
        vehicleDetailsCache[vin] = details
        return details
    }

    func exchangeCodeForToken(_ code: String, verifier: String) async throws {
        let epoch = sessionEpoch
        guard let clientID, let clientSecret else { throw VolvoError.appNotConfigured }
        var request = URLRequest(url: identityProvider.tokenURL)
        request.httpMethod = "POST"
        request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        Self.applyBasicAuth(&request, clientID: clientID, clientSecret: clientSecret)
        request.httpBody = Self.formBody([
            "grant_type": "authorization_code",
            "code": code,
            "redirect_uri": redirectURI.absoluteString,
            "code_verifier": verifier
        ])
        let token = try await requestToken(request)
        // A sign-out or restarted sign-in during the exchange must not repopulate the tokens
        // it just cleared (same guard as the Polestar grant paths).
        guard epoch == sessionEpoch else { throw CancellationError() }
        try tokens.adopt(TokenLifecycle.Grant(
            accessToken: token.accessToken,
            refreshToken: token.refreshToken,
            expiresIn: TimeInterval(token.expiresIn)))
        let issuer = identityProvider
        await MainActor.run { preferences.volvoSessionIdentity = issuer }
    }

    /// The most recent successful grant is the freshest token obtainable, so a caller arriving
    /// within a few seconds of one reuses it instead of starting another – this collapses the
    /// ~20-endpoint telemetry fan-out (and a wave of requests that all `401` at once) from
    /// several `refresh_token` grants down to one. The lifecycle enforces it as the policy's
    /// minimum regrant interval.
    static func tokenRenewalMargin(lifetime: TimeInterval) -> TimeInterval {
        // Scale to a short-lived token instead of a flat five minutes that would treat it as
        // perpetually stale, while never discarding most of a long-lived one.
        lifetime > 0 ? min(300, lifetime / 2) : 300
    }

    /// Whether `epoch` still names the live session. Consulted after every suspension so a grant
    /// that lands after a reset cannot be applied to the session that replaced it.
    func isSessionCurrent(_ epoch: Int) -> Bool { epoch == sessionEpoch }

    /// Cancels an in-flight grant without touching the session: a new authorization is about to
    /// replace it, and its rotated token must not land afterwards.
    func cancelInFlightTokenGrant() { tokens.cancelInFlightGrant() }

    /// Clears the in-memory session and any in-flight grant. The persisted token is untouched –
    /// only `signOut` and a dead grant delete that.
    func resetTokenLifecycle() { tokens.reset() }

    func hydrateStoredSessionIfValid(expectedRefreshToken: String) -> Bool {
        tokens.hydrateFromSharedStoreIfValid(expectedRefreshToken: expectedRefreshToken)
    }

    func refreshTokenIfNeeded() async throws {
        try await refreshAccessToken(force: false)
    }

    func explicitRestoreBaseline(for refreshToken: String) throws -> TokenLifecycle.ExplicitRestore? {
        let durable = try keychain.readFreshVolvoSessionToken()
        return durable == refreshToken ? nil : .init(previousDurableToken: durable)
    }

    func markStoredRefreshCredential() {
        tokens.markRefreshCredentialDurable()
    }

    func refreshAccessToken(force: Bool, replacing rejectedToken: String? = nil,
                            explicitRestore: TokenLifecycle.ExplicitRestore? = nil) async throws {
        let requestEpoch = sessionEpoch
        let reason: TokenLifecycle.Reason = force
            ? .serverRefused(rejectedToken: rejectedToken)
            : .renewalWindow
        // Captured before the closure runs so the grant does not read actor state after
        // `tokens.refresh` reloads Keychain credentials under the cross-process lock.
        let configuration = (clientID: clientID, secret: clientSecret)
        let lifecycle = tokens
        let tokenURL = identityProvider.tokenURL
        let outcome = try await tokens.refresh(
            reason, explicitRestore: explicitRestore,
            epochIsCurrent: { await self.isSessionCurrent(requestEpoch) },
            grant: {
                guard let clientID = configuration.clientID,
                      let clientSecret = configuration.secret,
                      let refreshToken = lifecycle.refreshToken, !refreshToken.isEmpty else {
                    throw VolvoError.authenticationRequired(.noStoredSession)
                }
                var request = URLRequest(url: tokenURL)
                request.httpMethod = "POST"
                request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
                Self.applyBasicAuth(&request, clientID: clientID, clientSecret: clientSecret)
                request.httpBody = Self.formBody([
                    "grant_type": "refresh_token", "refresh_token": refreshToken
                ])
                let token = try await self.requestToken(request)
                return TokenLifecycle.Grant(accessToken: token.accessToken,
                                            refreshToken: token.refreshToken,
                                            expiresIn: TimeInterval(token.expiresIn))
            }
        )
        if outcome == .deadGrant {
            await discardDeadRefreshToken(rejected: tokens.refreshToken)
            throw VolvoError.authenticationRequired(.invalidCredentials)
        }
    }

    /// Wipes the stored Volvo session – memory and Keychain – after the identity provider has
    /// declared the refresh token permanently dead (`invalid_grant` / `expired_token`). Without
    /// this, `hasResumableSession` stays `true` and the resume / garage-scan loop replays the
    /// dead token every few minutes; each replay is a failed login that counts toward Volvo's
    /// per-client lockout. Deliberately *not* triggered by a bare 401, `invalid_client`, or a
    /// network error – those can be transient or misconfiguration, and destroying a still-valid
    /// credential there is the failure mode `MultiCarFleetSwitchingTests` guards against.
    func discardDeadRefreshToken(rejected: String?) async {
        tokens.reset()
        if let rejected, (try? keychain.readFreshVolvoSessionToken()) == rejected {
            try? keychain.deleteVolvoSessionToken()
        }
        // The grant died with the session, so its recorded scopes stop answering gates.
        await MainActor.run { preferences.volvoGrantedScopes = [] }
        await MainActor.run { preferences.invalidateSessionCache() }
    }

    private func requestToken(_ request: URLRequest) async throws -> VolvoTokenResponseDTO {
        let isRefreshGrant = (request.httpBody.map { String(decoding: $0, as: UTF8.self) } ?? "")
            .contains("grant_type=refresh_token")
        let (data, response) = try await perform(request, operation: "Volvo token request",
                                                 scope: .account,
                                                 semanticError: { data, _ in Self.oauthErrorCode(in: data) })
        if response.statusCode == 400 || response.statusCode == 401 {
            if let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
                let err = json["error"] as? String ?? "auth_error"
                let desc = json["error_description"] as? String ?? ""
                logger.error("Volvo token request rejected: \(DiagnosticRedaction.redact(err), privacy: .private) - \(DiagnosticRedaction.redact(desc), privacy: .private)")
                // A 400 is not always bad credentials: `invalid_client` means the app's own
                // credentials are wrong, while anything else at 401 genuinely is a session
                // problem. Previously every 4xx here reported "invalid credentials", sending
                // users to re-enter a password that was never the issue.
                switch err {
                case "invalid_client", "unauthorized_client":
                    // The application's own credentials are refused, not the owner's account. It
                    // is what Volvo returned once it retired the original `dc-` applications, and
                    // reporting "add your client ID" there sent the owner to re-enter the same
                    // dead values.
                    throw VolvoError.appCredentialsRejected
                case let code where OAuthErrorBody.deadGrantCodes.contains(code):
                    if isRefreshGrant { throw TokenRequestFailure.deadRefreshToken }
                    throw VolvoError.authenticationRequired(.invalidCredentials)
                default:
                    throw response.statusCode == 401
                        ? VolvoError.authenticationRequired(.invalidCredentials)
                        : VolvoError.server(statusCode: response.statusCode)
                }
            }
            throw response.statusCode == 401
                ? VolvoError.authenticationRequired(.invalidCredentials)
                : VolvoError.server(statusCode: response.statusCode)
        }
        if let failure = VolvoError.httpFailure(statusCode: response.statusCode, retryAfter: ServiceResponseClassifier.retryAfter(from: response), operation: "token request") {
            throw failure
        }
        guard let decoded = try? JSONDecoder.volvo.decode(VolvoTokenResponseDTO.self, from: data),
              decoded.expiresIn > 0 else {
            throw VolvoError.decoding(operation: "token response")
        }
        await recordGrantedScopes(decoded.scope)
        return decoded
    }

    private func authenticatedGET(_ path: String, scope: VehicleLogScope) async throws -> (Data, HTTPURLResponse) {
        if let until = rateLimitedUntil {
            let remaining = until.timeIntervalSinceNow
            if remaining > 0 {
                throw VolvoError.rateLimited(retryAfter: remaining)
            }
            rateLimitedUntil = nil
        }
        try await refreshTokenIfNeeded()
        guard var token = accessToken, let vccApiKey else {
            throw VolvoError.authenticationRequired(.expiredSession)
        }
        for attempt in 0...1 {
            var request = URLRequest(url: try apiURL(path: path))
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
            request.setValue(vccApiKey, forHTTPHeaderField: "vcc-api-key")
            request.setValue("Hisingen/\(Self.appVersion)", forHTTPHeaderField: "User-Agent")
            let (data, response) = try await perform(request, operation: path, scope: scope)
            if response.statusCode == 429 {
                let retryAfter = ServiceResponseClassifier.retryAfter(from: response)
                let cooldown = max(5, min(retryAfter ?? 60, 3_600))
                let deadline = Date().addingTimeInterval(cooldown)
                if rateLimitedUntil.map({ deadline > $0 }) ?? true {
                    rateLimitedUntil = deadline
                }
                throw VolvoError.rateLimited(retryAfter: retryAfter)
            }
            if response.statusCode == 401 {
                let bodyString = String(data: data, encoding: .utf8) ?? ""
                if bodyString.localizedCaseInsensitiveContains("VCC-API-KEY") || bodyString.localizedCaseInsensitiveContains("API-KEY") {
                    throw VolvoError.appNotConfigured
                }
                if attempt == 0 {
                    try await refreshAccessToken(force: true, replacing: token)
                    guard let refreshed = accessToken else {
                        throw VolvoError.authenticationRequired(.expiredSession)
                    }
                    token = refreshed
                    continue
                }
            }
            return (data, response)
        }
        throw VolvoError.authenticationRequired(.expiredSession)
    }

    func get<T: Decodable & Sendable>(_ path: String, scope: VehicleLogScope) async throws -> T {
        let (data, response) = try await authenticatedGET(path, scope: scope)
        if response.statusCode == 403 {
            // Volvo documents 403 as "scopes missing in the Bearer token". That is not a market
            // gate: for `/location/` it means `location:read` was not granted, and the fix is the
            // approved-permissions switch in Settings. Reporting it as a regional restriction told
            // the reader to give up on something they could turn on.
            // The exception is an answer that names the market itself.
            if Self.namesMarket(data) { throw VolvoError.regionRestricted(service: path) }
            throw VolvoError.permissionDenied(operation: path)
        }
        if response.statusCode == 451 || (response.statusCode == 404 && Self.namesMarket(data)) {
            throw VolvoError.regionRestricted(service: path)
        }
        if path.hasPrefix("/location/"), response.statusCode == 404 {
            // Volvo documents this 404 as "No location found for vin": the car has no stored
            // location yet, which resolves the moment it parks somewhere. Treated as a structural
            // 404 it stood the endpoint down for an hour, so moving the car left location dark.
            throw VolvoError.temporarilyUnavailable(service: path)
        }
        if let failure = VolvoError.httpFailure(statusCode: response.statusCode, retryAfter: ServiceResponseClassifier.retryAfter(from: response), operation: path) { throw failure }
        let envelope = try? JSONDecoder.volvo.decode(VolvoEnvelope<T>.self, from: data)
        if let value = envelope?.data { return value }
        do {
            return try JSONDecoder.volvo.decode(T.self, from: data)
        } catch {
            // Keep both decode errors in the (private) log: `DecodingError` names the exact
            // missing/mismatched key, which is the difference between a five-minute diagnosis
            // and a guessing game when Volvo changes a payload shape.
            logger.error("""
                Volvo response for \(DiagnosticRedaction.redact(path), privacy: .public) matched neither envelope nor direct decoding \
                (envelope: \(String(describing: envelope?.payloadError), privacy: .private); direct: \(String(describing: error), privacy: .private))
                """)
            throw VolvoError.decoding(operation: path)
        }
    }

    /// Whether Volvo's error text gives the market as the reason. A bare status never does.
    static func namesMarket(_ data: Data) -> Bool {
        guard let error = (try? JSONDecoder.volvo.decode(VolvoCommandErrorDTO.self, from: data))?.error else { return false }
        let text = [error.message, error.description].compactMap { $0 }.joined(separator: " ").lowercased()
        return ["region", "market", "country"].contains { text.contains($0) }
    }

    func getList<T: Decodable & Sendable>(_ path: String, scope: VehicleLogScope) async throws -> [T] {
        let (data, response) = try await authenticatedGET(path, scope: scope)
        if let failure = VolvoError.httpFailure(statusCode: response.statusCode, retryAfter: ServiceResponseClassifier.retryAfter(from: response), operation: path) { throw failure }
        if let envelope = try? JSONDecoder.volvo.decode(VolvoEnvelope<[T]>.self, from: data), let list = envelope.data {
            return list
        }
        guard let direct = try? JSONDecoder.volvo.decode([T].self, from: data) else {
            throw VolvoError.decoding(operation: path)
        }
        return direct
    }


    /// One optional telemetry endpoint for one vehicle. Volvo's market-restricted and not-exposed
    /// responses are per vehicle, so the vehicle travels with the subject; the identifier is
    /// Volvo's own, which is what keeps the shared store free of brand knowledge.
    static func endpointBackoffSubject(_ key: String, vin: String) -> ProviderBackoffStore.Subject {
        ProviderBackoffStore.Subject("volvo.endpoint.\(key)", vin: vin)
    }

    func optional<Value: Sendable>(
        enabled: Bool, key: String, vin: String, bypassCache: Bool = false,
        operation: @escaping @Sendable () async throws -> Value
    ) async throws -> Value? {
        guard enabled else { return nil }
        let backoffKey = "\(vin)|\(key)"
        let subject = Self.endpointBackoffSubject(key, vin: vin)
        if let until = backoffs.blockedUntil(subject), until > Date() { return nil }
        if !bypassCache,
           let cached = optionalTelemetryCache[backoffKey], cached.expiresAt > Date(),
           let value = cached.value as? Value { return value }
        let epoch = sessionEpoch
        let flight: (id: UUID, task: Task<any Sendable, Error>)
        let coalesced: Bool
        if !bypassCache, let existing = optionalTelemetryFlights[backoffKey] {
            flight = existing
            coalesced = true
        } else {
            let newFlight = (id: UUID(), task: Task<any Sendable, Error> { try await operation() })
            if !bypassCache { optionalTelemetryFlights[backoffKey] = newFlight }
            flight = newFlight
            coalesced = false
        }
        do {
            let raw = try await withTaskCancellationHandler {
                try await flight.task.value
            } onCancel: {
                if !coalesced { flight.task.cancel() }
            }
            if !bypassCache, optionalTelemetryFlights[backoffKey]?.id == flight.id {
                optionalTelemetryFlights.removeValue(forKey: backoffKey)
            }
            guard epoch == sessionEpoch else { throw CancellationError() }
            guard let value = raw as? Value else { return nil }
            let ttl = Self.optionalTelemetryTTL(for: key)
            if ttl > 0 {
                optionalTelemetryCache[backoffKey] = CapabilityCacheEntry(
                    value: value, expiresAt: Date().addingTimeInterval(ttl))
            }
            backoffs.unblock(subject)
            return value
        } catch {
            if !bypassCache, optionalTelemetryFlights[backoffKey]?.id == flight.id {
                optionalTelemetryFlights.removeValue(forKey: backoffKey)
            }
            if error is CancellationError { throw error }
            guard let standDown = Self.optionalStandDown(for: error) else { throw error }
            backoffs.block(subject, until: Date().addingTimeInterval(standDown.duration),
                           reason: Self.failureCause(of: error).rawValue)
            switch standDown {
            case .permanent:
                logger.info("Optional Volvo endpoint restricted: \(key, privacy: .public)")
            case .transient:
                logger.warning("Optional Volvo endpoint unavailable: \(key, privacy: .public) – \(DiagnosticRedaction.describe(error), privacy: .public)")
            }
            return nil
        }
    }

    static func failureCause(of error: Error) -> ServiceFailureCause {
        switch error as? VolvoError {
        case .regionRestricted: return .region
        case .permissionDenied: return .missingPermission
        case .client(let status) where status == 404 || status == 410: return .notFound
        case .server, .network, .temporarilyUnavailable: return .temporary
        default: return .unknown
        }
    }

    /// The telemetry services standing down for this car, with the reason each one gave.
    func serviceFailures(vin: String, locationNotGranted: Bool) -> [ProviderServiceFailure] {
        let services: [(key: String, label: String, feature: AppFeature)] = [
            ("energy-state", L10n.text("Energy readings"), .chargingDetails),
            ("doors", L10n.text("Doors"), .exteriorStatus),
            ("windows", L10n.text("Windows"), .exteriorStatus),
            ("tyres", L10n.text("Tyre Pressure"), .tyreAndWarnings),
            ("warnings", L10n.text("Warnings"), .tyreAndWarnings),
            ("odometer", L10n.text("Odometer"), .vehicleHealth),
            ("diagnostics", L10n.text("Vehicle Health"), .vehicleHealth),
            ("engine-diagnostics", L10n.text("Engine"), .vehicleHealth),
            ("brakes", L10n.text("Brakes"), .vehicleHealth),
            ("fuel", L10n.text("Fuel"), .vehicleHealth),
            ("statistics", L10n.text("Trip meters"), .tripMeters),
            ("location", L10n.text("Location"), .vehicleLocation),
            ("command-accessibility", L10n.text("Availability"), .vehicleAvailability)
        ]
        return services.compactMap { service in
            if service.key == "location", locationNotGranted {
                return ProviderServiceFailure(feature: service.feature, service: service.key, label: service.label, cause: .missingPermission)
            }
            let subject = Self.endpointBackoffSubject(service.key, vin: vin)
            guard backoffs.blockedUntil(subject) != nil else { return nil }
            let cause = ServiceFailureCause(rawValue: backoffs.reason(for: subject, fallback: "")) ?? .unknown
            return ProviderServiceFailure(feature: service.feature, service: service.key, label: service.label, cause: cause)
        }
    }

    /// How long an endpoint stands down after `error`, and the two durations that answer it.
    /// A 404 is stable: the resource is simply not exposed for this vehicle or market (e.g.
    /// `/environment` on a model without the sensor). A 410 means Volvo removed the API version,
    /// which is just as permanent. Standing those down for an hour keeps a settled answer from
    /// being re-probed on every refresh; anything else is transient and gets five minutes.
    enum StandDown {
        case permanent
        case transient

        var duration: TimeInterval {
            switch self {
            case .permanent: return 60 * 60
            case .transient: return 5 * 60
            }
        }
    }

    /// Nil means the failure is request-level and must reach the caller instead of being
    /// swallowed into a fallback.
    static func optionalStandDown(for error: Error) -> StandDown? {
        guard !isGlobalFailure(error) else { return nil }
        switch error as? VolvoError {
        case .regionRestricted, .permissionDenied:
            return .permanent
        case .client(let statusCode) where statusCode == 404 || statusCode == 410:
            return .permanent
        default:
            return .transient
        }
    }

    /// Provider timestamps show that these categories change on very different timescales.
    /// Poll fast operational state normally while avoiding hourly re-downloads of multi-day
    /// diagnostics and static capability lists.
    static func optionalTelemetryTTL(for key: String) -> TimeInterval {
        switch key {
        // `commands` left this list with the command-list age rule in `advertisedCommandList`:
        // it gates controls, so it is refreshed on its own shorter window instead of this TTL.
        case "voc-subscription", "energy-capabilities":
            return 60 * 60
        case "odometer", "statistics", "fuel", "location", "brakes":
            return 15 * 60
        case "tyres", "diagnostics", "engine-diagnostics", "warnings",
             "command-accessibility":
            return 5 * 60
        default:
            return 0
        }
    }


    private static func isGlobalFailure(_ error: Error) -> Bool {
        guard let error = error as? VolvoError else { return false }
        switch error {
        case .authenticationRequired, .appNotConfigured, .appCredentialsRejected, .rateLimited: return true
        default: return false
        }
    }

    /// Request-level failures that must propagate instead of degrading to fallback data –
    /// auth problems, rate limiting, server outages, transport breakdowns.
    static func isRequestLevelFailure(_ error: Error) -> Bool {
        switch error as? VolvoError {
        case .authenticationRequired, .appNotConfigured, .appCredentialsRejected, .rateLimited, .server,
             .network, .invalidResponse, .responseTooLarge:
            return true
        default:
            return false
        }
    }


    static func applyBasicAuth(_ request: inout URLRequest, clientID: String, clientSecret: String) {
        let credentials = Data("\(clientID):\(clientSecret)".utf8).base64EncodedString()
        request.setValue("Basic \(credentials)", forHTTPHeaderField: "Authorization")
    }

    static func makeSession() -> URLSession {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = 20
        configuration.timeoutIntervalForResource = 30
        configuration.waitsForConnectivity = false
        return URLSession(configuration: configuration, delegate: CredentialRedirectGuard(), delegateQueue: nil)
    }

    private static var appVersion: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "development"
    }
}

extension JSONDecoder {
    static var volvo: JSONDecoder { .iso }
}
