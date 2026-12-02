using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Onboarding guarantees that live in persistence: a fresh install has nothing to restore,
/// choosing a sign-in variant is not a sign-in, remote controls need a separate grant and consent
/// never travels in a settings archive, and a pending one-time callback expires or can be revoked
/// by an explicit disconnect. Page state-machine tests belong in an App-reference test project.
/// </summary>
[TestClass]
public sealed class OnboardingFlowTests
{
    private const string Redirect = "http://127.0.0.1:49152/callback";
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 8, 0, 0, TimeSpan.Zero);
    private string preferencesPath = null!;

    [TestInitialize]
    public void SetUp()
    {
        var stem = $"hisingen-onboarding-{Guid.NewGuid():N}";
        preferencesPath = Path.Combine(Path.GetTempPath(), stem + "-preferences.sqlite3");
    }

    [TestCleanup]
    public void CleanUp()
    {
        foreach (var suffix in new[] { string.Empty, "-shm", "-wal" })
        {
            File.Delete(preferencesPath + suffix);
        }
    }

    [TestMethod]
    public void AFreshInstallHasNoSessionToRestoreAndNoSignOutMarker()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var coordinator = new SignInCoordinator(
            Authority(), new FakeCredentialStore(), () => Now, preferences: preferences);

        Assert.AreEqual("polestarID", preferences.Get(PreferenceKeys.PolestarConnectionMode));
        Assert.IsFalse(preferences.Get(SignInCoordinator.ExplicitSignOut,
            PreferenceScope.Account("polestar", "account-1")));
        Assert.IsFalse(coordinator.CanRestoreSession("polestar", "account-1"));
        Assert.IsFalse(coordinator.CanRestoreSession("volvo", "account-1"));
    }

    [TestMethod]
    public void ChoosingASignInVariantIsNotASignInAndDoesNotTravelInAnArchive()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var coordinator = new SignInCoordinator(
            Authority(), new FakeCredentialStore(), () => Now, preferences: preferences);
        var account = PreferenceScope.Account("polestar", "account-1");

        preferences.Set(PreferenceKeys.PolestarConnectionMode, "dataPortal", account);
        Assert.AreEqual("dataPortal", preferences.Get(PreferenceKeys.PolestarConnectionMode, account));

        // The variant is a choice, not a credential: it cannot restore a session on its own.
        Assert.IsFalse(coordinator.CanRestoreSession("polestar", "account-1"));
        preferences.Set(PreferenceKeys.PolestarConnectionMode, "unsupported");
        Assert.AreEqual("polestarID", preferences.Get(PreferenceKeys.PolestarConnectionMode));
        Assert.IsFalse(preferences.ExportTransferable()
                .Contains("polestar_connection_mode", StringComparison.Ordinal),
            "The connection-mode choice must not travel in a settings archive.");
        // A macOS archive carries this key too; import ignores it rather than adopting or refusing it.
        preferences.ImportTransferable("{\"polestar_connection_mode\":\"dataPortal\"}");
        Assert.AreEqual("polestarID", preferences.Get(PreferenceKeys.PolestarConnectionMode));
    }

    [TestMethod]
    public void OnlyAnInteractiveSignInClearsTheFirstLaunchBlock()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var store = new FakeCredentialStore();
        var coordinator = new SignInCoordinator(
            Authority(), store, () => Now, preferences: preferences, exchange: CodeAsRefreshToken);
        var account = PreferenceScope.Account("polestar", "account-1");

        preferences.Set(PreferenceKeys.PolestarConnectionMode, "dataPortal", account);
        Assert.IsFalse(coordinator.CanRestoreSession("polestar", "account-1"));

        var first = coordinator.Begin("polestar", "account-1", Redirect, CredentialGrant.Read);
        coordinator.Complete(first.Session, Callback(first.Session.State, "code-1"), first.Verifier);
        Assert.IsTrue(coordinator.CanRestoreSession("polestar", "account-1"));
        Assert.IsFalse(preferences.Get(SignInCoordinator.ExplicitSignOut, account));

        coordinator.SignOut("polestar", "account-1");
        Assert.IsTrue(preferences.Get(SignInCoordinator.ExplicitSignOut, account));
        Assert.IsFalse(coordinator.CanRestoreSession("polestar", "account-1"));

        // A stale credential on disk cannot undo an explicit disconnect across a relaunch.
        store.Write(new CredentialScope("polestar", "account-1", CredentialGrant.Read), "leftover");
        var reopened = new PreferencesStore(preferencesPath);
        var relaunched = new SignInCoordinator(Authority(), store, () => Now, preferences: reopened, exchange: CodeAsRefreshToken);
        Assert.IsFalse(relaunched.CanRestoreSession("polestar", "account-1"));

        var again = relaunched.Begin("polestar", "account-1", Redirect, CredentialGrant.Read);
        relaunched.Complete(again.Session, Callback(again.Session.State, "code-2"), again.Verifier);
        Assert.IsTrue(relaunched.CanRestoreSession("polestar", "account-1"));
        Assert.IsFalse(reopened.Get(SignInCoordinator.ExplicitSignOut, account));
    }

    [TestMethod]
    public void RemoteControlsNeedASeparateGrantAndConsentIsNotTransferable()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var store = new FakeCredentialStore();
        var coordinator = new SignInCoordinator(
            Authority(), store, () => Now, preferences: preferences, exchange: CodeAsRefreshToken);
        var readScope = new CredentialScope("polestar", "account-1", CredentialGrant.Read);
        var writeScope = new CredentialScope("polestar", "account-1", CredentialGrant.Write);

        var read = coordinator.Begin("polestar", "account-1", Redirect, CredentialGrant.Read);
        coordinator.Complete(read.Session, Callback(read.Session.State, "code-read"), read.Verifier);
        Assert.AreEqual("code-read", store.Read(readScope));
        Assert.IsNull(store.Read(writeScope));

        var write = coordinator.Begin("polestar", "account-1", Redirect, CredentialGrant.Write);
        coordinator.Complete(write.Session, Callback(write.Session.State, "code-write"), write.Verifier);
        Assert.AreEqual("code-write", store.Read(writeScope));

        preferences.Set(PreferenceKeys.PersistLocationHistory, true);
        preferences.Set(PreferenceKeys.RequireBiometricsForRemoteControls, true);
        var archive = preferences.ExportTransferable();
        Assert.IsFalse(archive.Contains("persist_location_history", StringComparison.Ordinal),
            "Location-history consent must not travel in a settings archive.");
        Assert.IsFalse(archive.Contains("require_biometrics_for_remote_controls", StringComparison.Ordinal),
            "The remote-control biometrics requirement must not travel in a settings archive.");

        Assert.AreEqual(2, coordinator.SignOut("polestar", "account-1"));
        Assert.IsNull(store.Read(readScope));
        Assert.IsNull(store.Read(writeScope));
    }

    [TestMethod]
    public void AnExpiredCallbackCannotFinishThePendingOnboardingFlow()
    {
        var now = Now;
        var authority = new OAuthCallbackAuthority(() => now, TimeSpan.FromMinutes(10));
        authority.RegisterRedirect("volvo", Redirect);
        var store = new FakeCredentialStore();
        var coordinator = new SignInCoordinator(authority, store, () => now);
        var started = coordinator.Begin("volvo", "account-1", Redirect, CredentialGrant.Read);
        Assert.IsTrue(authority.IsFlowPending(started.Session.State));

        now = Now.AddMinutes(11);
        var failure = Assert.ThrowsExactly<InvalidOperationException>(() => coordinator.Complete(
            started.Session, Callback(started.Session.State, "late-code"), started.Verifier));
        StringAssert.Contains(failure.Message, "callback-rejected");
        Assert.IsNull(store.Read(new CredentialScope("volvo", "account-1", CredentialGrant.Read)));
    }

    [TestMethod]
    public void AnExplicitDisconnectInvalidatesThePendingCallbackState()
    {
        var authority = Authority();
        var store = new FakeCredentialStore();
        var coordinator = new SignInCoordinator(authority, store, () => Now);
        var started = coordinator.Begin("volvo", "account-1", Redirect, CredentialGrant.Read);
        Assert.IsTrue(authority.IsFlowPending(started.Session.State));

        coordinator.SignOut("volvo", "account-1");
        Assert.IsFalse(authority.IsFlowPending(started.Session.State));
        Assert.IsFalse(coordinator.CanRestoreSession("volvo", "account-1"));

        var rejected = Assert.ThrowsExactly<InvalidOperationException>(() => coordinator.Complete(
            started.Session, Callback(started.Session.State, "after-disconnect"), started.Verifier));
        StringAssert.Contains(rejected.Message, "stale-session");
        Assert.AreEqual(0, store.Writes);
    }

    // Stands in for a provider exchange. Only a refresh token reaches the store, so the fixture
    // uses the code as that token to keep each sign-in distinguishable.
    private static TokenLifecycle.Grant CodeAsRefreshToken(string code, string verifier, CredentialGrant grant) =>
        new("fixture-access", code, 3600);

    private static OAuthCallbackAuthority Authority()
    {
        var authority = new OAuthCallbackAuthority(() => Now, TimeSpan.FromMinutes(10));
        authority.RegisterRedirect("polestar", Redirect);
        authority.RegisterRedirect("volvo", Redirect);
        return authority;
    }

    private static Uri Callback(string state, string code = "test-code") =>
        new($"{Redirect}?code={code}&state={state}");

    private sealed class FakeCredentialStore : IProtectedCredentialStore
    {
        private readonly Dictionary<CredentialScope, string> secrets = [];

        public int Writes { get; private set; }

        public void Write(CredentialScope scope, string secret)
        {
            ArgumentNullException.ThrowIfNull(secret);
            secrets[scope] = secret;
            Writes++;
        }

        public string? Read(CredentialScope scope) => secrets.GetValueOrDefault(scope);

        public bool Delete(CredentialScope scope) => secrets.Remove(scope);

        public int DeleteAccount(string provider, string accountId)
        {
            var matching = secrets.Keys
                .Where(scope => scope.Provider == provider && scope.AccountId == accountId)
                .ToArray();
            foreach (var scope in matching)
            {
                secrets.Remove(scope);
            }

            return matching.Length;
        }
    }
}
