import Foundation
import Security
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

@Suite(.serialized)
@MainActor
struct PolestarAuthenticationTests {
    private func makeAPI() async -> (PolestarAPI, KeychainStore) {
        let keychain = KeychainStore(service: "io.kheirallah.hisingen.tests.auth.\(UUID())")
        let api = PolestarAPI(keychain: keychain, diagnosticLog: APIDiagnosticLogStore())
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [AuthenticationTransport.self]
        await api.installAuthenticationTestSession(URLSession(configuration: configuration))
        AuthenticationTransport.handler.set { request in
            if request.url?.path == "/userinfo" { return Data(#"{"sub":"account-a"}"#.utf8) }
            return Data(#"{"access_token":"command-access","refresh_token":"rotated-refresh","expires_in":3600}"#.utf8)
        }
        return (api, keychain)
    }

    /// The same discovered endpoints with no consumer grant: an augmented account that only
    /// holds Developer Portal credentials.
    private func makeSignedOutAPI() async -> (PolestarAPI, KeychainStore) {
        let (api, keychain) = await makeAPI()
        await api.installSignedOutTestSession()
        return (api, keychain)
    }

    private func commandCallback(_ api: PolestarAPI) async throws -> URL {
        let url = try await api.beginCommandAuthorization()
        let state = try #require(PolestarAPI.queryValue("state", from: url))
        return URL(string: "polestar-explore://explore.polestar.com?code=code&state=\(state)")!
    }

    @Test func supersededWebGrantCannotWriteTokens() async throws {
        let (api, keychain) = await makeAPI()
        let gate = AuthenticationGate()
        AuthenticationTransport.handler.set { _ in
            await gate.arriveAndWait()
            return Data(#"{"access_token":"old-access","refresh_token":"old-refresh","expires_in":3600}"#.utf8)
        }
        let exchange = Task { try await api.exchangeCodeForToken("old-code", verifier: "old-verifier") }
        await gate.waitForArrival()
        _ = try await api.beginWebAuthorization()
        await gate.release()
        do { try await exchange.value; Issue.record("Superseded grant was accepted") }
        catch { #expect(error is CancellationError) }
        // Opening a new authorization keeps the warm session usable; what must not happen is the
        // superseded exchange replacing it.
        #expect(await api.accessToken == "base-access")
        #expect(try keychain.readSessionToken() != "old-refresh")
    }

    @Test func supersededCommandGrantCannotWriteTokens() async throws {
        let (api, keychain) = await makeAPI()
        let callback = try await commandCallback(api)
        let gate = AuthenticationGate()
        AuthenticationTransport.handler.set { _ in
            await gate.arriveAndWait()
            return Data(#"{"access_token":"old-command","refresh_token":"old-refresh","expires_in":3600}"#.utf8)
        }
        let exchange = Task { try await api.completeCommandAuthorization(callbackURL: callback) }
        await gate.waitForArrival()
        _ = try await api.beginCommandAuthorization()
        await gate.release()
        do { try await exchange.value; Issue.record("Superseded command grant was accepted") }
        catch { #expect(error is CancellationError) }
        #expect(await api.commandAccessToken == nil)
        #expect(try keychain.readCommandSessionToken() == nil)
    }

    @Test func differentCommandAccountIsRejectedAndStoredSessionIsRemoved() async throws {
        let (api, keychain) = await makeAPI()
        try keychain.saveCommandSessionToken("other-account-refresh")
        AuthenticationTransport.handler.set { request in
            if request.url?.path == "/userinfo" {
                let account = request.value(forHTTPHeaderField: "Authorization") == "Bearer base-access" ? "account-a" : "account-b"
                return Data("{\"sub\":\"\(account)\"}".utf8)
            }
            return Data(#"{"access_token":"other-account-access","refresh_token":"rotated-refresh","expires_in":3600}"#.utf8)
        }
        #expect(await api.commandClientAuthorization() == .notAuthorized)
        #expect(await api.commandAccessToken == nil)
        #expect(try keychain.readCommandSessionToken() == nil)
    }

    @Test func matchingAccountCanAuthorizeAndPersistCommands() async throws {
        let (api, keychain) = await makeAPI()
        let callback = try await commandCallback(api)
        try await api.completeCommandAuthorization(callbackURL: callback)
        #expect(await api.commandClientAuthorization() == .authorized("command-access"))
        #expect(try keychain.readCommandSessionToken() == "rotated-refresh")
    }

    @Test func missingRefreshTokenCannotReuseAnOlderIndependentGrant() async throws {
        let (api, keychain) = await makeAPI()
        try keychain.saveCommandSessionToken("old-refresh")
        let callback = try await commandCallback(api)
        AuthenticationTransport.handler.set { request in
            if request.url?.path == "/userinfo" { return Data(#"{"sub":"account-a"}"#.utf8) }
            return Data(#"{"access_token":"command-access","expires_in":3600}"#.utf8)
        }
        do { try await api.completeCommandAuthorization(callbackURL: callback); Issue.record("Missing refresh token accepted") }
        catch { #expect(error is PolestarError) }
        #expect(await api.commandAccessToken == nil)
    }

    @Test func initialStorageFailureDoesNotReportAuthorizationSuccess() async throws {
        let (api, keychain) = await makeAPI()
        await api.failCommandPersistence()
        let callback = try await commandCallback(api)
        do { try await api.completeCommandAuthorization(callbackURL: callback); Issue.record("Storage failure ignored") }
        catch { #expect(error is KeychainError) }
        #expect(await api.commandAccessToken == nil)
        #expect(try keychain.readCommandSessionToken() == nil)
    }

    @Test func rotatedTokenSurvivesStorageFailureForRetry() async throws {
        let (api, keychain) = await makeAPI()
        try keychain.saveCommandSessionToken("old-refresh")
        await api.failCommandPersistence()
        #expect(await api.commandClientAuthorization() == .storageFailure)
        #expect(await api.commandRefreshToken == "rotated-refresh")
        #expect(await api.commandAccessToken == nil)
        await api.restoreCommandPersistence()
        #expect(await api.commandClientAuthorization() == .authorized("command-access"))
        #expect(try keychain.readCommandSessionToken() == "rotated-refresh")
    }

    @Test func temporaryIdentityFailureRetainsRotationWithoutAuthorizingCommands() async throws {
        let (api, keychain) = await makeAPI()
        try keychain.saveCommandSessionToken("old-refresh")
        AuthenticationTransport.handler.set { request in
            if request.url?.path == "/userinfo" { return Data("invalid JSON".utf8) }
            return Data(#"{"access_token":"command-access","refresh_token":"rotated-refresh","expires_in":3600}"#.utf8)
        }
        #expect(await api.commandClientAuthorization() == .unavailable)
        #expect(await api.commandRefreshToken == "rotated-refresh")
        #expect(await api.commandAccessToken == nil)
    }

    @Test func backgroundRestoreCannotReplaceAnInteractiveLogin() async throws {
        let (api, _) = await makeAPI()
        let (authorizeURL, _) = try await api.beginWebAuthorization()
        do {
            try await api.restoreSession(token: "old-refresh", preferredVIN: nil, features: .default)
            Issue.record("Background restore replaced the interactive request")
        } catch { #expect(error is CancellationError) }
        #expect(await api.webAuthorization.pendingState == PolestarAPI.queryValue("state", from: authorizeURL))
        await api.cancelAuthorization(state: PolestarAPI.queryValue("state", from: authorizeURL))
        #expect(await api.webAuthorization.isInProgress == false)
    }

    @Test func restoringLiveGrantDoesNotCancelAnInFlightReading() async throws {
        let (api, _) = await makeAPI()
        await api.restoreDiscovery(cars: [.init(vin: "VIN-A", title: "Polestar")], identities: [:])
        let gate = AuthenticationGate()
        let reading = Task {
            try await api.optionalCapability(PolestarReading<Int>.targetSOC, enabled: true, vin: "VIN-A") {
                await gate.arriveAndWait()
                return 80
            }
        }
        await gate.waitForArrival()
        let epoch = await api.sessionEpoch
        do {
            try await api.restoreSession(token: "base-refresh", preferredVIN: "VIN-A",
                                         features: FeatureSelection(enabled: []))
        } catch {
            Issue.record("Restoring a live grant failed: \(error)")
        }
        await gate.release()
        #expect(await api.sessionEpoch == epoch)
        do {
            #expect(try await reading.value.value == 80)
        } catch {
            Issue.record("Session restoration interrupted the active refresh: \(error)")
        }
    }

    @Test func restoringLiveGrantRenewsExpiredTokenWithoutResettingDiscovery() async throws {
        let (api, _) = await makeAPI()
        await api.restoreDiscovery(cars: [.init(vin: "VIN-A", title: "Polestar")], identities: [:])
        await api.installAccessTokenForTesting("expired-access", lifetime: 3600, remaining: -1)
        let epoch = await api.sessionEpoch
        let requests = RequestCounter()
        AuthenticationTransport.handler.set { request in
            #expect(request.url?.path == "/token")
            await requests.increment()
            return Data(#"{"access_token":"renewed-access","refresh_token":"rotated-refresh","expires_in":3600}"#.utf8)
        }
        try await api.restoreSession(token: "base-refresh", preferredVIN: "VIN-A",
                                     features: FeatureSelection(enabled: []))
        #expect(await api.accessToken == "renewed-access")
        #expect(await api.refreshToken == "rotated-refresh")
        #expect(await api.sessionEpoch == epoch)
        #expect(await api.cars.map(\.vin) == ["VIN-A"])
        #expect(await requests.value == 1)
    }

    @Test func restoringDifferentGrantStillInvalidatesThePreviousSession() async throws {
        let (api, _) = await makeAPI()
        await api.restoreDiscovery(cars: [.init(vin: "VIN-A", title: "Polestar")], identities: [:])
        let epoch = await api.sessionEpoch
        do {
            try await api.restoreSession(token: "different-refresh", preferredVIN: nil,
                                         features: FeatureSelection(enabled: []))
            Issue.record("The fixture must reject cold discovery")
        } catch {
            #expect(error is PolestarError)
        }
        #expect(await api.sessionEpoch != epoch)
        #expect(await api.cars.isEmpty)
    }

    @Test(arguments: [true, false])
    func restoringDuringARefreshKeepsOnlyTheRequestedCredential(sameCredential: Bool) async throws {
        let (api, keychain) = await makeAPI()
        defer { try? keychain.deleteSessionToken() }
        try keychain.saveSessionToken("base-refresh")
        await api.installAccessTokenForTesting("expired-access", lifetime: 3600, remaining: -1)

        let grant = AuthenticationGate()
        let discovery = AuthenticationGate()
        let subsequentGrants = RequestCounter()
        AuthenticationTransport.handler.set { request in
            switch request.url?.path {
            case "/token" where request.url?.host == "auth.example":
                await grant.arriveAndWait()
                return Data(#"{"access_token":"rotated-access","refresh_token":"rotated-refresh","expires_in":3600}"#.utf8)
            case "/.well-known/openid-configuration":
                await discovery.arriveAndWait()
                return Data(#"""
                {"issuer":"https://polestarid.eu.polestar.com",
                 "token_endpoint":"https://polestarid.eu.polestar.com/token",
                 "authorization_endpoint":"https://polestarid.eu.polestar.com/authorize"}
                """#.utf8)
            case "/token":
                await subsequentGrants.increment()
                return Data(#"{"access_token":"replacement-access","refresh_token":"replacement-rotated","expires_in":3600}"#.utf8)
            default:
                return Data(#"{"data":{"getConsumerCarsV2":[{"vin":"YS2E1111111111111","modelName":"Polestar 2"}]}}"#.utf8)
            }
        }

        let refresh = Task { try await api.refreshTokenIfNeeded() }
        await grant.waitForArrival()
        let restore = Task {
            let credential = sameCredential ? "base-refresh" : "different-refresh"
            try await api.restoreSession(token: credential, preferredVIN: nil, features: FeatureSelection(enabled: []))
        }
        await discovery.waitForArrival()
        await grant.release()
        await #expect(throws: CancellationError.self) { try await refresh.value }
        #expect(try keychain.readSessionToken() == (sameCredential ? "rotated-refresh" : "base-refresh"))
        #expect(await api.refreshToken == (sameCredential ? "rotated-refresh" : "different-refresh"))
        await discovery.release()

        try await restore.value
        let expectedToken = sameCredential ? "rotated-refresh" : "replacement-rotated"
        #expect(await api.refreshToken == expectedToken)
        #expect(try keychain.readSessionToken() == expectedToken)
        #expect(await subsequentGrants.value == (sameCredential ? 0 : 1))
    }

    @Test func signOutClearsLocallyBeforeRevocationAndCannotClearANewerSession() async throws {
        let (api, keychain) = await makeAPI()
        try keychain.saveSessionToken("base-refresh")
        try keychain.saveCommandSessionToken("command-refresh")
        try keychain.savePassword("password")
        await api.enableTestRevocation()
        let gate = AuthenticationGate()
        AuthenticationTransport.handler.set { _ in await gate.arriveAndWait(); return Data() }
        let signOut = Task { try await api.signOut() }
        await gate.waitForArrival()
        #expect(await api.accessToken == nil)
        #expect(await api.commandAccessToken == nil)
        #expect(try keychain.readSessionToken() == nil)
        #expect(try keychain.readCommandSessionToken() == nil)
        #expect(try keychain.readPassword() == nil)
        await api.installNewTestSession()
        try keychain.saveSessionToken("new-refresh")
        await gate.release()
        try await signOut.value
        #expect(await api.accessToken == "new-access")
        #expect(try keychain.readSessionToken() == "new-refresh")
    }

    @Test func identityComparisonRequiresSameSubjectOrVerifiedEmail() {
        let a = PolestarAPI.AccountIdentity(sub: "a", email: "a@example.com", emailVerified: true)
        #expect(a.matches(.init(sub: "a", email: nil, emailVerified: nil)))
        #expect(a.matches(.init(sub: "pairwise-a", email: "a@example.com", emailVerified: true)))
        #expect(!a.matches(.init(sub: "b", email: "a@example.com", emailVerified: false)))
        #expect(!a.matches(.init(sub: "b", email: "b@example.com", emailVerified: true)))
    }

    @Test func authorizationFlowRejectsWrongStateWithoutDestroyingThePendingGrant() throws {
        var flow = PolestarAuthorizationFlow()
        flow.begin(verifier: "verifier", state: "expected")
        let redirect = URL(string: "polestar-explore://explore.polestar.com")!
        let wrong = URL(string: "polestar-explore://explore.polestar.com?code=x&state=wrong")!
        #expect(throws: PolestarError.self) {
            try flow.consume(callbackURL: wrong, redirectURL: redirect)
        }
        #expect(flow.pendingState == "expected")
        #expect(flow.isInProgress)
    }

    @Test func authorizationFlowExpiresAndInvalidatesAbandonedPKCESecrets() throws {
        var flow = PolestarAuthorizationFlow()
        let startedAt = Date(timeIntervalSince1970: 1_000)
        flow.begin(verifier: "verifier", state: "expected", now: startedAt)
        let redirect = URL(string: "polestar-explore://explore.polestar.com")!
        let callback = URL(string: "polestar-explore://explore.polestar.com?code=x&state=expected")!
        #expect(throws: PolestarError.self) {
            try flow.consume(
                callbackURL: callback, redirectURL: redirect,
                now: startedAt.addingTimeInterval(601), maximumAge: 600
            )
        }
        #expect(flow.pendingState == nil)
        #expect(!flow.isInProgress)
    }

    @Test func shortLivedAccessTokenIsReusedUntilItsActualRenewalWindow() async throws {
        let (api, _) = await makeAPI()
        let requests = RequestCounter()
        AuthenticationTransport.handler.set { request in
            if request.url?.path == "/token" { await requests.increment() }
            return Data(#"{"access_token":"refreshed-access","refresh_token":"rotated-refresh","expires_in":300}"#.utf8)
        }

        await api.installAccessTokenForTesting("short-lived", lifetime: 300, remaining: 240)
        let tasks = (0..<20).map { _ in Task { try await api.refreshTokenIfNeeded(); return await api.accessToken } }
        var tokens: [String?] = []
        for task in tasks { tokens.append(try await task.value) }

        #expect(tokens.allSatisfy { $0 == "short-lived" })
        #expect(await requests.value == 0)
        #expect(PolestarAPI.tokenRenewalMargin(lifetime: 300) == 30)
    }

    @Test func concurrentExpiryRefreshesUseOneTokenGrant() async throws {
        let (api, _) = await makeAPI()
        let requests = RequestCounter()
        AuthenticationTransport.handler.set { request in
            if request.url?.path == "/token" { await requests.increment() }
            try? await Task.sleep(for: .milliseconds(50))
            return Data(#"{"access_token":"refreshed-access","refresh_token":"rotated-refresh","expires_in":300}"#.utf8)
        }
        await api.installAccessTokenForTesting("expired", lifetime: 300, remaining: -1)

        let tasks = (0..<20).map { _ in Task { try await api.refreshTokenIfNeeded(); return await api.accessToken } }
        var tokens: [String?] = []
        for task in tasks { tokens.append(try await task.value) }

        #expect(tokens.allSatisfy { $0 == "refreshed-access" })
        #expect(await requests.value == 1)
    }

    @Test func lateUnauthorizedResponseDoesNotRefreshANewerTokenAgain() async throws {
        let (api, _) = await makeAPI()
        let requests = RequestCounter()
        AuthenticationTransport.handler.set { request in
            if request.url?.path == "/token" { await requests.increment() }
            return Data(#"{"access_token":"new-access","refresh_token":"rotated-refresh","expires_in":300}"#.utf8)
        }
        await api.installAccessTokenForTesting("rejected-access", lifetime: 300, remaining: 200)

        try await api.refreshAccessToken(force: true, replacing: "rejected-access")
        try await api.refreshAccessToken(force: true, replacing: "rejected-access")

        #expect(await requests.value == 1)
        #expect(await api.accessToken == "new-access")
    }

    // MARK: - Command authorization needs a consumer Polestar ID session

    /// The browser step mints a command grant that `verifyCommandAccount` checks against the
    /// consumer session, and every invocation is dispatched with that same session. With no
    /// session the round-trip used to complete in the browser and then throw the grant away,
    /// so the step has to be refused before a browser opens at all.
    @Test func commandAuthorizationNeedsAConsumerSessionBeforeItOpensTheBrowser() async throws {
        let (api, _) = await makeSignedOutAPI()
        let requests = RequestCounter()
        AuthenticationTransport.handler.set { request in
            await requests.increment()
            return Data()
        }
        do {
            _ = try await api.beginCommandAuthorization()
            Issue.record("The browser step was offered without a Polestar ID session")
        } catch let error as PolestarError {
            guard case .authenticationRequired(.noStoredSession) = error else {
                Issue.record("Expected noStoredSession before the browser, got \(error)")
                return
            }
        }
        #expect(await requests.value == 0)
    }

    /// A missing consumer session is the session's problem, not the command grant's: it must
    /// report "no session" instead of a stale-session error, and must not clear a healthy grant.
    @Test func commandTokenRefreshKeepsTheGrantWhenTheConsumerSessionIsGone() async throws {
        let (api, keychain) = await makeSignedOutAPI()
        try keychain.saveCommandSessionToken("command-refresh")
        #expect(await api.commandClientAuthorization() == .unavailable)
        #expect(await api.commandRefreshToken == "rotated-refresh")
        #expect(try keychain.readCommandSessionToken() == "rotated-refresh")
    }

    @Test func commandVerificationWithoutAConsumerSessionReportsNoStoredSession() async throws {
        let (api, _) = await makeSignedOutAPI()
        do {
            try await api.verifyCommandAccount(accessToken: "command-access")
            Issue.record("Verification passed without a consumer session")
        } catch let error as PolestarError {
            guard case .authenticationRequired(.noStoredSession) = error else {
                Issue.record("Expected noStoredSession, got \(error)")
                return
            }
        }
    }
}

private extension PolestarAPI {
    func installAuthenticationTestSession(_ transport: URLSession) {
        session.invalidateAndCancel()
        session = transport
        authorizationEndpoint = URL(string: "https://auth.example/authorize")!
        tokenEndpoint = URL(string: "https://auth.example/token")!
        userinfoEndpoint = URL(string: "https://auth.example/userinfo")!
        accessToken = "base-access"
        refreshToken = "base-refresh"
        tokenExpiry = Date().addingTimeInterval(3600)
    }
    /// Endpoints are discovered, but no consumer Polestar ID grant exists: the state a
    /// Developer-Portal-only augmented account sits in.
    func installSignedOutTestSession() {
        accessToken = nil
        refreshToken = nil
        tokenExpiry = nil
    }
    func failCommandPersistence() { saveCommandToken = { _ in throw KeychainError.status(errSecAuthFailed) } }
    func restoreCommandPersistence() { saveCommandToken = { [keychain] in try keychain.saveCommandSessionToken($0) } }
    func enableTestRevocation() { revocationEndpoint = URL(string: "https://auth.example/revoke")! }
    func installNewTestSession() { accessToken = "new-access"; refreshToken = "new-refresh" }
    func installAccessTokenForTesting(_ token: String, lifetime: TimeInterval, remaining: TimeInterval) {
        accessToken = token
        refreshToken = "base-refresh"
        tokenLifetime = lifetime
        tokenExpiry = Date().addingTimeInterval(remaining)
    }
}

private actor RequestCounter {
    private(set) var value = 0
    func increment() { value += 1 }
}

private actor AuthenticationGate {
    private var arrived = false
    private var released = false
    private var arrivalWaiters: [CheckedContinuation<Void, Never>] = []
    private var releaseWaiters: [CheckedContinuation<Void, Never>] = []
    func arriveAndWait() async {
        arrived = true
        arrivalWaiters.forEach { $0.resume() }
        arrivalWaiters = []
        if !released { await withCheckedContinuation { releaseWaiters.append($0) } }
    }
    func waitForArrival() async {
        if !arrived { await withCheckedContinuation { arrivalWaiters.append($0) } }
    }
    func release() {
        released = true
        releaseWaiters.forEach { $0.resume() }
        releaseWaiters = []
    }
}

private final class AuthenticationHandler: @unchecked Sendable {
    private let lock = NSLock()
    private var handler: @Sendable (URLRequest) async -> Data = { _ in Data() }
    func set(_ handler: @escaping @Sendable (URLRequest) async -> Data) {
        lock.lock(); defer { lock.unlock() }; self.handler = handler
    }
    func get() -> @Sendable (URLRequest) async -> Data {
        lock.lock(); defer { lock.unlock() }; return handler
    }
}

private final class AuthenticationTransport: URLProtocol {
    static let handler = AuthenticationHandler()
    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func stopLoading() {}
    override func startLoading() {
        let respond = Self.handler.get()
        nonisolated(unsafe) let loader = self
        Task { @Sendable [respond] in
            let data = await respond(loader.request)
            let response = HTTPURLResponse(url: loader.request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!
            loader.client?.urlProtocol(loader, didReceive: response, cacheStoragePolicy: .notAllowed)
            loader.client?.urlProtocol(loader, didLoad: data)
            loader.client?.urlProtocolDidFinishLoading(loader)
        }
    }
}
