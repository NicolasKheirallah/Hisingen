#if SWIFT_PACKAGE
import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport


private let liveVolvoCredentialsConfigured: Bool = {
    let environment = ProcessInfo.processInfo.environment
    return environment["HISINGEN_TEST_VOLVO_CLIENT_ID"]?.isEmpty == false
        && environment["HISINGEN_TEST_VOLVO_CLIENT_SECRET"]?.isEmpty == false
        && environment["HISINGEN_TEST_VOLVO_VCC_API_KEY"]?.isEmpty == false
        && environment["HISINGEN_TEST_VOLVO_REFRESH_TOKEN"]?.isEmpty == false
}()

// The probe tests below deliberately send credentials that Volvo's identity provider
// rejects (client_credentials and ROPC grants this client is not entitled to, plus a
// scripted Volvo ID form post). PingFederate counts every rejection towards a per-client
// lockout – running them unattended on every `swift test` locked the production client
// out of the token endpoint. They stay opt-in, and never carry a credential fallback.
private let volvoProbeRequiredVariables = [
    "HISINGEN_ENABLE_VOLVO_PROBES",
    "VOLVO_CLIENT_ID",
    "VOLVO_CLIENT_SECRET",
    "VOLVO_VCC_API_KEY",
    "VOLVO_VIN",
    "POLESTAR_LOGIN",
    "POLESTAR_PASS"
]

private let volvoProbesEnabled: Bool = {
    let environment = ProcessInfo.processInfo.environment
    return volvoProbeRequiredVariables.allSatisfy { environment[$0]?.isEmpty == false }
}()

private let volvoProbeDisabledReason: Comment = """
Volvo probe tests are opt-in: set \(volvoProbeRequiredVariables.joined(separator: ", ")). \
They burn failed-login attempts against the shared OAuth client and can lock it out.
"""

@MainActor
struct LiveVolvoReadOnlyIntegrationTests {
    @Test(.disabled(if: !liveVolvoCredentialsConfigured, "Live Volvo credentials are not configured"))
    func testResumeDiscoveryFetchAndSessionPersistence() async throws {
        let environment = ProcessInfo.processInfo.environment
        let clientID = try #require(environment["HISINGEN_TEST_VOLVO_CLIENT_ID"])
        let clientSecret = try #require(environment["HISINGEN_TEST_VOLVO_CLIENT_SECRET"])
        let vccApiKey = try #require(environment["HISINGEN_TEST_VOLVO_VCC_API_KEY"])
        let refreshToken = try #require(environment["HISINGEN_TEST_VOLVO_REFRESH_TOKEN"])
        let preferredVIN = environment["HISINGEN_TEST_VOLVO_VIN"].flatMap { $0.isEmpty ? nil : $0 }


        let keychain = KeychainStore(service: "io.kheirallah.hisingen.live-tests.\(UUID())")
        defer { try? keychain.deleteVolvoSessionToken() }
        try keychain.deleteVolvoSessionToken()
        let api = VolvoAPI(keychain: keychain)

        var features = FeatureSelection.default
        for feature in AppFeature.allCases where !feature.isRemoteControl {
            features.set(feature, enabled: true)
        }

        await api.configure(clientID: clientID, clientSecret: clientSecret, vccApiKey: vccApiKey)
        try await api.restoreSession(token: refreshToken, preferredVIN: preferredVIN, features: features)

        let cars = await api.cars
        #expect(!(cars.isEmpty))
        let resolvedVIN = await api.resolvedVIN(preferred: preferredVIN)
        let vin = try #require(resolvedVIN)

        let state = try await api.fetchVehicleState(vin: vin, features: features)
        #expect(state.identity.vin == vin)


        #expect(state.energy.batteryPercentage != nil || state.energy.rangeKm != nil
                || state.fuelSystem.rangeKm != nil || state.maintenance.odometerKm != nil)
        #expect(state.powertrain != .unknown)


        await api.resetSession()
        let persistedToken = try #require(try keychain.readVolvoSessionToken())
        if persistedToken != refreshToken {
            print("::warning::Volvo rotated the test refresh token. Renew the live-integration credential before its next run; token values are never written to logs or artifacts.")
        }
        let resumed = VolvoAPI(keychain: keychain)
        await resumed.configure(clientID: clientID, clientSecret: clientSecret, vccApiKey: vccApiKey)
        try await resumed.restoreSession(token: persistedToken, preferredVIN: vin, features: features)
        let resumedState = try await resumed.fetchVehicleState(vin: vin, features: features)
        #expect(resumedState.identity.vin == vin)

    }


    /// S31: the opt-in live sweep uses the same endpoint inventory as the fixture tests, so a
    /// green fixture run and a green live run describe the same surface. Each call goes through
    /// `VolvoAPI`'s own decode path; a provider refusal (missing scope, unsupported market,
    /// vehicle does not report the resource) is recorded distinctly from a decode failure,
    /// which fails the run.
    @Test(.disabled(if: !liveVolvoCredentialsConfigured, "Live Volvo credentials are not configured"))
    func testLiveSweepExercisesEveryFixturedEndpoint() async throws {
        let environment = ProcessInfo.processInfo.environment
        let clientID = try #require(environment["HISINGEN_TEST_VOLVO_CLIENT_ID"])
        let clientSecret = try #require(environment["HISINGEN_TEST_VOLVO_CLIENT_SECRET"])
        let vccApiKey = try #require(environment["HISINGEN_TEST_VOLVO_VCC_API_KEY"])
        let refreshToken = try #require(environment["HISINGEN_TEST_VOLVO_REFRESH_TOKEN"])
        let preferredVIN = environment["HISINGEN_TEST_VOLVO_VIN"].flatMap { $0.isEmpty ? nil : $0 }

        let keychain = KeychainStore(service: "io.kheirallah.hisingen.live-sweep.\(UUID())")
        defer { try? keychain.deleteVolvoSessionToken() }
        let api = VolvoAPI(keychain: keychain)
        await api.configure(clientID: clientID, clientSecret: clientSecret, vccApiKey: vccApiKey)
        try await api.restoreSession(token: refreshToken, preferredVIN: preferredVIN,
                                     features: FeatureSelection.default)
        let resolved = await api.resolvedVIN(preferred: preferredVIN)
        let vin = try #require(resolved)

        var decoded: [String] = []
        var refused: [String] = []
        var failed: [String] = []

        print("\n========================================================")
        print("📋 VOLVO FIXTURED-ENDPOINT LIVE SWEEP (\(VolvoFixturedEndpoint.allCases.count) endpoints)")
        for endpoint in VolvoFixturedEndpoint.allCases {
            do {
                let projection = try await endpoint.fetch(using: api, vin: vin)
                decoded.append(endpoint.title)
                print("  ✅ \(endpoint.title): \(projection)")
            } catch let error as VolvoError {
                switch error {
                case .permissionDenied, .regionRestricted, .temporarilyUnavailable, .unsupported:
                    refused.append("\(endpoint.title): \(error.errorDescription ?? "provider refused")")
                    print("  🔒 \(endpoint.title): provider refused")
                case .client(let status) where [403, 404, 410].contains(status):
                    refused.append("\(endpoint.title): HTTP \(status)")
                    print("  🔒 \(endpoint.title): HTTP \(status)")
                default:
                    failed.append("\(endpoint.title): \(error)")
                    print("  ❌ \(endpoint.title): \(error)")
                }
            } catch {
                failed.append("\(endpoint.title): \(error)")
                print("  ❌ \(endpoint.title): \(error)")
            }
        }
        print("  Decoded: \(decoded.count), refused by provider: \(refused.count), failed: \(failed.count)")
        print("========================================================\n")

        #expect(failed.isEmpty, "fixtured endpoints failed to decode: \(failed.joined(separator: "; "))")
        #expect(!decoded.isEmpty, "the live sweep decoded no endpoint; every result was a refusal: \(refused.joined(separator: "; "))")
    }

    /// Comprehensive live probe of all Volvo Developer APIs, OIDC discovery, and Connected Vehicle endpoints.
    @Test(.disabled(if: !volvoProbesEnabled, volvoProbeDisabledReason))
    func testProbeVolvoOAuthAuthorizeURL() async throws {
        let environment = ProcessInfo.processInfo.environment
        let clientID = try #require(environment["VOLVO_CLIENT_ID"])
        let clientSecret = try #require(environment["VOLVO_CLIENT_SECRET"])
        let vccApiKey = try #require(environment["VOLVO_VCC_API_KEY"])
        let email = try #require(environment["POLESTAR_LOGIN"])
        let password = try #require(environment["POLESTAR_PASS"])

        let api = VolvoAPI(keychain: KeychainStore(service: "io.kheirallah.hisingen.live-tests"))
        await api.configure(clientID: clientID, clientSecret: clientSecret, vccApiKey: vccApiKey)

        let authURL = try await api.beginSignIn()
        print("\n========================================================")
        print("🔐 VOLVO OAUTH AUTHORIZE URL PROBE")
        print("  • Authorize URL: \(authURL.absoluteString)")

        let config = URLSessionConfiguration.default
        config.httpCookieAcceptPolicy = .always
        config.httpShouldSetCookies = true
        let session = URLSession(configuration: config)

        var req = URLRequest(url: authURL)
        req.setValue("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36", forHTTPHeaderField: "User-Agent")
        let (data, response) = try await session.data(for: req)
        // TESTS-08: hard signals – the probe fails (not just prints) when the IdP does not
        // answer or the authorize form no longer exposes its authenticate action.
        let http = try #require(response as? HTTPURLResponse, "authorize probe must get an HTTP response")
        print("  • Authorize Response Status: HTTP \(http.statusCode)")
        #expect(http.statusCode < 500, "authorize endpoint returned HTTP \(http.statusCode)")
        let landingURL = http.url?.absoluteString ?? "none"
        print("  • Landing URL: \(landingURL)")

        let html = String(decoding: data, as: UTF8.self)
        print("  • HTML Length: \(html.count)")

        // Extract the authenticate URL
        if let urlStart = html.range(of: "\"url\": \""),
           let urlEnd = html[urlStart.upperBound...].range(of: "\"") {
            let authPath = String(html[urlStart.upperBound..<urlEnd.lowerBound]).replacingOccurrences(of: "\\/", with: "/")
            let fullAuthURL = URL(string: "https://auth.volvocars.com\(authPath)")!
            print("  • Found Auth Action: \(fullAuthURL.absoluteString)")

            var postReq = URLRequest(url: fullAuthURL)
            postReq.httpMethod = "POST"
            postReq.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
            postReq.setValue("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36", forHTTPHeaderField: "User-Agent")
            let postBody = "username=\(email.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? "")&password=\(password.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? "")&credentialId="
            postReq.httpBody = postBody.data(using: .utf8)

            let (postData, postResp) = try await session.data(for: postReq)
            let postHttp = try #require(postResp as? HTTPURLResponse, "form POST must get an HTTP response")
            print("  • POST Response Status: HTTP \(postHttp.statusCode)")
            print("  • Final URL after POST: \(postHttp.url?.absoluteString ?? "none")")
            #expect(postHttp.statusCode != 0, "form POST must reach a server")

            let postHtml = String(decoding: postData, as: UTF8.self)
            print("  • Checking error details in postHtml...")
            if let msgRange = postHtml.range(of: "\"message\":") {
                let rest = postHtml[msgRange.lowerBound...]
                print("  • Message Object: \(rest.prefix(300))")
            }

            var receivedCode = false
            if let finalURL = postHttp.url,
               let comps = URLComponents(url: finalURL, resolvingAgainstBaseURL: false),
               let code = comps.queryItems?.first(where: { $0.name == "code" })?.value {
                print("  🎉 RECEIVED AUTHORIZATION CODE: \(code.prefix(15))...")
                receivedCode = true
            }
            // A rejection (error message / 4xx) is a valid probe outcome; silence is not.
            let parsedRejection = postHtml.contains("\"message\":")
                || (400...499).contains(postHttp.statusCode)
            #expect(receivedCode || parsedRejection,
                    "form POST produced neither an authorization code nor a parsed rejection – the flow shape changed")
        } else {
            Issue.record("Volvo authorize form no longer exposes the authenticate action URL – form-shape regression")
        }
        print("========================================================\n")
    }

    @Test(.disabled(if: !volvoProbesEnabled, volvoProbeDisabledReason))
    func testComprehensiveVolvoAllAPIsProbeAndDump() async throws {
        let environment = ProcessInfo.processInfo.environment
        let clientID = try #require(environment["VOLVO_CLIENT_ID"])
        let clientSecret = try #require(environment["VOLVO_CLIENT_SECRET"])
        let vccApiKey = try #require(environment["VOLVO_VCC_API_KEY"])
        let vin = try #require(environment["VOLVO_VIN"])
        let login = try #require(environment["POLESTAR_LOGIN"])
        let pass = try #require(environment["POLESTAR_PASS"])

        print("\n========================================================")
        print("🔍 [1. VOLVO OIDC DISCOVERY & IDENTITY]")
        let oidcURL = URL(string: "https://volvoid.eu.volvocars.com/.well-known/openid-configuration")!
        let (oidcData, _) = try await URLSession.shared.data(from: oidcURL)
        // TESTS-08: discovery must actually answer with an OIDC document.
        let oidcJson = try #require(
            try? JSONSerialization.jsonObject(with: oidcData) as? [String: Any],
            "OIDC discovery must return a JSON document")
        #expect(oidcJson["token_endpoint"] != nil, "OIDC discovery document must contain token_endpoint")
        print("  • Token Endpoint:          \(oidcJson["token_endpoint"] ?? "N/A")")
        print("  • Authorization Endpoint:  \(oidcJson["authorization_endpoint"] ?? "N/A")")
        print("  • UserInfo Endpoint:       \(oidcJson["userinfo_endpoint"] ?? "N/A")")
        print("  • Scopes Supported Count:  \((oidcJson["scopes_supported"] as? [String])?.count ?? 0)")
        print("  • Grant Types Supported:   \(oidcJson["grant_types_supported"] ?? "N/A")")

        print("\n========================================================")
        print("🔑 [2. VOLVO TOKEN ENDPOINT PROBE]")
        var token: String? = nil

        // Probe 2a: client_credentials grant
        let tokenURL = URL(string: "https://volvoid.eu.volvocars.com/as/token.oauth2")!
        var ccReq = URLRequest(url: tokenURL)
        ccReq.httpMethod = "POST"
        ccReq.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        let authBasic = Data("\(clientID):\(clientSecret)".utf8).base64EncodedString()
        ccReq.setValue("Basic \(authBasic)", forHTTPHeaderField: "Authorization")
        ccReq.httpBody = "grant_type=client_credentials".data(using: .utf8)
        let (ccData, ccRes) = try await URLSession.shared.data(for: ccReq)
        let ccHttp = ccRes as? HTTPURLResponse
        print("  • Client Credentials Status: HTTP \(ccHttp?.statusCode ?? 0)")
        if let ccJson = try? JSONSerialization.jsonObject(with: ccData) as? [String: Any] {
            if let err = ccJson["error"] {
                print("    - Result: error=\(err), desc=\(ccJson["error_description"] ?? "")")
            } else if let tok = ccJson["access_token"] as? String {
                print("    - Acquired Client Token: \(tok.prefix(15))...")
                token = tok
            }
        }

        // Probe 2b: Resource Owner Password Credentials (ROPC)
        var ropcReq = URLRequest(url: tokenURL)
        ropcReq.httpMethod = "POST"
        ropcReq.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        ropcReq.setValue("Basic \(authBasic)", forHTTPHeaderField: "Authorization")
        let ropcBody = "grant_type=password&username=\(login.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? "")&password=\(pass.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? "")&scope=openid"
        ropcReq.httpBody = ropcBody.data(using: .utf8)
        let (ropcData, ropcRes) = try await URLSession.shared.data(for: ropcReq)
        let ropcHttp = ropcRes as? HTTPURLResponse
        print("  • ROPC Password Grant Status: HTTP \(ropcHttp?.statusCode ?? 0)")
        if let ropcJson = try? JSONSerialization.jsonObject(with: ropcData) as? [String: Any] {
            if let err = ropcJson["error"] {
                print("    - Result: error=\(err), desc=\(ropcJson["error_description"] ?? "")")
            } else if let tok = ropcJson["access_token"] as? String {
                print("    - Acquired User Token: \(tok.prefix(15))...")
                token = tok
            }
        }

        print("\n========================================================")
        print("📡 [3. VOLVO DEVELOPER API GATEWAY & LIVE ENDPOINTS]")
        print("  • Target Host:             https://api.volvocars.com")
        print("  • Client ID:               \(clientID)")
        print("  • VCC API Key:             \(vccApiKey.prefix(8))...")
        print("  • Target VIN:              \(vin)")

        // The sweep and the saved fixtures are one inventory (`VolvoFixturedEndpoint`), so it
        // lists only resources the adapter actually calls: the seven endpoints added for S31
        // (engine diagnostics, brakes, warnings, engine-status, command-accessibility,
        // commands, voc-subscription) and the read set around them. The retired energy/v1,
        // climatization-status, fuel-amount and extended-vehicle probes are gone: nothing in
        // the app calls them, so a green result said nothing about the shipping code.
        let endpoints: [(name: String, path: String, method: String)] =
            VolvoFixturedEndpoint.allCases.map { ($0.title, $0.path(vin: vin), "GET") }

        var endpointStatuses: [(endpoint: String, status: Int)] = []
        for ep in endpoints {
            let url = URL(string: "https://api.volvocars.com\(ep.path)")!
            var req = URLRequest(url: url)
            req.httpMethod = ep.method
            req.setValue(vccApiKey, forHTTPHeaderField: "vcc-api-key")
            req.setValue("application/json", forHTTPHeaderField: "Accept")
            if let token {
                req.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
            }

            let (data, res) = try await URLSession.shared.data(for: req)
            let http = res as? HTTPURLResponse
            let status = http?.statusCode ?? 0
            endpointStatuses.append((ep.name, status))
            let statusBadge = (200...299).contains(status) ? "✅ HTTP \(status)" : (status == 401 ? "🔒 HTTP 401 (Auth Required)" : "⚠️ HTTP \(status)")
            print("  • [\(ep.method)] \(ep.name.padding(toLength: 28, withPad: " ", startingAt: 0)) -> \(statusBadge)")
            if let bodyStr = String(data: data, encoding: .utf8), !bodyStr.isEmpty, status != 401 {
                let trimmed = bodyStr.trimmingCharacters(in: .whitespacesAndNewlines)
                print("    Payload: \(trimmed.prefix(120))...")
            }
        }

        // TESTS-08: hard signal – the sweep must reach at least one endpoint successfully;
        // per-endpoint 401s are expected when the deliberately-rejected grants yield no token.
        let successfulEndpoints = endpointStatuses.filter { (200...299).contains($0.status) }
        #expect(!successfulEndpoints.isEmpty,
                "the API sweep returned 0 successful endpoints: \(endpointStatuses.map { "\($0.endpoint)=\($0.status)" }.joined(separator: ", "))")
        Issue.record("Endpoint status summary: \(endpointStatuses.map { "\($0.endpoint)=\($0.status)" }.joined(separator: ", "))")

        print("\n========================================================")
        print("🎨 [4. VOLVO CAS & STUDIO IMAGE CDN PROBE]")
        let cdnURLs: [(name: String, url: String)] = [
            ("Volvo Global Image CDN", "https://images.volvocars.com/is/image/VolvoInformationTechnologyAB/xc40_exterior"),
            ("Volvo CAS Configurator V1", "https://cas.volvocars.com/image/v1/cars/volvo/2024/XC40/exterior/front-three-quarter.png"),
            ("Volvo Static Assets CDN", "https://www.volvocars.com/static/cars/xc40-recharge.png")
        ]

        for cdn in cdnURLs {
            if let u = URL(string: cdn.url) {
                var req = URLRequest(url: u)
                req.httpMethod = "HEAD"
                let (_, res) = (try? await URLSession.shared.data(for: req)) ?? (Data(), nil)
                let status = (res as? HTTPURLResponse)?.statusCode ?? 0
                print("  • \(cdn.name.padding(toLength: 28, withPad: " ", startingAt: 0)) -> HTTP \(status)")
            }
        }

        print("========================================================\n")
    }
}
#endif
