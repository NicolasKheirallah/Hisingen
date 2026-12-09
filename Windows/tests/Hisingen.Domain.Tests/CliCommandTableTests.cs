using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Pins the CLI command table and its pure parser to the source command surface.</summary>
[TestClass]
public sealed class CliCommandTableTests
{
    // The 33 RemoteCommand cases listed in docs/windows/FEATURE-PARITY.md.
    private static readonly string[] VehicleCommandCases =
    [
        "startClimate", "stopClimate", "startPreCleaning", "stopPreCleaning",
        "lock", "lockReducedGuard", "unlock", "unlockTrunk", "openTailgate", "closeTailgate",
        "openWindows", "closeWindows", "flashLights", "honkAndFlash", "honkHorn",
        "setChargeTarget", "setAmpLimit", "startChargingOverride", "stopChargingOverride",
        "setGlobalChargeTimer", "setClimateTimer", "deleteClimateTimer",
        "scheduleOTA", "installOTANow", "cancelOTA",
        "createChargeLocationAtCar", "updateChargeLocationAlias", "updateChargeLocationAmpLimit",
        "updateChargeLocationMinimumSoc", "setChargeLocationOptimisedCharging",
        "deleteChargeLocation", "startEngine", "stopEngine",
    ];

    [TestMethod]
    public void AllThirtyThreeWriteCommandsAreSpecifiedAndRequireAuthorization()
    {
        Assert.AreEqual(33, VehicleCommandCases.Length);

        foreach (var name in VehicleCommandCases)
        {
            var spec = CliCommandTable.Find(name);
            Assert.IsNotNull(spec, name);
            Assert.IsTrue(spec!.IsWrite, name);
            Assert.IsTrue(spec!.RequiresExplicitAuthorization, name);
        }

        var writes = CliCommandTable.Specs.Where(spec => spec.IsWrite).ToArray();
        Assert.AreEqual(33, writes.Length);
        Assert.AreEqual(33, writes.Select(spec => spec.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.IsTrue(writes.All(spec => spec.RequiresExplicitAuthorization));
    }

    [TestMethod]
    public void ReadOnlyCommandsDoNotRequireAuthorization()
    {
        foreach (var name in new[]
                 {
                     "help", "list", "vehicles", "status", "refresh", "routines", "chargers", "export"
                 })
        {
            var spec = CliCommandTable.Find(name);
            Assert.IsNotNull(spec, name);
            Assert.IsFalse(spec!.IsWrite, name);
            Assert.IsFalse(spec!.RequiresExplicitAuthorization, name);
            Assert.IsTrue(Accept(name).CanExecute, name);
        }
    }

    [TestMethod]
    public void ParserAcceptsNamedArgumentsAndSwitches()
    {
        var request = Accept("start-climate --temperature=21 --vin \"ABC 123\" --confirm");

        Assert.AreEqual("start-climate", request.Command.Name);
        Assert.AreEqual("21", request.Arguments["temperature"]);
        Assert.AreEqual("ABC 123", request.Vehicle);
        Assert.IsTrue(request.Confirmed);
        Assert.IsTrue(request.CanExecute);
        Assert.AreEqual(0, request.Positionals.Count);

        var positional = Accept("set-charge-target 80 --confirm");
        Assert.AreEqual("80", positional.Positionals.Single());
        Assert.IsTrue(positional.CanExecute);

        var timer = Accept("set-charge-timer --start 07:30 --stop 17:00 --inactive --confirm");
        Assert.AreEqual("07:30", timer.Arguments["start"]);
        Assert.AreEqual("17:00", timer.Arguments["stop"]);
        Assert.IsTrue(timer.Switches.Contains("inactive"));
        Assert.IsTrue(timer.Command.RequiresExplicitAuthorization);

        var climate = Accept("set-climate-timer --start 07:30 --weekdays mon,tue --confirm");
        Assert.AreEqual("mon,tue", climate.Arguments["weekdays"]);
    }

    [TestMethod]
    public void ParserRejectsUnknownCommand()
    {
        var message = Reject("launch-missiles");
        Assert.IsTrue(message.Contains("Unknown command", StringComparison.Ordinal), message);
    }

    [TestMethod]
    public void ParserRejectsUnknownArgument()
    {
        var message = Reject("lock --turbo on");
        Assert.IsTrue(message.Contains("Unknown argument", StringComparison.Ordinal), message);
    }

    [TestMethod]
    public void ParserRejectsDuplicateArgument()
    {
        var message = Reject("start-climate --temperature 20 --temperature 21");
        Assert.IsTrue(message.Contains("Duplicate argument", StringComparison.Ordinal), message);
    }

    [TestMethod]
    public void ParserRejectsMissingValue()
    {
        var missing = Reject("start-climate --temperature");
        Assert.IsTrue(missing.Contains("needs a value", StringComparison.Ordinal), missing);

        var stolen = Reject("start-climate --temperature --confirm");
        Assert.IsTrue(stolen.Contains("needs a value", StringComparison.Ordinal), stolen);
    }

    [TestMethod]
    public void WriteRequestIsExecutableOnlyWithExplicitAuthorization()
    {
        var unconfirmed = Accept("lock");
        Assert.IsTrue(unconfirmed.Command.RequiresExplicitAuthorization);
        Assert.IsFalse(unconfirmed.Confirmed);
        Assert.IsFalse(unconfirmed.CanExecute);

        Assert.IsTrue(Accept("lock --confirm").CanExecute);
    }

    [TestMethod]
    public void ParserRejectsValueOnSwitch()
    {
        var message = Reject("lock --confirm=true");
        Assert.IsTrue(message.Contains("takes no value", StringComparison.Ordinal), message);
    }

    [TestMethod]
    public void PositionalCommandsDeclareTheirValueNames()
    {
        var expected = new Dictionary<string, string[]>
        {
            ["set-charge-target"] = ["percent"],
            ["set-amp-limit"] = ["amps"],
            ["delete-climate-timer"] = ["id"],
            ["schedule-ota"] = ["minutes"],
            ["create-charge-location"] = ["alias"],
            ["rename-charge-location"] = ["id", "alias"],
            ["set-location-amp-limit"] = ["id", "amps"],
            ["set-location-min-soc"] = ["id", "percent"],
            ["set-location-optimised-charging"] = ["id"],
            ["delete-charge-location"] = ["id"],
            ["start-engine"] = ["minutes"],
            ["export"] = ["target"]
        };

        foreach (var (name, names) in expected)
        {
            var spec = CliCommandTable.Find(name);
            Assert.IsNotNull(spec, name);
            CollectionAssert.AreEqual(names, spec!.PositionalNames?.ToArray() ?? Array.Empty<string>(), name);
        }

        foreach (var spec in CliCommandTable.Specs.Where(spec => !expected.ContainsKey(spec.Name)))
        {
            Assert.AreEqual(0, spec.PositionalNames?.Count ?? 0, spec.Name);
        }
    }

    [TestMethod]
    public void ParserRejectsMissingOrExtraPositionalValues()
    {
        Assert.IsTrue(Reject("delete-charge-location --confirm").Contains("needs", StringComparison.Ordinal));
        Assert.IsTrue(Reject("set-charge-target 80 extra --confirm").Contains("accepts", StringComparison.Ordinal));
        Assert.IsTrue(Reject("rename-charge-location id --confirm").Contains("needs", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ParserAcceptsVehiclesRoutinesChargersAndExport()
    {
        var vehicles = Accept("vehicles --json --refresh");
        Assert.AreEqual("vehicles", vehicles.Command.Name);
        Assert.IsTrue(vehicles.Json);
        Assert.IsTrue(vehicles.Refresh);
        Assert.AreEqual("vehicles", CliCommandTable.Find("vehicles")!.Name);
        Assert.AreEqual("list", Accept("vehicles/list").Command.Name);

        var routines = Accept("routines --json");
        Assert.AreEqual("routines", routines.Command.Name);
        Assert.IsTrue(routines.Json);

        var chargers = Accept("chargers");
        Assert.AreEqual("chargers", chargers.Command.Name);
        Assert.IsFalse(chargers.Json);

        var export = Accept("export sessions --format csv --vin \"ABC 123\"");
        Assert.AreEqual("export", export.Command.Name);
        Assert.AreEqual("sessions", export.Positionals.Single());
        Assert.AreEqual("csv", export.Format);
        Assert.AreEqual("ABC 123", export.Vehicle);

        // The source parser defaults a missing target to sessions; --format=json is inline.
        var implicitTarget = Accept("export --format=json");
        Assert.AreEqual(0, implicitTarget.Positionals.Count);
        Assert.AreEqual("json", implicitTarget.Format);
    }

    [TestMethod]
    public void ParserRejectsMalformedExportArguments()
    {
        StringAssert.Contains(Reject("export trips --format csv"),
            "Unsupported export target", StringComparison.Ordinal);
        StringAssert.Contains(Reject("export sessions --format xml"),
            "Unsupported export format", StringComparison.Ordinal);
        StringAssert.Contains(Reject("export sessions --format"),
            "needs a value", StringComparison.Ordinal);
        StringAssert.Contains(Reject("export sessions csv --format csv"),
            "accepts", StringComparison.Ordinal);
        StringAssert.Contains(Reject("export sessions --format=csv=extra"),
            "Unsupported export format", StringComparison.Ordinal);
    }

    private static CliRequest Accept(string commandLine)
    {
        var result = CliCommandTable.Parse(commandLine);
        Assert.IsInstanceOfType(result, typeof(CliParseResult.Accepted));
        return ((CliParseResult.Accepted)result).Request;
    }

    private static string Reject(string commandLine)
    {
        var result = CliCommandTable.Parse(commandLine);
        Assert.IsInstanceOfType(result, typeof(CliParseResult.Rejected));
        return ((CliParseResult.Rejected)result).Message;
    }
}
