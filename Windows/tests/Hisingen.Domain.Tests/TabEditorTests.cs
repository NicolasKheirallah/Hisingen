using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// The editor surface over the 80-id catalog: stable identifiers, alias interpretation,
/// canonical ordering, custom tabs, placement presentation, independent feature opt-ins and
/// reversible moves.
/// </summary>
[TestClass]
public sealed class TabEditorTests
{
    [TestMethod]
    public void PlacementRoundTripKeepsStableIdsAndHonorsHiddenState()
    {
        var composition = TabComposition.Default;
        var editor = new TabEditor(composition);
        var tab = editor.AddCustomTab("Charging", id: "charging-corner")!.Value;

        Assert.AreEqual("custom:charging-corner", editor.StorageKey(tab));
        Assert.IsTrue(editor.SetPlaced(TabItemId.VehicleCharging, tab, true));
        Assert.IsFalse(editor.SetPlaced(TabItemId.VehicleCharging, tab, true));
        Assert.AreEqual(1, composition.Items(tab).Count);

        var row = editor.Describe(TabItemId.VehicleCharging, tab, TabEditorContext.Available);
        Assert.AreEqual(PlacementMode.Drawable, row.Mode);
        Assert.AreEqual("vehicle-charging", row.StableId);
        Assert.AreEqual(TabEditorReason.Drawable, row.Reason);
        Assert.IsTrue(row.Placed);
        Assert.IsFalse(row.CanAdd);
        Assert.IsTrue(row.CanToggle);

        Assert.IsTrue(editor.SetShown(TabItemId.VehicleCharging, tab, false));
        Assert.AreEqual(PlacementMode.SwitchedOff,
            editor.Mode(TabItemId.VehicleCharging, tab, TabEditorContext.Available));
        Assert.IsTrue(editor.SetShown(TabItemId.VehicleCharging, tab, true));
        Assert.AreEqual(PlacementMode.Drawable,
            editor.Mode(TabItemId.VehicleCharging, tab, TabEditorContext.Available));

        var reloaded = new TabEditor(TabComposition.FromJson(composition.ToJson()));
        var restoredTab = reloaded.ResolveTab("custom:charging-corner")!.Value;
        Assert.AreEqual(tab, restoredTab);
        Assert.AreEqual("vehicle-charging", reloaded.StableId(TabItemId.VehicleCharging));
        Assert.AreEqual(row.Mode, reloaded.Mode(TabItemId.VehicleCharging, restoredTab, TabEditorContext.Available));
        CollectionAssert.AreEqual(
            composition.Items(tab).ToArray(), reloaded.Composition.Items(restoredTab).ToArray());
    }

    [TestMethod]
    public void AliasesResolveToCanonicalCardsAndKeepTheirRawIds()
    {
        var editor = new TabEditor();
        var tab = editor.AddCustomTab("Planner", id: "planner")!.Value;

        Assert.AreEqual(TabItemId.ControlsChargingPlanner, editor.ResolveItem("vehicle-charging-planner"));
        Assert.AreEqual(TabItemId.VehicleReceipts, editor.ResolveItem("controls-receipts"));
        Assert.AreEqual("vehicle-charging-planner", editor.StableId(TabItemId.VehicleChargingPlanner));
        Assert.IsTrue(editor.IsAlias(TabItemId.VehicleChargingPlanner));
        Assert.IsFalse(editor.IsAlias(TabItemId.ControlsChargingPlanner));

        Assert.IsTrue(editor.SetPlaced(TabItemId.VehicleChargingPlanner, tab, true));
        CollectionAssert.AreEqual(
            new[] { TabItemId.ControlsChargingPlanner }, editor.Composition.Items(tab).ToArray());

        var noCapability = new TabEditorContext(Capability: false);
        Assert.AreEqual(PlacementMode.Unsupported,
            editor.Mode(TabItemId.VehicleChargingPlanner, tab, noCapability));
        Assert.AreEqual(
            editor.Mode(TabItemId.VehicleChargingPlanner, tab, noCapability),
            editor.Mode(TabItemId.ControlsChargingPlanner, tab, noCapability));
    }

    [TestMethod]
    public void CanonicalOrderRestorationRemovesRetiredIdsAndDuplicates()
    {
        var editor = new TabEditor();
        var expected = editor.CanonicalOrder(new[]
        {
            TabItemId.VehicleMore,
            TabItemId.VehicleHero,
            TabItemId.ControlsChargingPlanner,
            TabItemId.VehicleChargingPlanner,
            TabItemId.VehicleSwitcher,
            TabItemId.VehicleHero
        });
        CollectionAssert.AreEqual(
            new[] { TabItemId.VehicleSwitcher, TabItemId.VehicleHero, TabItemId.ControlsChargingPlanner },
            expected.ToArray());

        var tab = editor.AddCustomTab("Ordered", id: "ordered")!.Value;
        editor.Composition.SetItems(new[]
        {
            TabItemId.ControlsChargingPlanner, TabItemId.VehicleSwitcher, TabItemId.VehicleHero
        }, tab);
        Assert.IsTrue(editor.RestoreCanonicalOrder(tab));
        CollectionAssert.AreEqual(expected.ToArray(), editor.Composition.Items(tab).ToArray());
        Assert.IsFalse(editor.RestoreCanonicalOrder(tab));

        Assert.IsFalse(editor.ResetTab(TabRef.Settings));
        Assert.IsTrue(editor.ResetTab(TabRef.Vehicle));
        CollectionAssert.AreEqual(
            TabCatalog.DefaultItems(BuiltInTab.Vehicle).ToArray(),
            editor.Composition.Items(TabRef.Vehicle).ToArray());
    }

    [TestMethod]
    public void DuplicateCustomTabIdsAreRefused()
    {
        var editor = new TabEditor();
        var first = editor.AddCustomTab("Mine", id: "same-id");
        Assert.IsNotNull(first);
        Assert.IsNull(editor.AddCustomTab("Copy", id: "same-id"));
        Assert.IsNull(editor.AddCustomTab("Blank", id: "  "));
        Assert.AreEqual(1, editor.Composition.CustomTabs.Count);
        Assert.AreEqual("Mine", editor.Composition.CustomTab("same-id")!.Name);
    }

    [TestMethod]
    public void CustomTabIdSurvivesRenameAndKeepsItsContents()
    {
        var editor = new TabEditor();
        var tab = editor.AddCustomTab("Original", id: "stable-id", symbol: "bolt.fill")!.Value;
        Assert.IsTrue(editor.SetPlaced(TabItemId.VehicleCharging, tab, true));
        var key = editor.StorageKey(tab);

        Assert.IsTrue(editor.RenameCustomTab("stable-id", "Renamed"));
        Assert.IsTrue(editor.RenameCustomTab("stable-id", " Renamed Again "));
        Assert.AreEqual("Renamed Again", editor.Composition.CustomTab("stable-id")!.Name);
        Assert.AreEqual(key, tab.StorageKey);
        Assert.AreEqual("bolt.fill", editor.Composition.Symbol(TabRef.Custom("stable-id")));
        CollectionAssert.AreEqual(
            new[] { TabItemId.VehicleCharging },
            editor.Composition.Items(TabRef.Custom("stable-id")).ToArray());
        Assert.IsFalse(editor.RenameCustomTab("missing", "X"));
        Assert.IsFalse(editor.RenameCustomTab("stable-id", "   "));

        Assert.IsTrue(editor.DeleteCustomTab("stable-id"));
        Assert.AreEqual(0, editor.Composition.CustomTabs.Count);
        Assert.IsFalse(editor.Composition.TabContents.ContainsKey(key));
        Assert.IsFalse(editor.DeleteCustomTab("stable-id"));
    }

    [TestMethod]
    public void UnavailableCardsPresentTheirPlacementModes()
    {
        var editor = new TabEditor();

        var signedOut = editor.Describe(
            TabItemId.VehicleHomeCharger, TabRef.Vehicle, new TabEditorContext(SignedIn: false));
        Assert.AreEqual(PlacementMode.NotSignedIn, signedOut.Mode);
        Assert.AreEqual(TabEditorReason.NotSignedIn, signedOut.Reason);
        Assert.IsTrue(signedOut.IsUnavailable);
        Assert.IsFalse(signedOut.CanAdd);
        Assert.IsFalse(signedOut.CanToggle);

        var retired = editor.Describe(
            TabItemId.VehicleMore, TabRef.Vehicle, TabEditorContext.Available);
        Assert.AreEqual(PlacementMode.Unsupported, retired.Mode);
        Assert.AreEqual(TabEditorReason.Unsupported, retired.Reason);

        var capability = editor.Describe(
            TabItemId.ControlsChargingPlanner, TabRef.Vehicle, new TabEditorContext(Capability: false));
        Assert.AreEqual(PlacementMode.Unsupported, capability.Mode);

        var missingReading = editor.Describe(
            TabItemId.VehicleWeather, TabRef.Vehicle, new TabEditorContext(Reported: false));
        Assert.AreEqual(PlacementMode.NotReported, missingReading.Mode);
        Assert.AreEqual(TabEditorReason.NotReported, missingReading.Reason);

        Assert.IsTrue(editor.SetShown(TabItemId.VehicleWeather, TabRef.Vehicle, false));
        var switchedOff = editor.Describe(
            TabItemId.VehicleWeather, TabRef.Vehicle, new TabEditorContext(Reported: false));
        Assert.AreEqual(PlacementMode.SwitchedOff, switchedOff.Mode);
        Assert.AreEqual(TabEditorReason.SwitchedOff, switchedOff.Reason);
        Assert.IsFalse(switchedOff.CanAdd);
        Assert.IsTrue(switchedOff.CanToggle);

        Assert.IsTrue(editor.SetShown(TabItemId.VehicleWeather, TabRef.Vehicle, true));
        var drawable = editor.Describe(
            TabItemId.VehicleWeather, TabRef.Vehicle, TabEditorContext.Available);
        Assert.AreEqual(PlacementMode.Drawable, drawable.Mode);
        Assert.IsTrue(drawable.IsDrawable);
        Assert.IsFalse(drawable.CanAdd);
        Assert.IsTrue(drawable.CanToggle);
    }

    [TestMethod]
    public void FeatureOptInsDoNotChangeComposition()
    {
        var editor = new TabEditor();
        var items = editor.Composition.Items(TabRef.Vehicle).ToArray();
        var hidden = editor.Composition.HiddenItems.Count;

        Assert.IsTrue(editor.SetFeature(AppFeature.ChargingDetails, false));
        Assert.IsFalse(editor.IsFeatureEnabled(AppFeature.ChargingDetails));
        Assert.IsFalse(editor.SetFeature(AppFeature.ChargingDetails, false));
        Assert.AreEqual(PlacementMode.SwitchedOff,
            editor.Mode(TabItemId.VehicleCharging, TabRef.Vehicle, TabEditorContext.Available));
        Assert.AreEqual(PlacementMode.Drawable,
            editor.Mode(TabItemId.VehicleAttention, TabRef.Vehicle, TabEditorContext.Available));

        CollectionAssert.AreEqual(items, editor.Composition.Items(TabRef.Vehicle).ToArray());
        Assert.AreEqual(hidden, editor.Composition.HiddenItems.Count);
        Assert.IsFalse(editor.Composition.HiddenItems.Contains(TabItemId.VehicleCharging));
        Assert.IsFalse(editor.Composition.IsHidden(TabItemId.VehicleCharging, TabRef.Vehicle));
        Assert.AreEqual(0, editor.Composition.HiddenPlacements.Count);
        Assert.AreEqual(0, editor.Composition.CardViewTypes.Count);

        Assert.IsTrue(editor.SetFeature(AppFeature.ChargingDetails, true));
        Assert.AreEqual(PlacementMode.Drawable,
            editor.Mode(TabItemId.VehicleCharging, TabRef.Vehicle, TabEditorContext.Available));
    }

    [TestMethod]
    public void MoveUndoRestoresThePriorComposition()
    {
        var editor = new TabEditor();
        var tab = editor.AddCustomTab("Trip", id: "trip")!.Value;
        Assert.IsTrue(editor.SetPlaced(TabItemId.VehicleHero, tab, true));
        Assert.IsTrue(editor.SetPlaced(TabItemId.VehicleCharging, tab, true));
        var expected = editor.Snapshot().ToJson();

        var cardMove = editor.MoveCard(TabItemId.VehicleHero, tab, 1);
        Assert.AreEqual(TabEditorMoveKind.Card, cardMove.Kind);
        Assert.AreEqual(tab.StorageKey, cardMove.TabStorageKey);
        Assert.IsTrue(cardMove.Applied);
        CollectionAssert.AreEqual(
            new[] { TabItemId.VehicleCharging, TabItemId.VehicleHero },
            editor.Composition.Items(tab).ToArray());
        cardMove.Undo(editor);
        Assert.IsFalse(cardMove.Applied);
        Assert.AreEqual(expected, editor.Composition.ToJson());

        var tabMove = editor.MoveTab(TabRef.History, 1);
        Assert.AreEqual(TabEditorMoveKind.Tab, tabMove.Kind);
        Assert.IsTrue(tabMove.Applied);
        tabMove.Undo(editor);
        Assert.AreEqual(expected, editor.Composition.ToJson());

        var refused = editor.MoveTab(TabRef.Vehicle, -1);
        Assert.IsFalse(refused.Applied);
        refused.Undo(editor);
        Assert.AreEqual(expected, editor.Composition.ToJson());
    }

    [TestMethod]
    public void MovesUseStableStorageKeysAfterRename()
    {
        var editor = new TabEditor();
        var tab = editor.AddCustomTab("Original", id: "stable")!.Value;
        Assert.IsTrue(editor.SetPlaced(TabItemId.VehicleHero, tab, true));
        Assert.IsTrue(editor.SetPlaced(TabItemId.VehicleCharging, tab, true));
        Assert.IsTrue(editor.RenameCustomTab("stable", "Renamed"));

        var byKey = editor.ResolveTab("custom:stable")!.Value;
        Assert.AreEqual(tab, byKey);
        var cardMove = editor.MoveCardTo(TabItemId.VehicleHero, TabItemId.VehicleCharging, byKey);
        Assert.IsTrue(cardMove.Applied);
        CollectionAssert.AreEqual(
            new[] { TabItemId.VehicleCharging, TabItemId.VehicleHero },
            editor.Composition.Items(byKey).ToArray());
        cardMove.Undo(editor);
        CollectionAssert.AreEqual(
            new[] { TabItemId.VehicleHero, TabItemId.VehicleCharging },
            editor.Composition.Items(byKey).ToArray());

        var tabMove = editor.MoveTabTo(byKey, TabRef.Vehicle);
        Assert.IsTrue(tabMove.Applied);
        Assert.AreEqual(byKey, editor.Composition.OrderedTabs()[0]);
        tabMove.Undo(editor);
        Assert.AreEqual(TabRef.Vehicle, editor.Composition.OrderedTabs()[0]);
    }
}
