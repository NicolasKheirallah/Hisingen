using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class CredentialIdentityCanonicalizationTests
{
    [TestMethod]
    public void CredentialScopesCanonicalizeProviderAndUnicodeWithoutCaseFoldingAccounts()
    {
        var decomposed = new CredentialScope(" VOLVO ", "Cafe\u0301", CredentialGrant.Read);
        var composed = new CredentialScope("volvo", "Café", CredentialGrant.Read);
        var differentCase = new CredentialScope("volvo", "CAFÉ", CredentialGrant.Read);

        Assert.AreEqual("volvo", decomposed.Provider);
        Assert.AreEqual(decomposed, composed);
        Assert.AreNotEqual(composed, differentCase);
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void DpapiFilenamesKeepCaseDistinctAccountsAndReadLegacyFiles()
    {
        var directory = Path.Combine(
            Environment.CurrentDirectory, ".credential-hardening-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DpapiCredentialStore(directory);
            var upper = new CredentialScope("volvo", "Account", CredentialGrant.Read);
            var lower = new CredentialScope("volvo", "account", CredentialGrant.Read);
            store.Write(upper, "upper-secret");
            store.Write(lower, "lower-secret");

            Assert.AreEqual("upper-secret", store.Read(upper));
            Assert.AreEqual("lower-secret", store.Read(lower));
            Assert.AreEqual(2, Directory.EnumerateFiles(directory).Count());
            Assert.IsTrue(Directory.EnumerateFiles(directory)
                .All(path => !Path.GetFileName(path).Contains("account", StringComparison.OrdinalIgnoreCase)));

            Assert.IsTrue(store.DeleteAccount("VOLVO", "Account") > 0);
            Assert.IsNull(store.Read(upper));
            Assert.AreEqual("lower-secret", store.Read(lower));

            var legacy = new CredentialScope("volvo", "legacy-account", CredentialGrant.Read);
            store.Write(legacy, "legacy-secret");
            var current = Path.Combine(directory,
                $"v2_{Hash("volvo")}_{Hash("legacy-account")}_0.bin");
            var legacyPath = Path.Combine(directory, "volvo_legacy-account_0.bin");
            File.Move(current, legacyPath);

            Assert.AreEqual("legacy-secret", store.Read(legacy));
            store.Write(legacy, "migrated-secret");
            Assert.AreEqual("migrated-secret", store.Read(legacy));
            Assert.IsFalse(File.Exists(legacyPath));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    public void OAuthBindingsUseTheSameCanonicalProviderAndAccount()
    {
        const string redirect = "http://127.0.0.1:49152/callback";
        var authority = new OAuthCallbackAuthority();
        authority.RegisterRedirect(" VOLVO ", redirect);
        var request = authority.BeginWithVerifier("VOLVO", " Cafe\u0301 ");

        Assert.AreEqual("volvo", request.Request.Provider);
        Assert.AreEqual("Café", request.Request.AccountBinding);
        var result = authority.Complete(
            "volvo",
            "Café",
            new Uri($"{redirect}?code=code&state={request.Request.State}"),
            request.Verifier);

        Assert.IsTrue(result.Accepted);
    }

    private static string Hash(string value) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(value)));
}
