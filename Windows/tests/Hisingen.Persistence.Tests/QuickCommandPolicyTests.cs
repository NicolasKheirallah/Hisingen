using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The quick-control choice must not disappear when a reading is null. These vectors pin the
/// normal, non-destructive command for each unknown state; the authority's capability, opt-in,
/// grant and confirmation gates remain the only way any of them is sent.
/// </summary>
[TestClass]
public sealed class QuickCommandPolicyTests
{
    [TestMethod]
    public void UnknownLocksOfferTheNormalLock()
    {
        Assert.AreEqual(CommandCase.Lock, QuickCommandPolicy.Locks(null));
        Assert.AreEqual(CommandCase.Lock, QuickCommandPolicy.Locks(false));
        Assert.AreEqual(CommandCase.Unlock, QuickCommandPolicy.Locks(true));
    }

    [TestMethod]
    public void UnknownClimateAndAirCleaningOfferStart()
    {
        Assert.AreEqual(CommandCase.StartClimate, QuickCommandPolicy.Climate(null));
        Assert.AreEqual(CommandCase.StartClimate, QuickCommandPolicy.Climate(false));
        Assert.AreEqual(CommandCase.StopClimate, QuickCommandPolicy.Climate(true));

        Assert.AreEqual(CommandCase.StartPreCleaning, QuickCommandPolicy.AirCleaning(null));
        Assert.AreEqual(CommandCase.StartPreCleaning, QuickCommandPolicy.AirCleaning(false));
        Assert.AreEqual(CommandCase.StopPreCleaning, QuickCommandPolicy.AirCleaning(true));
    }

    [TestMethod]
    public void UnknownTailgateOffersTheNormalOpenOrUnlock()
    {
        Assert.AreEqual(CommandCase.OpenTailgate,
            QuickCommandPolicy.Tailgate(DomainOpeningState.Unknown, supportsOpenTailgate: true));
        Assert.AreEqual(CommandCase.UnlockTrunk,
            QuickCommandPolicy.Tailgate(DomainOpeningState.Unknown, supportsOpenTailgate: false));
        Assert.AreEqual(CommandCase.OpenTailgate,
            QuickCommandPolicy.Tailgate(DomainOpeningState.Closed, supportsOpenTailgate: true));
        Assert.AreEqual(CommandCase.CloseTailgate,
            QuickCommandPolicy.Tailgate(DomainOpeningState.Open, supportsOpenTailgate: true));
        Assert.AreEqual(CommandCase.CloseTailgate,
            QuickCommandPolicy.Tailgate(DomainOpeningState.Ajar, supportsOpenTailgate: false));
    }

    [TestMethod]
    public void UnknownWindowsCloseRatherThanDisappear()
    {
        Assert.AreEqual(CommandCase.CloseWindows, QuickCommandPolicy.Windows([]));
        Assert.AreEqual(CommandCase.CloseWindows,
            QuickCommandPolicy.Windows([DomainOpeningState.Unknown, DomainOpeningState.Closed]));
        Assert.AreEqual(CommandCase.CloseWindows,
            QuickCommandPolicy.Windows([DomainOpeningState.Open, DomainOpeningState.Closed]));
        Assert.AreEqual(CommandCase.OpenWindows,
            QuickCommandPolicy.Windows([DomainOpeningState.Closed, DomainOpeningState.Closed]));
    }

    [TestMethod]
    public void ChargingOverrideUsesTheReportedOverrideAndDefaultsToChargeNow()
    {
        Assert.AreEqual(CommandCase.StopChargingOverride,
            QuickCommandPolicy.ChargingOverride(
                overrideActive: true, DomainChargerConnection.Disconnected, DomainChargingState.Charging));
        Assert.AreEqual(CommandCase.StartChargingOverride,
            QuickCommandPolicy.ChargingOverride(
                overrideActive: false, DomainChargerConnection.Unknown, DomainChargingState.Unknown));
        Assert.AreEqual(CommandCase.StartChargingOverride,
            QuickCommandPolicy.ChargingOverride(
                overrideActive: false, DomainChargerConnection.Connected, DomainChargingState.Idle));
        Assert.AreEqual(CommandCase.StartChargingOverride,
            QuickCommandPolicy.ChargingOverride(
                overrideActive: false, DomainChargerConnection.Unknown, DomainChargingState.Scheduled));
    }

    [TestMethod]
    public void ChargingOverrideStaysOutOfAmbiguousOrImpossibleCases()
    {
        Assert.IsNull(QuickCommandPolicy.ChargingOverride(
            overrideActive: false, DomainChargerConnection.Disconnected, DomainChargingState.Unknown));
        Assert.IsNull(QuickCommandPolicy.ChargingOverride(
            overrideActive: false, DomainChargerConnection.Fault, DomainChargingState.Unknown));
        Assert.IsNull(QuickCommandPolicy.ChargingOverride(
            overrideActive: false, DomainChargerConnection.Connected, DomainChargingState.Charging));
        Assert.IsNull(QuickCommandPolicy.ChargingOverride(
            overrideActive: false, DomainChargerConnection.Connected, DomainChargingState.Complete));
        Assert.IsNull(QuickCommandPolicy.ChargingOverride(
            overrideActive: false, DomainChargerConnection.Connected, DomainChargingState.Fault));
    }
}
