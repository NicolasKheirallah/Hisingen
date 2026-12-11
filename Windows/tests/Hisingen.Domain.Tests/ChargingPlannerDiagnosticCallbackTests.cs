using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// A faulted planner pass reports through the host's diagnostic hook, still surfaces its
/// original fault, and releases the single-flight guard — and a host that never implements
/// the hook (the default interface method) is unchanged.
/// </summary>
[TestClass]
public sealed class ChargingPlannerDiagnosticCallbackTests
{
    private static readonly DateTimeOffset Now = new(2026, 2, 10, 3, 30, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task AFaultedPassReportsToTheHostAndStillThrows()
    {
        var host = new FaultingHost(throwInReport: false);
        var controller = new ChargingPlannerController(host, new MemoryStore(), () => Now);

        var fault = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => controller.EvaluateAsync());

        Assert.AreEqual("Simulated planner fault.", fault.Message);
        Assert.AreEqual(1, host.Reports.Count);
        Assert.AreSame(fault, host.Reports[0]);
        Assert.IsFalse(controller.IsEvaluating);
    }

    [TestMethod]
    public async Task AThrowingDiagnosticSinkDoesNotReplaceTheFault()
    {
        var host = new FaultingHost(throwInReport: true);
        var controller = new ChargingPlannerController(host, new MemoryStore(), () => Now);

        var fault = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => controller.EvaluateAsync());

        Assert.AreEqual("Simulated planner fault.", fault.Message);
        Assert.IsFalse(controller.IsEvaluating);
    }

    [TestMethod]
    public async Task AHostWithoutTheHookKeepsTheDefaultNoOpBehavior()
    {
        var host = new OmittingHost();
        var controller = new ChargingPlannerController(host, new MemoryStore(), () => Now);

        var fault = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => controller.EvaluateAsync());

        Assert.AreEqual("Simulated planner fault.", fault.Message);
        Assert.IsFalse(controller.IsEvaluating);
    }

    private abstract class HostBase : IChargingPlannerHost
    {
        public bool Available => throw new InvalidOperationException("Simulated planner fault.");
        public bool NotificationsEnabled => false;
        public bool WindowNoticeEnabled => false;
        public bool PricesNoticeEnabled => false;
        public bool AutoStartEnabled => false;
        public bool KeepAwakeEnabled => false;
        public int LeadMinutes => 15;
        public TimeZoneInfo HomeZone => TimeZoneInfo.Utc;
        public string PriceZoneKey => "SE3";
        public string Currency => "SEK";
        public string? TargetVin => null;
        public IReadOnlyList<string> ActiveVins => [];
        public IReadOnlyList<PlannerPriceSlot> Prices => [];
        public DateTimeOffset? PricesFetchedAt => null;
        public double ChargerPowerKw => 10;
        public double? UsableBatteryCapacityKwh => null;
        public TimeSpan PriceGranularity => TimeSpan.FromHours(1);

        public PlannerVehicleReading? Vehicle(string? vin) => null;
        public bool HomeAssistantOwns(string vin) => false;

        public Task<PlannerSendOutcome> StartChargingAsync(string vin, CancellationToken cancellationToken) =>
            Task.FromResult(PlannerSendOutcome.Deferred);

        public Task<PlannerSendOutcome> StopChargingAsync(string vin, CancellationToken cancellationToken) =>
            Task.FromResult(PlannerSendOutcome.Deferred);

        public void Publish(PlannerNotice notice)
        {
        }

        public void UpdateKeepAwake(PlannerWindow? window, bool hold)
        {
        }
    }

    // Re-declaring the interface is what makes this derived host's ReportDiagnostic the
    // interface implementation instead of the default interface method inherited via HostBase.
    private sealed class FaultingHost(bool throwInReport) : HostBase, IChargingPlannerHost
    {
        public List<Exception> Reports { get; } = [];

        public void ReportDiagnostic(Exception exception)
        {
            Reports.Add(exception);
            if (throwInReport)
            {
                throw new InvalidOperationException("Diagnostic sink failed.");
            }
        }
    }

    private sealed class OmittingHost : HostBase
    {
    }

    private sealed class MemoryStore : IChargingPlannerStateStore
    {
        public PlannerWindow? CommittedWindow(string vin) => null;
        public void SetCommittedWindow(string vin, PlannerWindow? window)
        {
        }

        public DateTimeOffset? NotifiedWindowEnd(string vin) => null;
        public void SetNotifiedWindowEnd(string vin, DateTimeOffset? windowEnd)
        {
        }

        public int? PricesNotifiedDay(string zone) => null;
        public void SetPricesNotifiedDay(string zone, int day)
        {
        }
    }
}
