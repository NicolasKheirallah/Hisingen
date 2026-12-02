using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class DeviceOwnerVerifierTests
{
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");

    [TestMethod]
    [DataRow(CommandCase.Unlock)]
    [DataRow(CommandCase.HonkAndFlash)]
    [DataRow(CommandCase.DeleteChargeLocation)]
    public async Task RiskyCommandIsChallengedWithThePreferenceOff(CommandCase command)
    {
        var challenges = 0;
        var verifier = new DeviceOwnerVerifier(() => false, _ =>
        {
            challenges++;
            return Task.FromResult(false);
        });
        var transport = new Transport();

        var result = await Ready().ExecuteAsync(Request(command), verifier, transport);

        Assert.AreEqual(CommandStatus.DeniedConfirmation, result.Status);
        Assert.AreEqual(1, challenges);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task RoutineCommandIsNotChallengedWithThePreferenceOff()
    {
        var challenges = 0;
        var verifier = new DeviceOwnerVerifier(() => false, _ =>
        {
            challenges++;
            return Task.FromResult(false);
        });
        var transport = new Transport();

        var result = await Ready().ExecuteAsync(Request(CommandCase.Lock), verifier, transport);

        Assert.AreEqual(CommandStatus.Delivered, result.Status);
        Assert.AreEqual(0, challenges);
    }

    [TestMethod]
    public async Task ExplicitConfirmationRequestIsChallengedWithThePreferenceOff()
    {
        var verifier = new DeviceOwnerVerifier(() => false, _ => Task.FromResult(false));
        var transport = new Transport();

        var result = await Ready().ExecuteAsync(
            Request(CommandCase.Lock, requiresConfirmation: true), verifier, transport);

        Assert.AreEqual(CommandStatus.DeniedConfirmation, result.Status);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task TurningThePreferenceOnChallengesTheNextRoutineCommand()
    {
        var required = false;
        var verifier = new DeviceOwnerVerifier(() => required, _ => Task.FromResult(false));
        var transport = new Transport();
        var authority = Ready();

        var before = await authority.ExecuteAsync(Request(CommandCase.FlashLights), verifier, transport);
        required = true;
        var after = await authority.ExecuteAsync(Request(CommandCase.FlashLights), verifier, transport);

        Assert.AreEqual(CommandStatus.Delivered, before.Status);
        Assert.AreEqual(CommandStatus.DeniedConfirmation, after.Status);
        Assert.AreEqual(1, transport.Calls);
    }

    [TestMethod]
    public async Task VerifiedOwnerDeliversARiskyCommand()
    {
        var verifier = new DeviceOwnerVerifier(() => false, _ => Task.FromResult(true));
        var transport = new Transport();

        var result = await Ready().ExecuteAsync(Request(CommandCase.Unlock), verifier, transport);

        Assert.AreEqual(CommandStatus.Delivered, result.Status);
        Assert.AreEqual(1, transport.Calls);
    }

    [TestMethod]
    public async Task FailingChallengeDeniesTheCommand()
    {
        var verifier = new DeviceOwnerVerifier(
            () => false, _ => throw new InvalidOperationException("no verifier device"));
        var transport = new Transport();

        var result = await Ready().ExecuteAsync(Request(CommandCase.Unlock), verifier, transport);

        Assert.AreEqual(CommandStatus.DeniedConfirmation, result.Status);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task ScopedChallengeReceivesTheExactRequest()
    {
        CommandRequest? prompted = null;
        var verifier = new DeviceOwnerVerifier(() => false, _ => Task.FromResult(false),
            (request, _) =>
            {
                prompted = request;
                return Task.FromResult(true);
            });
        var request = Request(CommandCase.Unlock);

        var result = await Ready().ExecuteAsync(request, verifier, new Transport());

        Assert.AreEqual(request, prompted);
        Assert.AreEqual(CommandStatus.Delivered, result.Status);
    }

    [TestMethod]
    public async Task CancellationDuringScopedChallengeNeverVerifies()
    {
        using var cancellation = new CancellationTokenSource();
        var verifier = new DeviceOwnerVerifier(() => false, _ => Task.FromResult(true),
            async (_, token) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
                return true;
            });

        var pending = verifier.VerifyAsync(Request(CommandCase.Unlock), cancellation.Token);
        cancellation.Cancel();

        Assert.IsFalse(await pending);
    }

    [TestMethod]
    public async Task MissingScopedChallengeFallsBackToTheGenericChallenge()
    {
        var challenges = 0;
        var verifier = new DeviceOwnerVerifier(() => false, _ =>
        {
            challenges++;
            return Task.FromResult(false);
        });

        var result = await verifier.VerifyAsync(Request(CommandCase.Unlock), CancellationToken.None);

        Assert.IsFalse(result);
        Assert.AreEqual(1, challenges);
    }

    [TestMethod]
    public async Task ThrowingScopedChallengeRefusesInsteadOfSucceeding()
    {
        var verifier = new DeviceOwnerVerifier(() => false, _ => Task.FromResult(true),
            (_, _) => throw new InvalidOperationException("hello unavailable"));

        Assert.IsFalse(await verifier.VerifyAsync(Request(CommandCase.Unlock), CancellationToken.None));
    }

    private static CommandAuthority Ready()
    {
        var authority = new CommandAuthority();
        authority.Select(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin);
        authority.SetOptIn("remoteCommands", true);
        foreach (var name in Enum.GetNames<CommandCase>())
        {
            authority.SetCapability(Vehicle, name, true);
        }

        return authority;
    }

    private static CommandRequest Request(CommandCase command, bool requiresConfirmation = false) =>
        new(command, Vehicle,
            command == CommandCase.DeleteChargeLocation
                ? new Dictionary<string, string> { ["id"] = "location-1" }
                : new Dictionary<string, string>(),
            "remoteCommands", command.ToString(), requiresConfirmation);

    private sealed class Transport : ICommandTransport
    {
        public int Calls { get; private set; }

        public Task<bool> SendAsync(CommandRequest request, string receiptId, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(true);
        }
    }
}
