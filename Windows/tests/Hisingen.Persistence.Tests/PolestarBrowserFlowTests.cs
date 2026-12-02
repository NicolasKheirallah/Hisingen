using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class PolestarBrowserFlowTests
{
    private static readonly Uri Authorization = new(PolestarEndpoints.Authorization + "?state=fixture");

    [TestMethod]
    public void WebsiteLoginCanResumeTheSameAuthorizationOnce()
    {
        var flow = new PolestarBrowserFlow(Authorization, "fixture");
        Assert.IsNull(flow.ResumeAfterWebsiteLogin(new Uri("https://auth.polestar.com/login")));
        Assert.IsNull(flow.ResumeAfterWebsiteLogin(new Uri("https://example.invalid/login")));
        Assert.AreSame(Authorization, flow.ResumeAfterWebsiteLogin(new Uri("https://www.polestar.com/se/account")));
        Assert.IsNull(flow.ResumeAfterWebsiteLogin(new Uri("https://www.polestar.com/error")));
    }

    [TestMethod]
    [DataRow("https://www.polestar.com/sign-in-callback?state=fixture&code=sample", true)]
    [DataRow("https://www.polestar.com/sign-in-callback?state=fixture&error=access_denied", true)]
    [DataRow("https://www.polestar.com/sign-in-callback?state=fixture&code=sample&session_state=session&iss=https%3A%2F%2Fpolestarid.eu.polestar.com", true)]
    [DataRow("https://www.polestar.com/sign-in-callback?state=fixture&code=sample&iss=https%3A%2F%2Fother.invalid", false)]
    [DataRow("https://www.polestar.com/sign-in-callback?state=invalid&code=sample", false)]
    [DataRow("https://www.polestar.com/sign-in-callback?state=fixture&state=duplicate&code=sample", false)]
    [DataRow("https://www.polestar.com/sign-in-callback?state=fixture", false)]
    [DataRow("https://www.polestar.com/account?state=fixture&code=sample", false)]
    [DataRow("https://polestar.com.invalid/sign-in-callback?state=fixture&code=sample", false)]
    public void CallbackRequiresTheRegisteredRedirectAndCurrentState(string url, bool accepted)
    {
        var flow = new PolestarBrowserFlow(Authorization, "fixture");
        Assert.AreEqual(accepted, flow.Callback(new Uri(url)) is not null);
    }

    [TestMethod]
    [DataRow("https://www.polestar.com/sign-in-callback?state=fixture&code=sample", true)]
    [DataRow("https://www.polestar.com/sign-in-callback?state=fixture&error=access_denied", true)]
    [DataRow("https://www.polestar.com/sign-in-callback?state=fixture&code=sample&session_state=session", true)]
    [DataRow("https://www.polestar.com/sign-in-callback?state=fixture&code=sample&iss=https%3A%2F%2Fpolestarid.eu.polestar.com", true)]
    [DataRow("https://www.polestar.com/sign-in-callback?state=fixture&code=sample&iss=https%3A%2F%2Fother.invalid", false)]
    [DataRow("https://www.polestar.com/account?state=fixture&code=sample", false)]
    [DataRow("http://www.polestar.com/sign-in-callback?state=fixture&code=sample", false)]
    [DataRow("hisingen://oauth/volvo/callback?state=fixture&code=sample", false)]
    [DataRow("https://user@www.polestar.com/sign-in-callback?state=fixture&code=sample", false)]
    [DataRow("https://www.polestar.com/sign-in-callback?state=fixture&code=sample#fragment", false)]
    [DataRow("https://www.polestar.com/sign-in-callback?state=fixture&state=duplicate&code=sample", false)]
    [DataRow("https://www.polestar.com/sign-in-callback?code=sample", false)]
    public void OidcNormalizationIsFailClosed(string url, bool accepted)
    {
        var redirect = new Uri(PolestarFlows.WebRedirectUri);
        Assert.AreEqual(accepted, ProtocolActivationParser.NormalizeOidcCallback(
            new Uri(url), redirect, PolestarEndpoints.Issuer) is not null);
    }

    [TestMethod]
    public void OidcNormalizationReturnsTheCandidateUnchanged()
    {
        var callback = new Uri("https://www.polestar.com/sign-in-callback?state=fixture&code=sample");
        Assert.AreSame(callback, ProtocolActivationParser.NormalizeOidcCallback(
            callback, new Uri(PolestarFlows.WebRedirectUri), PolestarEndpoints.Issuer));
    }

    [TestMethod]
    public void OidcNormalizationRefusesAnUnverifiableIssuerClaim()
    {
        var callback = new Uri(
            "https://www.polestar.com/sign-in-callback?state=fixture&code=sample"
            + "&iss=https%3A%2F%2Fpolestarid.eu.polestar.com");
        Assert.IsNull(ProtocolActivationParser.NormalizeOidcCallback(
            callback, new Uri(PolestarFlows.WebRedirectUri), null));
    }
}
