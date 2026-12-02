using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class ShellBugFixTests
{
    private const string VolvoIdHost = "auth.volvocars.com";
    private const string LegacyHost = "volvoid.eu.volvocars.com";
    private const string Redirect = "https://nicolaskheirallah.github.io/Hisingen/oauth-callback.html";

    // BUG-09: the Volvo authorize URL follows the client's identity system and asks for a scope.
    [TestMethod]
    public void VolvoIdClientsUseTheCurrentAuthorizationHost()
    {
        var endpoint = VolvoAuthorization.AuthorizationEndpointFor("vid-dcr-example");

        Assert.AreEqual(VolvoIdHost, endpoint.Host);
        Assert.AreEqual("/realms/volvocars/protocol/openid-connect/auth", endpoint.AbsolutePath);
        Assert.AreEqual(Uri.UriSchemeHttps, endpoint.Scheme);
    }

    [TestMethod]
    public void OriginalAndUnknownClientsKeepTheLegacyHost()
    {
        Assert.AreEqual(LegacyHost, VolvoAuthorization.AuthorizationEndpointFor("dc-example").Host);
        Assert.AreEqual(LegacyHost, VolvoAuthorization.AuthorizationEndpointFor(string.Empty).Host);
        Assert.AreEqual(LegacyHost, VolvoAuthorization.AuthorizationEndpointFor(null).Host);
    }

    [TestMethod]
    public void SignInScopeIsNonEmptyAndExcludesRestrictedScopes()
    {
        var scopes = VolvoAuthorization.SignInScopes;

        Assert.IsTrue(scopes.Count > 0, "The Volvo sign-in must request at least one scope.");
        CollectionAssert.Contains(scopes.ToArray(), "openid");
        CollectionAssert.Contains(scopes.ToArray(), "conve:battery_charge_level");
        foreach (var restricted in VolvoScopes.RestrictedScopes)
        {
            CollectionAssert.DoesNotContain(scopes.ToArray(), restricted);
        }
    }

    [TestMethod]
    public void VolvoAuthorizeUrlCarriesHostAndNonEmptyScope()
    {
        var client = "vid-dcr-example";
        var request = new OAuthCallbackAuthority.AuthorizationRequest(
            "volvo", "default", "state-1", "challenge-1", Redirect, CredentialGrant.Read,
            VolvoAuthorization.SignInScopes, "S256");

        var url = AuthorizationUrlBuilder.Build(new AuthorizationRequestInput(
            "volvo", client, VolvoAuthorization.AuthorizationEndpointFor(client).AbsoluteUri, Redirect, request));

        Assert.AreEqual(VolvoIdHost, url.Host);
        var query = url.Query.TrimStart('?').Split('&')
            .Select(segment => segment.Split('=', 2))
            .ToDictionary(parts => Uri.UnescapeDataString(parts[0]),
                parts => Uri.UnescapeDataString(parts[1]), StringComparer.Ordinal);
        Assert.IsFalse(string.IsNullOrWhiteSpace(query["scope"]));
        Assert.AreEqual(string.Join(" ", VolvoAuthorization.SignInScopes), query["scope"]);
    }
}
