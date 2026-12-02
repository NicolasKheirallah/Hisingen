using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// Pins the tray priority ladder and the half-open charging-completion dwell. Each test uses
/// plain signals, so no vehicle, timer or shell handle is involved.
/// </summary>
[TestClass]
public sealed class TrayStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset Recently => Now - TimeSpan.FromMinutes(1);

    [TestMethod]
    public void RestingSnapshotUsesNormalGlyphAndKey()
    {
        var status = TrayStatusResolver.Resolve(new TrayStatusInputs(), Now);

        Assert.AreEqual(TrayState.Normal, status.State);
        Assert.AreEqual(TrayGlyphKey.Normal, status.GlyphKey);
        Assert.AreEqual(TrayTooltipKey.Normal, status.TooltipKey);
        Assert.AreEqual(TraySeverity.Normal, status.Severity);
    }

    [TestMethod]
    public void OfflineWinsOverCriticalAlarm()
    {
        var status = TrayStatusResolver.Resolve(new TrayStatusInputs(
            AlarmTriggered: true, RemoteOperationInProgress: true, IsCharging: true, Offline: true), Now);

        Assert.AreEqual(TrayState.Offline, status.State);
        Assert.AreEqual(TrayGlyphKey.Offline, status.GlyphKey);
        Assert.AreEqual(TrayTooltipKey.Offline, status.TooltipKey);
        Assert.AreEqual(TraySeverity.Warning, status.Severity);
    }

    [TestMethod]
    public void OfflineWinsOverChargingFaultAndClimate()
    {
        var status = TrayStatusResolver.Resolve(new TrayStatusInputs(
            ChargingFault: true, ClimateActive: true, PluggedIn: true, Offline: true), Now);

        Assert.AreEqual(TrayState.Offline, status.State);
    }

    [TestMethod]
    public void AlarmWinsOverRemoteOperation()
    {
        var status = TrayStatusResolver.Resolve(new TrayStatusInputs(
            AlarmTriggered: true, RemoteOperationInProgress: true), Now);

        Assert.AreEqual(TrayState.Warning, status.State);
        Assert.AreEqual(TrayGlyphKey.Warning, status.GlyphKey);
        Assert.AreEqual(TraySeverity.Critical, status.Severity);
    }

    [TestMethod]
    public void ChargingFaultWinsOverChargingAndClimate()
    {
        var status = TrayStatusResolver.Resolve(new TrayStatusInputs(
            ChargingFault: true, IsCharging: true, ClimateActive: true), Now);

        Assert.AreEqual(TrayState.Warning, status.State);
        Assert.AreEqual(TrayGlyphKey.Warning, status.GlyphKey);
    }

    [TestMethod]
    public void RemoteOperationWinsOverCharging()
    {
        var status = TrayStatusResolver.Resolve(new TrayStatusInputs(
            RemoteOperationInProgress: true, IsCharging: true, PluggedIn: true), Now);

        Assert.AreEqual(TrayState.RemoteOperation, status.State);
        Assert.AreEqual(TrayGlyphKey.RemoteOperation, status.GlyphKey);
        Assert.AreEqual(TrayTooltipKey.RemoteOperation, status.TooltipKey);
        Assert.AreEqual(TraySeverity.Activity, status.Severity);
    }

    [TestMethod]
    public void RemoteOperationWinsOverClimateAndConnected()
    {
        var status = TrayStatusResolver.Resolve(new TrayStatusInputs(
            RemoteOperationInProgress: true, ClimateActive: true, PluggedIn: true), Now);

        Assert.AreEqual(TrayState.RemoteOperation, status.State);
    }

    [TestMethod]
    public void ChargingWinsOverClimate()
    {
        var status = TrayStatusResolver.Resolve(new TrayStatusInputs(
            IsCharging: true, ClimateActive: true), Now);

        Assert.AreEqual(TrayState.Charging, status.State);
        Assert.AreEqual(TrayGlyphKey.Charging, status.GlyphKey);
    }

    [TestMethod]
    public void ChargingWinsOverConnected()
    {
        var status = TrayStatusResolver.Resolve(new TrayStatusInputs(
            IsCharging: true, PluggedIn: true), Now);

        Assert.AreEqual(TrayState.Charging, status.State);
    }

    [TestMethod]
    public void ChargingSuppressesCompletionAcknowledgement()
    {
        var status = TrayStatusResolver.Resolve(new TrayStatusInputs(
            IsCharging: true, ChargingCompletedAt: Recently), Now);

        Assert.AreEqual(TrayState.Charging, status.State);
        Assert.AreEqual(TrayGlyphKey.Charging, status.GlyphKey);
    }

    [TestMethod]
    public void ChargingCompleteWinsOverClimateAndConnected()
    {
        var status = TrayStatusResolver.Resolve(new TrayStatusInputs(
            ChargingCompletedAt: Recently, ClimateActive: true, PluggedIn: true), Now);

        Assert.AreEqual(TrayState.ChargingComplete, status.State);
        Assert.AreEqual(TrayGlyphKey.ChargingComplete, status.GlyphKey);
        Assert.AreEqual(TrayTooltipKey.ChargingComplete, status.TooltipKey);
        Assert.AreEqual(TraySeverity.Activity, status.Severity);
    }

    [TestMethod]
    public void ClimateWinsOverConnected()
    {
        var status = TrayStatusResolver.Resolve(new TrayStatusInputs(
            ClimateActive: true, PluggedIn: true), Now);

        Assert.AreEqual(TrayState.Climate, status.State);
        Assert.AreEqual(TrayGlyphKey.Climate, status.GlyphKey);
    }

    [TestMethod]
    public void ConnectedWinsOverNormal()
    {
        var status = TrayStatusResolver.Resolve(new TrayStatusInputs(PluggedIn: true), Now);

        Assert.AreEqual(TrayState.Connected, status.State);
        Assert.AreEqual(TrayGlyphKey.Connected, status.GlyphKey);
        Assert.AreEqual(TrayTooltipKey.Connected, status.TooltipKey);
        Assert.AreEqual(TraySeverity.Connected, status.Severity);
    }

    [TestMethod]
    public void CompletionDwellIsInclusiveAtStartAndExclusiveAtExpiry()
    {
        var completedAt = Now - TrayStatusResolver.ChargingCompleteDwell;

        Assert.IsTrue(TrayStatusResolver.IsWithinDwell(completedAt, completedAt));
        Assert.IsTrue(TrayStatusResolver.IsWithinDwell(completedAt, completedAt + TimeSpan.FromTicks(1)));
        Assert.IsTrue(TrayStatusResolver.IsWithinDwell(completedAt, Now - TimeSpan.FromTicks(1)));
        Assert.IsFalse(TrayStatusResolver.IsWithinDwell(completedAt, Now));

        var atBoundary = TrayStatusResolver.Resolve(new TrayStatusInputs(
            PluggedIn: true, ChargingCompletedAt: completedAt), Now);
        Assert.AreEqual(TrayState.Connected, atBoundary.State);

        var justInside = TrayStatusResolver.Resolve(new TrayStatusInputs(
            PluggedIn: true, ChargingCompletedAt: completedAt), Now - TimeSpan.FromTicks(1));
        Assert.AreEqual(TrayState.ChargingComplete, justInside.State);
    }

    [TestMethod]
    public void CompletionDwellIgnoresMissingAndFutureTimestamps()
    {
        Assert.IsFalse(TrayStatusResolver.IsWithinDwell(null, Now));
        Assert.IsFalse(TrayStatusResolver.IsWithinDwell(Now + TimeSpan.FromSeconds(1), Now));

        var future = TrayStatusResolver.Resolve(new TrayStatusInputs(
            ChargingCompletedAt: Now + TimeSpan.FromSeconds(1)), Now);
        Assert.AreEqual(TrayState.Normal, future.State);
    }

    [TestMethod]
    public void CompletionOutsideDwellFallsBackToLowerPriority()
    {
        var status = TrayStatusResolver.Resolve(new TrayStatusInputs(
            ChargingCompletedAt: Now - TrayStatusResolver.ChargingCompleteDwell,
            ClimateActive: true), Now);

        Assert.AreEqual(TrayState.Climate, status.State);
        Assert.AreEqual(TrayGlyphKey.Climate, status.GlyphKey);
    }

    [TestMethod]
    public void ConnectionGlyphsSwitchCollapsesChargingCompletionAndConnected()
    {
        var charging = TrayStatusResolver.Resolve(new TrayStatusInputs(
            IsCharging: true, ConnectionGlyphsEnabled: false), Now);
        var completed = TrayStatusResolver.Resolve(new TrayStatusInputs(
            ChargingCompletedAt: Recently, ConnectionGlyphsEnabled: false), Now);
        var connected = TrayStatusResolver.Resolve(new TrayStatusInputs(
            PluggedIn: true, ConnectionGlyphsEnabled: false), Now);

        Assert.AreEqual(TrayState.Normal, charging.State);
        Assert.AreEqual(TrayState.Normal, completed.State);
        Assert.AreEqual(TrayState.Normal, connected.State);
    }

    [TestMethod]
    public void EveryResolvedStateCarriesStableKeysAndNeverAUserFacingLiteral()
    {
        var cases = new (TrayStatusInputs Inputs, TrayState State, string Glyph, string Tooltip, TraySeverity Severity)[]
        {
            (new TrayStatusInputs(), TrayState.Normal, TrayGlyphKey.Normal, TrayTooltipKey.Normal, TraySeverity.Normal),
            (new TrayStatusInputs(PluggedIn: true), TrayState.Connected, TrayGlyphKey.Connected, TrayTooltipKey.Connected, TraySeverity.Connected),
            (new TrayStatusInputs(ClimateActive: true), TrayState.Climate, TrayGlyphKey.Climate, TrayTooltipKey.Climate, TraySeverity.Activity),
            (new TrayStatusInputs(IsCharging: true), TrayState.Charging, TrayGlyphKey.Charging, TrayTooltipKey.Charging, TraySeverity.Activity),
            (new TrayStatusInputs(ChargingCompletedAt: Recently), TrayState.ChargingComplete, TrayGlyphKey.ChargingComplete, TrayTooltipKey.ChargingComplete, TraySeverity.Activity),
            (new TrayStatusInputs(RemoteOperationInProgress: true), TrayState.RemoteOperation, TrayGlyphKey.RemoteOperation, TrayTooltipKey.RemoteOperation, TraySeverity.Activity),
            (new TrayStatusInputs(AlarmTriggered: true), TrayState.Warning, TrayGlyphKey.Warning, TrayTooltipKey.Warning, TraySeverity.Critical),
            (new TrayStatusInputs(Offline: true), TrayState.Offline, TrayGlyphKey.Offline, TrayTooltipKey.Offline, TraySeverity.Warning)
        };

        foreach (var (inputs, state, glyph, tooltip, severity) in cases)
        {
            var status = TrayStatusResolver.Resolve(inputs, Now);
            Assert.AreEqual(state, status.State, state.ToString());
            Assert.AreEqual(glyph, status.GlyphKey, state.ToString());
            Assert.AreEqual(tooltip, status.TooltipKey, state.ToString());
            Assert.AreEqual(severity, status.Severity, state.ToString());
            Assert.IsTrue(status.TooltipKey.StartsWith("TrayTooltip.", StringComparison.Ordinal));
            Assert.IsFalse(status.GlyphKey.Any(char.IsWhiteSpace));
            Assert.IsFalse(status.TooltipKey.Any(char.IsWhiteSpace));
        }
    }
}
