using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// A re-evaluation without new signals (window activation, show, hide) must keep the reported
/// state; only a real charging-to-idle report may start the completion dwell.
/// </summary>
[TestClass]
public sealed class TrayStatusTrackerTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void ReevaluationKeepsChargingGlyph()
    {
        var tracker = new TrayStatusTracker();
        tracker.Update(new TrayStatusInputs(IsCharging: true, PluggedIn: true), Now);

        var status = tracker.Current(Now + TimeSpan.FromSeconds(5));

        Assert.AreEqual(TrayState.Charging, status.State);
    }

    [TestMethod]
    public void ReevaluationKeepsClimateAndWarning()
    {
        var tracker = new TrayStatusTracker();
        tracker.Update(new TrayStatusInputs(ClimateActive: true), Now);
        Assert.AreEqual(TrayState.Climate, tracker.Current(Now).State);

        tracker.Update(new TrayStatusInputs(AlarmTriggered: true), Now);
        Assert.AreEqual(TrayState.Warning, tracker.Current(Now).State);
    }

    [TestMethod]
    public void ReportedStopStartsDwellThatExpires()
    {
        var tracker = new TrayStatusTracker();
        tracker.Update(new TrayStatusInputs(IsCharging: true), Now);

        var stopped = tracker.Update(new TrayStatusInputs(PluggedIn: true), Now);
        Assert.AreEqual(TrayState.ChargingComplete, stopped.State);

        var later = tracker.Current(Now + TrayStatusResolver.ChargingCompleteDwell);
        Assert.AreEqual(TrayState.Connected, later.State);
    }

    [TestMethod]
    public void ChargingWithoutLivePowerShowsNoBoltAndNoCompletion()
    {
        var reported = new TrayStatusInputs(IsCharging: true, PluggedIn: true);
        var tracker = new TrayStatusTracker();

        var never = tracker.Update(reported.RequireLiveCharging(false), Now);
        Assert.AreEqual(TrayState.Connected, never.State);

        tracker.Update(reported.RequireLiveCharging(true), Now);
        var lost = tracker.Update(reported.RequireLiveCharging(false), Now);
        Assert.AreEqual(TrayState.Connected, lost.State);

        var stopped = tracker.Update(new TrayStatusInputs(PluggedIn: true), Now);
        Assert.AreEqual(TrayState.ChargingComplete, stopped.State);
    }

    [TestMethod]
    public void VehicleSwitchAndOutageInvalidateChargingHistory()
    {
        var tracker = new TrayStatusTracker();
        var charging = new TrayStatusInputs(IsCharging: true);
        var connected = new TrayStatusInputs(PluggedIn: true);
        tracker.Update(charging, Now, "first");
        Assert.AreEqual(TrayState.Connected, tracker.Update(connected, Now, "second").State);

        tracker.Update(charging, Now, "second");
        tracker.Update(charging with { Offline = true }, Now, "second");
        Assert.AreEqual(TrayState.Connected, tracker.Update(connected, Now, "second").State);
        Assert.IsNull(tracker.NextChange(Now));
    }

    [TestMethod]
    public void WakesForCommandAndChargeCompletionExpiry()
    {
        var tracker = new TrayStatusTracker();
        var commandExpiry = Now.AddMinutes(1);
        var chargeExpiry = Now + TrayStatusResolver.ChargingCompleteDwell;
        tracker.Update(new TrayStatusInputs(IsCharging: true), Now);
        tracker.Update(new TrayStatusInputs(PluggedIn: true, RemoteOperationUntil: commandExpiry), Now);

        Assert.AreEqual(TrayState.RemoteOperation, tracker.Current(Now).State);
        Assert.AreEqual(commandExpiry, tracker.NextChange(Now));
        Assert.AreEqual(TrayState.ChargingComplete, tracker.Current(commandExpiry).State);
        Assert.AreEqual(chargeExpiry, tracker.NextChange(commandExpiry));
        Assert.AreEqual(TrayState.Connected, tracker.Current(chargeExpiry).State);
        Assert.IsNull(tracker.NextChange(chargeExpiry));
    }

    [TestMethod]
    public void NoSignalsYetResolvesToRest()
    {
        Assert.AreEqual(TrayState.Normal, new TrayStatusTracker().Current(Now).State);
    }
}
