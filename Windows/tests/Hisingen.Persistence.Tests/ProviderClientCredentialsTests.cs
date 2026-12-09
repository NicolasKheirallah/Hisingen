using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class ProviderClientCredentialsTests
{
    [TestMethod]
    public void PolestarCredentialsRoundTripAndPrintNoSecrets()
    {
        var store = new InMemoryCredentialStore();
        ProviderClientCredentialsStore.Write(store, "polestar", "client-id", "client-secret", null);

        var read = ProviderClientCredentialsStore.Read(store, "polestar");

        Assert.IsNotNull(read);
        Assert.AreEqual("client-id", read.ClientId);
        Assert.AreEqual("client-secret", read.ClientSecret);
        Assert.IsNull(read.ApiKey);
        Assert.IsFalse(read.ToString().Contains("client-secret", StringComparison.Ordinal));
    }

    [TestMethod]
    public void VolvoRequiresAllThreeValues()
    {
        var store = new InMemoryCredentialStore();

        Assert.ThrowsExactly<ArgumentException>(() =>
            ProviderClientCredentialsStore.Write(store, "volvo", "client-id", "client-secret", null));
        Assert.IsNull(ProviderClientCredentialsStore.Read(store, "volvo"));

        ProviderClientCredentialsStore.Write(store, "volvo", "client-id", "client-secret", "api-key");
        var read = ProviderClientCredentialsStore.Read(store, "volvo");

        Assert.IsNotNull(read);
        Assert.AreEqual("api-key", read.ApiKey);
    }

    [TestMethod]
    public void AnUnknownProviderChangesNothing()
    {
        var store = new InMemoryCredentialStore();

        Assert.ThrowsExactly<ArgumentException>(() =>
            ProviderClientCredentialsStore.Write(store, "other", "id", "secret", null));
        Assert.IsFalse(ProviderClientCredentialsStore.Delete(store, "other"));
        Assert.IsNull(ProviderClientCredentialsStore.Read(store, "other"));
    }

    [TestMethod]
    public void DeletingClientCredentialsLeavesAnAccountGrantAlone()
    {
        var store = new InMemoryCredentialStore();
        var account = new CredentialScope("polestar", "default", CredentialGrant.Read);
        store.Write(account, "refresh");
        ProviderClientCredentialsStore.Write(store, "polestar", "client-id", "client-secret", null);

        Assert.IsTrue(ProviderClientCredentialsStore.Delete(store, "polestar"));
        Assert.IsNull(ProviderClientCredentialsStore.Read(store, "polestar"));
        Assert.AreEqual("refresh", store.Read(account));
    }
}
