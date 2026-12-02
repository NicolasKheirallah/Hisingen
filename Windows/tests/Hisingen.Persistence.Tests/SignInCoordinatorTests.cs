using System.Security.Cryptography;
using System.Text;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Deterministic coverage of the application-level sign-in wiring. The credential store is a
/// process-local fake and the two databases are temporary files; no network call or live provider
/// endpoint is involved.
/// </summary>
[TestClass]
public sealed class SignInCoordinatorTests
{
    private const string Redirect = "http://127.0.0.1:49152/callback";
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");
    private string preferencesPath = null!;
    private string historyPath = null!;

    [TestInitialize]
    public void SetUp()
    {
        var stem = $"hisingen-signin-{Guid.NewGuid():N}";
        preferencesPath = Path.Combine(Path.GetTempPath(), stem + "-preferences.sqlite3");
        historyPath = Path.Combine(Path.GetTempPath(), stem + "-history.sqlite3");
    }

    [TestCleanup]
    public void CleanUp()
    {
        foreach (var path in new[] { preferencesPath, historyPath })
        {
            File.Delete(path);
            File.Delete(path + "-shm");
            File.Delete(path + "-wal");
        }
    }

    [TestMethod]
    public void AValidSignInStoresTheTokenAndAppliesSavedConsent()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var recorder = new TripHistoryStore(historyPath);
        preferences.Set(PreferenceKeys.PersistLocationHistory, true);
        var authority = Authority();
        var store = new FakeCredentialStore();
        var coordinator = Coordinator(authority, store, recorder, preferences);

        var (url, session, verifier) = coordinator.Begin(
            "volvo", "account-1", Redirect, CredentialGrant.Read, ["openid"]);
        StringAssert.Contains(url.Query, "state=");
        var account = coordinator.Complete(session, Callback(session.State, "code-1"), verifier, Vehicle);

        Assert.AreEqual("volvo", account.Provider);
        Assert.AreEqual("account-1", account.AccountId);
        CollectionAssert.Contains(account.Grants.ToArray(), CredentialGrant.Read);
        Assert.AreEqual("code-1",
            store.Read(new CredentialScope("volvo", "account-1", CredentialGrant.Read)));
        Assert.AreEqual(1, store.Writes);
        Assert.AreEqual(0, authority.PendingCount);
        Assert.IsTrue(recorder.GetPrivacy(Vehicle).PersistLocation);
    }

    [TestMethod]
    public void ReplayAndCrossAccountCallbacksAreRejectedWithoutStoringTokens()
    {
        var authority = Authority();
        var store = new FakeCredentialStore();
        var coordinator = Coordinator(authority, store);

        var first = coordinator.Begin("volvo", "account-1", Redirect, CredentialGrant.Read);
        var second = coordinator.Begin("volvo", "account-2", Redirect, CredentialGrant.Read);

        var cross = Rejects(() => coordinator.Complete(
            first.Session, Callback(second.Session.State), first.Verifier));
        StringAssert.Contains(cross.Message, "callback-rejected");
        Assert.IsNull(store.Read(new CredentialScope("volvo", "account-1", CredentialGrant.Read)));
        Assert.IsNull(store.Read(new CredentialScope("volvo", "account-2", CredentialGrant.Read)));

        coordinator.Complete(first.Session, Callback(first.Session.State, "code-1"), first.Verifier);
        Assert.AreEqual("code-1",
            store.Read(new CredentialScope("volvo", "account-1", CredentialGrant.Read)));
        Assert.AreEqual(1, store.Writes);

        var replay = Rejects(() => coordinator.Complete(
            first.Session, Callback(first.Session.State, "code-2"), first.Verifier));
        StringAssert.Contains(replay.Message, "stale-session");
        Assert.AreEqual("code-1",
            store.Read(new CredentialScope("volvo", "account-1", CredentialGrant.Read)));
        Assert.AreEqual(1, store.Writes);
    }

    [TestMethod]
    public async Task SignOutPurgesCredentialsInvalidatesFlowsAndClearsCachedRefreshes()
    {
        var authority = Authority();
        var store = new FakeCredentialStore();
        var refresh = new VehicleRefreshCoordinator(() => Now, TimeSpan.FromMinutes(15));
        var coordinator = Coordinator(authority, store);
        coordinator.AttachRefresh(refresh, Vehicle);
        await refresh.RefreshAsync(Vehicle, _ => Task.FromResult(Coordinates()));

        var signedIn = coordinator.Begin("volvo", "account-1", Redirect, CredentialGrant.Read);
        var pending = coordinator.Begin("volvo", "account-1", Redirect, CredentialGrant.Write);
        coordinator.Complete(signedIn.Session, Callback(signedIn.Session.State, "code-1"),
            signedIn.Verifier);

        Assert.AreEqual(1, coordinator.SignOut("volvo", "account-1"));
        Assert.AreEqual(1, store.DeleteAccountCalls);
        Assert.IsNull(store.Read(new CredentialScope("volvo", "account-1", CredentialGrant.Read)));
        Assert.AreEqual(0, authority.PendingCount);
        Assert.IsFalse(authority.IsFlowPending(signedIn.Session.State));
        Assert.IsFalse(authority.IsFlowPending(pending.Session.State));
        Assert.IsTrue(refresh.Suspended);
        Assert.AreEqual(RefreshStatus.Stale, refresh.Read(Vehicle)?.Status);
        Assert.IsFalse(refresh.Read(Vehicle)?.Snapshot?.Values.ContainsKey("latitude") == true);
    }

    [TestMethod]
    public async Task AttachRefreshSelectsTheScopeAndInvalidatesCachedCoordinates()
    {
        var refresh = new VehicleRefreshCoordinator(() => Now, TimeSpan.FromMinutes(15));
        refresh.Select("volvo", "account-1", "VIN-1");
        await refresh.RefreshAsync(Vehicle, _ => Task.FromResult(Coordinates()));
        var generation = refresh.Generation;

        var coordinator = Coordinator(Authority(), new FakeCredentialStore());
        coordinator.AttachRefresh(refresh, Vehicle);

        Assert.IsTrue(generation < refresh.Generation);
        Assert.IsFalse(refresh.Suspended);
        Assert.AreEqual(RefreshStatus.Partial, refresh.Read(Vehicle)?.Status);
        Assert.IsFalse(refresh.Read(Vehicle)?.Snapshot?.Values.ContainsKey("longitude") == true);
        Assert.AreEqual(70d, refresh.Read(Vehicle)?.Snapshot?.Values["battery"]);
    }

    [TestMethod]
    public void AReconstructedOrInvalidatedSessionIsRejectedAsStale()
    {
        var authority = Authority();
        var store = new FakeCredentialStore();
        var coordinator = Coordinator(authority, store);
        var started = coordinator.Begin("volvo", "account-1", Redirect, CredentialGrant.Read);

        var forged = new SignInSession("volvo", "account-1", started.Session.State,
            CredentialGrant.Read, started.Session.StartedAt);
        var stale = Rejects(() => coordinator.Complete(
            forged, Callback(forged.State), started.Verifier));
        StringAssert.Contains(stale.Message, "stale-session");
        Assert.AreEqual(0, store.Writes);
        Assert.IsTrue(authority.IsFlowPending(started.Session.State));

        coordinator.SignOut("volvo", "account-1");
        var invalidated = Rejects(() => coordinator.Complete(
            started.Session, Callback(started.Session.State), started.Verifier));
        StringAssert.Contains(invalidated.Message, "stale-session");
        Assert.AreEqual(0, authority.PendingCount);
        Assert.AreEqual(0, store.Writes);
    }

    [TestMethod]
    public void AnAccessTokenIsNeverStoredAsTheRefreshToken()
    {
        var store = new FakeCredentialStore();
        var scope = new CredentialScope("volvo", "account-1", CredentialGrant.Read);
        store.Write(scope, "previous-session-refresh");
        var coordinator = Coordinator(Authority(), store,
            exchange: (code, verifier, grant) => new TokenLifecycle.Grant("access-only", null, 3600));
        var started = coordinator.Begin("volvo", "account-1", Redirect, CredentialGrant.Read);

        coordinator.Complete(started.Session, Callback(started.Session.State, "code-1"), started.Verifier);

        Assert.IsNull(store.Read(scope));
    }

    [TestMethod]
    public void ThePkceVerifierReachesTheTokenExchange()
    {
        var authority = Authority();
        var store = new FakeCredentialStore();
        string? exchanged = null;
        var coordinator = Coordinator(authority, store, exchange: (code, verifier, grant) =>
        {
            exchanged = verifier;
            return new TokenLifecycle.Grant("access", "refresh", 3600);
        });

        var (url, session, verifier) = coordinator.Begin(
            "volvo", "account-1", Redirect, CredentialGrant.Read);
        coordinator.Complete(session, Callback(session.State, "code-1"), verifier);

        Assert.IsFalse(string.IsNullOrEmpty(exchanged));
        Assert.AreEqual(verifier, exchanged);
        Assert.AreEqual("S256", QueryValue(url, "code_challenge_method"));
        Assert.AreEqual(Challenge(verifier!), QueryValue(url, "code_challenge"));
    }

    [TestMethod]
    public async Task ASignOutDuringTheExchangeCannotBeUndone()
    {
        var authority = Authority();
        var store = new FakeCredentialStore();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<TokenLifecycle.Grant>(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = Coordinator(authority, store, exchange: (code, verifier, grant) =>
        {
            entered.TrySetResult(true);
            return release.Task.GetAwaiter().GetResult();
        });
        var started = coordinator.Begin("volvo", "account-1", Redirect, CredentialGrant.Read);

        var completing = Task.Run(() => coordinator.Complete(
            started.Session, Callback(started.Session.State, "code-race"), started.Verifier));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        coordinator.SignOut("volvo", "account-1");
        release.SetResult(new TokenLifecycle.Grant("late-access", "late-refresh", 3600));

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await completing);
        Assert.AreEqual(0, store.Writes);
        Assert.IsNull(store.Read(new CredentialScope("volvo", "account-1", CredentialGrant.Read)));
        Assert.IsFalse(coordinator.CanRestoreSession("volvo", "account-1"));
    }

    [TestMethod]
    public void SignOutSuppressionSurvivesRelaunchAndBlocksAutomaticRestore()
    {
        var preferences = new PreferencesStore(preferencesPath);
        var store = new FakeCredentialStore();
        var coordinator = Coordinator(Authority(), store, preferences: preferences);
        var started = coordinator.Begin("volvo", "account-1", Redirect, CredentialGrant.Read);
        coordinator.Complete(started.Session, Callback(started.Session.State, "code-1"), started.Verifier);
        Assert.IsTrue(coordinator.CanRestoreSession("volvo", "account-1"));

        coordinator.SignOut("volvo", "account-1");
        Assert.IsFalse(coordinator.CanRestoreSession("volvo", "account-1"));

        // A stale on-disk grant must not re-enable restore after a relaunch.
        store.Write(new CredentialScope("volvo", "account-1", CredentialGrant.Read), "stale-token");
        var reopened = new PreferencesStore(preferencesPath);
        var relaunched = Coordinator(Authority(), store, preferences: reopened);
        Assert.IsFalse(relaunched.CanRestoreSession("volvo", "account-1"));
        Assert.IsTrue(reopened.Get(SignInCoordinator.ExplicitSignOut,
            PreferenceScope.Account("volvo", "account-1")));

        // The marker is not transferable in either direction and other accounts stay independent.
        Assert.IsFalse(reopened.ExportTransferable().Contains("explicit_sign_out", StringComparison.Ordinal));
        // A foreign archive's suppression value is ignored; only a fresh local sign-in clears it.
        reopened.ImportTransferable("{\"explicit_sign_out\":false}");
        Assert.IsTrue(reopened.Get(SignInCoordinator.ExplicitSignOut,
            PreferenceScope.Account("volvo", "account-1")));
        store.Write(new CredentialScope("volvo", "account-2", CredentialGrant.Read), "other-token");
        Assert.IsTrue(relaunched.CanRestoreSession("volvo", "account-2"));

        // Only a fresh interactive sign-in clears the suppression.
        var again = relaunched.Begin("volvo", "account-1", Redirect, CredentialGrant.Read);
        relaunched.Complete(again.Session, Callback(again.Session.State, "code-2"), again.Verifier);
        Assert.IsTrue(relaunched.CanRestoreSession("volvo", "account-1"));
    }

    private static OAuthCallbackAuthority Authority() => new(() => Now, TimeSpan.FromMinutes(10));

    // Stands in for a provider exchange. Only a refresh token reaches the store, so the fixture
    // uses the code as that token to keep each sign-in distinguishable.
    private static TokenLifecycle.Grant CodeAsRefreshToken(string code, string verifier, CredentialGrant grant) =>
        new("fixture-access", code, 3600);

    private static SignInCoordinator Coordinator(
        OAuthCallbackAuthority authority,
        IProtectedCredentialStore store,
        TripHistoryStore? recorder = null,
        PreferencesStore? preferences = null,
        TokenExchange? exchange = null,
        Func<Exception, bool>? isDeadGrant = null) =>
        new(authority, store, () => Now, recorder, preferences, exchange ?? CodeAsRefreshToken, isDeadGrant);

    private static Uri Callback(string state, string code = "test-code") =>
        new($"{Redirect}?code={code}&state={state}");

    private static string? QueryValue(Uri url, string name)
    {
        foreach (var segment in url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = segment.Split('=', 2);
            if (string.Equals(Uri.UnescapeDataString(parts[0]), name, StringComparison.Ordinal))
            {
                return Uri.UnescapeDataString(parts[1]);
            }
        }

        return null;
    }

    private static string Challenge(string verifier) =>
        Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static ReadingSnapshot Coordinates() => new(Now,
        new Dictionary<string, double?>
        {
            ["battery"] = 70,
            ["latitude"] = 57.7,
            ["longitude"] = 11.9
        },
        Array.Empty<string>());

    private static InvalidOperationException Rejects(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException exception)
        {
            return exception;
        }

        throw new AssertFailedException("Expected an InvalidOperationException.");
    }

    private sealed class FakeCredentialStore : IProtectedCredentialStore
    {
        private readonly Dictionary<CredentialScope, string> secrets = [];

        public int Writes { get; private set; }
        public int DeleteAccountCalls { get; private set; }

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
            DeleteAccountCalls++;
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
