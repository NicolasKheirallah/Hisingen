import Foundation
import Testing
@testable import Hisingen
@testable import HisingenDomain
@testable import HisingenSupport

struct PolestarKeycloakSignInPageTests {
    @Test func loginActionIsUnescapedAndRestrictedToPolestarKeycloak() {
        let html = #"""
        <script>
        const kcContext = {
            "url": {
                "loginAction": "https:\/\/auth.polestar.com\/realms\/polestar\/login-actions\/authenticate?session_code=abc&amp;execution=1"
            },
            "pageId": "login"
        };
        </script>
        """#
        let base = URL(string: "https://auth.polestar.com/realms/polestar/login")!

        let action = PolestarSignInPage.keycloakLoginAction(in: html, relativeTo: base)

        #expect(action?.absoluteString ==
                "https://auth.polestar.com/realms/polestar/login-actions/authenticate?session_code=abc&execution=1")
        #expect(PolestarSignInPage.keycloakPageID(in: html) == "login")
    }

    @Test func loginActionCannotRedirectCredentialsToAnotherHost() {
        let html = #"""
        {"loginAction":"https://evil.example/collect","pageId":"login"}
        """#
        #expect(PolestarSignInPage.keycloakLoginAction(in: html, relativeTo: nil) == nil)
    }

    @Test func keycloakCredentialErrorsAreRecognized() {
        #expect(PolestarSignInPage.rejectsCredentials(
            #"<span>Invalid username or password.</span>"#
        ))
    }

    @Test func javascriptURLHexAndUnicodeEscapesAreUnwrapped() {
        #expect(PolestarSignInPage.unescapeKeycloakURL(
            #"https:\x2f\/auth.polestar.com\u002fpath\u0026x=1"#
        ) == "https://auth.polestar.com/path&x=1")
    }
}

@Suite(.serialized)
@MainActor
struct PolestarKeycloakAuthenticationTests {
    private func makeAPI(_ initialPage: KeycloakFixture.InitialPage = .keycloak) async -> PolestarAPI {
        await KeycloakTransport.fixture.reset(initialPage: initialPage)
        let api = PolestarAPI(
            keychain: KeychainStore(service: "io.kheirallah.hisingen.tests.keycloak.\(UUID())"),
            diagnosticLog: APIDiagnosticLogStore()
        )
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [KeycloakTransport.self]
        await api.configureCandidate(
            configuration: configuration,
            tokenEndpoint: URL(string: "https://polestarid.eu.polestar.com/token"),
            authorizationEndpoint: URL(string: "https://polestarid.eu.polestar.com/as/authorize"),
            userinfoEndpoint: nil,
            revocationEndpoint: nil
        )
        return api
    }

    @Test func completesKeycloakLoginAndPostsTheExpectedFields() async throws {
        let api = await makeAPI()

        let result = try await api.obtainAuthorizationCode(
            email: "driver@example.com",
            password: "secret+value"
        )

        #expect(result.code == "keycloak-code")
        #expect(!result.verifier.isEmpty)
        #expect(await KeycloakTransport.fixture.formValue("username") == "driver@example.com")
        #expect(await KeycloakTransport.fixture.formValue("password") == "secret+value")
        #expect(await KeycloakTransport.fixture.formValue("credentialId") == "")
    }

    @Test func keycloakRejectedPasswordKeepsTheCredentialError() async throws {
        let api = await makeAPI()

        do {
            _ = try await api.obtainAuthorizationCode(
                email: "driver@example.com",
                password: "wrong"
            )
            Issue.record("Rejected credentials were accepted")
        } catch let error as PolestarError {
            guard case .authenticationRequired(.invalidCredentials) = error else {
                Issue.record("Expected invalidCredentials, got \(error)")
                return
            }
        }
    }

    @Test(arguments: [
        "login-otp", "login-config-totp", "login-update-password",
        "login-verify-email", "select-authenticator"
    ])
    func keycloakAdditionalStepUsesInteractiveFallback(_ pageID: String) async throws {
        let api = await makeAPI()
        await KeycloakTransport.fixture.setAdditionalStep(pageID)

        do {
            _ = try await api.obtainAuthorizationCode(
                email: "driver@example.com",
                password: "secret+value"
            )
            Issue.record("Additional Keycloak step completed without user interaction")
        } catch let error as PolestarError {
            guard case .authenticationRequired(.additionalStepRequired) = error else {
                Issue.record("Expected additionalStepRequired, got \(error)")
                return
            }
        }
    }

    @Test func legacyPingFederateLoginStillCompletes() async throws {
        let api = await makeAPI(.legacy)

        let result = try await api.obtainAuthorizationCode(
            email: "driver@example.com",
            password: "secret+value"
        )

        #expect(result.code == "legacy-code")
        #expect(await KeycloakTransport.fixture.formValue("pf.username") == "driver@example.com")
        #expect(await KeycloakTransport.fixture.formValue("pf.pass") == "secret+value")
    }

    @Test func malformedInterceptedCallbackRemainsAnAuthenticationFailure() async throws {
        let api = await makeAPI()
        await KeycloakTransport.fixture.omitCallbackCode()

        do {
            _ = try await api.obtainAuthorizationCode(
                email: "driver@example.com",
                password: "secret+value"
            )
            Issue.record("Callback without a code was accepted")
        } catch let error as PolestarError {
            guard case .authenticationRequired(.callbackRejected) = error else {
                Issue.record("Expected callbackRejected, got \(error)")
                return
            }
        }
    }

    @Test func wrongStateDoesNotReturnAKeycloakAuthorizationCode() async throws {
        let api = await makeAPI()
        await KeycloakTransport.fixture.useWrongCallbackState()

        do {
            _ = try await api.obtainAuthorizationCode(
                email: "driver@example.com",
                password: "secret+value"
            )
            Issue.record("Callback with the wrong state was accepted")
        } catch let error as PolestarError {
            guard case .authenticationRequired(.callbackRejected) = error else {
                Issue.record("Expected callbackRejected, got \(error)")
                return
            }
        }
    }
}

private actor KeycloakFixture {
    enum InitialPage: Sendable, Equatable {
        case keycloak
        case legacy
    }

    private var initialPage = InitialPage.keycloak
    private var additionalStep: String?
    private var state: String?
    private var form: [String: String] = [:]
    private var shouldOmitCallbackCode = false
    private var shouldUseWrongCallbackState = false

    func reset(initialPage: InitialPage) {
        self.initialPage = initialPage
        additionalStep = nil
        state = nil
        form = [:]
        shouldOmitCallbackCode = false
        shouldUseWrongCallbackState = false
    }

    func setAdditionalStep(_ pageID: String) {
        additionalStep = pageID
    }

    func omitCallbackCode() {
        shouldOmitCallbackCode = true
    }

    func useWrongCallbackState() {
        shouldUseWrongCallbackState = true
    }

    func formValue(_ key: String) -> String? {
        form[key]
    }

    func response(for request: KeycloakTransport.Request) -> KeycloakTransport.Response {
        guard let url = request.url else {
            return .init(statusCode: 500, headers: [:], body: Data())
        }
        switch (url.host, url.path, request.method) {
        case ("polestarid.eu.polestar.com", "/as/authorize", "GET"):
            state = URLComponents(url: url, resolvingAgainstBaseURL: false)?
                .queryItems?.first(where: { $0.name == "state" })?.value
            if initialPage == .legacy {
                return html(#"<form action="/as/legacy/resume"></form>"#)
            }
            return redirect(
                "https://auth.polestar.com/realms/polestar/protocol/openid-connect/auth?client_id=test"
            )
        case ("auth.polestar.com", "/realms/polestar/protocol/openid-connect/auth", "GET"):
            return html(Self.keycloakPage(pageID: "login"))
        case ("auth.polestar.com", "/realms/polestar/login-actions/authenticate", "POST"):
            form = Self.decodeForm(request.body)
            if form["password"] != "secret+value" {
                return html(Self.keycloakPage(
                    pageID: "login",
                    message: "Invalid username or password."
                ))
            }
            if let additionalStep {
                return html(Self.keycloakPage(pageID: additionalStep))
            }
            return redirect("https://polestarid.eu.polestar.com/sp/keycloak/cb.openid?code=broker-code")
        case ("polestarid.eu.polestar.com", "/sp/keycloak/cb.openid", "GET"):
            return redirect("/as/keycloak/resume/as/authorization.ping")
        case ("polestarid.eu.polestar.com", "/as/keycloak/resume/as/authorization.ping", "GET"):
            return authorizationRedirect(code: "keycloak-code")
        case ("polestarid.eu.polestar.com", "/as/legacy/resume", "POST"):
            form = Self.decodeForm(request.body)
            return authorizationRedirect(code: "legacy-code")
        default:
            return .init(statusCode: 404, headers: [:], body: Data("unexpected request".utf8))
        }
    }

    private func html(_ body: String) -> KeycloakTransport.Response {
        .init(statusCode: 200, headers: ["Content-Type": "text/html"], body: Data(body.utf8))
    }

    private func redirect(_ location: String) -> KeycloakTransport.Response {
        .init(statusCode: 302, headers: ["Location": location], body: Data())
    }

    private func authorizationRedirect(code: String) -> KeycloakTransport.Response {
        let codeQuery = shouldOmitCallbackCode ? "" : "code=\(code)&"
        let callbackState = shouldUseWrongCallbackState ? "wrong" : state ?? "missing"
        return redirect(
            "https://www.polestar.com/sign-in-callback?\(codeQuery)state=\(callbackState)"
        )
    }

    private static func decodeForm(_ body: Data) -> [String: String] {
        var components = URLComponents()
        components.percentEncodedQuery = String(decoding: body, as: UTF8.self)
        return Dictionary(
            uniqueKeysWithValues: (components.queryItems ?? []).compactMap { item in
                item.value.map { (item.name, $0) }
            }
        )
    }

    private static func keycloakPage(pageID: String, message: String? = nil) -> String {
        let summary = message.map { #""summary": "\#($0)","# } ?? ""
        return #"""
        <script>
        const kcContext = {
            "url": {
                "loginAction": "https:\/\/auth.polestar.com\/realms\/polestar\/login-actions\/authenticate?session_code=abc&amp;execution=1&amp;client_id=test"
            },
            "message": { \#(summary) "type": "error" },
            "pageId": "\#(pageID)"
        };
        </script>
        """#
    }
}

private final class KeycloakTransport: URLProtocol {
    struct Request: Sendable {
        let url: URL?
        let method: String
        let body: Data
    }

    struct Response: Sendable {
        let statusCode: Int
        let headers: [String: String]
        let body: Data
    }

    static let fixture = KeycloakFixture()

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func stopLoading() {}

    override func startLoading() {
        let request = Request(
            url: request.url,
            method: request.httpMethod ?? "GET",
            body: Self.readBody(from: request)
        )
        nonisolated(unsafe) let loader = self
        Task { @Sendable in
            let result = await Self.fixture.response(for: request)
            let response = HTTPURLResponse(
                url: loader.request.url!,
                statusCode: result.statusCode,
                httpVersion: nil,
                headerFields: result.headers
            )!
            if (300...399).contains(result.statusCode),
               let location = result.headers.first(where: {
                   $0.key.caseInsensitiveCompare("Location") == .orderedSame
               })?.value,
               let target = URL(string: location, relativeTo: loader.request.url)?.absoluteURL {
                loader.client?.urlProtocol(
                    loader,
                    wasRedirectedTo: URLRequest(url: target),
                    redirectResponse: response
                )
                loader.client?.urlProtocolDidFinishLoading(loader)
                return
            }
            loader.client?.urlProtocol(loader, didReceive: response, cacheStoragePolicy: .notAllowed)
            loader.client?.urlProtocol(loader, didLoad: result.body)
            loader.client?.urlProtocolDidFinishLoading(loader)
        }
    }

    private static func readBody(from request: URLRequest) -> Data {
        if let body = request.httpBody { return body }
        guard let stream = request.httpBodyStream else { return Data() }
        stream.open()
        defer { stream.close() }
        var result = Data()
        var buffer = [UInt8](repeating: 0, count: 1024)
        while stream.hasBytesAvailable {
            let count = stream.read(&buffer, maxLength: buffer.count)
            guard count > 0 else { break }
            result.append(buffer, count: count)
        }
        return result
    }
}
