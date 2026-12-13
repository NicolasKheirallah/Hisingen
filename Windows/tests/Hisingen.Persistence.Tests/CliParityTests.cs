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
        StringAssert.Contains(CliReport.Usage, "routines");
        StringAssert.Contains(CliReport.Usage, "chargers");
        StringAssert.Contains(CliReport.Usage, "export sessions");
    }

    [TestMethod]
    public async Task VehiclesAliasListsWithoutBecomingAWrite()
    {
        var dispatcher = Suite();

        var result = await dispatcher.DispatchAsync("vehicles --json");

        Assert.AreEqual(CliDispatchStatus.ReadOnly, result.Status);
        StringAssert.Contains(result.Message, "Test Car");
        Assert.HasCount(2, result.Vehicles!);
        Assert.IsNull(result.Output);
    }

    [TestMethod]
    public async Task RoutinesTextAndJsonMatchTheMacListing()
    {
        var dispatcher = SuiteWithSources(new CliReadSources(
            Routines: () =>
            [
                new CliRoutineReport("r-1", "Warm up", 3),
                new CliRoutineReport("r-2", "Departure", 1)
            ]));

        var text = await dispatcher.DispatchAsync("routines");
        Assert.AreEqual(CliDispatchStatus.ReadOnly, text.Status);
        Assert.AreEqual("Warm up (3 steps)\nDeparture (1 steps)", text.Message);
        Assert.IsNull(text.Output);

        var json = await dispatcher.DispatchAsync("routines --json");
        Assert.AreEqual(CliDispatchStatus.ReadOnly, json.Status);
        Assert.AreEqual(json.Message, json.Output);
        using var document = JsonDocument.Parse(json.Message);
        var routines = document.RootElement;
        Assert.AreEqual(JsonValueKind.Array, routines.ValueKind);
        Assert.AreEqual(2, routines.GetArrayLength());
        Assert.AreEqual("r-1", routines[0].GetProperty("id").GetString());
        Assert.AreEqual("Warm up", routines[0].GetProperty("name").GetString());
        Assert.AreEqual("3", routines[0].GetProperty("steps").GetString());
        Assert.IsFalse(routines[0].TryGetProperty("stepCount", out _));
        Assert.IsFalse(routines[0].TryGetProperty("vin", out _));
        Assert.IsFalse(routines[0].TryGetProperty("locationName", out _));
    }

    [TestMethod]
    public async Task EmptyRoutinesAndChargersUseTheMacSentences()
    {
        var dispatcher = SuiteWithSources(new CliReadSources(
            Routines: () => [],
            Chargers: () => []));

        Assert.AreEqual("No saved routines.", (await dispatcher.DispatchAsync("routines")).Message);
        Assert.AreEqual(
            "No paired home chargers.", (await dispatcher.DispatchAsync("chargers")).Message);
        Assert.AreEqual("[]", (await dispatcher.DispatchAsync("routines --json")).Message);
        Assert.AreEqual("[]", (await dispatcher.DispatchAsync("chargers --json")).Message);
    }

    [TestMethod]
    public async Task ChargersTextAndJsonCarryOnlyThePairing()
    {
        var dispatcher = SuiteWithSources(new CliReadSources(
            Chargers: () =>
            [
                new CliChargerReport("charger-1", "Driveway", "nexblue", Selected.Vin)
            ]));

        var text = await dispatcher.DispatchAsync("chargers");
        Assert.AreEqual(
            $"Driveway [nexblue] -> {Selected.Vin}", text.Message);
        Assert.IsNull(text.Output);

        var json = await dispatcher.DispatchAsync("chargers --json");
        using var document = JsonDocument.Parse(json.Message);
        var charger = document.RootElement[0];
        Assert.AreEqual("charger-1", charger.GetProperty("chargerId").GetString());
        Assert.AreEqual("Driveway", charger.GetProperty("name").GetString());
        Assert.AreEqual("nexblue", charger.GetProperty("source").GetString());
        Assert.AreEqual(Selected.Vin, charger.GetProperty("vin").GetString());
        Assert.IsFalse(charger.TryGetProperty("ChargerId", out _));
        Assert.IsFalse(charger.TryGetProperty("token", out _));
    }

    [TestMethod]
    public async Task ExportSessionsPassesTheRequestedVinAndFormat()
    {
        var requests = new List<CliSessionExportRequest>();
        var dispatcher = SuiteWithSources(new CliReadSources(
            ExportSessions: request =>
            {
                requests.Add(request);
                return request.Format == CliExportFormat.Csv
                    ? "Date,kWh Delivered\n2026-01-01T00:00:00Z,10\n"
                    : "[{\"id\":\"s-1\"}]";
            }));

        var csv = await dispatcher.DispatchAsync("export sessions --format csv --vin 0001");
        Assert.AreEqual(CliDispatchStatus.ReadOnly, csv.Status);
        Assert.AreEqual(csv.Message, csv.Output);
        StringAssert.StartsWith(csv.Message, "Date,kWh Delivered");
        Assert.AreEqual(CliExportFormat.Csv, requests[0].Format);
        Assert.AreEqual("0001", requests[0].Vin);

        // --format json is the document choice; it does not need the --json switch.
        var json = await dispatcher.DispatchAsync("export --format json");
        Assert.AreEqual(CliDispatchStatus.ReadOnly, json.Status);
        StringAssert.StartsWith(json.Message, "[");
        Assert.AreEqual(CliExportFormat.Json, requests[1].Format);
        Assert.AreEqual(Selected.Vin, requests[1].Vin);
    }

    [TestMethod]
    public async Task ExportWithoutAVehicleIsAUsageRefusal()
    {
        var authority = new CommandAuthority(() => Now);
        var dispatcher = new CliDispatcher(
            authority, new Verifier(), new Transport(), null,
            new CliHostState(
                Vehicles,
                null,
                null,
                new CliReadSources(ExportSessions: _ => "should not run")));

        var result = await dispatcher.DispatchAsync("export sessions --format csv");

        Assert.AreEqual(CliDispatchStatus.Rejected, result.Status);
        StringAssert.Contains(result.Message, "No vehicle selected");
        Assert.IsNull(result.Output);
    }

    [TestMethod]
    public async Task ExportJsonRendersCamelCaseWithoutLocationOrVin()
    {
        var dispatcher = SuiteWithSources(new CliReadSources(
            ExportSessions: request => CliSessionExport.Render(
                [
                    new CliChargingSession(
                        "s-1",
                        new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
                        new DateTimeOffset(2026, 1, 2, 4, 4, 5, TimeSpan.Zero),
                        12.5,
                        WallboxEnergyKwh: 12.25,
                        Cost: 30,
                        Currency: "kr",
                        TariffPricePerKwh: 2.4,
                        SpotCost: 28,
                        ChargerId: "charger-1")
                ],
                request.Format)));

        var result = await dispatcher.DispatchAsync("export sessions --format json");

        using var document = JsonDocument.Parse(result.Message);
        var session = document.RootElement[0];
        Assert.AreEqual("s-1", session.GetProperty("id").GetString());
        Assert.AreEqual(12.5, session.GetProperty("energyKwh").GetDouble());
        Assert.AreEqual("kr", session.GetProperty("currencySymbol").GetString());
        Assert.AreEqual("charger-1", session.GetProperty("chargerId").GetString());
        Assert.IsFalse(session.TryGetProperty("locationName", out _));
        Assert.IsFalse(session.TryGetProperty("vin", out _));
        Assert.IsFalse(session.TryGetProperty("accountId", out _));
    }

    [TestMethod]
    public void SessionCsvNeutralizesQuotedFieldsAndUsesInvariantNumbers()
    {
        var csv = CliSessionExport.Render(
            [
                new CliChargingSession(
                    "s-1",
                    new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
                    null,
                    12.5,
                    Cost: 30,
                    Currency: "kr, \"incl\"")
            ],
            CliExportFormat.Csv);

        var lines = csv.TrimEnd('\n').Split('\n');
        Assert.AreEqual(CliSessionExport.CsvHeader, lines[0]);
        StringAssert.Contains(lines[1], "\"kr, \"\"incl\"\"\"");
        StringAssert.Contains(lines[1], "12.5");
        StringAssert.Contains(lines[1], "30.00");
    }

    [TestMethod]
    public void SessionPayloadParsingSkipsMalformedRows()
    {
        var records = new[]
        {
            new Hisingen.Persistence.History.HistoryRecord(
                1, Hisingen.Persistence.History.HistoryKind.ChargingSession,
                new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
                "{\"startedAt\":\"2026-01-02T03:04:05Z\",\"energyKwh\":10}"),
            new Hisingen.Persistence.History.HistoryRecord(
                2, Hisingen.Persistence.History.HistoryKind.ChargingSession,
                new DateTimeOffset(2026, 1, 2, 4, 4, 5, TimeSpan.Zero),
                "not json")
        };

        var sessions = CliSessionExport.Parse(records);

        Assert.HasCount(1, sessions);
        Assert.AreEqual("1", sessions[0].Id);
        Assert.AreEqual(10, sessions[0].EnergyKwh);
    }

    private static CliDispatcher Suite() => Suite(Vehicles, out _, out _);

    private static CliDispatcher SuiteWithSources(
        CliReadSources sources,
        TripHistoryScope? scope = null) =>
        Suite(Vehicles, out _, out _, sources, scope);

    private static CliDispatcher Suite(
        IReadOnlyList<CliVehicleReport> vehicles,
        out Verifier verifier,
        out Transport transport,
        CliReadSources? sources = null,
        TripHistoryScope? scope = null)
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
            authority, verifier, transport, scope ?? Selected,
            new CliHostState(vehicles, scope ?? Selected, null, sources));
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
