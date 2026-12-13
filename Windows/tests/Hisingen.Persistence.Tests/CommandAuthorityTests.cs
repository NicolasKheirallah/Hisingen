using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class CommandAuthorityTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-1", "VIN-1");
    private DateTimeOffset now = Now;

    [TestInitialize]
    public void SetUp()
    {
        now = Now;
    }

    [TestMethod]
    public async Task ACommandIsDeniedUntilOptInCapabilityAndScopeAllPass()
    {
        var authority = Authority(out _);
        var request = Request(CommandCase.Lock);
        var verifier = new Verifier(true);
        var transport = new Transport(true);

        Assert.AreEqual(CommandStatus.DeniedOptIn, (await authority.ExecuteAsync(request, verifier, transport)).Status);
        authority.SetOptIn("remoteCommands", true);
        Assert.AreEqual(CommandStatus.DeniedCapability, (await authority.ExecuteAsync(request, verifier, transport)).Status);
        authority.SetCapability(Vehicle, "Lock", true);
        authority.Select("volvo", "account-2", "VIN-1");
        Assert.AreEqual(CommandStatus.DeniedScope, (await authority.ExecuteAsync(request, verifier, transport)).Status);

        authority.Select("volvo", "account-1", "VIN-1");
        Assert.AreEqual(CommandStatus.Delivered, (await authority.ExecuteAsync(request, verifier, transport)).Status);
        Assert.AreEqual(1, transport.Calls);
    }

    [TestMethod]
    public async Task ParametersAreValidatedBeforeAnyWrite()
    {
        var authority = Ready(out var transport);
        var invalid = Request(CommandCase.SetAmpLimit, new Dictionary<string, string> { ["amps"] = "40" });
        var result = await authority.ExecuteAsync(invalid, new Verifier(true), transport);
        Assert.AreEqual(CommandStatus.DeniedParameters, result.Status);
        Assert.AreEqual(0, transport.Calls);

        var valid = Request(CommandCase.SetAmpLimit, new Dictionary<string, string> { ["amps"] = "16" });
        Assert.AreEqual(CommandStatus.Delivered,
            (await authority.ExecuteAsync(valid, new Verifier(true), transport)).Status);
        Assert.AreEqual(1, transport.Calls);
    }

    [TestMethod]
    public async Task OwnerConfirmationFailsClosed()
    {
        var authority = Ready(out var transport);
        var request = Request(CommandCase.Lock, requiresConfirmation: true);
        Assert.AreEqual(CommandStatus.DeniedConfirmation,
            (await authority.ExecuteAsync(request, new Verifier(false), transport)).Status);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public void DefaultConfirmationDeadlineIsTwoMinutes()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(120), CommandAuthority.DefaultConfirmationTimeout);
    }

    [TestMethod]
    public async Task RiskyCommandPassesTheExactRequestToTheScopedOwnerPrompt()
    {
        var authority = Ready(out var transport);
        var request = Request(CommandCase.Unlock);
        CommandRequest? prompted = null;
        var verifier = new DeviceOwnerVerifier(() => false, _ => Task.FromResult(false),
            (pending, _) =>
            {
                prompted = pending;
                return Task.FromResult(true);
            });

        var result = await authority.ExecuteAsync(request, verifier, transport);

        Assert.AreEqual(request, prompted);
        Assert.AreEqual(CommandStatus.Delivered, result.Status);
        Assert.AreEqual(1, transport.Calls);
    }

    [TestMethod]
    public async Task AConfirmationDeadlineNeverSendsTheCommand()
    {
        var authority = ReadyWithConfirmationTimeout(TimeSpan.FromMilliseconds(30), out var transport);
        var verifier = new DeviceOwnerVerifier(() => false, _ => Task.FromResult(true), (_, _) => Never());

        var result = await authority.ExecuteAsync(Request(CommandCase.Unlock), verifier, transport);

        Assert.AreEqual(CommandStatus.TimedOut, result.Status);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task CancellingTheCallerDuringConfirmationIsDistinctFromTimeout()
    {
        var authority = ReadyWithConfirmationTimeout(TimeSpan.FromSeconds(30), out var transport);
        var verifier = new DeviceOwnerVerifier(() => false, _ => Task.FromResult(true), (_, _) => Never());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = await authority.ExecuteAsync(Request(CommandCase.Unlock), verifier, transport,
            cancellation.Token);

        Assert.AreEqual(CommandStatus.Cancelled, result.Status);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task ACallbackThatIgnoresItsTokenStillCannotOutliveTheDeadline()
    {
        var authority = ReadyWithConfirmationTimeout(TimeSpan.FromMilliseconds(30), out var transport);

        var result = await authority.ExecuteAsync(Request(CommandCase.Unlock), (_, _) => Never(), transport);

        Assert.AreEqual(CommandStatus.TimedOut, result.Status);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task ConfirmationRechecksTheAccountAfterTheWait()
    {
        var authority = Ready(out var transport);
        var verifier = new Verifier(true, () => authority.Select("volvo", "account-2", "VIN-1"));
        var result = await authority.ExecuteAsync(Request(CommandCase.Lock, requiresConfirmation: true),
            verifier, transport);
        Assert.AreEqual(CommandStatus.DeniedConfirmation, result.Status);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    [DataRow(true, CommandStatus.DeniedOptIn)]
    [DataRow(false, CommandStatus.DeniedCapability)]
    public async Task ConfirmationRechecksRevokedPermission(bool revokeConsent, CommandStatus expected)
    {
        var authority = Ready(out var transport);
        var verifier = new Verifier(true, revokeConsent
            ? () => authority.SetOptIn("remoteCommands", false)
            : () => authority.SetCapability(Vehicle, "Lock", false));

        var result = await authority.ExecuteAsync(Request(CommandCase.Lock, requiresConfirmation: true),
            verifier, transport);

        Assert.AreEqual(expected, result.Status);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task AnAcknowledgementSurvivesSelectionChangesAndUsesTheDispatchTime()
    {
        var authority = Ready(out var transport);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Gate = release.Task;
        var sendAt = Now.AddMinutes(1);

        var pending = authority.ExecuteAsync(Request(CommandCase.Lock, requiresConfirmation: true),
            new Verifier(true, () => now = sendAt), transport);
        Assert.AreEqual(1, transport.Calls);
        authority.Select("volvo", "account-2", "VIN-2");
        release.SetResult(true);

        var result = await pending;
        Assert.AreEqual(CommandStatus.Delivered, result.Status);
        Assert.AreEqual(sendAt, result.At);
        Assert.AreEqual(CommandStatus.TransportFailed,
            authority.ConfirmObserved(result.ReceiptId, sendAt.AddSeconds(-1)));
        Assert.AreEqual(CommandStatus.Observed,
            authority.ConfirmObserved(result.ReceiptId, sendAt.AddSeconds(1)));
    }

    [TestMethod]
    public async Task CancellationAfterTransportAdmissionKeepsTheUncertainReceiptAndHold()
    {
        var authority = Ready(out var transport);
        transport.Gate = Never();
        using var cancellation = new CancellationTokenSource();
        var request = Request(CommandCase.Lock);

        var pending = authority.ExecuteAsync(request, new Verifier(true), transport, cancellation.Token);
        Assert.AreEqual(1, transport.Calls);
        cancellation.Cancel();

        var result = await pending;
        Assert.AreEqual(CommandStatus.UnknownOutcome, result.Status);
        Assert.IsFalse(string.IsNullOrEmpty(result.ReceiptId));
        var retry = await authority.ExecuteAsync(request, new Verifier(true), transport);
        Assert.AreEqual(CommandStatus.DeniedCooldown, retry.Status);
        Assert.AreEqual(1, transport.Calls);
    }

    [TestMethod]
    public async Task ANewAuthorityRestoresTheHoldForAnUncertainDismissedReceipt()
    {
        var path = Path.GetTempFileName();
        try
        {
            var store = new CommandReceiptStore(path, () => now);
            CommandAuthority Configured()
            {
                var authority = new CommandAuthority(() => now, receiptStore: store);
                authority.Select(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin);
                authority.SetOptIn("remoteCommands", true);
                authority.SetCapability(Vehicle, nameof(CommandCase.Lock), true);
                return authority;
            }

            using var cancellation = new CancellationTokenSource();
            var transport = new Transport(true) { Gate = Never() };
            var request = Request(CommandCase.Lock);
            var pending = Configured().ExecuteAsync(request, new Verifier(true), transport, cancellation.Token);
            cancellation.Cancel();
            var result = await pending;
            Assert.AreEqual(CommandStatus.UnknownOutcome, result.Status);
            Assert.IsTrue(store.Dismiss(Vehicle, result.ReceiptId));

            var reopened = Configured();
            var retryTransport = new Transport(true);
            Assert.AreEqual(CommandStatus.DeniedCooldown,
                (await reopened.ExecuteAsync(request, new Verifier(true), retryTransport)).Status);
            Assert.AreEqual(0, retryTransport.Calls);

            now += CommandReceiptStore.ReceiptWindow;
            Assert.AreEqual(CommandStatus.Delivered,
                (await reopened.ExecuteAsync(request, new Verifier(true), retryTransport)).Status);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task CooldownBlocksASecondCommandInTheSameFamily()
    {
        var authority = Ready(out var transport);
        var request = Request(CommandCase.Lock);
        Assert.AreEqual(CommandStatus.Delivered,
            (await authority.ExecuteAsync(request, new Verifier(true), transport)).Status);
        Assert.AreEqual(CommandStatus.DeniedCooldown,
            (await authority.ExecuteAsync(request, new Verifier(true), transport)).Status);
        Assert.AreEqual(1, transport.Calls);

        // Time is injected, so advancing it proves the cooldown expires.
        now = Now.AddMinutes(3);
        Assert.AreEqual(CommandStatus.Delivered,
            (await authority.ExecuteAsync(request, new Verifier(true), transport)).Status);
        Assert.AreEqual(2, transport.Calls);
    }

    [TestMethod]
    public async Task TransportFailureAndCancellationAreDistinctFromObservedCompletion()
    {
        var authority = Ready(out var transport);
        transport.Delivered = false;
        var failed = await authority.ExecuteAsync(Request(CommandCase.Lock), new Verifier(true), transport);
        Assert.AreEqual(CommandStatus.TransportFailed, failed.Status);

        transport.Delivered = true;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = await authority.ExecuteAsync(Request(CommandCase.Unlock), new Verifier(true),
            transport, cancellation.Token);
        Assert.AreEqual(CommandStatus.Cancelled, cancelled.Status);
        Assert.AreEqual(CommandStatus.TransportFailed, authority.ConfirmObserved(failed.ReceiptId));
        now = Now.AddMinutes(3);
        var delivered = await authority.ExecuteAsync(Request(CommandCase.Lock), new Verifier(true), transport);
        Assert.AreEqual(CommandStatus.Observed, authority.ConfirmObserved(delivered.ReceiptId));
    }

    [TestMethod]
    public async Task ATransportThatTimesOutMidCallHasAnUnknownOutcome()
    {
        var authority = new CommandAuthority(() => now, TimeSpan.FromMilliseconds(30));
        authority.Select("volvo", "account-1", "VIN-1");
        authority.SetOptIn("remoteCommands", true);
        authority.SetCapability(Vehicle, "Lock", true);
        var transport = new Transport(true) { Delay = TimeSpan.FromSeconds(5) };
        var result = await authority.ExecuteAsync(Request(CommandCase.Lock), new Verifier(true), transport);
        // The request may already have reached the car, so it is neither "sent" nor "not sent".
        Assert.AreEqual(CommandStatus.UnknownOutcome, result.Status);
    }

    [TestMethod]
    public async Task UndoIsAnIndependentlyAuthorizedCommand()
    {
        var authority = Ready(out var transport);
        var delivered = await authority.ExecuteAsync(Request(CommandCase.Lock, requiresConfirmation: true),
            new Verifier(true), transport);
        Assert.AreEqual(CommandStatus.Delivered, delivered.Status);

        Assert.AreEqual(CommandStatus.DeniedConfirmation,
            (await authority.UndoAsync(delivered.ReceiptId, new Verifier(false), transport)).Status);
        var undone = await authority.UndoAsync(delivered.ReceiptId, new Verifier(true), transport);
        Assert.AreEqual(CommandStatus.Delivered, undone.Status);
        Assert.AreEqual(2, transport.Calls);
        Assert.AreEqual(CommandCase.Unlock, transport.LastRequest?.Case);
    }

    [TestMethod]
    public async Task ConcurrentSubmissionsOfTheSameCommandOnlyReachTransportOnce()
    {
        var authority = Ready(out var transport);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Gate = release.Task;
        var request = Request(CommandCase.Lock, requiresConfirmation: true);
        var first = authority.ExecuteAsync(request, new Verifier(true), transport);
        await Task.Delay(30);
        var second = await authority.ExecuteAsync(request, new Verifier(true), transport);
        release.SetResult(true);
        var firstResult = await first;

        Assert.AreEqual(CommandStatus.DeniedCooldown, second.Status);
        Assert.AreEqual(CommandStatus.Delivered, firstResult.Status);
        Assert.AreEqual(1, transport.Calls);
    }

    [TestMethod]
    public async Task AnAdvertisedChargeRangeExtendsValidationForTheSelectedCar()
    {
        var authority = Ready(out var transport);
        authority.SetChargeBounds(Vehicle, VehicleChargeBounds.From(20, 6, 64, 60));

        var target = Request(CommandCase.SetChargeTarget,
            new Dictionary<string, string> { ["percent"] = "20" });
        var current = Request(CommandCase.SetAmpLimit,
            new Dictionary<string, string> { ["amps"] = "64" });
        Assert.AreEqual(CommandStatus.Delivered,
            (await authority.ExecuteAsync(target, new Verifier(true), transport)).Status);
        Assert.AreEqual(CommandStatus.Delivered,
            (await authority.ExecuteAsync(current, new Verifier(true), transport)).Status);

        Assert.AreEqual(CommandStatus.DeniedParameters,
            (await authority.ExecuteAsync(
                Request(CommandCase.SetChargeTarget, new Dictionary<string, string> { ["percent"] = "19" }),
                new Verifier(true), transport)).Status);
        Assert.AreEqual(CommandStatus.DeniedParameters,
            (await authority.ExecuteAsync(
                Request(CommandCase.SetAmpLimit, new Dictionary<string, string> { ["amps"] = "65" }),
                new Verifier(true), transport)).Status);

        var availability = authority.Describe(target);
        var percent = availability.Parameters.Single(spec => spec.Name == "percent");
        Assert.AreEqual(20, percent.Minimum);
        Assert.AreEqual(100, percent.Maximum);
        Assert.AreEqual(2, transport.Calls);
    }

    [TestMethod]
    public async Task ANoProfileFallbackWriteCannotEraseAdvertisedBounds()
    {
        var authority = Ready(out var transport);
        authority.SetChargeBounds(Vehicle, VehicleChargeBounds.From(20, 6, 64, 60));
        // The Now projection re-records bounds on every pass; without a fresh profile it
        // supplies the pure fallback. That must not narrow the car back to 40 % / 32 A.
        authority.SetChargeBounds(Vehicle, VehicleChargeBounds.From(null, null, null));

        var bounds = authority.ChargeBoundsFor(Vehicle);
        Assert.AreEqual(20, bounds.TargetRange.Lower);
        Assert.AreEqual(64, bounds.AmperageRange.Upper);
        Assert.AreEqual(60, bounds.DailyTarget);

        var target = Request(CommandCase.SetChargeTarget,
            new Dictionary<string, string> { ["percent"] = "20" });
        var current = Request(CommandCase.SetAmpLimit,
            new Dictionary<string, string> { ["amps"] = "64" });
        Assert.AreEqual(CommandStatus.Delivered,
            (await authority.ExecuteAsync(target, new Verifier(true), transport)).Status);
        Assert.AreEqual(CommandStatus.Delivered,
            (await authority.ExecuteAsync(current, new Verifier(true), transport)).Status);

        var availability = authority.Describe(target);
        Assert.AreEqual(20, availability.Parameters.Single(spec => spec.Name == "percent").Minimum);
    }

    [TestMethod]
    public void AdvertisedBoundsApplyToTheSameCarUnderAnotherAccountAndUnknownCarsFallBack()
    {
        var authority = Authority(out _);
        var polestar = new TripHistoryScope("polestar", "account-a", "VIN-P1");
        authority.SetChargeBounds(polestar, VehicleChargeBounds.From(20, 6, 64, 60));

        // Bounds are a property of the car: a request scoped through another sign-in
        // account for the same VIN still resolves the advertised range.
        var sameCar = authority.ChargeBoundsFor(new TripHistoryScope("polestar", "account-b", "VIN-P1"));
        Assert.AreEqual(20, sameCar.TargetRange.Lower);
        Assert.AreEqual(64, sameCar.AmperageRange.Upper);

        // A fallback recorded under the other account's key must not shadow the advertised
        // range when that account's scope is queried.
        authority.SetChargeBounds(new TripHistoryScope("polestar", "account-b", "VIN-P1"),
            VehicleChargeBounds.Fallback);
        var afterFallbackWrite = authority.ChargeBoundsFor(new TripHistoryScope("polestar", "account-b", "VIN-P1"));
        Assert.AreEqual(20, afterFallbackWrite.TargetRange.Lower);
        Assert.AreEqual(64, afterFallbackWrite.AmperageRange.Upper);

        // No bounds source has advertised for this car (Volvo discovery carries command
        // names only, no charge ranges), so the documented conservative fallback applies.
        var unknownVolvo = authority.ChargeBoundsFor(new TripHistoryScope("volvo", "account-a", "VIN-V1"));
        Assert.AreEqual(VehicleChargeBounds.Fallback, unknownVolvo);
        Assert.AreEqual(40, unknownVolvo.TargetRange.Lower);
        Assert.AreEqual(32, unknownVolvo.AmperageRange.Upper);

        var unknownPolestar = authority.ChargeBoundsFor(new TripHistoryScope("polestar", "account-a", "VIN-P9"));
        Assert.AreEqual(VehicleChargeBounds.Fallback, unknownPolestar);
    }

    [TestMethod]
    public void TheMostRecentlyStoredBoundsWinAmongSameProviderEntriesForTheSameCar()
    {
        var authority = Authority(out _);
        var accountA = new TripHistoryScope("polestar", "account-a", "VIN-P1");
        var accountB = new TripHistoryScope("polestar", "account-b", "VIN-P1");
        authority.SetChargeBounds(accountA, VehicleChargeBounds.From(20, 6, 64, 60));
        authority.SetChargeBounds(accountB, VehicleChargeBounds.From(30, 6, 32));

        // Updating account-a's entry in place must make it the most recently stored entry;
        // Dictionary enumeration order does not move on update, so without the stamped
        // sequence the resolver would still pick account-b's older bounds for account-c.
        authority.SetChargeBounds(accountA, VehicleChargeBounds.From(25, 6, 48, 55));

        var resolved = authority.ChargeBoundsFor(new TripHistoryScope("polestar", "account-c", "VIN-P1"));
        Assert.AreEqual(25, resolved.TargetRange.Lower);
        Assert.AreEqual(48, resolved.AmperageRange.Upper);
        Assert.AreEqual(55, resolved.DailyTarget);
    }

    [TestMethod]
    public void AllThirtyThreeCommandCasesAreCataloged()
    {
        Assert.AreEqual(33, Enum.GetValues<CommandCase>().Length);
    }

    private CommandAuthority Authority(out Func<DateTimeOffset> clock)
    {
        clock = () => now;
        return new CommandAuthority(clock);
    }

    private CommandAuthority Ready(out Transport transport)
    {
        var authority = Authority(out _);
        authority.Select("volvo", "account-1", "VIN-1");
        authority.SetOptIn("remoteCommands", true);
        foreach (var name in Enum.GetNames<CommandCase>())
        {
            authority.SetCapability(Vehicle, name, true);
        }

        transport = new Transport(true);
        return authority;
    }

    private CommandAuthority ReadyWithConfirmationTimeout(TimeSpan confirmationTimeout, out Transport transport)
    {
        var authority = new CommandAuthority(() => now, TimeSpan.FromSeconds(30), confirmationTimeout);
        authority.Select("volvo", "account-1", "VIN-1");
        authority.SetOptIn("remoteCommands", true);
        foreach (var name in Enum.GetNames<CommandCase>())
        {
            authority.SetCapability(Vehicle, name, true);
        }

        transport = new Transport(true);
        return authority;
    }

    private static Task<bool> Never() =>
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously).Task;

    private static CommandRequest Request(
        CommandCase command,
        IReadOnlyDictionary<string, string>? parameters = null,
        bool requiresConfirmation = false) =>
        new(command, Vehicle, parameters ?? new Dictionary<string, string>(), "remoteCommands",
            command.ToString(), requiresConfirmation);

    private sealed class Verifier(bool result, Action? onVerify = null) : IOwnerVerifier
    {
        public Task<bool> VerifyAsync(CancellationToken cancellationToken)
        {
            onVerify?.Invoke();
            return Task.FromResult(result);
        }
    }

    private sealed class Transport(bool delivered) : ICommandTransport
    {
        public bool Delivered { get; set; } = delivered;
        public TimeSpan Delay { get; set; }
        public Task<bool>? Gate { get; set; }
        public int Calls { get; private set; }
        public CommandRequest? LastRequest { get; private set; }

        public async Task<bool> SendAsync(CommandRequest request, string receiptId, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            if (Gate is not null)
            {
                _ = await Gate.WaitAsync(cancellationToken);
            }

            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            return Delivered;
        }
    }
}
