using System;
using System.Collections.Generic;
using System.Linq;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// Live-defect vectors for the Now page: every catalogued quick control draws (blocked ones
/// with a reason, never silently absent), openings verdicts never read unknown as closed, and
/// parking-address sharing honours redaction before consent.
/// </summary>
[TestClass]
public sealed class NowCatalogVisibilityTests
{
    private static HashSet<NowFeatureFlag> Features(params NowFeatureFlag[] flags) => new(flags);

    private static HashSet<NowFeatureFlag> EveryFeature() => new(Enum.GetValues<NowFeatureFlag>());

    private static HashSet<NowCapability> Capabilities(params NowCapability[] values) => new(values);

    private static HashSet<NowCapability> EveryCapability() => new(Enum.GetValues<NowCapability>());

    // Quick-control catalog visibility

    [TestMethod]
    public void CatalogShowsEveryControlWhenRemoteFeaturesAreOff()
    {
        var catalog = NowQuickControls.Catalog(
            NowQuickControls.All, Features(), hasElectricRange: true,
            Capabilities(), supportsTrunkControl: false);

        Assert.AreEqual(NowQuickControls.All.Count, catalog.Count);
        CollectionAssert.AreEqual(NowQuickControls.All.ToArray(), catalog.Select(e => e.Control).ToArray());

        var available = catalog.Where(e => e.Availability == NowQuickControlAvailability.Available)
            .Select(e => e.Control).ToArray();
        CollectionAssert.AreEqual(
            new[] { NowQuickControl.Locks, NowQuickControl.Climate, NowQuickControl.Charging },
            available);

        // State exceptions draw as readings; the command families say they are switched off.
        foreach (var control in new[]
                 {
                     NowQuickControl.ChargeLimit, NowQuickControl.CurrentLimit,
                     NowQuickControl.AirCleaning, NowQuickControl.Windows,
                     NowQuickControl.Locate, NowQuickControl.Tailgate
                 })
        {
            Assert.AreEqual(NowQuickControlAvailability.FeatureOff,
                catalog.Single(e => e.Control == control).Availability, control.ToString());
        }
    }

    [TestMethod]
    public void CatalogNamesTheMissingCapabilityPerControl()
    {
        var catalog = NowQuickControls.Catalog(
            NowQuickControls.All, EveryFeature(), hasElectricRange: true,
            Capabilities(NowCapability.ChargeTarget), supportsTrunkControl: false);

        Assert.AreEqual(NowQuickControlAvailability.Available,
            catalog.Single(e => e.Control == NowQuickControl.ChargeLimit).Availability);
        foreach (var control in new[]
                 {
                     NowQuickControl.CurrentLimit, NowQuickControl.AirCleaning,
                     NowQuickControl.Windows, NowQuickControl.Locate, NowQuickControl.Tailgate
                 })
        {
            var entry = catalog.Single(e => e.Control == control);
            Assert.AreEqual(NowQuickControlAvailability.UnsupportedCapability, entry.Availability,
                control.ToString());
            Assert.IsFalse(entry.IsApplicable, control.ToString());
        }
    }

    [TestMethod]
    public void CatalogKeepsChosenOrderFirstAndMarksUnchosenControls()
    {
        var catalog = NowQuickControls.Catalog(
            new[] { NowQuickControl.Windows, NowQuickControl.Locks },
            EveryFeature(), hasElectricRange: true,
            Capabilities(NowCapability.Windows), supportsTrunkControl: true);

        CollectionAssert.AreEqual(
            new[]
            {
                NowQuickControl.Windows, NowQuickControl.Locks, NowQuickControl.Climate,
                NowQuickControl.Charging, NowQuickControl.ChargeLimit, NowQuickControl.CurrentLimit,
                NowQuickControl.AirCleaning, NowQuickControl.Locate, NowQuickControl.Tailgate
            },
            catalog.Select(e => e.Control).ToArray());

        var windows = catalog[0];
        Assert.IsTrue(windows.IsChosen && windows.IsApplicable);
        Assert.AreEqual(NowQuickControlAvailability.Available, windows.Availability);

        // Applicable but not chosen: visible, disabled with the not-chosen reason, never executable.
        var climate = catalog.Single(e => e.Control == NowQuickControl.Climate);
        Assert.IsFalse(climate.IsChosen);
        Assert.IsTrue(climate.IsApplicable);
        Assert.AreEqual(NowQuickControlAvailability.NotChosen, climate.Availability);
    }

    [TestMethod]
    public void CatalogMarksElectricOnlyControlsUnsupportedOnCombustionCars()
    {
        var catalog = NowQuickControls.Catalog(
            NowQuickControls.All, EveryFeature(), hasElectricRange: false,
            EveryCapability(), supportsTrunkControl: true);

        foreach (var control in new[]
                 {
                     NowQuickControl.Charging, NowQuickControl.ChargeLimit, NowQuickControl.CurrentLimit
                 })
        {
            Assert.AreEqual(NowQuickControlAvailability.NotSupported,
                catalog.Single(e => e.Control == control).Availability, control.ToString());
        }

        Assert.AreEqual(NowQuickControlAvailability.Available,
            catalog.Single(e => e.Control == NowQuickControl.Windows).Availability);
    }

    [TestMethod]
    public void CatalogAvailableSetMatchesApplicableForEveryScenario()
    {
        var scenarios = new[]
        {
            (Features(), true, Capabilities(), false),
            (EveryFeature(), true, EveryCapability(), true),
            (Features(NowFeatureFlag.RemoteWindows, NowFeatureFlag.RemoteCharging), true,
                Capabilities(NowCapability.Windows, NowCapability.ChargeTarget), false),
            (EveryFeature(), false, EveryCapability(), true)
        };

        foreach (var (features, electric, capabilities, trunk) in scenarios)
        {
            var catalog = NowQuickControls.Catalog(
                NowQuickControls.All, features, electric, capabilities, trunk);
            var available = catalog
                .Where(e => e.Availability == NowQuickControlAvailability.Available)
                .Select(e => e.Control).ToHashSet();
            var applicable = NowQuickControls.Applicable(
                NowQuickControls.All, features, electric, capabilities, trunk).ToHashSet();

            CollectionAssert.AreEquivalent(applicable.ToArray(), available.ToArray());
            Assert.AreEqual(NowQuickControls.All.Count, catalog.Count);
        }
    }

    [TestMethod]
    public void CatalogWithAnExplicitlyEmptyChoiceDrawsNothingExecutable()
    {
        var catalog = NowQuickControls.Catalog(
            Array.Empty<NowQuickControl>(), EveryFeature(), hasElectricRange: true,
            EveryCapability(), supportsTrunkControl: true);

        Assert.AreEqual(NowQuickControls.All.Count, catalog.Count);
        Assert.IsTrue(catalog.All(e => e.Availability == NowQuickControlAvailability.NotChosen));
    }

    // Openings verdicts

    [TestMethod]
    public void OpeningsVerdictNeverReadsUnknownAsClosed()
    {
        var allUnknown = NowOpeningsPresentation.Summarize(
            Enumerable.Repeat(DomainOpeningState.Unknown, 12), locked: true);
        Assert.AreEqual(NowOpeningsVerdict.NotReported, allUnknown.Verdict);

        var empty = NowOpeningsPresentation.Summarize(
            Array.Empty<DomainOpeningState>(), locked: true);
        Assert.AreEqual(NowOpeningsVerdict.NotReported, empty.Verdict);
    }

    [TestMethod]
    public void OpeningsVerdictDistinguishesPartialAllClosedAndLocked()
    {
        var partial = NowOpeningsPresentation.Summarize(
            new[]
            {
                DomainOpeningState.Closed, DomainOpeningState.Closed,
                DomainOpeningState.Unknown, DomainOpeningState.Unknown
            }, locked: true);
        Assert.AreEqual(NowOpeningsVerdict.PartiallyReported, partial.Verdict);
        Assert.AreEqual(2, partial.ClosedCount);
        Assert.AreEqual(2, partial.UnknownCount);

        var locked = NowOpeningsPresentation.Summarize(
            new[] { DomainOpeningState.Closed, DomainOpeningState.Closed }, locked: true);
        Assert.AreEqual(NowOpeningsVerdict.AllClosedLocked, locked.Verdict);

        var unlocked = NowOpeningsPresentation.Summarize(
            new[] { DomainOpeningState.Closed }, locked: false);
        Assert.AreEqual(NowOpeningsVerdict.AllClosed, unlocked.Verdict);

        var lockUnknown = NowOpeningsPresentation.Summarize(
            new[] { DomainOpeningState.Closed }, locked: null);
        Assert.AreEqual(NowOpeningsVerdict.AllClosed, lockUnknown.Verdict);
    }

    [TestMethod]
    public void OpeningsVerdictCountsOpenAndAjarFromTheEnum()
    {
        var summary = NowOpeningsPresentation.Summarize(
            new[]
            {
                DomainOpeningState.Open, DomainOpeningState.Ajar,
                DomainOpeningState.Closed, DomainOpeningState.Unknown
            }, locked: false);

        Assert.AreEqual(NowOpeningsVerdict.Open, summary.Verdict);
        Assert.AreEqual(2, summary.OpenCount);
        Assert.AreEqual(1, summary.ClosedCount);
        Assert.AreEqual(1, summary.UnknownCount);
        Assert.IsTrue(NowOpeningsPresentation.IsOpen(DomainOpeningState.Open));
        Assert.IsTrue(NowOpeningsPresentation.IsOpen(DomainOpeningState.Ajar));
        Assert.IsFalse(NowOpeningsPresentation.IsOpen(DomainOpeningState.Closed));
        Assert.IsFalse(NowOpeningsPresentation.IsOpen(DomainOpeningState.Unknown));
    }

    // Parking-location privacy

    [TestMethod]
    public void ParkingAddressSharingRequiresConsentAndFeatureAndNoRedaction()
    {
        Assert.IsTrue(NowLocationPrivacy.CanShareAddress(
            redactionEnabled: false, locationSharingConsent: true, vehicleLocationFeatureEnabled: true));
        Assert.IsFalse(NowLocationPrivacy.CanShareAddress(
            redactionEnabled: true, locationSharingConsent: true, vehicleLocationFeatureEnabled: true));
        Assert.IsFalse(NowLocationPrivacy.CanShareAddress(
            redactionEnabled: false, locationSharingConsent: false, vehicleLocationFeatureEnabled: true));
        Assert.IsFalse(NowLocationPrivacy.CanShareAddress(
            redactionEnabled: false, locationSharingConsent: true, vehicleLocationFeatureEnabled: false));
    }

    [TestMethod]
    public void ParkingLocationRoundingRejectsMissingNullIslandAndOutOfRange()
    {
        var rounded = NowLocationPrivacy.RoundedLocation(57.123456789, 18.987654321);
        Assert.IsNotNull(rounded);
        Assert.AreEqual(57.12346, rounded!.Value.Latitude, 1e-9);
        Assert.AreEqual(18.98765, rounded.Value.Longitude, 1e-9);

        Assert.IsNull(NowLocationPrivacy.RoundedLocation(null, 18.0));
        Assert.IsNull(NowLocationPrivacy.RoundedLocation(57.0, null));
        Assert.IsNull(NowLocationPrivacy.RoundedLocation(0, 0));
        Assert.IsNull(NowLocationPrivacy.RoundedLocation(91, 18.0));
        Assert.IsNull(NowLocationPrivacy.RoundedLocation(57.0, -181));
        Assert.IsNull(NowLocationPrivacy.RoundedLocation(double.NaN, 18.0));
        Assert.IsNull(NowLocationPrivacy.RoundedLocation(57.0, double.PositiveInfinity));
    }

    [TestMethod]
    public void ParkingCacheBucketAbsorbsOrdinaryGpsJitter()
    {
        // Two readings at the same parked spot jitter inside one 4dp bucket.
        Assert.AreEqual(
            NowLocationPrivacy.CacheBucket(57.12341, 18.98761),
            NowLocationPrivacy.CacheBucket(57.12344, 18.98764));
        // A spot across the bucket boundary is a different cache entry.
        Assert.AreNotEqual(
            NowLocationPrivacy.CacheBucket(57.12344, 18.98764),
            NowLocationPrivacy.CacheBucket(57.12346, 18.98766));
    }

    [TestMethod]
    public void ParkingFailureBackoffExpiresSoALookupCanRetry()
    {
        var checkedAt = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        Assert.IsTrue(NowLocationPrivacy.FailureActive(checkedAt, checkedAt));
        Assert.IsTrue(NowLocationPrivacy.FailureActive(
            checkedAt, checkedAt + NowLocationPrivacy.FailureRetryInterval - TimeSpan.FromMinutes(1)));
        Assert.IsFalse(NowLocationPrivacy.FailureActive(
            checkedAt, checkedAt + NowLocationPrivacy.FailureRetryInterval));
        Assert.IsFalse(NowLocationPrivacy.FailureActive(
            checkedAt, checkedAt + TimeSpan.FromHours(2)));
    }

    [TestMethod]
    public void OpeningsSummaryOverEveryPanelKeepsUnknownCounted()
    {
        // The producer passes every panel: 8 reported closed, 4 the provider never reports.
        var states = Enumerable.Repeat(DomainOpeningState.Closed, 8)
            .Concat(Enumerable.Repeat(DomainOpeningState.Unknown, 4));
        var summary = NowOpeningsPresentation.Summarize(states, locked: true);

        Assert.AreEqual(NowOpeningsVerdict.PartiallyReported, summary.Verdict);
        Assert.AreEqual(8, summary.ReportedCount);
        Assert.AreEqual(4, summary.UnknownCount);
    }

    [TestMethod]
    public void LimitAutomationIgnoresOutOfRangeRequests()
    {
        var range = new IntegerRange(20, 100);

        Assert.AreEqual(50, NowLimitAutomation.Requested(50.4, range));
        Assert.AreEqual(20, NowLimitAutomation.Requested(20, range));
        Assert.AreEqual(100, NowLimitAutomation.Requested(100, range));
        Assert.AreEqual(20, NowLimitAutomation.Requested(19.9, range));
        Assert.IsNull(NowLimitAutomation.Requested(19.4, range));
        Assert.IsNull(NowLimitAutomation.Requested(100.6, range));
        Assert.IsNull(NowLimitAutomation.Requested(double.NaN, range));
        Assert.IsNull(NowLimitAutomation.Requested(double.PositiveInfinity, range));
    }
}
