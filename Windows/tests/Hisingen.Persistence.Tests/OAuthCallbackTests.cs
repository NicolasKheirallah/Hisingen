using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class OAuthCallbackTests
{
    private const string Redirect = "http://127.0.0.1:49152/callback";
    private static readonly DateTimeOffset Now = new(2026, 4, 1, 10, 0, 0, TimeSpan.Zero);
    private DateTimeOffset now = Now;

    [TestInitialize]
    public void SetUp() => now = Now;

    [TestMethod]
    public void AValidCallbackIsAcceptedOnceAndReplayIsRejected()
    {
        var authority = Authority();
        var (request, verifier) = authority.BeginWithVerifier("volvo", "account-1");
        var callback = new Uri($"{Redirect}?code=abc&state={request.State}");

        var first = authority.Complete("volvo", "account-1", callback, verifier);
        Assert.IsTrue(first.Accepted);
        Assert.AreEqual("abc", first.Code);
        Assert.AreEqual(0, authority.PendingCount);

        var replay = authority.Complete("volvo", "account-1", callback, verifier);
        Assert.IsFalse(replay.Accepted);
        Assert.AreEqual("unknown-or-replayed-state", replay.Reason);
    }

    [TestMethod]
    public void AVolvoHostedCallbackWithSessionStateAndIssuerIsAccepted()
    {
        // Volvo ID (Keycloak) appends session_state and iss to the redirect; both are inert
        // auxiliary keys, so the genuine callback must still complete.
        const string hosted = "https://nicolaskheirallah.github.io/Hisingen/oauth-callback.html";
        var authority = new OAuthCallbackAuthority(() => now, TimeSpan.FromMinutes(10));
        authority.RegisterRedirect("volvo", hosted, "nicolaskheirallah.github.io");
        var (request, verifier) = authority.BeginWithVerifier("volvo", "account-1");

        var accepted = authority.Complete("volvo", "account-1",
            new Uri($"{hosted}?code=abc&state={request.State}"
                + "&session_state=xyz&iss=https://auth.volvocars.com/realms/volvocars"), verifier);

        Assert.IsTrue(accepted.Accepted);
        Assert.AreEqual("abc", accepted.Code);
        Assert.AreEqual(0, authority.PendingCount);
    }

    [TestMethod]
    public void AnUidIsIgnoredWithoutChangingTheGrantBindingAndReplayStillFails()
    {
        var authority = Authority();
        var (request, verifier) = authority.BeginWithVerifier(
            "volvo", "account-1", grant: CredentialGrant.Write);
        var callback = new Uri($"{Redirect}?code=abc&state={request.State}&uid=terms-subject-42");

        var accepted = authority.Complete("volvo", "account-1", callback, verifier, CredentialGrant.Write);
        Assert.IsTrue(accepted.Accepted);
        Assert.AreEqual("abc", accepted.Code);
        Assert.AreEqual(0, authority.PendingCount);

        var replay = authority.Complete("volvo", "account-1", callback, verifier, CredentialGrant.Write);
        Assert.IsFalse(replay.Accepted);
        Assert.AreEqual("unknown-or-replayed-state", replay.Reason);

        var (other, otherVerifier) = authority.BeginWithVerifier(
            "volvo", "account-1", grant: CredentialGrant.Write);
        Assert.AreEqual("grant-mismatch", authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?code=abc&state={other.State}&uid=terms-subject-42"),
            otherVerifier, CredentialGrant.Read).Reason);
        Assert.IsTrue(authority.IsFlowPending(other.State));
    }

    [TestMethod]
    public void UidWithoutCodeOrStateIsRejected()
    {
        var authority = Authority();
        Assert.AreEqual("unexpected-query", authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?uid=terms-subject-42"), "verifier").Reason);

        var (request, verifier) = authority.BeginWithVerifier("volvo", "account-1");
        Assert.AreEqual("missing-code", authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?state={request.State}&uid=terms-subject-42"), verifier).Reason);
        Assert.IsTrue(authority.IsFlowPending(request.State));
    }

    [TestMethod]
    public void DuplicateUidKeysAndOtherUnlistedKeysAreRejected()
    {
        var authority = Authority();
        var (request, verifier) = authority.BeginWithVerifier("volvo", "account-1");

        Assert.AreEqual("unexpected-query", authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?code=abc&state={request.State}&uid=one&uid=two"), verifier).Reason);
        Assert.IsTrue(authority.IsFlowPending(request.State));

        Assert.AreEqual("unexpected-query", authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?code=abc&state={request.State}&uid=one&account=evil"), verifier).Reason);
        Assert.IsTrue(authority.IsFlowPending(request.State));

        var genuine = authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?code=abc&state={request.State}"), verifier);
        Assert.IsTrue(genuine.Accepted);
    }

    [TestMethod]
    public void ExpiredStateIsRejected()
    {
        var authority = Authority();
        var (request, verifier) = authority.BeginWithVerifier("volvo", "account-1");
        now = Now.AddMinutes(11);
        var result = authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?code=abc&state={request.State}"), verifier);
        Assert.IsFalse(result.Accepted);
        Assert.AreEqual("expired", result.Reason);
        // The rejected expired flow (and its verifier) is evicted, not retained.
        Assert.AreEqual(0, authority.PendingCount);
        Assert.IsFalse(authority.IsFlowPending(request.State));
    }

    [TestMethod]
    public void ExpiredFlowsArePrunedOnBegin()
    {
        var authority = Authority();
        var (first, _) = authority.BeginWithVerifier("volvo", "account-1");
        var (second, _) = authority.BeginWithVerifier("volvo", "account-1");
        Assert.AreEqual(2, authority.PendingCount);

        now = Now.AddMinutes(11);
        var (third, thirdVerifier) = authority.BeginWithVerifier("volvo", "account-1");

        Assert.AreEqual(1, authority.PendingCount);
        Assert.IsFalse(authority.IsFlowPending(first.State));
        Assert.IsFalse(authority.IsFlowPending(second.State));
        Assert.IsTrue(authority.IsFlowPending(third.State));
        Assert.IsTrue(authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?code=abc&state={third.State}"), thirdVerifier).Accepted);
    }

    [TestMethod]
    public void AnExpiredForcedStateCanBeRebegunAfterPruning()
    {
        var authority = Authority();
        _ = authority.BeginWithVerifier("volvo", "account-1", forcedState: "fixed-state");

        now = Now.AddMinutes(11);
        var (request, _) = authority.BeginWithVerifier("volvo", "account-2", forcedState: "fixed-state");

        Assert.AreEqual("fixed-state", request.State);
        Assert.AreEqual(1, authority.PendingCount);
    }

    [TestMethod]
    public void AnEarlyRejectionOfAnExpiredFlowEvictsIt()
    {
        var authority = Authority();
        var (request, verifier) = authority.BeginWithVerifier("volvo", "account-1");
        now = Now.AddMinutes(11);

        var result = authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?code=abc&state={request.State}#fragment"), verifier);

        Assert.AreEqual("fragment", result.Reason);
        Assert.AreEqual(0, authority.PendingCount);
        Assert.IsFalse(authority.IsFlowPending(request.State));
    }

    [TestMethod]
    public void AWrongVerifierOnALiveFlowKeepsItForTheGenuineRetry()
    {
        var authority = Authority();
        var (request, verifier) = authority.BeginWithVerifier("volvo", "account-1");

        Assert.AreEqual("pkce-mismatch", authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?code=abc&state={request.State}"), "not-the-verifier").Reason);
        Assert.IsTrue(authority.IsFlowPending(request.State));

        Assert.IsTrue(authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?code=abc&state={request.State}"), verifier).Accepted);
        Assert.AreEqual(0, authority.PendingCount);
    }

    [TestMethod]
    public void APathlessRedirectAcceptsTheRootButRejectsOtherPaths()
    {
        const string redirect = "polestar-explore://example.invalid";
        var authority = new OAuthCallbackAuthority(() => now);
        authority.RegisterRedirect("polestar", redirect, "example.invalid");
        var (request, verifier) = authority.BeginWithVerifier("polestar", "account-1");
        var query = $"?code=abc&state={request.State}";

        var wrongPath = authority.Complete("polestar", "account-1", new Uri(redirect + "/other" + query), verifier);
        Assert.AreEqual("redirect-mismatch", wrongPath.Reason);
        Assert.IsTrue(authority.IsFlowPending(request.State));

        var correct = authority.Complete("polestar", "account-1", new Uri(redirect + "/" + query), verifier);
        Assert.IsTrue(correct.Accepted);
    }

    [TestMethod]
    public void WrongRedirectProviderAccountAndVerifierAreRejected()
    {
        var authority = Authority();
        var (request, verifier) = authority.BeginWithVerifier("volvo", "account-1");

        var wrongRedirect = authority.Complete("volvo", "account-1",
            new Uri($"http://127.0.0.1:49153/callback?code=abc&state={request.State}"), verifier);
        Assert.IsFalse(wrongRedirect.Accepted);
        Assert.AreEqual("redirect-mismatch", wrongRedirect.Reason);

        var (second, secondVerifier) = authority.BeginWithVerifier("volvo", "account-1");
        Assert.AreEqual("account-mismatch", authority.Complete("volvo", "account-2",
            new Uri($"{Redirect}?code=abc&state={second.State}"), secondVerifier).Reason);
        var (third, _) = authority.BeginWithVerifier("volvo", "account-1");
        Assert.AreEqual("pkce-mismatch", authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?code=abc&state={third.State}"), "not-the-verifier").Reason);
    }

    [TestMethod]
    public void AStateCollisionAndAFragmentAreRejected()
    {
        var authority = Authority();
        var (request, _) = authority.BeginWithVerifier("volvo", "account-1", forcedState: "fixed-state");
        Assert.AreEqual("fixed-state", request.State);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            authority.BeginWithVerifier("volvo", "account-2", forcedState: "fixed-state"));

        var fragment = authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?code=abc&state=fixed-state#fragment"), "verifier");
        Assert.AreEqual("fragment", fragment.Reason);
    }

    [TestMethod]
    public void ProviderErrorAndMissingCodeAreRejected()
    {
        var authority = Authority();
        var (request, verifier) = authority.BeginWithVerifier("volvo", "account-1");
        Assert.AreEqual("provider-error:access_denied", authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?error=access_denied&state={request.State}"), verifier).Reason);

        var (second, secondVerifier) = authority.BeginWithVerifier("volvo", "account-1");
        Assert.AreEqual("missing-code", authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?state={second.State}"), secondVerifier).Reason);
    }

    [TestMethod]
    public void AnUnregisteredRedirectCannotBeRegisteredForAnUntrustedScheme()
    {
        var authority = Authority();
        Assert.ThrowsExactly<ArgumentException>(() => authority.RegisterRedirect("volvo", "file:///callback"));
        Assert.ThrowsExactly<InvalidOperationException>(() => authority.Begin("unknown-provider", "account-1"));
    }

    [TestMethod]
    public void ARejectedCallbackDoesNotBurnTheLiveFlow()
    {
        var authority = Authority();
        var (request, verifier) = authority.BeginWithVerifier("volvo", "account-1");

        var forged = authority.Complete("volvo", "account-2",
            new Uri($"{Redirect}?code=abc&state={request.State}"), verifier);
        Assert.IsFalse(forged.Accepted);
        Assert.IsTrue(authority.IsFlowPending(request.State));

        var genuine = authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?code=abc&state={request.State}"), verifier);
        Assert.IsTrue(genuine.Accepted);
    }

    [TestMethod]
    public void SmuggledQueryParametersAndWrongGrantAreRejected()
    {
        var authority = Authority();
        var (request, verifier) = authority.BeginWithVerifier("volvo", "account-1");
        Assert.AreEqual("unexpected-query", authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?code=abc&state={request.State}&redirect_uri=https://evil.example"), verifier).Reason);
        Assert.IsTrue(authority.IsFlowPending(request.State));

        var (second, secondVerifier) = authority.BeginWithVerifier("volvo", "account-1");
        Assert.AreEqual("grant-mismatch", authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?code=abc&state={second.State}"), secondVerifier,
            CredentialGrant.Write).Reason);
    }

    [TestMethod]
    public void EmbeddedUserInfoIsRejectedWithoutBurningTheLiveFlow()
    {
        var authority = Authority();
        Assert.ThrowsExactly<ArgumentException>(() =>
            authority.RegisterRedirect("volvo", "http://user:pw@127.0.0.1:49152/callback"));

        var (request, verifier) = authority.BeginWithVerifier("volvo", "account-1");
        var forged = authority.Complete("volvo", "account-1",
            new Uri($"http://user:pw@127.0.0.1:49152/callback?code=abc&state={request.State}"), verifier);
        Assert.IsFalse(forged.Accepted);
        Assert.AreEqual("userinfo", forged.Reason);
        Assert.IsTrue(authority.IsFlowPending(request.State));

        var genuine = authority.Complete("volvo", "account-1",
            new Uri($"{Redirect}?code=abc&state={request.State}"), verifier);
        Assert.IsTrue(genuine.Accepted);
    }

    [TestMethod]
    public void ApprovedCustomSchemesCanBeRegisteredAndInvalidated()
    {
        var authority = new OAuthCallbackAuthority(() => now, TimeSpan.FromMinutes(10));
        const string custom = "hisingen://oauth/volvo/callback";
        authority.RegisterRedirect("volvo", custom, "oauth");
        var (request, verifier) = authority.BeginWithVerifier("volvo", "account-1");
        Assert.AreEqual("S256", request.CodeChallengeMethod);

        Assert.AreEqual(1, authority.Invalidate("volvo", "account-1"));
        Assert.IsFalse(authority.IsFlowPending(request.State));
        Assert.IsFalse(authority.Complete("volvo", "account-1",
            new Uri($"{custom}?code=abc&state={request.State}"), verifier).Accepted);
    }

    private OAuthCallbackAuthority Authority()
    {
        var authority = new OAuthCallbackAuthority(() => now, TimeSpan.FromMinutes(10));
        authority.RegisterRedirect("volvo", Redirect);
        return authority;
    }
}
