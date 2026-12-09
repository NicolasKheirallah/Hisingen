using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Deterministic coverage for the shell-facing activation, query and confirmation surfaces of the
/// command authority. Every transport is local; no credential value or live provider is involved.
/// </summary>
[TestClass]
public sealed class CommandAuthorityActivationTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("volvo", "account-secret", "SECRET-VIN-1234");

    private DateTimeOffset now = Epoch;

    [TestInitialize]
    public void SetUp() => now = Epoch;

    [TestMethod]
    public async Task AllThirtyThreeCasesAreReachableAfterActivation()
    {
        var authority = Ready(out var transport);
        var described = authority.DescribeAll();

        Assert.AreEqual(33, described.Count);
        foreach (var availability in described)
        {
            Assert.IsTrue(availability.Available, availability.Case.ToString());
            Assert.AreEqual(CommandAuthority.RemoteCommandsFeature, availability.RequiredFeature);
            Assert.AreEqual(CredentialGrant.Write, availability.RequiredGrant);
            Assert.IsTrue(availability.Enabled, availability.Case.ToString());
            Assert.IsTrue(availability.CapabilityEnabled, availability.Case.ToString());
        }

        foreach (var command in Enum.GetValues<CommandCase>())
        {
            var result = await authority.ExecuteAsync(Request(command), Approve, transport);
            Assert.AreEqual(CommandStatus.Delivered, result.Status, command.ToString());
        }

        Assert.AreEqual(33, transport.Calls);
    }

    [TestMethod]
    public void EveryCaseHasAConcreteSchemaAndARedactedQuery()
    {
        Assert.AreEqual(33, CommandParameters.Count);
        var authority = Ready(out _);
        var described = authority.DescribeAll();

        Assert.AreEqual(33, described.Count);
        foreach (var availability in described)
        {
            Assert.AreEqual(availability.Case.ToString(), availability.CommandName);
            Assert.AreEqual(CommandParameters.For(availability.Case).Count, availability.Parameters.Count);
            Assert.IsFalse(availability.RequiresConfirmation
                ^ (CommandRisk.LevelFor(availability.Case) != CommandRiskLevel.Routine),
                availability.Case.ToString());
            Assert.IsFalse(availability.Reason.Contains("SECRET", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(availability.Reason.Contains("VIN", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(availability.Reason.Contains("account", StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(TimeSpan.Zero, availability.CooldownRemaining);
        }

        foreach (var command in Enum.GetValues<CommandCase>())
        {
            var request = Request(command, CommandParameters.DefaultsFor(command));
            Assert.IsTrue(CommandParameters.Validate(request, out var reason), $"{command}: {reason}");
        }
    }

    [TestMethod]
    public async Task EachGateExposesItsOwnBlockedReason()
    {
        var authority = Fresh();
        authority.Select(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin);
        var request = Request(CommandCase.Lock);
        var transport = new Transport();

        Assert.AreEqual(CommandStatus.DeniedOptIn,
            (await authority.ExecuteAsync(request, Approve, transport)).Status);
        var optInBlocked = authority.Describe(request);
        Assert.IsTrue(optInBlocked.Blocked);
        Assert.AreEqual(CommandStatus.DeniedOptIn, optInBlocked.BlockingStatus);
        StringAssert.Contains(optInBlocked.Reason, "switched off");

        authority.SetOptIn(CommandAuthority.RemoteCommandsFeature, true);
        Assert.AreEqual(CommandStatus.DeniedCapability,
            (await authority.ExecuteAsync(request, Approve, transport)).Status);
        var capabilityBlocked = authority.Describe(request);
        Assert.IsTrue(capabilityBlocked.Blocked);
        Assert.AreEqual(CommandStatus.DeniedCapability, capabilityBlocked.BlockingStatus);
        StringAssert.Contains(capabilityBlocked.Reason, "does not support");

        authority.SetCapabilities(Vehicle, ["Lock", "SetAmpLimit"], replace: false);
        var otherVehicle = new TripHistoryScope(Vehicle.Provider, Vehicle.AccountId, "OTHER-VIN");
        authority.SetCapabilities(otherVehicle, ["Lock"], replace: false);
        var wrongCar = request with { Scope = otherVehicle };
        Assert.AreEqual(CommandStatus.DeniedScope,
            (await authority.ExecuteAsync(wrongCar, Approve, transport)).Status);
        var scopeBlocked = authority.Describe(wrongCar);
        Assert.AreEqual(CommandStatus.DeniedScope, scopeBlocked.BlockingStatus);
        StringAssert.Contains(scopeBlocked.Reason, "different car");

        var badParameter = Request(CommandCase.SetAmpLimit, new Dictionary<string, string> { ["amps"] = "40" });
        Assert.AreEqual(CommandStatus.DeniedParameters,
            (await authority.ExecuteAsync(badParameter, Approve, transport)).Status);
        var parameterBlocked = authority.Describe(badParameter);
        Assert.AreEqual(CommandStatus.DeniedParameters, parameterBlocked.BlockingStatus);
        StringAssert.Contains(parameterBlocked.Reason, "amps");
        Assert.IsFalse(parameterBlocked.Reason.Contains("SECRET-VIN-1234", StringComparison.Ordinal));
        Assert.AreEqual(0, transport.Calls);

        var confirmRequest = request with { RequiresConfirmation = true };
        var declined = await authority.ExecuteAsync(confirmRequest, Decline, transport);
        Assert.AreEqual(CommandStatus.DeniedConfirmation, declined.Status);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task CooldownAndDuplicateClaimsAreReportedAndEnforced()
    {
        var authority = Ready(out var transport);
        var request = Request(CommandCase.Lock);
        Assert.AreEqual(CommandStatus.Delivered,
            (await authority.ExecuteAsync(request, Approve, transport)).Status);

        var cooling = authority.Describe(CommandCase.Lock);
        Assert.IsTrue(cooling.Blocked);
        Assert.AreEqual(CommandStatus.DeniedCooldown, cooling.BlockingStatus);
        Assert.IsTrue(cooling.CooldownRemaining > TimeSpan.Zero);
        StringAssert.Contains(cooling.Reason, "Wait");

        var denied = await authority.ExecuteAsync(request, Approve, transport);
        Assert.AreEqual(CommandStatus.DeniedCooldown, denied.Status);
        Assert.IsTrue(denied.RetryAfter is { } wait && wait > TimeSpan.Zero);
        Assert.AreEqual(1, transport.Calls);

        now = now.AddSeconds(31);
        Assert.IsFalse(authority.Describe(CommandCase.Lock).Blocked);

        var gatedAuthority = Ready(out var gatedTransport);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        gatedTransport.Gate = release.Task;
        var first = gatedAuthority.ExecuteAsync(Request(CommandCase.Lock), Approve, gatedTransport);
        await gatedTransport.Started.Task;

        var inFlight = gatedAuthority.Describe(CommandCase.Lock);
        Assert.IsTrue(inFlight.Blocked);
        StringAssert.Contains(inFlight.Reason, "already in progress");
        var duplicate = await gatedAuthority.ExecuteAsync(Request(CommandCase.Lock), Approve, gatedTransport);
        Assert.AreEqual(CommandStatus.DeniedCooldown, duplicate.Status);

        release.SetResult(true);
        Assert.AreEqual(CommandStatus.Delivered, (await first).Status);
        Assert.AreEqual(1, gatedTransport.Calls);
    }

    [TestMethod]
    public async Task UnknownOutcomeBlocksResendAndIsNeverUndoable()
    {
        var authority = Ready(out var transport);
        transport.ThrowCancellation = true;
        var result = await authority.ExecuteAsync(Request(CommandCase.Unlock), Approve, transport);

        Assert.AreEqual(CommandStatus.UnknownOutcome, result.Status);
        var hold = authority.Describe(CommandCase.Unlock);
        Assert.IsTrue(hold.Blocked);
        Assert.AreEqual(CommandStatus.DeniedCooldown, hold.BlockingStatus);
        Assert.IsTrue(hold.CooldownRemaining > TimeSpan.Zero);
        StringAssert.Contains(hold.Reason, "unconfirmed outcome");
        Assert.IsFalse(authority.CanUndo(result.ReceiptId));
        Assert.AreEqual(TimeSpan.Zero, authority.UndoRemaining(result.ReceiptId));

        Assert.AreEqual(CommandStatus.DeniedCooldown,
            (await authority.ExecuteAsync(Request(CommandCase.Unlock), Approve, new Transport())).Status);
        Assert.AreEqual(CommandStatus.Observed, authority.ConfirmObserved(result.ReceiptId));
    }

    [TestMethod]
    public async Task ParameterSchemasRejectMissingMalformedAndUnexpectedValues()
    {
        var authority = Ready(out var transport);

        foreach (var command in Enum.GetValues<CommandCase>())
        {
            var specs = CommandParameters.For(command);
            if (specs.Any(spec => spec.Required))
            {
                Assert.AreEqual(CommandStatus.DeniedParameters,
                    (await authority.ExecuteAsync(
                        Request(command, new Dictionary<string, string>()), Approve, transport)).Status,
                    $"{command} with no arguments");

                foreach (var spec in specs.Where(spec => spec.Required))
                {
                    var missingOne = new Dictionary<string, string>(CommandParameters.DefaultsFor(command));
                    missingOne.Remove(spec.Name);
                    Assert.AreEqual(CommandStatus.DeniedParameters,
                        (await authority.ExecuteAsync(Request(command, missingOne), Approve, transport)).Status,
                        $"{command} without {spec.Name}");
                }
            }

            var unexpected = new Dictionary<string, string>(CommandParameters.DefaultsFor(command))
            {
                ["surprise"] = "ignored"
            };
            Assert.AreEqual(CommandStatus.DeniedParameters,
                (await authority.ExecuteAsync(Request(command, unexpected), Approve, transport)).Status,
                $"{command} with an unexpected argument");
        }

        var malformed = new (CommandCase Case, string Key, string Value)[]
        {
            (CommandCase.SetAmpLimit, "amps", "not-a-number"),
            (CommandCase.SetAmpLimit, "amps", "40"),
            (CommandCase.SetChargeTarget, "percent", "-1"),
            (CommandCase.SetClimateTimer, "hour", "24"),
            (CommandCase.SetClimateTimer, "minute", "60"),
            (CommandCase.SetClimateTimer, "start", "99:99"),
            (CommandCase.SetClimateTimer, "weekdays", "someday"),
            (CommandCase.SetChargeLocationOptimisedCharging, "enabled", "maybe"),
            (CommandCase.DeleteChargeLocation, "id", "   "),
            (CommandCase.StartEngine, "minutes", "0"),
            (CommandCase.StartEngine, "minutes", "16"),
            (CommandCase.ScheduleOta, "minutes", "0")
        };

        foreach (var (command, key, value) in malformed)
        {
            var values = new Dictionary<string, string>(CommandParameters.DefaultsFor(command))
            {
                [key] = value
            };
            Assert.AreEqual(CommandStatus.DeniedParameters,
                (await authority.ExecuteAsync(Request(command, values), Approve, transport)).Status,
                $"{command}.{key}");
        }

        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task ConfirmationRequestCarriesCaseVehicleAndRiskWithoutSecrets()
    {
        var authority = Ready(out var transport);
        var request = Request(CommandCase.Unlock, requiresConfirmation: true);
        var prompt = authority.ConfirmationFor(request);

        Assert.AreEqual(CommandCase.Unlock, prompt.Case);
        Assert.AreEqual("Unlock", prompt.CommandName);
        Assert.AreEqual("unlock", prompt.CliName);
        Assert.AreEqual("1234", prompt.VinSuffix);
        StringAssert.Contains(prompt.VehicleDisplay, "ending 1234");
        StringAssert.Contains(prompt.RiskReason, "unlock");
        Assert.IsTrue(prompt.RequiresOwner);
        Assert.IsFalse(prompt.VehicleDisplay.Contains("SECRET-VIN-1234", StringComparison.Ordinal));
        Assert.IsFalse(prompt.RiskReason.Contains("SECRET-VIN-1234", StringComparison.Ordinal));
        Assert.IsFalse(prompt.RiskReason.Contains("account-secret", StringComparison.Ordinal));

        var seen = new List<CommandConfirmationRequest>();
        var delivered = await authority.ExecuteAsync(request, (captured, _) =>
        {
            seen.Add(captured);
            return Task.FromResult(true);
        }, transport);
        Assert.AreEqual(CommandStatus.Delivered, delivered.Status);
        Assert.AreEqual(1, seen.Count);
        Assert.AreEqual(prompt, seen[0]);

        var refused = await authority.ExecuteAsync(request, Decline, new Transport());
        Assert.AreEqual(CommandStatus.DeniedConfirmation, refused.Status);
    }

    [TestMethod]
    public async Task DeviceOwnerVerifierCanBridgeTheCallbackWithoutOwningTheDialog()
    {
        var policy = new DeviceOwnerVerifier(() => false, _ => Task.FromResult(true));
        var authority = Ready(out var transport);
        var result = await authority.ExecuteAsync(Request(CommandCase.Lock), policy.ConfirmAsync,
            transport, () => policy.RequiredForEveryCommand);

        Assert.AreEqual(CommandStatus.Delivered, result.Status);
        Assert.AreEqual(1, transport.Calls);
    }

    [TestMethod]
    public async Task ReceiptAndUndoWindowsAreExposedAndClosedOnTime()
    {
        var authority = Ready(out var transport);
        var delivered = await authority.ExecuteAsync(Request(CommandCase.Lock), Approve, transport);

        Assert.AreEqual(CommandStatus.Delivered, delivered.Status);
        Assert.AreEqual(CommandReceiptStore.UndoWindow, authority.UndoRemaining(delivered.ReceiptId));
        Assert.AreEqual(CommandReceiptStore.ReceiptWindow, authority.ReceiptRemaining(delivered.ReceiptId));
        Assert.IsTrue(authority.CanUndo(delivered.ReceiptId));

        var undone = await authority.UndoAsync(delivered.ReceiptId, new ApprovingVerifier(), transport);
        Assert.AreEqual(CommandStatus.Delivered, undone.Status);
        Assert.AreEqual(CommandCase.Unlock, transport.LastRequest?.Case);
        Assert.AreEqual(TimeSpan.Zero, authority.UndoRemaining(delivered.ReceiptId));

        var observedAuthority = Ready(out var observedTransport);
        var second = await observedAuthority.ExecuteAsync(Request(CommandCase.Lock), Approve, observedTransport);
        Assert.AreEqual(CommandStatus.TransportFailed,
            observedAuthority.ConfirmObserved(second.ReceiptId, now.AddMinutes(-1)));
        Assert.AreEqual(CommandStatus.Observed, observedAuthority.ConfirmObserved(second.ReceiptId, now));

        now = now.AddSeconds(30);
        Assert.IsFalse(observedAuthority.CanUndo(second.ReceiptId));
        Assert.AreEqual(CommandStatus.UndoExpired,
            (await observedAuthority.UndoAsync(second.ReceiptId, new ApprovingVerifier(), observedTransport)).Status);
        Assert.AreEqual(TimeSpan.Zero, observedAuthority.ReceiptRemaining("unknown-receipt"));
    }

    [TestMethod]
    public async Task ApplyActivationUpdatesConsentAndCapabilitiesAsOneStep()
    {
        var authority = Fresh();
        authority.Select(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin);

        authority.ApplyActivation(Vehicle, true, ["Lock"]);
        Assert.IsTrue(authority.IsOptedIn());
        Assert.AreEqual(CommandStatus.Delivered,
            (await authority.ExecuteAsync(Request(CommandCase.Lock), Approve, new Transport())).Status);
        Assert.AreEqual(CommandStatus.DeniedCapability,
            (await authority.ExecuteAsync(Request(CommandCase.Unlock), Approve, new Transport())).Status);

        authority.ApplyActivation(Vehicle, false, ["Unlock"]);
        Assert.IsFalse(authority.IsOptedIn());
        Assert.AreEqual(CommandStatus.DeniedOptIn,
            (await authority.ExecuteAsync(Request(CommandCase.Unlock), Approve, new Transport())).Status);

        var beforeInvalid = authority.Describe(CommandCase.Lock);
        Assert.ThrowsExactly<ArgumentException>(
            () => authority.ApplyActivation(Vehicle, true, ["Unlock", "  "]));
        Assert.AreEqual(beforeInvalid.Enabled, authority.Describe(CommandCase.Lock).Enabled);
        Assert.AreEqual(beforeInvalid.CapabilityEnabled, authority.Describe(CommandCase.Lock).CapabilityEnabled);

        authority.ApplyActivation(Vehicle, true, ["Unlock"]);
        Assert.AreEqual(CommandStatus.Delivered,
            (await authority.ExecuteAsync(Request(CommandCase.Unlock), Approve, new Transport())).Status);
        Assert.AreEqual(CommandStatus.DeniedCapability,
            (await authority.ExecuteAsync(Request(CommandCase.Lock), Approve, new Transport())).Status);
    }

    private CommandAuthority Fresh() => new(() => now);

    private CommandAuthority Ready(out Transport transport)
    {
        var authority = Fresh();
        authority.Select(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin);
        authority.ApplyActivation(Vehicle, true, Enum.GetNames<CommandCase>());
        transport = new Transport();
        return authority;
    }

    private static CommandRequest Request(
        CommandCase command,
        IReadOnlyDictionary<string, string>? parameters = null,
        bool requiresConfirmation = false) =>
        new(command, Vehicle, parameters ?? CommandParameters.DefaultsFor(command),
            CommandAuthority.RemoteCommandsFeature, command.ToString(), requiresConfirmation);

    private static Func<CommandConfirmationRequest, CancellationToken, Task<bool>> Approve =>
        (_, _) => Task.FromResult(true);

    private static Func<CommandConfirmationRequest, CancellationToken, Task<bool>> Decline =>
        (_, _) => Task.FromResult(false);

    private sealed class ApprovingVerifier : IOwnerVerifier
    {
        public Task<bool> VerifyAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class Transport : ICommandTransport
    {
        public int Calls { get; private set; }
        public CommandRequest? LastRequest { get; private set; }
        public Task? Gate { get; set; }
        public bool ThrowCancellation { get; set; }
        public TaskCompletionSource<bool> Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<bool> SendAsync(
            CommandRequest request, string receiptId, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            Started.TrySetResult(true);
            if (Gate is not null)
            {
                await Gate.WaitAsync(cancellationToken);
            }

            if (ThrowCancellation)
            {
                throw new OperationCanceledException();
            }

            return true;
        }
    }
}
