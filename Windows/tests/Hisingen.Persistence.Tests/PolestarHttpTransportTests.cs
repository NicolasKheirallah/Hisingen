using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class PolestarHttpTransportTests
{
    private const string Vin = "YSMVSEDE6PL147228";
    private const string Account = "account-1";
    private const string Login = "reader@example.test";
    private const string Password = "not-a-real-password";
    private const string MobileAccess = "mobile-access-token";
    private const string PortalAccess = "portal-access-token";

    private const string KeycloakAction =
        "https://auth.polestar.com/realms/polestar/login-actions/authenticate"
        + "?session_code=session-7&execution=9f2a&tab_id=tab-7&client_id=volvocars-pingfederate-client";

    private static readonly Uri TokenEndpoint = new("https://polestarid.eu.polestar.com/as/token.oauth2");
    private static readonly Uri PortalBase = new("https://pc-api.polestar.com/eu-north-1/data-portal/m2m/");
    private static readonly Uri M2mEndpoint = new("https://pc-api.polestar.com/eu-north-1/data-portal/m2m/token");

    [TestMethod]
    public void TrustedHttpRedirectsAreUpgradedBeforeTheNextHop()
    {
        var upgraded = PolestarHttpTransport.UpgradeTrustedRedirect(
            new Uri("http://polestarid.eu.polestar.com/sp/8f3d/cb.openid?x=1"));
        Assert.AreEqual(
            "https://polestarid.eu.polestar.com/sp/8f3d/cb.openid?x=1", upgraded.AbsoluteUri);

        var untrusted = new Uri("http://example.invalid/sp/cb");
        Assert.AreEqual(untrusted, PolestarHttpTransport.UpgradeTrustedRedirect(untrusted));
    }

    [TestMethod]
    public async Task MobileLoginExchangesTheCodeAndKeepsTheGrantInMemory()
    {
        var handler = new FakeHandler(MobileSequence);
        using var transport = new PolestarHttpTransport(handler, TimeSpan.FromSeconds(5), Options());

        var grant = await transport.LoginAsync(Login, Password);

        Assert.AreEqual(MobileAccess, grant.AccessToken);
        Assert.AreEqual("mobile-refresh", grant.RefreshToken);
        Assert.AreEqual(MobileAccess, transport.MobileTokens?.AccessToken);
        Assert.AreEqual(MobileAccess, transport.Tokens?.AccessToken);
        Assert.AreEqual(3, handler.Calls.Count);
        var tokenPost = handler.Calls.Single(call => call.Uri == TokenEndpoint);
        StringAssert.Contains(tokenPost.Body!, "grant_type=authorization_code");
        StringAssert.Contains(tokenPost.Body!, "code=code-1");
        StringAssert.Contains(tokenPost.Body!, "code_verifier=");
        var credentialPost = handler.Calls.Single(call => call.Uri.AbsolutePath == "/as/form99/resume");
        StringAssert.Contains(credentialPost.Body!, "pf.username=reader%40example.test");
        StringAssert.Contains(credentialPost.Body!, $"pf.pass={Password}");
    }

    [TestMethod]
    public async Task PortalGrantUsesClientCredentialsWithoutKeepingTheSecret()
    {
        var handler = new FakeHandler(call => call.Uri == M2mEndpoint
            ? Json("{\"accessToken\":\"" + PortalAccess + "\",\"expiresIn\":3600,\"tokenType\":\"Bearer\"}")
            : throw new InvalidOperationException("Unmapped request; live calls are disabled."));
        using var transport = new PolestarHttpTransport(handler, TimeSpan.FromSeconds(5), Options());

        var grant = await transport.RequestPortalTokenAsync();

        Assert.AreEqual(PortalAccess, grant.AccessToken);
        Assert.IsNull(grant.RefreshToken);
        Assert.AreEqual(PortalAccess, transport.PortalTokens?.AccessToken);
        Assert.AreEqual(1, handler.Calls.Count);
        StringAssert.Contains(handler.Calls[0].Body!, "\"clientId\":\"portal-client\"");
        StringAssert.Contains(handler.Calls[0].Body!, "\"clientSecret\":\"portal-secret\"");
        Assert.AreEqual("application/json", handler.Calls[0].Headers["Content-Type"]);
    }

    [TestMethod]
    public async Task A429ResponseMapsRetryAfterAndDropsTheUpstreamBody()
    {
        var handler = new FakeHandler(_ =>
        {
            var response = Json("{\"upstream\":\"secret-body\"}", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(12));
            return response;
        });
        using var transport = new PolestarHttpTransport(handler, TimeSpan.FromSeconds(5), Options());

        var response = await transport.SendAsync(
            new Uri(PortalBase, "v1/vehicles"), new Dictionary<string, string>(), null, CancellationToken.None);

        Assert.AreEqual(429, response.StatusCode);
        Assert.IsTrue(response.IsQuotaExhausted);
        Assert.AreEqual(12, transport.LastRetryAfterSeconds!.Value);
        Assert.AreEqual(12, response.RetryAfterSeconds!.Value, "The provider must see the captured retry window.");
        StringAssert.Contains(response.Body, "retryAfterSeconds");
        Assert.IsFalse(response.Body.Contains("secret-body", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task AnUnauthorizedResponseIsSanitized()
    {
        var handler = new FakeHandler(_ => Json(
            "{\"access_token\":\"leaked-token\"}", HttpStatusCode.Unauthorized));
        using var transport = new PolestarHttpTransport(handler, TimeSpan.FromSeconds(5), Options());

        var response = await transport.SendAsync(
            new Uri(PortalBase, "v1/vehicles"),
            new Dictionary<string, string> { ["Authorization"] = "Bearer presented-token" },
            null,
            CancellationToken.None);

        Assert.AreEqual(401, response.StatusCode);
        Assert.AreEqual("{\"error\":\"http\"}", response.Body);
        Assert.IsFalse(response.Body.Contains("leaked-token", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task MalformedTokenJsonThrowsWithoutEchoingTheBody()
    {
        const string marker = "never-echo-this-token";
        var handler = new FakeHandler(_ => Json("{\"access_token\":\"" + marker + "\""));
        using var transport = new PolestarHttpTransport(handler, TimeSpan.FromSeconds(5), Options());

        var exception = await Assert.ThrowsExactlyAsync<PolestarProviderException>(
            async () => await transport.RequestPortalTokenAsync());

        Assert.AreEqual("The Polestar token response was malformed.", exception.Message);
        Assert.IsFalse(exception.Message.Contains(marker, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task TheVerifierRefusesWithoutTheExplicitAllowLiveFlag()
    {
        var handler = new FakeHandler(_ => throw new InvalidOperationException("Live calls are disabled."));
        using var transport = new PolestarHttpTransport(handler, TimeSpan.FromSeconds(5), Options());
        var verifier = new LivePolestarVerifier(transport, Credentials());

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await verifier.VerifyAsync(allowLive: false));

        Assert.AreEqual(0, handler.Calls.Count);
    }

    [TestMethod]
    public async Task TheVerifierReturnsARedactedSummaryAfterOneLoginAndOneRead()
    {
        var handler = new FakeHandler(VerifySequence);
        using var transport = new PolestarHttpTransport(handler, TimeSpan.FromSeconds(5), Options());
        var verifier = new LivePolestarVerifier(transport, Credentials());

        var summary = await verifier.VerifyAsync(allowLive: true);

        Assert.AreEqual(1, summary.LoginCount);
        Assert.AreEqual(1, summary.DiscoveryVehicleCount);
        Assert.AreEqual(4, summary.ObservedReadingCount);
        CollectionAssert.AreEqual(new[] { "targetSoc" }, summary.MissingReadings.ToArray());
        Assert.AreEqual(ReadingProvenance.Observed, summary.Provenance["battery"]);
        Assert.AreEqual(ReadingProvenance.Unavailable, summary.Provenance["targetSoc"]);
        Assert.IsFalse(summary.QuotaExhausted);
        Assert.AreEqual(7, handler.Calls.Count);

        var discovery = handler.Calls.Single(call => call.Uri.AbsolutePath.EndsWith("/v1/vehicles", StringComparison.Ordinal));
        Assert.AreEqual($"Bearer {PortalAccess}", discovery.Headers["Authorization"]);
        Assert.AreEqual("application/json", discovery.Headers["Accept"]);
        Assert.AreEqual(Account, discovery.Headers["x-client-id"]);

        var text = summary.ToString();
        Assert.IsFalse(text.Contains(MobileAccess, StringComparison.Ordinal));
        Assert.IsFalse(text.Contains(PortalAccess, StringComparison.Ordinal));
        Assert.IsFalse(text.Contains(Password, StringComparison.Ordinal));
        Assert.IsFalse(text.Contains(Vin, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task MobileLoginAcceptsAnAbsoluteFormActionAndAJsonAuthorizationCode()
    {
        var handler = new FakeHandler(AbsoluteActionSequence);
        using var transport = new PolestarHttpTransport(handler, TimeSpan.FromSeconds(5), Options());

        var grant = await transport.LoginAsync(Login, Password);

        Assert.AreEqual(MobileAccess, grant.AccessToken);
        Assert.AreEqual(4, handler.Calls.Count);
        var tokenPost = handler.Calls.Single(call => call.Uri == TokenEndpoint);
        StringAssert.Contains(tokenPost.Body!, "code=code-2");
    }

    [TestMethod]
    public async Task MobileLoginFollowsAResumeParameterAndAHiddenCallbackInput()
    {
        var handler = new FakeHandler(ResumeLocationSequence);
        using var transport = new PolestarHttpTransport(handler, TimeSpan.FromSeconds(5), Options());

        var grant = await transport.LoginAsync(Login, Password);

        Assert.AreEqual(MobileAccess, grant.AccessToken);
        Assert.AreEqual(4, handler.Calls.Count);
        Assert.IsTrue(handler.Calls.Any(call => call.Uri.AbsolutePath == "/as/form99/resume/verify"));
        var tokenPost = handler.Calls.Single(call => call.Uri == TokenEndpoint);
        StringAssert.Contains(tokenPost.Body!, "code=code-3");
    }

    [TestMethod]
    public async Task MobileLoginPostsToTheKeycloakActionAndFollowsTheCallbackChain()
    {
        var handler = new FakeHandler(KeycloakSequence());
        using var transport = new PolestarHttpTransport(handler, TimeSpan.FromSeconds(5), Options());

        var grant = await transport.LoginAsync(Login, Password);

        Assert.AreEqual(MobileAccess, grant.AccessToken);
        Assert.AreEqual(6, handler.Calls.Count);
        Assert.IsTrue(handler.Calls.Any(call =>
            call.Method == HttpMethod.Get
            && call.Uri.Host == "auth.polestar.com"
            && call.Uri.AbsolutePath == "/realms/polestar/protocol/openid-connect/auth"));

        var actionPost = handler.Calls.Single(call =>
            call.Method == HttpMethod.Post
            && call.Uri.AbsolutePath == "/realms/polestar/login-actions/authenticate");
        Assert.AreEqual(KeycloakAction, actionPost.Uri.AbsoluteUri);
        StringAssert.Contains(actionPost.Body!, $"username={Uri.EscapeDataString(Login)}");
        StringAssert.Contains(actionPost.Body!, $"password={Uri.EscapeDataString(Password)}");
        StringAssert.Contains(actionPost.Body!, "credentialId=");
        Assert.AreEqual("application/x-www-form-urlencoded", actionPost.Headers["Content-Type"]);
        Assert.IsFalse(actionPost.Uri.Query.Contains("code_challenge", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(actionPost.Uri.Query.Contains("redirect_uri", StringComparison.OrdinalIgnoreCase));

        Assert.IsTrue(handler.Calls.Any(call => call.Uri.AbsolutePath == "/sp/8f3d/cb.openid"));
        Assert.IsTrue(handler.Calls.Any(call => call.Uri.AbsolutePath == "/as/resume/9c12/path"));
        var tokenPost = handler.Calls.Single(call => call.Uri == TokenEndpoint);
        StringAssert.Contains(tokenPost.Body!, "code=code-4");
    }

    [TestMethod]
    public async Task MobileLoginReportsKeycloakCredentialRejection()
    {
        var handler = new FakeHandler(KeycloakSequence(KeycloakOutcome.WrongPassword));
        using var transport = new PolestarHttpTransport(handler, TimeSpan.FromSeconds(5), Options());

        var failure = await Assert.ThrowsExactlyAsync<PolestarProviderException>(
            async () => await transport.LoginAsync(Login, Password));

        StringAssert.Contains(failure.Message, "credentials", StringComparison.OrdinalIgnoreCase);
        Assert.IsFalse(failure.Message.Contains("Invalid username or password", StringComparison.Ordinal));
        Assert.IsFalse(handler.Calls.Any(call => call.Uri == TokenEndpoint));
    }

    [TestMethod]
    public async Task MobileLoginReportsMfaInsteadOfGuessingAnOtp()
    {
        var handler = new FakeHandler(KeycloakSequence(KeycloakOutcome.Mfa));
        using var transport = new PolestarHttpTransport(handler, TimeSpan.FromSeconds(5), Options());

        var failure = await Assert.ThrowsExactlyAsync<PolestarProviderException>(
            async () => await transport.LoginAsync(Login, Password));

        StringAssert.Contains(failure.Message, "MFA required");
        StringAssert.Contains(failure.Message, "polestar.com");
        Assert.IsFalse(failure.Message.Contains("login-otp", StringComparison.Ordinal));
        Assert.IsFalse(handler.Calls.Any(call => call.Uri == TokenEndpoint));
    }

    [TestMethod]
    public void CallbackEndpointMatchRequiresExactPortAndNoUserInfo()
    {
        var registered = new Uri("https://www.polestar.com/sign-in-callback");

        Assert.IsTrue(PolestarHttpTransport.SameEndpoint(registered, registered));
        Assert.IsTrue(PolestarHttpTransport.SameEndpoint(
            new Uri("https://www.polestar.com:443/sign-in-callback/"), registered));
        Assert.IsFalse(PolestarHttpTransport.SameEndpoint(
            new Uri("https://www.polestar.com:8443/sign-in-callback?code=abc&state=xyz"), registered));
        Assert.IsFalse(PolestarHttpTransport.SameEndpoint(
            new Uri("https://reader@www.polestar.com/sign-in-callback?code=abc&state=xyz"), registered));
        Assert.IsFalse(PolestarHttpTransport.SameEndpoint(
            new Uri("http://www.polestar.com/sign-in-callback"), registered));
        Assert.IsFalse(PolestarHttpTransport.SameEndpoint(
            new Uri("https://www.polestar.com/other-callback"), registered));
    }

    [TestMethod]
    public void KeycloakContextDecodesEscapedLoginActionAndPageId()
    {
        var html = "<script>window.kcContext = {\"loginAction\":"
            + "\"https:\\/\\/auth.polestar.com\\/realms\\/polestar\\/login-actions\\/authenticate"
            + "?session_code=abc&amp;execution=def\",\"pageId\":\"login\"};</script>";

        var context = KeycloakContext.TryDecode(Encoding.UTF8.GetBytes(html));

        Assert.IsNotNull(context);
        Assert.AreEqual(
            "https://auth.polestar.com/realms/polestar/login-actions/authenticate?session_code=abc&execution=def",
            context!.LoginAction);
        Assert.AreEqual("login", context.PageId);
    }

    [TestMethod]
    public void KeycloakContextDecodesNumericHtmlEscapes()
    {
        var html = "{\"loginAction\":\"https:&#x2F;&#x2F;auth.polestar.com&#x2F;realms&#x2F;x"
            + "&#x2F;login-actions&#x2F;authenticate?a=1&amp;b=2\",\"pageId\":\"login\"}";

        var context = KeycloakContext.TryDecode(Encoding.UTF8.GetBytes(html));

        Assert.IsNotNull(context);
        Assert.AreEqual(
            "https://auth.polestar.com/realms/x/login-actions/authenticate?a=1&b=2", context.LoginAction);
    }

    [TestMethod]
    public void KeycloakContextFailsClosedOnMalformedOversizedAndForeignActions()
    {
        Assert.IsNull(KeycloakContext.TryDecode(Encoding.UTF8.GetBytes("<html>no context</html>")));

        var oversized = new string('x', 9000);
        Assert.IsNull(KeycloakContext.TryDecode(Encoding.UTF8.GetBytes(
            "{\"loginAction\":\"https:\\/\\/auth.polestar.com\\/realms\\/x\\/login-actions\\/authenticate?"
            + oversized + "\"}")));

        Assert.IsNull(KeycloakContext.TryDecode(Encoding.UTF8.GetBytes(
            "{\"loginAction\":\"https:\\/\\/evil.example\\/realms\\/x\\/login-actions\\/authenticate\"}")));

        Assert.IsNull(KeycloakContext.TryDecode(Encoding.UTF8.GetBytes(
            "{\"loginAction\":\"/realms/x/login-actions/authenticate\"}")));

        Assert.IsNull(KeycloakContext.TryDecode(Encoding.UTF8.GetBytes(
            "{\"loginAction\":\"https:\\/\\/auth.polestar.com\\/realms\\/x\\/login-actions\\/authenticate\","
            + "\"pageId\":\"" + new string('p', 200) + "\"}")));
    }

    private static PolestarLiveOptions Options() => new(
        OidcProvider: new Uri("https://polestarid.eu.polestar.com"),
        TokenEndpoint: TokenEndpoint,
        AuthorizationEndpoint: new Uri("https://polestarid.eu.polestar.com/as/authorization.oauth2"),
        PortalBase: PortalBase,
        M2mTokenEndpoint: M2mEndpoint,
        MobileClientId: "l3oopkc_10",
        ClientId: "portal-client",
        ClientSecret: "portal-secret",
        AccountId: Account,
        RedirectUri: "https://www.polestar.com/sign-in-callback");

    private static PolestarLiveCredentials Credentials() => new(Login, Password, Vin, Account);

    private static HttpResponseMessage MobileSequence(CapturedRequest call) => call.Uri.AbsolutePath switch
    {
        "/as/authorization.oauth2" => Html("<form action=\"/as/form99/resume\"></form>"),
        "/as/form99/resume" => Redirect(Callback(QueryValue(call.Uri, "state"))),
        "/as/token.oauth2" => Json("{\"access_token\":\"" + MobileAccess +
            "\",\"refresh_token\":\"mobile-refresh\",\"expires_in\":3600,\"token_type\":\"Bearer\"}"),
        _ => throw new InvalidOperationException("Unmapped request; live calls are disabled.")
    };

    private static HttpResponseMessage VerifySequence(CapturedRequest call)
    {
        var path = call.Uri.AbsolutePath;
        if (path == "/eu-north-1/data-portal/m2m/token")
        {
            return Json("{\"access_token\":\"" + PortalAccess +
                "\",\"expires_in\":3600,\"token_type\":\"Bearer\"}");
        }

        if (path.EndsWith("/v1/vehicles", StringComparison.Ordinal))
        {
            return Json("{\"data\":[\"" + Vin + "\"],\"meta\":{\"count\":1}}");
        }

        if (path.EndsWith("/telemetry/battery", StringComparison.Ordinal))
        {
            return Json("{\"data\":{\"vin\":\"" + Vin +
                "\",\"batteryChargeLevelPercentage\":78.5,\"estimatedDistanceToEmptyKm\":340,\"chargingPowerWatts\":9000}}");
        }

        if (path.EndsWith("/telemetry/odometer", StringComparison.Ordinal))
        {
            return Json("{\"data\":{\"vin\":\"" + Vin + "\",\"odometerMeters\":42150800}}");
        }

        return MobileSequence(call);
    }

    private static HttpResponseMessage AbsoluteActionSequence(CapturedRequest call)
    {
        var path = call.Uri.AbsolutePath;
        if (path == "/as/authorization.oauth2")
        {
            return Html("<form action=\"https://polestarid.eu.polestar.com/as/form99/resume\" method=\"post\"></form>");
        }

        if (path == "/as/form99/resume" && call.Body!.Contains("pf.username=", StringComparison.Ordinal))
        {
            return Json("{\"uid\":\"user-42\"}");
        }

        if (path == "/as/form99/resume" && call.Body!.Contains("pf.submit=true", StringComparison.Ordinal))
        {
            return Json("{\"code\":\"code-2\",\"state\":\"" + QueryValue(call.Uri, "state") + "\"}");
        }

        return path == "/as/token.oauth2"
            ? TokenResponse()
            : throw new InvalidOperationException("Unmapped request; live calls are disabled.");
    }

    private static HttpResponseMessage ResumeLocationSequence(CapturedRequest call)
    {
        var path = call.Uri.AbsolutePath;
        if (path == "/as/authorization.oauth2")
        {
            return Json("{\"resumePath\":\"https://polestarid.eu.polestar.com/as/form99/resume\"}");
        }

        if (path == "/as/form99/resume" && call.Body?.Contains("pf.username=", StringComparison.Ordinal) == true)
        {
            return Redirect("https://polestarid.eu.polestar.com/as/next?resume=%2Fas%2Fform99%2Fresume%2Fverify");
        }

        if (path == "/as/form99/resume/verify" && call.Method == HttpMethod.Get)
        {
            var state = Uri.EscapeDataString(QueryValue(call.Uri, "state") ?? string.Empty);
            return Html("<input type=\"hidden\" name=\"callback\" value=\"https://www.polestar.com/sign-in-callback?code=code-3&amp;state=" + state + "\">");
        }

        return path == "/as/token.oauth2"
            ? TokenResponse()
            : throw new InvalidOperationException("Unmapped request; live calls are disabled.");
    }

    private static Func<CapturedRequest, HttpResponseMessage> KeycloakSequence(
        KeycloakOutcome outcome = KeycloakOutcome.Success)
    {
        string? state = null;
        return call =>
        {
            var path = call.Uri.AbsolutePath;
            if (path == "/as/authorization.oauth2")
            {
                state = QueryValue(call.Uri, "state");
                return Redirect(
                    "https://auth.polestar.com/realms/polestar/protocol/openid-connect/auth?state="
                    + Uri.EscapeDataString(state ?? string.Empty) + "&client_id=l3oopkc_10");
            }

            if (path == "/realms/polestar/protocol/openid-connect/auth")
            {
                return Html("<html><script>window.kcContext = {\"loginAction\":"
                    + "\"https:\\/\\/auth.polestar.com\\/realms\\/polestar\\/login-actions\\/authenticate"
                    + "?session_code=session-7&amp;execution=9f2a&amp;tab_id=tab-7&amp;client_id=volvocars-pingfederate-client\","
                    + "\"pageId\":\"login\"};</script></html>");
            }

            if (path == "/realms/polestar/login-actions/authenticate")
            {
                if (outcome == KeycloakOutcome.WrongPassword)
                {
                    return Html("<html><script>window.kcContext = {\"pageId\":\"login\"};</script>"
                        + "<div>Invalid username or password.</div></html>");
                }

                if (outcome == KeycloakOutcome.Mfa)
                {
                    return Html("<html><script>window.kcContext = {\"pageId\":\"login-otp\"};</script></html>");
                }

                return Redirect("https://polestarid.eu.polestar.com/sp/8f3d/cb.openid");
            }

            if (path == "/sp/8f3d/cb.openid")
            {
                return Redirect("/as/resume/9c12/path");
            }

            if (path == "/as/resume/9c12/path")
            {
                return Redirect("https://www.polestar.com/sign-in-callback?code=code-4&state="
                    + Uri.EscapeDataString(state ?? string.Empty));
            }

            return path == "/as/token.oauth2"
                ? TokenResponse()
                : throw new InvalidOperationException("Unmapped request; live calls are disabled.");
        };
    }

    private enum KeycloakOutcome
    {
        Success,
        WrongPassword,
        Mfa
    }

    private static HttpResponseMessage TokenResponse() =>
        Json("{\"access_token\":\"" + MobileAccess +
            "\",\"refresh_token\":\"mobile-refresh\",\"expires_in\":3600,\"token_type\":\"Bearer\"}");

    private static string Callback(string? state) =>
        "https://www.polestar.com/sign-in-callback?code=code-1&state=" + Uri.EscapeDataString(state ?? string.Empty);

    private static string? QueryValue(Uri uri, string key)
    {
        foreach (var segment in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = segment.Split('=', 2);
            if (pair.Length == 2 && pair[0] == key)
            {
                return Uri.UnescapeDataString(pair[1]);
            }
        }

        return null;
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Html(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/html") };

    private static HttpResponseMessage Redirect(string location) =>
        new(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) }
        };

    private sealed record CapturedRequest(
        HttpMethod Method, Uri Uri, string? Body, IReadOnlyDictionary<string, string> Headers);

    private sealed class FakeHandler(Func<CapturedRequest, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<CapturedRequest> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in request.Headers)
            {
                headers[header.Key] = string.Join(",", header.Value);
            }

            if (request.Content is not null)
            {
                foreach (var header in request.Content.Headers)
                {
                    headers[header.Key] = string.Join(",", header.Value);
                }
            }

            var captured = new CapturedRequest(request.Method, request.RequestUri!, body, headers);
            Calls.Add(captured);
            return respond(captured);
        }
    }
}
