using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class ProviderFreshnessTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task ARetiredGrantMarksTheRetainedReadingAsNeedingSignIn()
    {
        var coordinator = new VehicleRefreshCoordinator(() => Now);
        var scope = new TripHistoryScope("volvo", "account-1", "YV1TEST0000000001");
        coordinator.Select(scope.Provider, scope.AccountId, scope.Vin);
        var good = new ReadingSnapshot(Now, new Dictionary<string, double?> { ["battery"] = 55d }, []);
        await coordinator.RefreshAsync(scope, _ => Task.FromResult(good));

        var outage = await coordinator.RefreshAsync(
            scope, _ => Task.FromException<ReadingSnapshot>(new HttpRequestException("offline")));
        var expired = await coordinator.RefreshAsync(
            scope, _ => Task.FromException<ReadingSnapshot>(new VolvoSignInRequiredException()));
        var recovered = await coordinator.RefreshAsync(scope, _ => Task.FromResult(good));

        Assert.IsFalse(outage.RequiresSignIn);
        Assert.IsTrue(expired.RequiresSignIn);
        Assert.AreEqual(RefreshStatus.Stale, expired.Status);
        Assert.AreEqual(55d, expired.Snapshot!.Value.Values["battery"]);
        Assert.IsFalse(recovered.RequiresSignIn);
    }

    [TestMethod]
    public async Task ASignInFailureWithNoEarlierReadingStillSaysSo()
    {
        var coordinator = new VehicleRefreshCoordinator(() => Now);
        var scope = new TripHistoryScope("polestar", "account-1", "LPSTEST0000000001");
        coordinator.Select(scope.Provider, scope.AccountId, scope.Vin);

        var result = await coordinator.RefreshAsync(scope, _ => Task.FromException<ReadingSnapshot>(
            new PolestarProviderException("expired") { RequiresSignIn = true }));

        Assert.AreEqual(RefreshStatus.Failed, result.Status);
        Assert.IsNull(result.Snapshot);
        Assert.IsTrue(result.RequiresSignIn);
    }

    [TestMethod]
    public async Task AClockSteppedBackwardsDoesNotStretchARateLimitWindow()
    {
        var clock = Now;
        using var scheduler = new RefreshScheduler(
            () => clock,
            _ => Task.FromResult(RefreshOutcome.RateLimited(TimeSpan.FromMinutes(1))),
            delay: (_, token) => Task.Delay(Timeout.InfiniteTimeSpan, token),
            jitterUnit: () => 0);
        scheduler.RequestRefresh();
        await scheduler.CurrentAttempt!;
        Assert.AreEqual(Now.AddMinutes(1), scheduler.NextRefresh);

        clock = Now.AddDays(-2);
        scheduler.RequestRefresh();

        Assert.AreEqual(clock.AddHours(1), scheduler.NextRefresh);
    }

    [TestMethod]
    [DataRow(401, 15)]
    [DataRow(429, 5)]
    public async Task ARefusedChargerSignInIsNotRepeatedUntilItsBackoffEnds(int status, int minutes)
    {
        var clock = Now;
        var transport = new Answering(status);
        var provider = new EaseeProvider(
            new DirectChargerCredentials("fixture-user", "fixture-password"), transport, now: () => clock);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            await Assert.ThrowsExactlyAsync<DirectChargerException>(() => provider.ChargersAsync());
        }

        Assert.AreEqual(1, transport.Calls);
        clock = Now.AddMinutes(minutes).AddSeconds(1);
        await Assert.ThrowsExactlyAsync<DirectChargerException>(() => provider.ChargersAsync());
        Assert.AreEqual(2, transport.Calls);
    }

    [TestMethod]
    public async Task AChargerOutageIsRetriedOnTheNextRead()
    {
        var transport = new Answering(503);
        var provider = new EaseeProvider(
            new DirectChargerCredentials("fixture-user", "fixture-password"), transport, now: () => Now);

        await Assert.ThrowsExactlyAsync<DirectChargerException>(() => provider.ChargersAsync());
        await Assert.ThrowsExactlyAsync<DirectChargerException>(() => provider.ChargersAsync());

        Assert.AreEqual(2, transport.Calls);
    }

    [TestMethod]
    public void GridCarbonExpiresAndNeverCrossesZones()
    {
        Assert.IsTrue(EnergyFreshness.GridCarbonIsCurrent(Now.AddMinutes(-59), "SE-SE3", "SE-SE3", Now));
        Assert.IsFalse(EnergyFreshness.GridCarbonIsCurrent(Now.AddHours(-1), "SE-SE3", "SE-SE3", Now));
        Assert.IsFalse(EnergyFreshness.GridCarbonIsCurrent(Now, "SE-SE3", "SE-SE4", Now));
        Assert.IsFalse(EnergyFreshness.GridCarbonIsCurrent(Now, null, null, Now));
        Assert.IsFalse(EnergyFreshness.GridCarbonIsCurrent(Now.AddHours(2), "SE-SE3", "SE-SE3", Now));
    }

    [TestMethod]
    public void SolarForecastExpiresAfterItsStaleLifetime()
    {
        Assert.IsTrue(EnergyFreshness.SolarForecastIsCurrent(Now.AddHours(-5), Now));
        Assert.IsFalse(EnergyFreshness.SolarForecastIsCurrent(Now.AddHours(-6), Now));
        Assert.IsFalse(EnergyFreshness.SolarForecastIsCurrent(null, Now));
    }

    [TestMethod]
    public void AFailedPriceFetchIsRetriedAfterMinutesNotAfterTheCacheLifetime()
    {
        var hour = TimeSpan.FromHours(1);
        Assert.AreEqual(Now, EnergyFreshness.CheckedStamp(Now, hour, succeeded: true));

        var failed = EnergyFreshness.CheckedStamp(Now, hour, succeeded: false);

        Assert.IsTrue(Now.AddMinutes(4) - failed < hour);
        Assert.IsFalse(Now.AddMinutes(5) - failed < hour);
    }

    private sealed class Answering(int status) : IPriceTransport
    {
        public int Calls { get; private set; }

        public Task<PriceResponse> SendAsync(PriceRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new PriceResponse(status, "{}"));
        }
    }
}
