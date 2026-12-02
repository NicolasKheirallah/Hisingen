using System.Reflection;
using Hisingen.Persistence.Providers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class CredBugFixTests
{
    // BUG-12: the password-based mobile-client login must not be part of the production
    // public surface. It is reachable only from internal test tooling.
    [TestMethod]
    public void PasswordLoginIsNotPubliclyReachable()
    {
        var method = typeof(PolestarHttpTransport).GetMethod(
            "LoginAsync",
            BindingFlags.Public | BindingFlags.Instance,
            binder: null,
            types: [typeof(string), typeof(string), typeof(CancellationToken)],
            modifiers: null);

        Assert.IsNull(method, "PolestarHttpTransport.LoginAsync(login, password) must not be public.");
    }

    [TestMethod]
    public void LivePolestarVerifierIsNotPublic()
    {
        Assert.IsFalse(typeof(LivePolestarVerifier).IsPublic,
            "LivePolestarVerifier drives the password login and must stay internal.");
    }

    [TestMethod]
    public void LivePolestarCredentialsIsNotPublic()
    {
        Assert.IsFalse(typeof(PolestarLiveCredentials).IsPublic,
            "PolestarLiveCredentials holds a password and must stay internal.");
    }
}
