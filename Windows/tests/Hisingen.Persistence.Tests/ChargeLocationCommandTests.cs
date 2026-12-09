using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// Pins the parameter names the Plan charge-location editor sends to the shared authority, so a
/// renamed field cannot become a silent refusal at runtime.
/// </summary>
[TestClass]
public sealed class ChargeLocationCommandTests
{
    private static readonly TripHistoryScope Car = new("polestar", "account", "VIN1");

    [TestMethod]
    public void TheEditorParameterNamesValidateForEveryLocationCase()
    {
        var cases = new (CommandCase Command, Dictionary<string, string> Parameters)[]
        {
            (CommandCase.CreateChargeLocationAtCar, new() { ["alias"] = "Home" }),
            (CommandCase.UpdateChargeLocationAlias, new() { ["id"] = "loc-1", ["alias"] = "Work" }),
            (CommandCase.UpdateChargeLocationAmpLimit, new() { ["id"] = "loc-1", ["amps"] = "16" }),
            (CommandCase.UpdateChargeLocationMinimumSoc, new() { ["id"] = "loc-1", ["percent"] = "40" }),
            (CommandCase.SetChargeLocationOptimisedCharging, new() { ["id"] = "loc-1", ["enabled"] = "true" }),
            (CommandCase.DeleteChargeLocation, new() { ["id"] = "loc-1" })
        };

        foreach (var (command, parameters) in cases)
        {
            Assert.IsTrue(CommandParameters.Validate(command, parameters, out var reason), reason);
        }

        Assert.IsFalse(CommandParameters.Validate(
            CommandCase.UpdateChargeLocationMinimumSoc,
            new Dictionary<string, string> { ["id"] = "loc-1", ["minimumSoc"] = "40" }, out _));
        Assert.IsFalse(CommandParameters.Validate(
            CommandCase.UpdateChargeLocationAmpLimit,
            new Dictionary<string, string> { ["id"] = "loc-1", ["amps"] = "65" }, out _));
    }

    [TestMethod]
    public async Task ALocationEditIsDeliveredThroughTheSharedAuthority()
    {
        var authority = new CommandAuthority();
        authority.Select(Car.Provider, Car.AccountId, Car.Vin);
        authority.SetOptIn(AppFeatures.Id(AppFeature.RemoteSchedules), true);
        foreach (var command in new[]
                 {
                     CommandCase.UpdateChargeLocationAlias,
                     CommandCase.UpdateChargeLocationAmpLimit,
                     CommandCase.UpdateChargeLocationMinimumSoc,
                     CommandCase.SetChargeLocationOptimisedCharging,
                     CommandCase.DeleteChargeLocation
                 })
        {
            authority.SetCapability(Car, command.ToString(), true);
        }

        var credentials = new InMemoryCredentialStore();
        // Charge-location edits are Polestar chronos writes: they ride the ordinary read grant.
        credentials.Write(new CredentialScope(Car.Provider, Car.AccountId, CredentialGrant.Read), "fixture");
        var router = new CommandRouter(authority, credentials);
        var sink = new RecordingSink();

        var request = new CommandRequest(
            CommandCase.UpdateChargeLocationMinimumSoc,
            Car,
            new Dictionary<string, string> { ["id"] = "loc-1", ["percent"] = "40" },
            AppFeatures.Id(AppFeature.RemoteSchedules),
            CommandCase.UpdateChargeLocationMinimumSoc.ToString(),
            RequiresConfirmation: false);
        var result = await router.DispatchAsync(request, new Verifier(), sink);

        Assert.AreEqual(CommandStatus.Delivered, result.Status);
        Assert.AreEqual(CommandCase.UpdateChargeLocationMinimumSoc, sink.Command);
        Assert.AreEqual("loc-1", sink.Parameters!["id"]);
        Assert.AreEqual("40", sink.Parameters["percent"]);
    }

    private sealed class Verifier : IOwnerVerifier
    {
        public Task<bool> VerifyAsync(CancellationToken cancellationToken) =>
            Task.FromResult(true);
    }

    private sealed class RecordingSink : IProviderCommandSink
    {
        public CommandCase? Command { get; private set; }
        public IReadOnlyDictionary<string, string>? Parameters { get; private set; }
        public TripHistoryScope? Scope { get; private set; }

        public bool Supports(CommandCase command, TripHistoryScope scope) => true;

        public Task<ProviderDelivery> SendAsync(
            CommandCase command, TripHistoryScope scope, IReadOnlyDictionary<string, string> parameters,
            CredentialGrant grant, CancellationToken cancellationToken)
        {
            Command = command;
            Scope = scope;
            Parameters = parameters;
            return Task.FromResult(new ProviderDelivery(true, "provider-receipt", null));
        }
    }
}
