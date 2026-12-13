using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Compact-panel regressions: the panel draws the same full nine-control catalog Now
/// draws (blocked cards visible with their reason, never silently absent), and Now/Plan/
/// Log/Car switch content in place — only Settings/custom tabs (and explicit Open
/// affordances) delegate to the main window with their destination key intact.
/// </summary>
[TestClass]
public sealed class CompactPanelCatalogTests
{
    private static NowVehicleSnapshot Snapshot(
        IReadOnlyList<NowQuickControl>? chosen = null,
        IReadOnlySet<NowFeatureFlag>? features = null,
        IReadOnlySet<NowCapability>? capabilities = null,
        bool electric = true,
        bool trunk = false,
        bool hasVehicle = true) =>
        new(
            new NowPlacementContext(
                hasVehicle
                    ? new NowVehicleContext(
                        true,
                        electric ? VehiclePowertrain.BatteryElectric : VehiclePowertrain.Combustion)
                    : null,
                default),
            EnabledFeatures: features,
            ChosenControls: chosen,
            Capabilities: capabilities,
            SupportsTrunkControl: trunk);

    private static HashSet<NowFeatureFlag> EveryFeature() => new(Enum.GetValues<NowFeatureFlag>());

    private static HashSet<NowCapability> EveryCapability() => new(Enum.GetValues<NowCapability>());

    // Catalog completeness at the compact seam

    [TestMethod]
    public void CompactCatalogWithoutSnapshotStillListsEveryControl()
    {
        var catalog = CompactPanelWindow.CompactCatalogFor(null);

        Assert.AreEqual(NowQuickControls.All.Count, catalog.Count);
        CollectionAssert.AreEquivalent(
            NowQuickControls.All.ToArray(), catalog.Select(e => e.Control).ToArray());
    }

    [TestMethod]
    public void CompactCatalogDrawsAllNineChosenFirstNotJustApplicableThree()
    {
        // The live defect: with no capabilities reported, Applicable kept only
        // Locks/Climate/Charging. The compact panel must draw all nine, disabled.
        var catalog = CompactPanelWindow.CompactCatalogFor(Snapshot(
            chosen: NowQuickControls.Defaults,
            features: EveryFeature(),
            capabilities: new HashSet<NowCapability>()));

        Assert.AreEqual(NowQuickControls.All.Count, catalog.Count);
        CollectionAssert.AreEqual(
            new[]
            {
                NowQuickControl.Locks, NowQuickControl.Climate, NowQuickControl.Charging,
                NowQuickControl.ChargeLimit, NowQuickControl.CurrentLimit,
                NowQuickControl.AirCleaning, NowQuickControl.Windows,
                NowQuickControl.Locate, NowQuickControl.Tailgate
            },
            catalog.Select(e => e.Control).ToArray());
        Assert.AreEqual(NowQuickControlAvailability.Available,
            catalog.Single(e => e.Control == NowQuickControl.Locks).Availability);
        // Unchosen controls draw as NotChosen (never executable) even though the car
        // also lacks their capabilities; chosen-but-unsupported names that gate instead.
        foreach (var control in new[]
                 {
                     NowQuickControl.ChargeLimit, NowQuickControl.CurrentLimit,
                     NowQuickControl.AirCleaning, NowQuickControl.Windows,
                     NowQuickControl.Locate, NowQuickControl.Tailgate
                 })
        {
            Assert.AreEqual(NowQuickControlAvailability.NotChosen,
                catalog.Single(e => e.Control == control).Availability, control.ToString());
        }

        var chosenUnsupported = CompactPanelWindow.CompactCatalogFor(Snapshot(
            chosen: new[] { NowQuickControl.Windows },
            features: EveryFeature(),
            capabilities: new HashSet<NowCapability>()));
        Assert.AreEqual(NowQuickControlAvailability.UnsupportedCapability,
            chosenUnsupported.Single(e => e.Control == NowQuickControl.Windows).Availability);
    }

    [TestMethod]
    public void CompactCatalogKeepsReaderOrderAndMarksUnchosenControls()
    {
        var catalog = CompactPanelWindow.CompactCatalogFor(Snapshot(
            chosen: new[] { NowQuickControl.Windows, NowQuickControl.Locks },
            features: EveryFeature(),
            capabilities: EveryCapability(),
            trunk: true));

        Assert.AreEqual(NowQuickControls.All.Count, catalog.Count);
        Assert.AreEqual(NowQuickControl.Windows, catalog[0].Control);
        Assert.AreEqual(NowQuickControl.Locks, catalog[1].Control);
        var climate = catalog.Single(e => e.Control == NowQuickControl.Climate);
        Assert.IsFalse(climate.IsChosen);
        Assert.AreEqual(NowQuickControlAvailability.NotChosen, climate.Availability);
    }

    [TestMethod]
    public void CompactCatalogWithEmptyChoiceDrawsNineNoneExecutable()
    {
        var catalog = CompactPanelWindow.CompactCatalogFor(Snapshot(
            chosen: Array.Empty<NowQuickControl>(),
            features: EveryFeature(),
            capabilities: EveryCapability(),
            trunk: true));

        Assert.AreEqual(NowQuickControls.All.Count, catalog.Count);
        Assert.IsTrue(catalog.All(e => e.Availability == NowQuickControlAvailability.NotChosen));
    }

    [TestMethod]
    public void CompactCatalogNamesFeatureOffAndUnsupportedElectricControls()
    {
        var featuresOff = CompactPanelWindow.CompactCatalogFor(Snapshot(
            chosen: NowQuickControls.All,
            features: new HashSet<NowFeatureFlag>(),
            capabilities: EveryCapability(),
            trunk: true));
        Assert.AreEqual(NowQuickControlAvailability.FeatureOff,
            featuresOff.Single(e => e.Control == NowQuickControl.Windows).Availability);
        Assert.AreEqual(NowQuickControlAvailability.Available,
            featuresOff.Single(e => e.Control == NowQuickControl.Locks).Availability);

        var combustion = CompactPanelWindow.CompactCatalogFor(Snapshot(
            chosen: NowQuickControls.All,
            features: EveryFeature(),
            capabilities: EveryCapability(),
            electric: false,
            trunk: true));
        Assert.AreEqual(NowQuickControlAvailability.NotSupported,
            combustion.Single(e => e.Control == NowQuickControl.Charging).Availability);
    }

    // Blocked reason for every availability class

    private static NowQuickControlCatalogEntry Entry(
        NowQuickControl control,
        NowQuickControlAvailability availability,
        bool chosen = true,
        bool applicable = true) =>
        new(control, chosen, applicable, availability);

    private static string? Reason(
        NowQuickControlCatalogEntry entry,
        string? detailReason = null,
        bool hasSnapshot = true,
        bool isSignedIn = true,
        bool commandsBusy = false,
        string? discoveryError = null,
        bool chargingActivelyCharging = false,
        bool needsFreshReading = false,
        bool featureEnabled = true,
        bool hasReportedVehicle = true) =>
        CompactPanelWindow.CompactBlockReasonFor(
            entry, detailReason, hasSnapshot, isSignedIn, commandsBusy, discoveryError,
            chargingActivelyCharging, needsFreshReading, featureEnabled, hasReportedVehicle);

    [TestMethod]
    public void CompactBlockReasonNamesEveryCatalogGate()
    {
        StringAssert.Contains(
            Reason(Entry(NowQuickControl.Climate, NowQuickControlAvailability.NotChosen)),
            "Not in your chosen controls");
        StringAssert.Contains(
            Reason(Entry(NowQuickControl.Windows, NowQuickControlAvailability.FeatureOff)),
            "Switched off in Settings");
        StringAssert.Contains(
            Reason(Entry(
                NowQuickControl.Windows, NowQuickControlAvailability.UnsupportedCapability,
                applicable: false),
                hasReportedVehicle: false),
            "Not reported by the car");
        StringAssert.Contains(
            Reason(Entry(
                NowQuickControl.Windows, NowQuickControlAvailability.UnsupportedCapability,
                applicable: false)),
            "Not supported by this car");
        StringAssert.Contains(
            Reason(Entry(
                NowQuickControl.Charging, NowQuickControlAvailability.NotSupported,
                applicable: false)),
            "Not supported by this car");
        StringAssert.Contains(
            Reason(
                Entry(NowQuickControl.Locks, NowQuickControlAvailability.Available),
                isSignedIn: false),
            "Sign in to use this control");
    }

    [TestMethod]
    public void CompactBlockReasonSynthesizesAvailableNoIntentGatesInNowOrder()
    {
        var available = Entry(NowQuickControl.Locks, NowQuickControlAvailability.Available);

        StringAssert.Contains(Reason(available, commandsBusy: true), "still pending");
        Assert.AreEqual("capability check failed",
            Reason(available, discoveryError: "capability check failed"));
        StringAssert.Contains(
            Reason(
                Entry(NowQuickControl.Charging, NowQuickControlAvailability.Available),
                chargingActivelyCharging: true),
            "car's schedule");
        StringAssert.Contains(
            Reason(available, needsFreshReading: true), "Refresh the car");
        Assert.AreEqual("Remote controls are not turned on",
            Reason(available, detailReason: "Remote controls are not turned on"));
        StringAssert.Contains(
            Reason(available, featureEnabled: false), "Switched off in Settings");
        StringAssert.Contains(
            Reason(available), "Check remote command authorization");
    }

    [TestMethod]
    public void CompactBlockReasonWithoutSnapshotKeepsOnlyProducerReason()
    {
        var available = Entry(NowQuickControl.Locks, NowQuickControlAvailability.Available);
        Assert.AreEqual("producer gate", Reason(
            available, detailReason: "producer gate", hasSnapshot: false, isSignedIn: false));
        Assert.IsNull(Reason(available, hasSnapshot: false));
    }

    // Tab routing at the controller seam

    [TestMethod]
    public void NowPlanLogCarSwitchInPlaceSettingsAndCustomDelegate()
    {
        foreach (var builtIn in new[]
                 {
                     BuiltInTab.Vehicle, BuiltInTab.Controls, BuiltInTab.History, BuiltInTab.Info
                 })
        {
            Assert.IsTrue(
                CompactPanelController.SwitchesInPlaceTab(builtIn), builtIn.ToString());
        }

        Assert.IsFalse(CompactPanelController.SwitchesInPlaceTab(BuiltInTab.Settings));
        Assert.IsFalse(CompactPanelController.SwitchesInPlaceTab(null));
    }

    [TestMethod]
    public void CompactContentKindFollowsTheBuiltInTab()
    {
        Assert.AreEqual(CompactTabContent.Now, CompactPanelWindow.ContentFor(BuiltInTab.Vehicle));
        Assert.AreEqual(CompactTabContent.Plan, CompactPanelWindow.ContentFor(BuiltInTab.Controls));
        Assert.AreEqual(CompactTabContent.Log, CompactPanelWindow.ContentFor(BuiltInTab.History));
        Assert.AreEqual(CompactTabContent.Car, CompactPanelWindow.ContentFor(BuiltInTab.Info));
        Assert.AreEqual(CompactTabContent.Now, CompactPanelWindow.ContentFor(BuiltInTab.Settings));
        Assert.AreEqual(CompactTabContent.Now, CompactPanelWindow.ContentFor(null));
    }

    [TestMethod]
    public void PerTabModelsCarryTheirTabData()
    {
        var data = new CompactTabData(
            Plan: new CompactPlanData(
                new[] { new CompactTabLine("Charge target", "80 %") }, "Window 22:00–23:00", IsLastKnown: true),
            Log: new CompactLogData(
                "Last 30 days", "120.0 kWh", "240.00 kr",
                new[] { new CompactLogSessionRow("1 Dec 18:00", "42.0 kWh", "84.00 kr") },
                "Battery health 91%", IsLastKnown: true),
            Car: new CompactCarData(new[] { new CompactTabLine("Battery", "66 %") }));

        Assert.AreEqual("80 %", data.Plan!.Lines[0].Value);
        Assert.IsTrue(data.Plan.IsLastKnown);
        Assert.AreEqual("120.0 kWh", data.Log!.EnergyText);
        Assert.AreEqual("42.0 kWh", data.Log.Sessions[0].EnergyText);
        Assert.AreEqual("66 %", data.Car!.Lines[0].Value);

        var empty = new CompactTabData();
        Assert.IsNull(empty.Plan);
        Assert.IsNull(empty.Log);
        Assert.IsNull(empty.Car);
    }

    [TestMethod]
    public void DelegatedTabKeyPreservesDestinationAndRejectsBlank()
    {
        Assert.AreEqual("builtin:controls",
            CompactPanelController.DelegatedTabKey("builtin:controls"));
        Assert.AreEqual("builtin:history",
            CompactPanelController.DelegatedTabKey("  builtin:history  "));
        Assert.AreEqual("builtin:info",
            CompactPanelController.DelegatedTabKey(TabRef.Info.StorageKey));
        Assert.AreEqual("builtin:vehicle",
            CompactPanelController.DelegatedTabKey(TabRef.Vehicle.StorageKey));
        Assert.IsNull(CompactPanelController.DelegatedTabKey(null));
        Assert.IsNull(CompactPanelController.DelegatedTabKey(""));
        Assert.IsNull(CompactPanelController.DelegatedTabKey("   "));
    }

    [TestMethod]
    public void CompactTabClickDelegatesThroughInPlaceSeamAndCatalogIsSnapshotDriven()
    {
        var panel = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "CompactPanelWindow.xaml.cs");
        var click = Slice(panel, "private void CompactTabClick(", "/// <summary>activeTabKey owns the truth");

        StringAssert.Contains(click, "CompactPanelController.SwitchesInPlaceTab");
        StringAssert.Contains(click, "activeTabKey = key;");
        // The delegated branch (Settings/custom) still expands with the key intact.
        StringAssert.Contains(click, "TabActivated?.Invoke(key)");
        // In-panel tabs render host-supplied models; explicit expands reuse the same seam.
        StringAssert.Contains(panel, "public void SetTabData(CompactTabData? data)");
        StringAssert.Contains(panel, "RenderPlanTab();");
        StringAssert.Contains(panel, "RenderLogTab();");
        StringAssert.Contains(panel, "RenderCarTab();");
        StringAssert.Contains(panel, "ExpandAtTab(TabRef.History.StorageKey)");
        Assert.IsFalse(panel.Contains("NowQuickControls.Applicable("),
            "The compact panel must not filter the catalog back down to applicable controls.");
        StringAssert.Contains(panel, "snapshot.ChosenControls ?? NowQuickControls.All");

        var card = Slice(panel, "private void CardClick(", "private void CarChipClick(");
        StringAssert.Contains(card, "entry.Availability == NowQuickControlAvailability.Available");
    }

    private static string ReadSource(params string[] parts)
    {
        var path = Path.Combine(parts);
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, path)))
        {
            dir = dir.Parent;
        }

        Assert.IsNotNull(dir, "Repository root not found from test output directory.");
        return File.ReadAllText(Path.Combine(dir!.FullName, path));
    }

    private static string Slice(string source, string start, string end)
    {
        var startIndex = source.IndexOf(start, StringComparison.Ordinal);
        Assert.IsTrue(startIndex >= 0, $"Missing slice start: {start}");
        var endIndex = source.IndexOf(end, startIndex + start.Length, StringComparison.Ordinal);
        Assert.IsTrue(endIndex > startIndex, $"Missing slice end: {end}");
        return source[startIndex..endIndex];
    }
}
