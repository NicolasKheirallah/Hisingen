using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// P2-61/P3-32 CLI parity: a script reads camelCase vehicle fields, a person reads per-command
/// state and reasons, and --vin accepts a suffix or the selected name instead of an exact VIN only.
/// </summary>
[TestClass]
public sealed class CliParityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Selected = new("volvo", "account-1", "YV1TEST0000000001");
    private static readonly TripHistoryScope Other = new("volvo", "account-1", "YV1TEST0000000002");

    private static readonly IReadOnlyList<CliVehicleReport> Vehicles =
    [
        new(Selected.Vin, "Test Car", "Volvo", Selected: true, State: "cached",
            FetchedAt: Now, Commands: new Dictionary<string, string>
            {
                ["lock"] = "available",
                ["start-climate"] = "unsupported-by-vehicle"
            },
            Reasons: new Dictionary<string, string>
            {
                ["start-climate"] = "This vehicle does not allow that command."
            },
            Note: "Refresh failed; showing the last stored reading."),
        new(Other.Vin, "Other Car", "Volvo")
    ];

    [TestMethod]
    public void NestedVehicleReportsSerializeInCamelCaseWithVehicleAndOutcome()
    {
        var json = CliReport.Json(
            "sent", "lock", Selected.Vin, "Test Car", "delivered", "The command was sent.", Vehicles);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.AreEqual("Test Car", root.GetProperty("vehicle").GetString());
        Assert.AreEqual("delivered", root.GetProperty("outcome").GetString());

        var vehicle = root.GetProperty("vehicles")[0];
        Assert.AreEqual(Selected.Vin, vehicle.GetProperty("vin").GetString());
        Assert.AreEqual("Test Car", vehicle.GetProperty("name").GetString());
        Assert.IsTrue(vehicle.GetProperty("selected").GetBoolean());
        Assert.IsTrue(vehicle.TryGetProperty("fetchedAt", out _));
        Assert.IsTrue(vehicle.TryGetProperty("commands", out _));
        Assert.IsTrue(vehicle.TryGetProperty("reasons", out _));
        Assert.IsFalse(vehicle.TryGetProperty("Vin", out _));
        Assert.IsFalse(vehicle.TryGetProperty("FetchedAt", out _));
    }

    [TestMethod]
    public async Task VinSuffixAndSelectedNameResolveButAnotherCarIsRefused()
    {
        // Each write uses a fresh authority: the command family cools down after a delivery.
        var suffix = await Suite().DispatchAsync("lock --vin 0001 --confirm");
        Assert.AreEqual(CliDispatchStatus.Delivered, suffix.Status);
        Assert.AreEqual("delivered", suffix.Outcome);

        var name = await Suite().DispatchAsync("lock --vin \"Test Car\" --confirm");
        Assert.AreEqual(CliDispatchStatus.Delivered, name.Status);

        var other = await Suite().DispatchAsync("lock --vin 0002 --confirm");
        Assert.AreEqual(CliDispatchStatus.DeniedScope, other.Status);
        Assert.IsTrue(other.Message.Contains("different vehicle", StringComparison.Ordinal), other.Message);
    }

    [TestMethod]
    public async Task AnAmbiguousVehicleNameIsRefusedBeforeTheVerifier()
    {
        var dispatcher = Suite(vehicles:
        [
            new(Selected.Vin, "Shared", "Volvo"),
            new(Other.Vin, "Shared", "Volvo")
        ], out var verifier, out var transport);

        var result = await dispatcher.DispatchAsync("lock --vin Shared --confirm");

        Assert.AreEqual(CliDispatchStatus.DeniedScope, result.Status);
        StringAssert.Contains(result.Message, "more than one");
        Assert.AreEqual(0, verifier.Calls);
        Assert.AreEqual(0, transport.Calls);
    }

    [TestMethod]
    public async Task ListTextCarriesStateNoteReadyAndBlockedReasons()
    {
        var dispatcher = Suite();

        var result = await dispatcher.DispatchAsync("list");

        Assert.AreEqual(CliDispatchStatus.ReadOnly, result.Status);
        StringAssert.Contains(result.Message, "cached");
        StringAssert.Contains(result.Message, "Refresh failed");
        StringAssert.Contains(result.Message, "Ready: lock");
        StringAssert.Contains(result.Message, "Blocked:");
        StringAssert.Contains(result.Message, "start-climate");
        StringAssert.Contains(result.Message, "does not allow");
    }

    [TestMethod]
    public async Task ARejectedParseCarriesTheUsageBlockForTheEntranceToPrint()
    {
        var dispatcher = Suite();

        var result = await dispatcher.DispatchAsync("lock --turbo on --confirm");

        Assert.AreEqual(CliDispatchStatus.Rejected, result.Status);
        StringAssert.Contains(result.Message, "Unknown argument");
        StringAssert.StartsWith(CliReport.Usage, "Usage:");
    }

    private static CliDispatcher Suite() => Suite(Vehicles, out _, out _);

    private static CliDispatcher Suite(
        IReadOnlyList<CliVehicleReport> vehicles,
        out Verifier verifier,
        out Transport transport)
    {
        var authority = new CommandAuthority(() => Now);
        authority.Select(Selected.Provider, Selected.AccountId, Selected.Vin);
        authority.SetOptIn("remoteCommands", true);
        foreach (var command in Enum.GetValues<CommandCase>())
        {
            authority.SetCapability(Selected, command.ToString(), true);
        }

        verifier = new Verifier();
        transport = new Transport();
        return new CliDispatcher(
            authority, verifier, transport, Selected,
            new CliHostState(vehicles, Selected));
    }

    private sealed class Verifier : IOwnerVerifier
    {
        public int Calls { get; private set; }

        public Task<bool> VerifyAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(true);
        }
    }

    private sealed class Transport : ICommandTransport
    {
        public int Calls { get; private set; }

        public Task<bool> SendAsync(
            CommandRequest request, string receiptId, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(true);
        }
    }
}
