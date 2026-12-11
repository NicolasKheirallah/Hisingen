using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Volvo client-registration precedence in composition: DPAPI-stored registration first, then
/// the build-time embedded registration, then the process environment, then no sign-in. Every
/// tier needs all three values; an incomplete tier falls through. Tier values here are fakes:
/// the live embedded and environment tiers are asserted only for presence, never by value.
/// </summary>
[TestClass]
public sealed class VolvoCredentialResolutionTests
{
    private static readonly ProviderClientCredentials Stored =
        new("stored-client-id", "stored-client-secret", "stored-api-key");
    private static readonly ProviderClientCredentials Embedded =
        new("embedded-client-id", "embedded-client-secret", "embedded-api-key");
    private static readonly ProviderClientCredentials EnvironmentTier =
        new("environment-client-id", "environment-client-secret", "environment-api-key");

    [TestMethod]
    public void StoredRegistrationWinsOverEmbeddedAndEnvironment()
    {
        var resolved = App.ResolveVolvoClientCredentials(Stored, Embedded, EnvironmentTier);

        Assert.AreEqual(Stored, resolved);
    }

    [TestMethod]
    public void EmbeddedRegistrationWinsOverEnvironmentWhenNothingIsStored()
    {
        var resolved = App.ResolveVolvoClientCredentials(null, Embedded, EnvironmentTier);

        Assert.AreEqual(Embedded, resolved);
    }

    [TestMethod]
    public void EnvironmentRegistrationIsTheFinalFallback()
    {
        var resolved = App.ResolveVolvoClientCredentials(null, null, EnvironmentTier);

        Assert.AreEqual(EnvironmentTier, resolved);
    }

    [TestMethod]
    public void NoCompleteTierResolvesToNullSoSignInStaysUnavailable()
    {
        Assert.IsNull(App.ResolveVolvoClientCredentials(null, null, null));
        Assert.IsNull(App.ResolveVolvoClientCredentials(
            new ProviderClientCredentials("stored-client-id", "stored-client-secret"),
            new ProviderClientCredentials("embedded-client-id", "embedded-client-secret", " "),
            new ProviderClientCredentials("", "environment-client-secret", "environment-api-key")));
    }

    [TestMethod]
    public void AnIncompleteStoredRegistrationFallsThroughToTheEmbeddedOne()
    {
        // A stored Volvo set without its API key previously failed transport construction and
        // left sign-in unavailable; now the next complete tier is used instead.
        var resolved = App.ResolveVolvoClientCredentials(
            new ProviderClientCredentials("stored-client-id", "stored-client-secret"),
            Embedded, EnvironmentTier);

        Assert.AreEqual(Embedded, resolved);
    }

    [TestMethod]
    public void AnIncompleteEmbeddedRegistrationFallsThroughToTheEnvironment()
    {
        var resolved = App.ResolveVolvoClientCredentials(
            null,
            new ProviderClientCredentials("embedded-client-id", null!, "embedded-api-key"),
            EnvironmentTier);

        Assert.AreEqual(EnvironmentTier, resolved);
    }

    [TestMethod]
    public void ARegistrationSavedThroughTheStoreResolvesAgainWithoutRestart()
    {
        // The sign-in page save path: Write the entered values to protected storage, then the
        // same resolution composition runs at startup must find the stored tier complete.
        var store = new InMemoryCredentialStore();
        ProviderClientCredentialsStore.Write(
            store, ProviderRegistry.VolvoProviderName,
            "  entered-client-id  ", "entered-client-secret", "entered-api-key");

        var stored = ProviderClientCredentialsStore.Read(store, ProviderRegistry.VolvoProviderName);
        var resolved = App.ResolveVolvoClientCredentials(stored, null, null);

        Assert.IsNotNull(resolved);
        Assert.AreEqual("entered-client-id", resolved.ClientId);
        Assert.AreEqual("entered-client-secret", resolved.ClientSecret);
        Assert.AreEqual("entered-api-key", resolved.ApiKey);
    }

    [TestMethod]
    public void TheEnvironmentTierReflectsWhichProcessVariablesAreSet()
    {
        var resolved = App.EnvironmentVolvoClientCredentials();
        var allSet = new[] { VolvoHttpTransport.ClientIdVariable, VolvoHttpTransport.ClientSecretVariable, VolvoHttpTransport.ApiKeyVariable }
            .All(name => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name)));

        Assert.AreEqual(allSet, resolved is not null);
    }

    [TestMethod]
    public void EmbeddedMetadataIsNeverPartialAndFixtureBuildsEmbedNothing()
    {
        var embedded = App.EmbeddedVolvoClientCredentials();

        if (embedded is not null)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(embedded.ClientId));
            Assert.IsFalse(string.IsNullOrWhiteSpace(embedded.ClientSecret));
            Assert.IsFalse(string.IsNullOrWhiteSpace(embedded.ApiKey));
        }

        if (string.Equals(
                Environment.GetEnvironmentVariable("HISINGEN_BUILD_CONFIGURATION"),
                "fixture", StringComparison.Ordinal))
        {
            Assert.IsNull(embedded);
        }

        // Verification builds that embed the registration set this flag and assert presence
        // only; values are never printed or compared.
        if (string.Equals(
                Environment.GetEnvironmentVariable("HISINGEN_TEST_EXPECT_EMBEDDED_VOLVO"),
                "1", StringComparison.Ordinal))
        {
            Assert.IsNotNull(embedded);
            Assert.IsNotNull(App.ResolveVolvoClientCredentials(null, embedded, null));
        }
    }
}
