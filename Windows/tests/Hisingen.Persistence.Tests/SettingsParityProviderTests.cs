using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The Settings opt-in for Volvo's restricted command scopes. With the switch off the request
/// must carry only read scopes; turning it on adds the restricted set through the existing tier
/// cascade, and a refusal can still fall back to Standard or Core.
/// </summary>
[TestClass]
public sealed class SettingsParityProviderTests
{
    [TestMethod]
    public void RestrictedScopesAreAbsentWhenTheOptInIsOff()
    {
        var full = VolvoScopes.ForTier(VolvoScopeTier.Full, restrictedWanted: false);
        foreach (var scope in VolvoScopes.RestrictedScopes)
        {
            Assert.IsFalse(full.Contains(scope, StringComparer.Ordinal), scope);
        }

        CollectionAssert.AreEquivalent(
            VolvoScopes.ReadScopes.ToArray(),
            full.ToArray());
    }

    [TestMethod]
    public void RestrictedScopesAppearOnlyWhenTheOptInIsOn()
    {
        var full = VolvoScopes.ForTier(VolvoScopeTier.Full, restrictedWanted: true);
        foreach (var scope in VolvoScopes.RestrictedScopes)
        {
            Assert.IsTrue(full.Contains(scope, StringComparer.Ordinal), scope);
        }

        CollectionAssert.IsSubsetOf(VolvoScopes.ReadScopes.ToArray(), full.ToArray());
    }

    [TestMethod]
    public void ReadScopesSurviveTheNarrowerTiersAndAnAbsentGrant()
    {
        CollectionAssert.AreEquivalent(
            VolvoScopes.ReadScopes.ToArray(),
            VolvoScopes.ForTier(VolvoScopeTier.Standard, restrictedWanted: true).ToArray());
        CollectionAssert.AreEquivalent(
            VolvoScopes.CoreReadScopes.ToArray(),
            VolvoScopes.ForTier(VolvoScopeTier.Core, restrictedWanted: true).ToArray());
        CollectionAssert.AreEquivalent(
            VolvoScopes.CoreReadScopes.ToArray(),
            VolvoScopes.Resolve(null, restrictedWanted: true).ToArray());
    }

    [TestMethod]
    public void PolestarVinEntryUsesTheExistingNormalizer()
    {
        Assert.AreEqual("YSMTEST1234567890", AccountSessions.NormalizePolestarVin(" ysmtest1234567890 "));
        Assert.IsNull(AccountSessions.NormalizePolestarVin("YSMTEST123456789"));
        Assert.IsNull(AccountSessions.NormalizePolestarVin("YSMTEST123456789I"));
        Assert.IsNull(AccountSessions.NormalizePolestarVin(string.Empty));
    }

    [TestMethod]
    public void DroppingLocationKeepsTheOtherRestrictedScopes()
    {
        var scopes = VolvoScopes.ForTier(
            VolvoScopeTier.Full, restrictedWanted: true, dropsLocation: true);
        Assert.IsFalse(scopes.Contains("location:read", StringComparer.Ordinal));
        Assert.IsTrue(scopes.Contains("conve:lock", StringComparer.Ordinal));
        Assert.IsTrue(scopes.Contains("conve:engine_start_stop", StringComparer.Ordinal));
    }
}
