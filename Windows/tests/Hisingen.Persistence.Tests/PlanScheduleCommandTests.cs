using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class PlanScheduleCommandTests
{
    private static readonly TripHistoryScope Car = new("polestar", "account", "VIN1");

    [TestMethod]
    public async Task ScheduleEditPassesThroughAuthorityWithTheSelectedVehicleAndUserValues()
    {
        var schedule = new PlanSchedule(ScheduleKind.Climate, "timer-1", 2, 7, 45,
            Weekdays: [PlanWeekday.Monday, PlanWeekday.Sunday]);
        var request = PlanScheduleCommand.Create(Car, schedule, false);
        Assert.IsNotNull(request);
        var authority = new CommandAuthority();
        authority.Select(Car.Provider, Car.AccountId, Car.Vin);
        authority.SetOptIn(AppFeatures.Id(AppFeature.RemoteSchedules), true);
        authority.SetCapability(Car, nameof(CommandCase.SetClimateTimer), true);
        var credentials = new InMemoryCredentialStore();
        // SetClimateTimer is a Polestar chronos write: it rides the ordinary read grant.
        credentials.Write(new CredentialScope(Car.Provider, Car.AccountId, CredentialGrant.Read), "fixture");
        var router = new CommandRouter(authority, credentials);
        var sink = new RecordingSink();

        var result = await router.DispatchAsync(request.Value, new Verifier(), sink);

        Assert.AreEqual(CommandStatus.Delivered, result.Status);
        Assert.AreEqual(Car, sink.Scope);
        Assert.AreEqual(CommandCase.SetClimateTimer, sink.Command);
        Assert.AreEqual("timer-1", sink.Parameters!["id"]);
        Assert.AreEqual("7", sink.Parameters["hour"]);
        Assert.AreEqual("45", sink.Parameters["minute"]);
        Assert.AreEqual("mon,sun", sink.Parameters["weekdays"]);
    }

    [TestMethod]
    public void InvalidOrUnrepresentableSchedulesNeverBecomeCommands()
    {
        var valid = new PlanSchedule(ScheduleKind.GlobalCharging, StartHour: 22, StartMinute: 30,
            EndHour: 6, EndMinute: 15);
        var command = PlanScheduleCommand.Create(Car, valid, false);
        Assert.IsNotNull(command);
        Assert.AreEqual("06:15", command.Value.Parameters["stop"]);
        Assert.IsNull(PlanScheduleCommand.Create(Car, valid with { EndHour = null }, false));
        Assert.IsNull(PlanScheduleCommand.Create(Car, valid with { Weekdays = [PlanWeekday.Monday] }, false));
        Assert.IsNull(PlanScheduleCommand.Create(Car,
            valid with { EndHour = valid.StartHour, EndMinute = valid.StartMinute }, false));
        Assert.IsNull(PlanScheduleCommand.Create(Car, valid, true));

        var newClimate = PlanScheduleCommand.Create(Car, new PlanSchedule(
            ScheduleKind.Climate, StartHour: 7, StartMinute: 30,
            Weekdays: [PlanWeekday.Monday]), false);
        Assert.IsNotNull(newClimate);
        Assert.AreEqual(CommandCase.SetClimateTimer, newClimate.Value.Case);
        Assert.IsFalse(newClimate.Value.Parameters.ContainsKey("id"));
        Assert.IsNull(PlanScheduleCommand.Create(Car, new PlanSchedule(ScheduleKind.Climate,
            BackendId: "timer", StartHour: 7, StartMinute: 0,
            Weekdays: [(PlanWeekday)0]), false));
        Assert.IsNull(PlanScheduleCommand.Create(new TripHistoryScope("volvo", "account", "VIN1"), valid, false));
    }

    [TestMethod]
    public async Task ScheduleEditDoesNotReachProviderWithoutGrantOrAfterVehicleSwitch()
    {
        var request = PlanScheduleCommand.Create(Car, new PlanSchedule(ScheduleKind.Climate,
            BackendId: "timer", StartHour: 7, StartMinute: 0), false)!.Value;
        var authority = new CommandAuthority();
        authority.Select(Car.Provider, Car.AccountId, Car.Vin);
        authority.SetOptIn(AppFeatures.Id(AppFeature.RemoteSchedules), true);
        authority.SetCapability(Car, nameof(CommandCase.SetClimateTimer), true);
        var credentials = new InMemoryCredentialStore();
        var router = new CommandRouter(authority, credentials);
        var sink = new RecordingSink();

        var noGrant = await router.DispatchAsync(request, new Verifier(), sink);
        Assert.AreNotEqual(CommandStatus.Delivered, noGrant.Status);
        Assert.IsNull(sink.Scope);

        credentials.Write(new CredentialScope(Car.Provider, Car.AccountId, CredentialGrant.Read), "fixture");
        authority.Select(Car.Provider, Car.AccountId, "VIN2");
        var switched = await router.DispatchAsync(request, new Verifier(), sink);
        Assert.AreEqual(CommandStatus.DeniedScope, switched.Status);
        Assert.IsNull(sink.Scope);
    }

    [TestMethod]
    public void ClimateEditRequiresARecentCompleteAndUnchangedVehicleReport()
    {
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var original = new PlanSchedule(ScheduleKind.Climate, "timer", 1, 7, 30,
            Weekdays: [PlanWeekday.Monday, PlanWeekday.Sunday]);
        var data = new PolestarCarData(ClimateSchedules: [original], ClimateObservation: new(now, true));

        Assert.IsTrue(PlanScheduleCommand.IsCurrent(original with { Weekdays = [PlanWeekday.Monday, PlanWeekday.Sunday] }, data, now));
        Assert.IsFalse(PlanScheduleCommand.IsCurrent(original, data with { ClimateObservation = null }, now));
        Assert.IsFalse(PlanScheduleCommand.IsCurrent(original, data with { ClimateObservation = new(now, false) }, now));
        Assert.IsFalse(PlanScheduleCommand.IsCurrent(original, data with { ClimateObservation = new(now.AddMinutes(-15), true) }, now));
        Assert.IsFalse(PlanScheduleCommand.IsCurrent(original, data with { ClimateObservation = new(now.AddSeconds(1), true) }, now));
        Assert.IsFalse(PlanScheduleCommand.IsCurrent(original, data with { ClimateSchedules = [original with { StartMinute = 45 }] }, now));
        Assert.IsFalse(PlanScheduleCommand.IsCurrent(original, data with { ClimateSchedules = [] }, now));
    }

    private sealed class Verifier : IOwnerVerifier
    {
        public Task<bool> VerifyAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class RecordingSink : IProviderCommandSink
    {
        public TripHistoryScope? Scope { get; private set; }
        public CommandCase Command { get; private set; }
        public IReadOnlyDictionary<string, string>? Parameters { get; private set; }

        public bool Supports(CommandCase command, TripHistoryScope scope) =>
            string.Equals(scope.Provider, "polestar", StringComparison.OrdinalIgnoreCase)
            && command == CommandCase.SetClimateTimer;

        public Task<ProviderDelivery> SendAsync(CommandCase command, TripHistoryScope scope,
            IReadOnlyDictionary<string, string> parameters, CredentialGrant grant, CancellationToken cancellationToken)
        {
            Scope = scope;
            Command = command;
            Parameters = parameters;
            return Task.FromResult(new ProviderDelivery(true, "fixture-receipt", null));
        }
    }
}
