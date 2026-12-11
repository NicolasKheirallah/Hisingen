using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Web;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Sign-out revocation (API-map gap G1). Sign-out captures each stored refresh token, purges
/// locally and returns without waiting; Volvo ID clients then revoke the captured strings
/// best-effort in the background, and legacy clients have no revocation endpoint and are
/// never called. All tokens here are fixtures, and assertions name body keys, never values
/// beyond comparing against those fixtures.
/// </summary>
[TestClass]
public sealed class VolvoTokenRevocationTests
{
    private const string Account = "account-1";
    private const string ReadToken = "fixture-read-refresh-not-real";
    private const string WriteToken = "fixture-write-refresh-not-real";
    private const string VidClientId = "vid-fixture-client";
    private const string LegacyClientId = "dc-legacy-fixture-client";
    private const string ClientSecret = "fixture-client-secret-not-real";
    private const string ApiKey = "fixture-vcc-api-key-not-real";

    private static readonly DateTimeOffset Now = new(2026, 8, 15, 10, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyDictionary<string, string> EmptyHeaders =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    [TestMethod]
    public async Task VidSignOutPurgesBothGrantsAndRevokesBothTokensInBackground()
    {
        var transport = new FakeTransport();
        var credentials = new InMemoryCredentialStore();
        var readSlot = new CredentialScope("volvo", Account, CredentialGrant.Read);
        StoreGrants(credentials, includeWrite: true, includeIdentity: true);
        transport.Probe = _ => credentials.Read(readSlot) is not null;
        var provider = NewProvider(transport, credentials, VidClientId);

        var removed = provider.SignOut(Account);

        Assert.AreEqual(3, removed, "Revocation must not change the purge count.");
        // Sign-out has already purged; the captured strings are revoked in the background.
        Assert.IsNull(credentials.Read(readSlot));
        Assert.IsNull(credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Write)));
        Assert.IsNull(credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Identity)));
        await WaitUntilAsync(() => transport.RevokeCompletedCount >= 2, "both revocations to complete");

        var revocations = transport.Revocations();
        Assert.AreEqual(2, revocations.Count, "One revoke POST per stored refresh token.");
        Assert.AreEqual(ReadToken, RevokedToken(revocations[0]));
        Assert.AreEqual(WriteToken, RevokedToken(revocations[1]));
        foreach (var call in revocations)
        {
            CollectionAssert.AreEquivalent(
                new[] { "token", "token_type_hint" },
                BodyKeys(call.Body),
                "macOS sends exactly token + token_type_hint=refresh_token.");
            Assert.AreEqual("refresh_token",
                HttpUtility.ParseQueryString(call.Body ?? string.Empty)["token_type_hint"]);
            Assert.AreEqual("application/x-www-form-urlencoded", call.Headers["content-type"]);
        }

        // The purge ran before any background revocation call reached the transport.
        Assert.AreEqual(2, transport.SlotPresentAtCall.Count(present => present == false));
    }

    [TestMethod]
    public async Task SignOutReturnsWhileRevokeTransportIsBlockedAndSlotsAlreadyPurged()
    {
        var transport = new FakeTransport { GateRevocations = true };
        var credentials = new InMemoryCredentialStore();
        StoreGrants(credentials, includeWrite: true, includeIdentity: true);
        var provider = NewProvider(transport, credentials, VidClientId);

        // If sign-out awaited the transport, this call could never return while the gate
        // below is closed; the purge must already be visible when it does.
        Assert.AreEqual(3, provider.SignOut(Account));
        Assert.IsNull(credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Read)));
        Assert.IsNull(credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Write)));
        Assert.IsNull(credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Identity)));

        await transport.RevokeStarted.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(0, transport.RevokeCompletedCount, "The revoke transport is still gated.");
        Assert.AreEqual(1, transport.Revocations().Count, "Only the first revocation has started.");

        transport.ReleaseRevocations();
        await WaitUntilAsync(() => transport.RevokeCompletedCount >= 2, "gated revocations to complete");
        var revocations = transport.Revocations();
        Assert.AreEqual(2, revocations.Count);
        Assert.AreEqual(ReadToken, RevokedToken(revocations[0]));
        Assert.AreEqual(WriteToken, RevokedToken(revocations[1]));
    }

    [TestMethod]
    public async Task VidSignOutWithOnlyAReadTokenRevokesExactlyOnce()
    {
        var transport = new FakeTransport();
        var credentials = new InMemoryCredentialStore();
        StoreGrants(credentials, includeWrite: false, includeIdentity: false);
        var provider = NewProvider(transport, credentials, VidClientId);

        Assert.AreEqual(1, provider.SignOut(Account));
        await WaitUntilAsync(() => transport.RevokeCompletedCount >= 1, "the revocation to complete");

        var revocations = transport.Revocations();
        Assert.AreEqual(1, revocations.Count);
        Assert.AreEqual(ReadToken, RevokedToken(revocations.Single()));
        Assert.IsNull(credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Read)));
    }

    [TestMethod]
    public void LegacySignOutMakesNoRevokeCallAndStillPurges()
    {
        var transport = new FakeTransport();
        var credentials = new InMemoryCredentialStore();
        StoreGrants(credentials, includeWrite: true, includeIdentity: true);
        var provider = NewProvider(transport, credentials, LegacyClientId);

        Assert.AreEqual(3, provider.SignOut(Account));

        Assert.AreEqual(0, transport.Revocations().Count,
            "Legacy clients have no documented revocation endpoint; none may be guessed.");
        Assert.IsNull(credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Read)));
        Assert.IsNull(credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Write)));
        Assert.IsNull(credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Identity)));
    }

    [TestMethod]
    public async Task RevokeHttp500StillPurgesAndReportsStageOnly()
    {
        var transport = new FakeTransport();
        transport.Set(VolvoProvider.RevokePath, new VolvoHttpResponse(500, "server error"));
        var credentials = new InMemoryCredentialStore();
        StoreGrants(credentials, includeWrite: true, includeIdentity: true);
        var reports = new ConcurrentBag<Exception>();
        var provider = NewProvider(transport, credentials, VidClientId, reports);

        Assert.AreEqual(3, provider.SignOut(Account));
        await WaitUntilAsync(
            () => transport.RevokeCompletedCount >= 2 && reports.Count >= 2,
            "both revocation failures to be reported");

        Assert.AreEqual(2, transport.Revocations().Count, "Each token is attempted independently.");
        Assert.IsNull(credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Read)));
        Assert.IsNull(credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Write)));
        Assert.AreEqual(2, reports.Count);
        foreach (var report in reports)
        {
            StringAssert.Contains(report.Message, "HTTP 500");
            Assert.IsFalse(report.Message.Contains(ReadToken, StringComparison.Ordinal));
            Assert.IsFalse(report.Message.Contains(WriteToken, StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public async Task RevokeTransportThrowStillPurgesAndReportsStageOnly()
    {
        // The fake throws with the request body in its message, as a careless transport might;
        // the provider must forward only the exception type, never the message.
        var transport = new FakeTransport { ThrowOnRevoke = true };
        var credentials = new InMemoryCredentialStore();
        StoreGrants(credentials, includeWrite: true, includeIdentity: true);
        var reports = new ConcurrentBag<Exception>();
        var provider = NewProvider(transport, credentials, VidClientId, reports);

        Assert.AreEqual(3, provider.SignOut(Account));
        await WaitUntilAsync(
            () => transport.RevokeCompletedCount >= 2 && reports.Count >= 2,
            "both revocation failures to be reported");

        Assert.AreEqual(2, transport.Revocations().Count);
        Assert.IsNull(credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Read)));
        Assert.IsNull(credentials.Read(new CredentialScope("volvo", Account, CredentialGrant.Write)));
        Assert.AreEqual(2, reports.Count);
        foreach (var report in reports)
        {
            StringAssert.Contains(report.Message, "InvalidOperationException");
            Assert.IsFalse(report.Message.Contains(ReadToken, StringComparison.Ordinal));
            Assert.IsFalse(report.Message.Contains(WriteToken, StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public void VidSignOutWithNoStoredTokenMakesNoCallAndSucceeds()
    {
        var transport = new FakeTransport();
        var credentials = new InMemoryCredentialStore();
        var provider = NewProvider(transport, credentials, VidClientId);

        Assert.AreEqual(0, provider.SignOut(Account));
        Assert.AreEqual(0, transport.Calls.Count);
    }

    [TestMethod]
    public async Task TransportPostsRevokeToTheVolvoIdEndpointWithBasicAuth()
    {
        var handler = new FakeHandler();
        var transport = new VolvoHttpTransport(
            handler, TimeSpan.FromSeconds(5), VidClientId, ClientSecret, ApiKey);

        var response = await transport.SendAsync(
            VolvoHttpTransport.RevokePath, EmptyHeaders,
            $"token={ReadToken}&token_type_hint=refresh_token", CancellationToken.None);

        Assert.AreEqual(200, response.StatusCode);
        Assert.AreEqual(1, transport.RevocationCount);
        Assert.AreEqual(
            "https://auth.volvocars.com/realms/volvocars/protocol/openid-connect/revoke",
            transport.RevocationEndpoint?.AbsoluteUri);
        var request = handler.Requests.Single();
        Assert.AreEqual(HttpMethod.Post, request.Method);
        Assert.AreEqual("/realms/volvocars/protocol/openid-connect/revoke",
            request.RequestUri!.AbsolutePath);
        var expectedBasic = "Basic " + Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{VidClientId}:{ClientSecret}"));
        Assert.IsTrue(request.Headers.TryGetValues("authorization", out var authorization));
        Assert.AreEqual(expectedBasic, authorization.Single());
        Assert.IsFalse(request.Headers.Contains("vcc-api-key"),
            "Revocation is a Basic-auth identity call, like the token endpoint.");
        var body = HttpUtility.ParseQueryString(handler.Bodies.Single());
        Assert.AreEqual(ReadToken, body["token"]);
        Assert.AreEqual("refresh_token", body["token_type_hint"]);
    }

    [TestMethod]
    public async Task LegacyTransportRevokeMakesNoHttpCall()
    {
        var handler = new FakeHandler();
        var transport = new VolvoHttpTransport(
            handler, TimeSpan.FromSeconds(5), LegacyClientId, ClientSecret, ApiKey);

        var response = await transport.SendAsync(
            VolvoHttpTransport.RevokePath, EmptyHeaders,
            $"token={ReadToken}&token_type_hint=refresh_token", CancellationToken.None);

        Assert.AreEqual(400, response.StatusCode);
        Assert.AreEqual("revocation_unsupported", response.ErrorCode);
        Assert.AreEqual(0, transport.RevocationCount);
        Assert.IsNull(transport.RevocationEndpoint);
        Assert.AreEqual(0, handler.Requests.Count);
    }

    private static VolvoProvider NewProvider(
        FakeTransport transport, InMemoryCredentialStore credentials, string clientId,
        ConcurrentBag<Exception>? reports = null)
    {
        var lifecycle = new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero));
        Action<Exception>? report = null;
        if (reports is not null)
        {
            report = exception => reports.Add(exception);
        }

        return new VolvoProvider(
            transport, credentials, lifecycle, () => Now, fixtureMode: true,
            options: new VolvoProviderOptions { ClientId = clientId },
            report: report);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail($"Timed out waiting for {because}.");
            }

            await Task.Delay(10);
        }
    }

    private static void StoreGrants(
        InMemoryCredentialStore credentials, bool includeWrite, bool includeIdentity)
    {
        credentials.Write(
            new CredentialScope("volvo", Account, CredentialGrant.Read), ReadToken);
        if (includeWrite)
        {
            // The write slot holds a JSON grant document, as the provider itself serializes it.
            credentials.Write(
                new CredentialScope("volvo", Account, CredentialGrant.Write),
                $$"""{"RefreshToken":"{{WriteToken}}","Subject":"subject-one","Scopes":["conve:lock"]}""");
        }

        if (includeIdentity)
        {
            credentials.Write(
                new CredentialScope("volvo", Account, CredentialGrant.Identity), "subject-one");
        }
    }

    private static string? RevokedToken(FakeTransport.Call call) =>
        HttpUtility.ParseQueryString(call.Body ?? string.Empty)["token"];

    private static string[] BodyKeys(string? body) =>
        (body ?? string.Empty).Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2)[0]).ToArray();

    private sealed class FakeTransport : IVolvoTransport
    {
        private readonly Dictionary<string, VolvoHttpResponse> responses = new(StringComparer.Ordinal);
        private readonly object sync = new();
        private readonly List<Call> calls = [];
        private readonly List<bool?> slotPresentAtCall = [];
        private readonly TaskCompletionSource revokeStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource revokeGate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int revokeCompleted;

        public IReadOnlyList<Call> Calls
        {
            get { lock (sync) return calls.ToArray(); }
        }

        public IReadOnlyList<bool?> SlotPresentAtCall
        {
            get { lock (sync) return slotPresentAtCall.ToArray(); }
        }

        public Func<string, bool>? Probe { get; set; }

        public bool ThrowOnRevoke { get; set; }

        public bool GateRevocations { get; set; }

        public Task RevokeStarted => revokeStarted.Task;

        public int RevokeCompletedCount => Volatile.Read(ref revokeCompleted);

        public void ReleaseRevocations() => revokeGate.TrySetResult();

        public void Set(string path, VolvoHttpResponse response) => responses[path] = response;

        public IReadOnlyList<Call> Revocations() =>
            Calls.Where(call => call.Path == VolvoProvider.RevokePath).ToArray();

        public async Task<VolvoHttpResponse> SendAsync(
            string path, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isRevoke = path == VolvoProvider.RevokePath;
            lock (sync)
            {
                calls.Add(new Call(path, new Dictionary<string, string>(headers), body));
                slotPresentAtCall.Add(
                    isRevoke && Probe is not null ? Probe(path) : null);
            }

            if (!isRevoke)
            {
                return responses.TryGetValue(path, out var response)
                    ? response
                    : new VolvoHttpResponse(404, null, null, "no-fixture-response");
            }

            revokeStarted.TrySetResult();
            try
            {
                if (GateRevocations)
                {
                    await revokeGate.Task.ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (ThrowOnRevoke)
                {
                    throw new InvalidOperationException($"transport failed while sending {body}");
                }

                return responses.TryGetValue(path, out var response)
                    ? response
                    : new VolvoHttpResponse(404, null, null, "no-fixture-response");
            }
            finally
            {
                Interlocked.Increment(ref revokeCompleted);
            }
        }

        public readonly record struct Call(
            string Path, IReadOnlyDictionary<string, string> Headers, string? Body);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
