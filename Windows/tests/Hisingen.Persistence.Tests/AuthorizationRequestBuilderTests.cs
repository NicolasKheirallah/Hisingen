using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class AuthorizationRequestBuilderTests
{
    private const string Endpoint = "https://polestarid.eu.polestar.com/as/authorization.oauth2";
    private const string Redirect = "https://www.polestar.com/sign-in-callback";

    [TestMethod]
    public void AuthorizationUrlCarriesEveryPkceParameter()
    {
        var url = AuthorizationUrlBuilder.Build(Input());
        var query = Query(url);

        Assert.AreEqual("https", url.Scheme);
        Assert.AreEqual("polestarid.eu.polestar.com", url.Host);
        Assert.AreEqual("code", query["response_type"]);
        Assert.AreEqual("client-1", query["client_id"]);
        Assert.AreEqual(Redirect, query["redirect_uri"]);
        Assert.AreEqual("state-1", query["state"]);
        Assert.AreEqual("challenge-1", query["code_challenge"]);
        Assert.AreEqual("S256", query["code_challenge_method"]);
        Assert.AreEqual("openid profile", query["scope"]);
        Assert.AreEqual("query", query["response_mode"]);
        Assert.AreEqual(8, query.Count);
    }

    [TestMethod]
    public void ScopesAreJoinedAndEveryValueIsEncoded()
    {
        var url = AuthorizationUrlBuilder.Build(Input(
            scopes: ["openid", "customer:attributes:write"], clientId: "client id+&"));

        StringAssert.Contains(url.Query, "client_id=client%20id%2B%26");
        StringAssert.Contains(url.Query, "scope=openid%20customer%3Aattributes%3Awrite");
        Assert.AreEqual("openid customer:attributes:write", Query(url)["scope"]);
    }

    [TestMethod]
    public void AnExistingEndpointQueryIsPreserved()
    {
        var url = AuthorizationUrlBuilder.Build(
            Input(endpoint: Endpoint + "?tenant=eu-north-1&prompt=login"));
        var query = Query(url);

        Assert.AreEqual("eu-north-1", query["tenant"]);
        Assert.AreEqual("login", query["prompt"]);
        Assert.AreEqual("state-1", query["state"]);
        Assert.AreEqual(10, query.Count);
    }

    [TestMethod]
    public void NonHttpsAndMalformedEndpointsAreRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            AuthorizationUrlBuilder.Build(Input(endpoint: "http://polestarid.eu.polestar.com/auth")));
        Assert.Throws<ArgumentException>(() =>
            AuthorizationUrlBuilder.Build(Input(endpoint: "file:///auth")));
        Assert.Throws<ArgumentException>(() =>
            AuthorizationUrlBuilder.Build(Input(endpoint: "not a uri")));
    }

    [TestMethod]
    public void ARedirectThatDoesNotMatchThePendingRequestIsRejected()
    {
        var input = Input();
        var mismatched = input with { Request = input.Request with { RedirectUri = "https://evil.example/cb" } };

        Assert.Throws<ArgumentException>(() => AuthorizationUrlBuilder.Build(mismatched));
    }

    [TestMethod]
    public void MissingAndBlankRequiredFieldsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => AuthorizationUrlBuilder.Build(Input(provider: " ")));
        Assert.Throws<ArgumentException>(() => AuthorizationUrlBuilder.Build(Input(clientId: "")));
        Assert.Throws<ArgumentException>(() => AuthorizationUrlBuilder.Build(Input(endpoint: "")));
        Assert.Throws<ArgumentException>(() => AuthorizationUrlBuilder.Build(Input(redirect: "")));
        Assert.Throws<ArgumentException>(() => AuthorizationUrlBuilder.Build(Input(state: "")));
        Assert.Throws<ArgumentException>(() => AuthorizationUrlBuilder.Build(Input(challenge: "")));
        Assert.Throws<ArgumentException>(() => AuthorizationUrlBuilder.Build(Input(method: "")));
    }

    [TestMethod]
    public void AudienceAndExtraParametersAreAddedButCannotOverrideTheFlow()
    {
        var url = AuthorizationUrlBuilder.Build(Input(
            audience: "volvo-api",
            extras: new Dictionary<string, string> { ["ui_locales"] = "sv-SE" }));
        var query = Query(url);

        Assert.AreEqual("volvo-api", query["audience"]);
        Assert.AreEqual("sv-SE", query["ui_locales"]);
        Assert.AreEqual("query", query["response_mode"]);
        Assert.Throws<ArgumentException>(() => AuthorizationUrlBuilder.Build(Input(
            extras: new Dictionary<string, string> { ["state"] = "forged" })));
        Assert.Throws<ArgumentException>(() => AuthorizationUrlBuilder.Build(Input(
            extras: new Dictionary<string, string> { [""] = "forged" })));
        Assert.Throws<ArgumentException>(() =>
            AuthorizationUrlBuilder.Build(Input(endpoint: Endpoint + "?state=forged")));
        Assert.Throws<ArgumentException>(() => AuthorizationUrlBuilder.Build(Input(
            endpoint: Endpoint + "?ui_locales=en",
            extras: new Dictionary<string, string> { ["ui_locales"] = "sv-SE" })));
    }

    [TestMethod]
    public void ThePkceVerifierIsNeverEmitted()
    {
        var url = AuthorizationUrlBuilder.Build(Input(challenge: "challenge-1"));

        Assert.IsFalse(url.AbsoluteUri.Contains("verifier", StringComparison.OrdinalIgnoreCase));
        Assert.Throws<ArgumentException>(() => AuthorizationUrlBuilder.Build(Input(
            extras: new Dictionary<string, string> { ["code_verifier"] = "secret" })));
        Assert.Throws<ArgumentException>(() =>
            AuthorizationUrlBuilder.Build(Input(endpoint: Endpoint + "?code_verifier=secret")));
    }

    [TestMethod]
    public void VolvoTierResolutionFallsBackToCoreWhenTheGrantIsUnknown()
    {
        CollectionAssert.AreEqual(VolvoScopes.CoreReadScopes.ToArray(), VolvoScopes.Resolve(null).ToArray());
        CollectionAssert.AreEqual(VolvoScopes.CoreReadScopes.ToArray(),
            VolvoScopes.Resolve(VolvoScopeTier.Core).ToArray());
        CollectionAssert.AreEqual(VolvoScopes.ReadScopes.ToArray(),
            VolvoScopes.Resolve(VolvoScopeTier.Standard).ToArray());
        CollectionAssert.AreEqual(VolvoScopes.ForTier(VolvoScopeTier.Full).ToArray(),
            VolvoScopes.Resolve(VolvoScopeTier.Full).ToArray());

        Assert.AreEqual(17, VolvoScopes.CoreReadScopes.Count);
        Assert.AreEqual(3, VolvoScopes.CommandReadScopes.Count);
        Assert.AreEqual(5, VolvoScopes.RestrictedScopes.Count);
        Assert.AreEqual(9, VolvoScopes.DomainScopes.Count);
        CollectionAssert.Contains(VolvoScopes.DomainScopes["location"].ToArray(), "location:read");
    }

    [TestMethod]
    public void VolvoRestrictedScopesFollowTheCascade()
    {
        var full = VolvoScopes.ForTier(VolvoScopeTier.Full, restrictedWanted: true);
        Assert.AreEqual(VolvoScopes.ReadScopes.Count + VolvoScopes.RestrictedScopes.Count, full.Count);
        CollectionAssert.Contains(full.ToArray(), "conve:lock");
        CollectionAssert.Contains(full.ToArray(), "location:read");

        var standard = VolvoScopes.ForTier(VolvoScopeTier.Standard);
        Assert.AreEqual(VolvoScopes.ReadScopes.Count, standard.Count);
        CollectionAssert.DoesNotContain(standard.ToArray(), "conve:lock");

        var withoutLocation = VolvoScopes.ForTier(VolvoScopeTier.Full, restrictedWanted: true, dropsLocation: true);
        Assert.AreEqual(full.Count - 1, withoutLocation.Count);
        CollectionAssert.DoesNotContain(withoutLocation.ToArray(), "location:read");
        CollectionAssert.Contains(withoutLocation.ToArray(), "conve:lock");

        CollectionAssert.DoesNotContain(VolvoScopes.ForTier(VolvoScopeTier.Full).ToArray(), "location:read");
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => VolvoScopes.ForTier((VolvoScopeTier)99));
    }

    [TestMethod]
    public void PolestarFlowSelectionUsesTheGrantSpecificClient()
    {
        Assert.AreEqual(PolestarFlows.WebClientId, PolestarFlows.Read.ClientId);
        Assert.AreEqual(PolestarFlows.WebRedirectUri, PolestarFlows.Read.RedirectUri);
        Assert.AreEqual(PolestarFlows.WebScope, PolestarFlows.Read.Scope);
        Assert.AreEqual(CredentialGrant.Read, PolestarFlows.Read.Grant);
        Assert.AreEqual(PolestarFlows.Read, PolestarFlows.Select(CredentialGrant.Read));

        var command = PolestarFlows.Select(CredentialGrant.Write);
        Assert.AreEqual(PolestarFlows.CommandClientId, command.ClientId);
        Assert.AreEqual(PolestarFlows.CommandRedirectUri, command.RedirectUri);
        Assert.AreEqual(PolestarFlows.WebScope, command.Scope);
        Assert.AreEqual(CredentialGrant.Write, command.Grant);
        Assert.AreEqual(PolestarFlows.Command, command);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PolestarFlows.Select(CredentialGrant.Password));
    }

    [TestMethod]
    public void CatalogFlowsBuildUrlsFromRegisteredRequests()
    {
        var authority = new OAuthCallbackAuthority();
        authority.RegisterRedirect("polestar", PolestarFlows.WebRedirectUri, "www.polestar.com");
        var (readRequest, verifier) = authority.BeginWithVerifier("polestar", "account-1",
            scopes: PolestarFlows.WebScope.Split(' '));
        var read = AuthorizationUrlBuilder.Build(new AuthorizationRequestInput(
            "polestar", PolestarFlows.WebClientId, Endpoint, PolestarFlows.WebRedirectUri, readRequest));

        Assert.AreEqual(PolestarFlows.WebScope, Query(read)["scope"]);
        Assert.AreEqual(readRequest.State, Query(read)["state"]);
        Assert.IsFalse(read.AbsoluteUri.Contains(verifier, StringComparison.OrdinalIgnoreCase));

        var commandFlow = PolestarFlows.Command;
        authority.RegisterRedirect("polestar-command", commandFlow.RedirectUri, "explore.polestar.com");
        var commandRequest = authority.Begin("polestar-command", "account-1",
            grant: CredentialGrant.Write, scopes: commandFlow.Scope.Split(' '));
        var command = AuthorizationUrlBuilder.Build(new AuthorizationRequestInput(
            "polestar-command", commandFlow.ClientId, Endpoint, commandFlow.RedirectUri, commandRequest));

        Assert.AreEqual(commandFlow.ClientId, Query(command)["client_id"]);
        Assert.AreEqual(commandFlow.RedirectUri, Query(command)["redirect_uri"]);
        Assert.AreEqual(commandRequest.CodeChallenge, Query(command)["code_challenge"]);
    }

    private static AuthorizationRequestInput Input(
        string provider = "polestar", string clientId = "client-1", string endpoint = Endpoint,
        string redirect = Redirect, IReadOnlyList<string>? scopes = null, string state = "state-1",
        string challenge = "challenge-1", string method = "S256", string? audience = null,
        IReadOnlyDictionary<string, string>? extras = null) =>
        new(provider, clientId, endpoint, redirect,
            new OAuthCallbackAuthority.AuthorizationRequest(provider, "account-1", state, challenge,
                redirect, CredentialGrant.Read, scopes ?? new[] { "openid", "profile" }, method),
            audience, extras);

    private static Dictionary<string, string> Query(Uri url)
    {
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var segment in url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = segment.Split('=', 2);
            query[Uri.UnescapeDataString(parts[0])] = Uri.UnescapeDataString(parts[1]);
        }

        return query;
    }
}
