using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class AccountSessionsTests
{
    private const string RequestedVin = "YSMTEST00N0000002";
    private const string OtherVin = "YSMTEST00N0000001";
    private string path = null!;
    private InMemoryCredentialStore credentials = null!;
    private Adapter adapter = null!;
    private ProviderRegistry providers = null!;

    [TestInitialize]
    public void SetUp()
    {
        path = Path.Combine(Path.GetTempPath(), $"hisingen-accounts-{Guid.NewGuid():N}.sqlite3");
        credentials = new InMemoryCredentialStore();
        adapter = new Adapter();
        providers = new ProviderRegistry(new VehicleRefreshCoordinator(), [adapter]);
    }

    [TestCleanup]
    public void CleanUp()
    {
        File.Delete(path);
        File.Delete(path + "-shm");
        File.Delete(path + "-wal");
    }

    [TestMethod]
    public async Task ConnectingListsTheCarsAndSelectsOne()
    {
        adapter.Vins = ["VIN-B", "VIN-A"];

        var result = await Sessions().ConnectAsync("polestar", "account-1");

        Assert.AreEqual(AccountConnection.Connected, result);
        Assert.AreEqual("VIN-A", providers.SelectedScope!.Vin);
    }

    [TestMethod]
    [DataRow(" ysmtest00n0000002 ", RequestedVin)]
    [DataRow("YSMTEST00N000000", null)]
    [DataRow("YSMTEST00N000000Q", null)]
    [DataRow("YSMTEST00N000000-", null)]
    [DataRow(null, null)]
    public void ThePolestarVinRequiresSeventeenValidCharacters(string? input, string? expected)
    {
        Assert.AreEqual(expected, AccountSessions.NormalizePolestarVin(input));
    }

    [TestMethod]
    public async Task APinnedPolestarVinSelectsTheMatchingCarAndSurvivesARelaunch()
    {
        adapter.Vins = [OtherVin, RequestedVin];
        Grant("account-1");

        var connected = await Sessions().ConnectAsync("polestar", "account-1", polestarVin: RequestedVin);
        Assert.AreEqual(AccountConnection.Connected, connected);
        Assert.AreEqual(RequestedVin, providers.SelectedScope!.Vin);
        Assert.AreEqual(AccountConnection.Connected,
            await Sessions().ConnectAsync("polestar", "account-1", polestarVin: RequestedVin));

        providers = new ProviderRegistry(new VehicleRefreshCoordinator(), [adapter]);
        var restored = await Sessions().RestoreAsync();

        Assert.AreEqual(AccountConnection.Connected, restored.Single().Result);
        Assert.AreEqual(RequestedVin, providers.SelectedScope!.Vin);
    }

    [TestMethod]
    public async Task AMismatchedPolestarVinDoesNotSelectAnotherCarOrUseOldDiscovery()
    {
        adapter.Vins = [RequestedVin];
        await providers.DiscoverAsync("polestar", "account-1");
        adapter.Vins = [OtherVin];

        var result = await Sessions().ConnectAsync("polestar", "account-1", polestarVin: RequestedVin);

        Assert.AreEqual(AccountConnection.VehicleNotOnAccount, result);
        Assert.IsNull(providers.SelectedScope);
    }

    [TestMethod]
    public async Task APolestarVinIsRejectedForAnotherProvider()
    {
        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            Sessions().ConnectAsync("volvo", "account-1", polestarVin: RequestedVin));
        Assert.AreEqual(0, Sessions().Accounts.Count);
    }

    [TestMethod]
    public async Task ASignOutClearsThePinnedPolestarVin()
    {
        adapter.Vins = [RequestedVin];
        var sessions = Sessions();
        await sessions.ConnectAsync("polestar", "account-1", polestarVin: RequestedVin);
        sessions.SignOut("polestar", "account-1");

        adapter.Vins = [OtherVin];
        Assert.AreEqual(AccountConnection.Connected,
            await sessions.ConnectAsync("polestar", "account-1"));
        Assert.AreEqual(OtherVin, providers.SelectedScope!.Vin);
    }

    [TestMethod]
    public async Task ARelaunchRestoresTheConnectedAccount()
    {
        adapter.Vins = ["VIN-A"];
        Grant("account-1");
        await Sessions().ConnectAsync("polestar", "account-1");
        providers = new ProviderRegistry(new VehicleRefreshCoordinator(), [adapter]);

        var restored = await Sessions().RestoreAsync();

        Assert.AreEqual(AccountConnection.Connected, restored.Single().Result);
        Assert.AreEqual("account-1", providers.SelectedScope!.AccountId);
    }

    [TestMethod]
    public async Task ASignOutPurgesTheGrantAndIsNeverRestored()
    {
        adapter.Vins = ["VIN-A"];
        Grant("account-1");
        var sessions = Sessions();
        await sessions.ConnectAsync("polestar", "account-1");

        sessions.SignOut("polestar", "account-1");
        Assert.IsNull(providers.SelectedScope);
        Assert.AreEqual(0, sessions.Accounts.Count);
        Grant("account-1");

        Assert.AreEqual(0, (await sessions.RestoreAsync()).Count);
    }

    [TestMethod]
    public async Task AnOutageKeepsTheGrantAndARetiredGrantAsksForSignIn()
    {
        Grant("account-1");
        adapter.Failure = () => throw new HttpRequestException("offline");
        Assert.AreEqual(AccountConnection.Unavailable,
            await Sessions().ConnectAsync("polestar", "account-1"));

        adapter.Failure = () =>
        {
            credentials.DeleteAccount("polestar", "account-1");
            throw new InvalidOperationException("retired");
        };

        Assert.AreEqual(AccountConnection.SignInRequired,
            await Sessions().ConnectAsync("polestar", "account-1"));
    }

    [TestMethod]
    public async Task ADefaultAccountStoredBeforeTheListExistedIsRestored()
    {
        adapter.Vins = ["VIN-A"];
        Grant(AccountSessions.DefaultAccountId);

        var restored = await Sessions().RestoreAsync();

        Assert.AreEqual(AccountSessions.DefaultAccountId, restored.Single().Account.AccountId);
    }

    [TestMethod]
    public async Task TestingAConnectionListsCarsWithoutSelectingOne()
    {
        adapter.Vins = ["VIN-A", "VIN-B"];
        Grant("account-1");

        var result = await Sessions().TestAsync("polestar", "account-1");

        Assert.AreEqual(AccountConnection.Connected, result);
        Assert.IsNull(providers.SelectedScope);
        Assert.AreEqual(0, Sessions().Accounts.Count);
    }

    [TestMethod]
    public async Task TestingWithoutAGrantAsksForSignIn()
    {
        Assert.AreEqual(AccountConnection.SignInRequired,
            await Sessions().TestAsync("polestar", "account-1"));
    }

    [TestMethod]
    public async Task TestingDuringAnOutageKeepsTheGrant()
    {
        Grant("account-1");
        adapter.Failure = () => throw new HttpRequestException("offline");

        Assert.AreEqual(AccountConnection.Unavailable,
            await Sessions().TestAsync("polestar", "account-1"));
        Assert.IsNotNull(credentials.Read(new CredentialScope("polestar", "account-1", CredentialGrant.Read)));
    }

    [TestMethod]
    public async Task RestoreKeepsTheCarTheReaderLastSaw()
    {
        adapter.Vins = ["VIN-A", "VIN-B"];
        Grant("account-1");
        var sessions = Sessions();
        sessions.RememberAccount("polestar", "account-1");
        sessions.PreferredVehicle = new TripHistoryScope("polestar", "account-1", "VIN-B");

        await sessions.RestoreAsync();

        Assert.AreEqual("VIN-B", providers.SelectedScope!.Vin);
    }

    [TestMethod]
    public void RestorableListsOnlyAccountsWithAGrant()
    {
        Assert.AreEqual(0, Sessions().Restorable().Count);

        Grant(AccountSessions.DefaultAccountId);

        Assert.AreEqual(1, Sessions().Restorable().Count);
    }

    private AccountSessions Sessions() => new(providers, credentials, new PreferencesStore(path));

    private void Grant(string account) =>
        credentials.Write(new CredentialScope("polestar", account, CredentialGrant.Read), "refresh");

    private sealed class Adapter : IProviderAdapter
    {
        public string[] Vins { get; set; } = [];
        public Action? Failure { get; set; }

        public string Name => "polestar";

        public Task<IReadOnlyList<FleetVehicle>> DiscoverAsync(string accountId, CancellationToken cancellationToken)
        {
            Failure?.Invoke();
            return Task.FromResult<IReadOnlyList<FleetVehicle>>(
                [.. Vins.Select(vin => new FleetVehicle(Name, accountId, vin))]);
        }

        public Task<ReadingSnapshot> ReadTelemetryAsync(TripHistoryScope scope, CancellationToken cancellationToken) =>
            Task.FromResult(new ReadingSnapshot(
                DateTimeOffset.UnixEpoch, new Dictionary<string, double?>(), []));

        public void SignOut(string accountId)
        {
        }
    }
}
