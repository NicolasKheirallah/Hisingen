using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// The Settings → Tabs &amp; Cards section edits a <see cref="TabEditor"/> and stores the result
/// as <see cref="TabComposition.ToJson"/>. These tests cover the edits the section makes and
/// that each one survives the same save and load the preference store performs.
/// </summary>
[TestClass]
public sealed class TabLayoutPersistenceTests
{
    [TestMethod]
    public void HiddenCardsCustomTabsAndTabOrderSurviveASaveAndLoad()
    {
        var composition = TabComposition.Default;
        var editor = new TabEditor(composition);

        Assert.IsTrue(editor.SetShown(TabItemId.VehicleOpenings, TabRef.Vehicle, false));
        Assert.IsTrue(editor.MoveCard(TabItemId.VehicleHero, TabRef.Vehicle, 1).Applied);
        composition.SetTab(BuiltInTab.Info, false);
        composition.MoveTab(TabRef.History, -1);

        var tab = editor.AddCustomTab("Charging")!.Value;
        Assert.IsTrue(editor.SetPlaced(TabItemId.VehicleCharging, tab, true));

        var saved = composition.ToJson();
        var reloaded = TabComposition.FromJson(saved);

        Assert.AreEqual(saved, reloaded.ToJson());
        CollectionAssert.AreEqual(
            composition.Items(TabRef.Vehicle).ToArray(),
            reloaded.Items(TabRef.Vehicle).ToArray());
        Assert.IsTrue(reloaded.IsHidden(TabItemId.VehicleOpenings, TabRef.Vehicle));
        Assert.IsFalse(reloaded.IsVisible(TabRef.Info));
        CollectionAssert.AreEqual(
            composition.OrderedTabs().ToArray(),
            reloaded.OrderedTabs().ToArray());
        Assert.AreEqual(1, reloaded.CustomTabs.Count);
        Assert.AreEqual(tab.CustomId, reloaded.CustomTabs[0].Id);
        Assert.AreEqual("Charging", reloaded.CustomTabs[0].Name);
        Assert.IsTrue(reloaded.Items(tab).Contains(TabItemId.VehicleCharging));
    }

    [TestMethod]
    public void AnEmptyStoredValueLoadsTheShippedLayout()
    {
        var recovered = TabComposition.FromJson(string.Empty);

        CollectionAssert.AreEqual(
            TabCatalog.DefaultItems(BuiltInTab.Vehicle).ToArray(),
            recovered.Items(TabRef.Vehicle).ToArray());
        Assert.IsTrue(recovered.IsVisible(TabRef.Info));
        Assert.AreEqual(0, recovered.CustomTabs.Count);
        Assert.AreEqual(0, recovered.TabOrder.Count);
    }

    [TestMethod]
    public void ResetTabRestoresTheShippedCardsAndSwitchesAfterASave()
    {
        var composition = TabComposition.Default;
        var editor = new TabEditor(composition);
        editor.SetShown(TabItemId.VehicleOpenings, TabRef.Vehicle, false);
        editor.MoveCard(TabItemId.VehicleHero, TabRef.Vehicle, 1);

        Assert.IsTrue(editor.ResetTab(TabRef.Vehicle));
        Assert.IsFalse(editor.ResetTab(TabRef.Settings));

        var reloaded = TabComposition.FromJson(composition.ToJson());
        CollectionAssert.AreEqual(
            TabCatalog.DefaultItems(BuiltInTab.Vehicle).ToArray(),
            reloaded.Items(TabRef.Vehicle).ToArray());
        Assert.IsTrue(reloaded.Shows(TabItemId.VehicleOpenings, TabRef.Vehicle));
    }

    [TestMethod]
    public void DeletingACustomTabRemovesItsPlacementsFromTheSavedLayout()
    {
        var composition = TabComposition.Default;
        var editor = new TabEditor(composition);
        var tab = editor.AddCustomTab("Scratch")!.Value;
        Assert.IsTrue(editor.SetPlaced(TabItemId.VehicleLocation, tab, true));

        Assert.IsTrue(editor.DeleteCustomTab(tab.CustomId!));

        var reloaded = TabComposition.FromJson(composition.ToJson());
        Assert.AreEqual(0, reloaded.CustomTabs.Count);
        Assert.IsFalse(reloaded.IsVisible(tab));
        Assert.AreEqual(0, reloaded.Items(tab).Count);
    }

    [TestMethod]
    public void RestoringTheTabOrderSurvivesASaveAndLoad()
    {
        var composition = TabComposition.Default;
        composition.MoveTab(TabRef.History, -1);
        Assert.IsTrue(composition.TabOrder.Count > 0);

        var moved = TabComposition.FromJson(composition.ToJson());
        CollectionAssert.AreEqual(
            composition.OrderedTabs().ToArray(),
            moved.OrderedTabs().ToArray());

        composition.ResetTabOrder();

        var restored = TabComposition.FromJson(composition.ToJson());
        Assert.AreEqual(0, restored.TabOrder.Count);
        CollectionAssert.AreEqual(
            new[] { TabRef.Vehicle, TabRef.Controls, TabRef.History, TabRef.Info },
            restored.OrderedTabs().ToArray());
    }
}
