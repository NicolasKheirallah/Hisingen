using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class CommandParameterParityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Vehicle = new("polestar", "default", "VIN-1");

    [TestMethod]
    public void GlobalChargeTimerAdvertisesStopButNotWeekdays()
    {
        var specs = CommandParameters.For(CommandCase.SetGlobalChargeTimer);
        Assert.IsTrue(specs.Any(spec => spec.Name == "stop"));
        Assert.IsFalse(specs.Any(spec => spec.Name == "weekdays"));
        Assert.IsTrue(CommandParameters.Validate(CommandCase.SetGlobalChargeTimer,
            Values(("hour", "7"), ("minute", "30"), ("start", "07:30"), ("stop", "17:00")),
            out var reason), reason);
    }

    [TestMethod]
    public void ClimateTimerAdvertisesWeekdaysButNotAStopTime()
    {
        var specs = CommandParameters.For(CommandCase.SetClimateTimer);
        Assert.IsTrue(specs.Any(spec => spec.Name == "weekdays"));
        Assert.IsFalse(specs.Any(spec => spec.Name == "stop"));
        Assert.IsTrue(CommandParameters.Validate(CommandCase.SetClimateTimer,
            Values(("hour", "7"), ("minute", "30"), ("start", "07:30"), ("weekdays", "mon,tue")),
            out var reason), reason);
    }

    [TestMethod]
    public void AChargeLocationAcceptsZeroAndSixtyFourAmps()
    {
        foreach (var command in new[]
                 {
                     CommandCase.UpdateChargeLocationAmpLimit, CommandCase.CreateChargeLocationAtCar
                 })
        {
            Assert.IsTrue(CommandParameters.Validate(command,
                command == CommandCase.CreateChargeLocationAtCar
                    ? Values(("alias", "Home"), ("amps", "0"))
                    : Values(("id", "loc-1"), ("amps", "0")), out var zero), zero);
            Assert.IsTrue(CommandParameters.Validate(command,
                command == CommandCase.CreateChargeLocationAtCar
                    ? Values(("alias", "Home"), ("amps", "64"))
                    : Values(("id", "loc-1"), ("amps", "64")), out var sixtyFour), sixtyFour);
            Assert.IsFalse(CommandParameters.Validate(command,
                command == CommandCase.CreateChargeLocationAtCar
                    ? Values(("alias", "Home"), ("amps", "65"))
                    : Values(("id", "loc-1"), ("amps", "65")), out _));
        }
    }

    [TestMethod]
    public void CliTableAndAuthorityAgreeOnTimerShapes()
    {
        var charge = CliCommandTable.Find("SetGlobalChargeTimer");
        var climate = CliCommandTable.Find("SetClimateTimer");
        Assert.IsNotNull(charge);
        Assert.IsNotNull(climate);
        CollectionAssert.Contains(charge!.ArgumentNames.ToArray(), "stop");
        CollectionAssert.DoesNotContain(charge.ArgumentNames.ToArray(), "weekdays");
        CollectionAssert.DoesNotContain(climate!.ArgumentNames.ToArray(), "stop");
        CollectionAssert.Contains(climate.ArgumentNames.ToArray(), "weekdays");
    }

    [TestMethod]
    public async Task ChargeTargetUndoTargetsTheCapturedPreviousValue()
    {
        var authority = new CommandAuthority(() => Now);
        authority.Select(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin);
        authority.SetOptIn(CommandAuthority.RemoteCommandsFeature, true);
        authority.SetCapability(Vehicle, CommandCase.SetChargeTarget.ToString(), true);
        var verifier = new Allow();
        var transport = new RecordingTransport();

        var result = await authority.ExecuteAsync(
            new CommandRequest(CommandCase.SetChargeTarget, Vehicle,
                Values(("percent", "80")), CommandAuthority.RemoteCommandsFeature,
                CommandCase.SetChargeTarget.ToString(), false, PreviousChargeTarget: 60),
            verifier, transport);

        Assert.AreEqual(CommandStatus.Delivered, result.Status);
        Assert.IsTrue(authority.CanUndo(result.ReceiptId));

        var undo = await authority.UndoAsync(result.ReceiptId, verifier, transport);
        Assert.AreEqual(CommandStatus.Delivered, undo.Status);
        Assert.AreEqual(2, transport.Requests.Count);
        Assert.AreEqual("60", transport.Requests[1].Parameters["percent"]);
    }

    [TestMethod]
    public async Task AChargeTargetWithoutThePreviousValueOffersNoUndo()
    {
        var authority = new CommandAuthority(() => Now);
        authority.Select(Vehicle.Provider, Vehicle.AccountId, Vehicle.Vin);
        authority.SetOptIn(CommandAuthority.RemoteCommandsFeature, true);
        authority.SetCapability(Vehicle, CommandCase.SetChargeTarget.ToString(), true);

        var result = await authority.ExecuteAsync(
            new CommandRequest(CommandCase.SetChargeTarget, Vehicle,
                Values(("percent", "80")), CommandAuthority.RemoteCommandsFeature,
                CommandCase.SetChargeTarget.ToString(), false),
            new Allow(), new RecordingTransport());

        Assert.AreEqual(CommandStatus.Delivered, result.Status);
        Assert.IsFalse(authority.CanUndo(result.ReceiptId));
    }

    private static Dictionary<string, string> Values(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    private sealed class Allow : IOwnerVerifier
    {
        public Task<bool> VerifyAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class RecordingTransport : ICommandTransport
    {
        public List<CommandRequest> Requests { get; } = [];

        public Task<bool> SendAsync(CommandRequest request, string receiptId, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(true);
        }
    }
}
