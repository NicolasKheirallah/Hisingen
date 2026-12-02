using System.Text.Json;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class InteractiveSignInHostTests
{
    private const string Account = "account-host";
    private static readonly DateTimeOffset Start = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly TokenLifecycle.Policy Policy = new(_ => 60, TimeSpan.Zero);
    private static readonly CredentialScope ReadScope =
        new(PolestarProvider.ProviderName, Account, CredentialGrant.Read);

    [TestMethod]
    public void BeginBuildsTheReadUrlWithThePolestarClientScopeAndPkce()
    {
        var fixture = new Fixture();

        var request = fixture.Host.Begin(Account);

        Assert.AreEqual(PolestarMode.Consumer, request.Mode);
        Assert.AreEqual(Account, request.AccountId);
        Assert.AreEqual(CredentialGrant.Read, request.Request.Grant);
        Assert.AreEqual(PolestarEndpoints.Authorization, request.Url.GetLeftPart(UriPartial.Path));
        var query = Query(request.Url);
        Assert.AreEqual(PolestarFlows.WebClientId, query["client_id"]);
        Assert.AreEqual(PolestarFlows.WebRedirectUri, query["redirect_uri"]);
        Assert.AreEqual("code", query["response_type"]);
        Assert.AreEqual(PolestarFlows.Read.Scope, query["scope"]);
        Assert.AreEqual(request.Request.State, query["state"]);
        Assert.AreEqual(request.Request.CodeChallenge, query["code_challenge"]);
        Assert.AreEqual("S256", query["code_challenge_method"]);
        Assert.AreEqual(request.Url, fixture.Host.AuthorizationUrl);
        Assert.AreEqual(Start.AddMinutes(10), fixture.Host.ExpiresAt);
        Assert.IsTrue(fixture.Host.HasPending);
        Assert.AreEqual(0, fixture.Transport.Calls.Count, "Begin must not use the transport.");
    }

    [TestMethod]
    public void BeginWithAWriteGrantUsesTheCommandClientAndItsRedirect()
    {
        var fixture = new Fixture();

        var request = fixture.Host.Begin(
            Account, PolestarMode.Augmented, CredentialGrant.Write, PolestarFlows.CommandRedirectUri);

        Assert.AreEqual(PolestarMode.Augmented, request.Mode);
        Assert.AreEqual(CredentialGrant.Write, request.Request.Grant);
        var query = Query(request.Url);
        Assert.AreEqual(PolestarFlows.CommandClientId, query["client_id"]);
        Assert.AreEqual(PolestarFlows.CommandRedirectUri, query["redirect_uri"]);
        Assert.AreEqual(PolestarFlows.CommandScope, query["scope"]);
    }

    [TestMethod]
    public void ARepeatedBeginIsIdempotentAndADifferentFlowRequiresCancel()
    {
        var fixture = new Fixture();
        var first = fixture.Host.Begin(Account);

        var again = fixture.Host.Begin(Account);

        Assert.AreEqual(first, again);
        Assert.AreEqual(1, fixture.Provider.PendingSignInCount);
        var exception = Assert.ThrowsExactly<InvalidOperationException>(
            () => fixture.Host.Begin("another-account"));
        StringAssert.Contains(exception.Message, "Cancel");
        Assert.AreEqual(1, fixture.Provider.PendingSignInCount);
        Assert.AreEqual(first.Url, fixture.Host.AuthorizationUrl);
        Assert.AreEqual(0, fixture.Transport.Calls.Count);

        fixture.Host.Cancel();
        var replacement = fixture.Host.Begin("another-account");
        Assert.AreEqual("another-account", replacement.AccountId);
    }

    [TestMethod]
    public async Task CompleteExchangesTheCodeClearsPendingAndWritesOnlyTheReadCredential()
    {
        var fixture = new Fixture();
        var request = fixture.Host.Begin(Account);

        var result = await fixture.Host.CompleteAsync(fixture.Callback(request, "code-host"));

        Assert.IsTrue(result.Accepted);
        Assert.IsNull(result.Reason);
        Assert.IsFalse(fixture.Host.HasPending);
        Assert.IsNull(fixture.Host.AuthorizationUrl);
        Assert.AreEqual("refresh-code-host", fixture.Store.Read(ReadScope));
        Assert.AreEqual("access-code-host", fixture.Tokens.AccessToken);
        Assert.AreEqual(0, fixture.Provider.PendingSignInCount);

        Assert.AreEqual(1, fixture.Transport.TokenPosts);
        Assert.AreEqual(new Uri(PolestarEndpoints.Token), fixture.Transport.Calls.Single());
        var body = fixture.Transport.Bodies.Single()!;
        Assert.AreEqual("authorization_code", Field(body, "grant_type"));
        Assert.AreEqual("code-host", Field(body, "code"));
        Assert.AreEqual(request.Verifier, Field(body, "code_verifier"));
        Assert.AreEqual(PolestarFlows.WebClientId, Field(body, "client_id"));
        Assert.AreEqual(PolestarFlows.WebRedirectUri, Field(body, "redirect_uri"));
        Assert.AreEqual("application/x-www-form-urlencoded",
            fixture.Transport.Headers.Single()["Content-Type"]);
    }

    [TestMethod]
    public async Task ReplayingTheCallbackCannotPostATokenTwice()
    {
        var fixture = new Fixture();
        var request = fixture.Host.Begin(Account);
        var callback = fixture.Callback(request, "code-replay");
        Assert.IsTrue((await fixture.Host.CompleteAsync(callback)).Accepted);

        var replay = await fixture.Host.CompleteAsync(callback);

        Assert.IsFalse(replay.Accepted);
        Assert.AreEqual(1, fixture.Transport.TokenPosts);
        Assert.AreEqual("refresh-code-replay", fixture.Store.Read(ReadScope));
    }

    [TestMethod]
    public async Task MalformedActivationsAreRefusedBeforeTheFlowCanBeConsumed()
    {
        var fixture = new Fixture();
        var request = fixture.Host.Begin(Account);
        var state = Uri.EscapeDataString(request.Request.State);
        var suspicious = new[]
        {
            new Uri($"https://userinfo@www.polestar.com/sign-in-callback?code=c&state={state}"),
            new Uri($"{PolestarFlows.WebRedirectUri}?code=c&state={state}#fragment"),
            new Uri($"{PolestarFlows.WebRedirectUri}?code=c&state={state}&admin=1"),
            new Uri($"{PolestarFlows.WebRedirectUri}?code=c&code=d&state={state}"),
            new Uri($"{PolestarFlows.WebRedirectUri}?code=c")
        };

        foreach (var callback in suspicious)
        {
            var result = await fixture.Host.CompleteAsync(callback);
            Assert.IsFalse(result.Accepted, callback.AbsoluteUri);
            Assert.AreEqual("invalid-callback", result.Reason);
            Assert.AreEqual(0, fixture.Transport.Calls.Count);
        }

        Assert.IsTrue(fixture.Host.HasPending);
        Assert.IsTrue((await fixture.Host.CompleteAsync(fixture.Callback(request, "code-good"))).Accepted);
        Assert.AreEqual(1, fixture.Transport.TokenPosts);
    }

    [TestMethod]
    public async Task CompleteWithoutAPendingRequestFailsWithoutCallingTheProvider()
    {
        var fixture = new Fixture();

        var result = await fixture.Host.CompleteAsync(
            new Uri($"{PolestarFlows.WebRedirectUri}?code=manual&state=manual"));
        var nullCallback = await fixture.Host.CompleteAsync(null!);

        Assert.IsFalse(result.Accepted);
        Assert.AreEqual("no-pending-sign-in", result.Reason);
        Assert.IsFalse(nullCallback.Accepted);
        Assert.AreEqual("no-pending-sign-in", nullCallback.Reason);
        Assert.AreEqual(0, fixture.Transport.Calls.Count);
        Assert.IsNull(fixture.Host.AuthorizationUrl);
        Assert.IsNull(fixture.Host.ExpiresAt);
    }

    [TestMethod]
    public async Task CancelDropsTheFlowWithoutWritingACredential()
    {
        var fixture = new Fixture();
        var request = fixture.Host.Begin(Account);

        fixture.Host.Cancel();

        Assert.IsFalse(fixture.Host.HasPending);
        Assert.IsNull(fixture.Host.AuthorizationUrl);
        Assert.IsNull(fixture.Host.ExpiresAt);
        var afterCancel = await fixture.Host.CompleteAsync(fixture.Callback(request, "code-cancel"));
        Assert.IsFalse(afterCancel.Accepted);
        Assert.AreEqual("no-pending-sign-in", afterCancel.Reason);
        Assert.AreEqual(0, fixture.Transport.Calls.Count);
        Assert.IsNull(fixture.Store.Read(ReadScope));
        Assert.IsNull(fixture.Tokens.AccessToken);
    }

    [TestMethod]
    public async Task AnExpiredFlowIsRefusedClearedAndReplacedByANewBegin()
    {
        var fixture = new Fixture();
        var first = fixture.Host.Begin(Account);
        fixture.Now = fixture.Now.AddMinutes(11);

        Assert.IsFalse(fixture.Host.HasPending);
        Assert.AreEqual(Start.AddMinutes(10), fixture.Host.ExpiresAt);
        var expired = await fixture.Host.CompleteAsync(fixture.Callback(first, "code-late"));
        Assert.IsFalse(expired.Accepted);
        Assert.AreEqual("expired-sign-in", expired.Reason);
        Assert.AreEqual(0, fixture.Transport.Calls.Count);

        var second = fixture.Host.Begin(Account);
        Assert.AreNotEqual(first.Request.State, second.Request.State);
        Assert.AreEqual(fixture.Now.AddMinutes(10), fixture.Host.ExpiresAt);
        Assert.IsTrue((await fixture.Host.CompleteAsync(fixture.Callback(second, "code-fresh"))).Accepted);
        Assert.AreEqual("refresh-code-fresh", fixture.Store.Read(ReadScope));
    }

    [TestMethod]
    public async Task AProviderRejectionKeepsThePendingRequestForARetry()
    {
        var fixture = new Fixture();
        var request = fixture.Host.Begin(Account);
        var denied = new Uri($"{request.Request.RedirectUri}?state={Uri.EscapeDataString(request.Request.State)}"
            + "&error=access_denied&error_description=cancelled");

        var rejected = await fixture.Host.CompleteAsync(denied);

        Assert.IsFalse(rejected.Accepted);
        Assert.IsTrue(fixture.Host.HasPending);
        Assert.AreEqual(request.Url, fixture.Host.AuthorizationUrl);
        Assert.AreEqual(0, fixture.Transport.Calls.Count);
        Assert.IsNull(fixture.Store.Read(ReadScope));
        Assert.IsTrue((await fixture.Host.CompleteAsync(fixture.Callback(request, "code-retry"))).Accepted);
        Assert.AreEqual(1, fixture.Transport.TokenPosts);
    }

    [TestMethod]
    public async Task ATokenRejectionFailsWithoutAWriteAndDoesNotLeakTheCode()
    {
        var fixture = new Fixture();
        var request = fixture.Host.Begin(Account);
        fixture.RejectNextToken = true;

        var rejected = await fixture.Host.CompleteAsync(fixture.Callback(request, "code-bad"));

        Assert.IsFalse(rejected.Accepted);
        Assert.AreEqual(1, fixture.Transport.TokenPosts);
        // The exchange consumed the one-time flow, so the next attempt needs a new request.
        Assert.IsFalse(fixture.Host.HasPending);
        Assert.IsNull(fixture.Store.Read(ReadScope));
        Assert.IsFalse((rejected.Reason ?? string.Empty).Contains("code-bad", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ToStringNeverShowsTheStateVerifierOrAuthorizationUrl()
    {
        var fixture = new Fixture();
        var request = fixture.Host.Begin(Account);

        var text = fixture.Host.ToString();

        StringAssert.Contains(text, "state=redacted");
        Assert.IsFalse(text.Contains(request.Request.State, StringComparison.Ordinal));
        Assert.IsFalse(text.Contains(request.Verifier, StringComparison.Ordinal));
        Assert.IsFalse(text.Contains(request.Url.AbsoluteUri, StringComparison.Ordinal));
        fixture.Host.Cancel();
        StringAssert.Contains(fixture.Host.ToString(), "pending=False");
    }

    private static string? Field(string? body, string key)
    {
        if (string.IsNullOrEmpty(body))
        {
            return null;
        }

        foreach (var segment in body.Split('&'))
        {
            var pair = segment.Split('=', 2);
            if (pair.Length == 2 && pair[0] == key)
            {
                return Uri.UnescapeDataString(pair[1]);
            }
        }

        return null;
    }

    private static System.Collections.Specialized.NameValueCollection Query(Uri uri) =>
        System.Web.HttpUtility.ParseQueryString(uri.Query);

    private sealed class Fixture
    {
        public Fixture()
        {
            Transport = new FakeTokenTransport(DefaultToken);
            Provider = new PolestarProvider(Transport, Store, Tokens, () => Now);
            Host = new InteractiveSignInHost(Provider, () => Now);
        }

        public DateTimeOffset Now { get; set; } = Start;

        public InMemoryCredentialStore Store { get; } = new();

        public TokenLifecycle Tokens { get; } = new(Policy);

        public FakeTokenTransport Transport { get; }

        public PolestarProvider Provider { get; }

        public InteractiveSignInHost Host { get; }

        public bool RejectNextToken { get; set; }

        public Uri Callback(PolestarSignInRequest request, string code) =>
            new($"{request.Request.RedirectUri}?code={code}&state={Uri.EscapeDataString(request.Request.State)}");

        private PolestarHttpResponse DefaultToken(Uri uri, string? body)
        {
            if (!string.Equals(uri.AbsoluteUri, PolestarEndpoints.Token, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Unmapped URI; live calls are disabled.");
            }

            if (RejectNextToken)
            {
                RejectNextToken = false;
                return PolestarHttpResponse.Json(400, "{\"error\":\"invalid_grant\"}");
            }

            var code = Field(body, "code");
            if (string.IsNullOrEmpty(code))
            {
                throw new InvalidOperationException("The token POST had no code.");
            }

            return PolestarHttpResponse.Json(200, JsonSerializer.Serialize(new
            {
                access_token = "access-" + code,
                refresh_token = "refresh-" + code,
                expires_in = 3600
            }));
        }
    }

    private sealed class FakeTokenTransport : IPolestarTransport
    {
        private readonly Func<Uri, string?, PolestarHttpResponse> respond;

        public FakeTokenTransport(Func<Uri, string?, PolestarHttpResponse> respond)
        {
            this.respond = respond ?? throw new ArgumentNullException(nameof(respond));
        }

        public List<Uri> Calls { get; } = [];

        public List<string?> Bodies { get; } = [];

        public List<IReadOnlyDictionary<string, string>> Headers { get; } = [];

        public int TokenPosts => Calls.Count(uri =>
            uri.AbsolutePath.EndsWith("/token.oauth2", StringComparison.Ordinal));

        public Task<PolestarHttpResponse> SendAsync(
            Uri uri, IReadOnlyDictionary<string, string> headers, string? body, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(uri);
            Headers.Add(headers);
            Bodies.Add(body);
            return Task.FromResult(respond(uri, body));
        }
    }
}
