using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// Checks the tab/card catalog, placement and feature rules shared with the Swift app: stable
/// identifiers, the shipped five tabs, aliases and retired cards, visibility, availability and
/// layout upgrades.
/// </summary>
[TestClass]
public sealed class TabCompositionTests
{
    [TestMethod]
    public void AllStableIdsAreUniqueAndCoverEightyIdentifiers()
    {
        Assert.AreEqual(80, TabCatalog.AllIds.Count);
        Assert.AreEqual(80, TabCatalog.AllIds.Select(TabCatalog.Id)
            .Distinct(StringComparer.Ordinal).Count());
        Assert.AreEqual(68, TabCatalog.Cards.Count);
        Assert.AreEqual(4, TabCatalog.Headers.Count);
        Assert.AreEqual(6, TabCatalog.Retired.Count);
        Assert.AreEqual(2, TabCatalog.Aliases.Count);

        foreach (var id in TabCatalog.AllIds)
        {
            var raw = TabCatalog.Id(id);
            Assert.IsFalse(string.IsNullOrWhiteSpace(raw), id.ToString());
            Assert.AreEqual(TabCatalog.Canonical(id), TabCatalog.Resolve(raw), raw);
        }
    }

    [TestMethod]
    public void TheRuntimePlanFollowsTheReadersTabOrderAndVisibility()
    {
        var composition = TabComposition.Default;
        var shipped = TabRuntimePlan.Build(composition);
        CollectionAssert.AreEqual(
            new[] { ViewSurface.Now, ViewSurface.Plan, ViewSurface.Log, ViewSurface.Car },
            shipped.Select(tab => tab.Surface!.Value).ToArray());
        Assert.AreEqual(BuiltInTab.Vehicle, shipped[0].Ref.BuiltIn);
        CollectionAssert.AreEqual(
            TabCatalog.DefaultItems(BuiltInTab.Vehicle).Where(item =>
                composition.Shows(item, TabRef.Vehicle)).ToArray(),
            shipped[0].Items.ToArray());

        composition.HiddenTabs.Add(BuiltInTab.Controls);
        composition.MoveTab(TabRef.Info, -3);
        var reduced = TabRuntimePlan.Build(composition);
        CollectionAssert.AreEqual(
            new[] { ViewSurface.Car, ViewSurface.Log, ViewSurface.Now },
            reduced.Select(tab => tab.Surface!.Value).ToArray());
        Assert.IsNull(TabRuntimePlan.Surface(reduced, ViewSurface.Plan));
    }

    [TestMethod]
    public void TheRuntimePlanComposesACustomTabFromItsOwnCards()
    {
        var composition = TabComposition.Default;
        var custom = composition.AddCustomTab("Weekend", "car.side");
        composition.AddItem(TabItemId.VehicleCharging, custom);
        composition.AddItem(TabItemId.VehicleHero, custom);
        composition.SetItem(TabItemId.VehicleCharging, shown: false, custom);

        var plan = TabRuntimePlan.Build(composition);
        var tab = plan.Single(entry => entry.Ref == custom);

        Assert.IsTrue(tab.IsCustom);
        Assert.IsNull(tab.Surface);
        Assert.AreEqual("Weekend", tab.Title);
        CollectionAssert.Contains(tab.Cards.ToArray(), TabItemId.VehicleHero);
        CollectionAssert.DoesNotContain(tab.Cards.ToArray(), TabItemId.VehicleCharging);
    }

    [TestMethod]
    public void AHeaderInThePlanIsNotACard()
    {
        var plan = TabRuntimePlan.Build(TabComposition.Default);
        var now = TabRuntimePlan.Surface(plan, ViewSurface.Now)!;

        CollectionAssert.Contains(now.Items.ToArray(), TabItemId.VehicleSwitcher);
        CollectionAssert.DoesNotContain(now.Cards.ToArray(), TabItemId.VehicleSwitcher);
    }

    [TestMethod]
    public void AliasesResolveToTheirCanonicalCards()
    {
        Assert.AreEqual(TabItemId.ControlsChargingPlanner,
            TabCatalog.Canonical(TabItemId.VehicleChargingPlanner));
        Assert.AreEqual(TabItemId.VehicleReceipts,
            TabCatalog.Canonical(TabItemId.ControlsReceipts));
        Assert.AreEqual(TabItemId.ControlsChargingPlanner,
            TabCatalog.Entry(TabItemId.VehicleChargingPlanner)!.Id);
        Assert.AreEqual(TabItemId.VehicleReceipts,
            TabCatalog.Entry(TabItemId.ControlsReceipts)!.Id);
        // The stored spelling survives a round trip; only interpretation is canonicalised.
        Assert.AreEqual("vehicle-charging-planner", TabCatalog.Id(TabItemId.VehicleChargingPlanner));
        Assert.AreEqual("controls-receipts", TabCatalog.Id(TabItemId.ControlsReceipts));

        Assert.AreEqual(
            TabAvailability.Evaluate(TabItemId.ControlsChargingPlanner, true, true, true, PlacementMode.Drawable),
            TabAvailability.Evaluate(TabItemId.VehicleChargingPlanner, true, true, true, PlacementMode.Drawable));
    }

    [TestMethod]
    public void ShippedTabsKeepCanonicalOrderAndCataloguedItems()
    {
        CollectionAssert.AreEqual(
            new[] { BuiltInTab.Vehicle, BuiltInTab.Controls, BuiltInTab.History, BuiltInTab.Info, BuiltInTab.Settings },
            BuiltInTabs.All.ToArray());

        foreach (var tab in BuiltInTabs.All)
        {
            var items = TabCatalog.DefaultItems(tab);
            Assert.AreEqual(items.Count, items.Distinct().Count(), tab.ToString());
            for (var index = 0; index < items.Count; index++)
            {
                Assert.IsNotNull(TabCatalog.Entry(items[index]), items[index].ToString());
                Assert.IsTrue(TabCatalog.CanRender(items[index], TabRef.Of(tab)), items[index].ToString());
            }

            // A header describes the whole tab, so it stays above every card.
            var list = items.ToList();
            var firstCard = list.FindIndex(TabCatalog.IsCard);
            var lastHeader = list.FindLastIndex(TabCatalog.IsHeader);
            if (firstCard >= 0 && lastHeader >= 0)
            {
                Assert.IsTrue(lastHeader < firstCard, tab.ToString());
            }
        }

        Assert.AreEqual(0, TabCatalog.DefaultItems(BuiltInTab.Settings).Count);
        CollectionAssert.AreEqual(
            new[] { TabRef.Vehicle, TabRef.Controls, TabRef.History, TabRef.Info },
            TabComposition.Default.VisibleTabs().ToArray());
    }

    [TestMethod]
    public void CanonicalOrderIgnoresAliasesAndRetiredIds()
    {
        var ordered = TabCatalog.CanonicalOrder(new[]
        {
            TabItemId.VehicleMore,
            TabItemId.ControlsChargingPlanner,
            TabItemId.VehicleHero,
            TabItemId.VehicleSwitcher,
            TabItemId.VehicleChargingPlanner
        });

        CollectionAssert.AreEqual(
            new[] { TabItemId.VehicleSwitcher, TabItemId.VehicleHero, TabItemId.ControlsChargingPlanner },
            ordered.ToArray());
    }

    [TestMethod]
    public void RetiredCardsAreDroppedAndAliasesMigrateDuringNormalization()
    {
        var composition = TabComposition.Default with { Version = 3 };
        composition.TabContents[TabRef.Vehicle.StorageKey] =
        [
            TabItemId.VehicleHero,
            TabItemId.VehicleChargingPlanner,
            TabItemId.VehicleReceipts,
            TabItemId.VehicleMore,
            TabItemId.VehicleHero
        ];
        // A v3 layout hid the old identities, not the current ones: the v4 migration must move
        // each switch to the canonical card's placement rather than leave it on the alias.
        composition.HiddenItems.Add(TabItemId.VehicleChargingPlanner);
        composition.HiddenItems.Add(TabItemId.ControlsReceipts);

        var migrated = composition.Normalized();

        CollectionAssert.AreEqual(
            new[] { TabItemId.VehicleHero, TabItemId.ControlsChargingPlanner, TabItemId.VehicleReceipts },
            migrated.Items(TabRef.Vehicle).ToArray());
        Assert.IsTrue(migrated.IsHidden(TabItemId.ControlsChargingPlanner, TabRef.Vehicle));
        Assert.IsFalse(migrated.IsHidden(TabItemId.ControlsChargingPlanner, TabRef.Controls));
        Assert.IsTrue(migrated.IsHidden(TabItemId.VehicleReceipts, TabRef.Controls));
        Assert.IsFalse(migrated.IsHidden(TabItemId.VehicleReceipts, TabRef.Vehicle));
        Assert.IsFalse(migrated.HiddenItems.Contains(TabItemId.VehicleChargingPlanner));
        Assert.IsFalse(migrated.HiddenItems.Contains(TabItemId.ControlsReceipts));
        Assert.IsFalse(migrated.Items(TabRef.Vehicle).Contains(TabItemId.VehicleMore));
        Assert.AreEqual(TabComposition.CurrentVersion, migrated.Version);
        Assert.AreEqual(migrated.ToJson(), migrated.Normalized().ToJson());
    }

    [TestMethod]
    public void HiddenPlacementsStayIndependentOfTheCardsOwnSwitch()
    {
        var composition = TabComposition.Default;
        composition.SetItem(TabItemId.VehicleReceipts, false);

        Assert.IsTrue(composition.IsHidden(TabItemId.VehicleReceipts, TabRef.Vehicle));
        Assert.IsFalse(composition.IsHidden(TabItemId.VehicleReceipts, TabRef.Controls));

        composition.SetItem(TabItemId.VehicleReceipts, false, TabRef.Controls);
        Assert.IsTrue(composition.IsHidden(TabItemId.VehicleReceipts, TabRef.Controls));
        Assert.IsTrue(composition.HiddenItemsFor(TabRef.Controls).Contains(TabItemId.VehicleReceipts));

        composition.SetItem(TabItemId.VehicleReceipts, true);
        Assert.IsFalse(composition.IsHidden(TabItemId.VehicleReceipts, TabRef.Vehicle));
        Assert.IsTrue(composition.IsHidden(TabItemId.VehicleReceipts, TabRef.Controls));

        var custom = composition.AddCustomTab("Mine");
        composition.AddItem(TabItemId.VehicleCharging, custom);
        composition.SetItem(TabItemId.VehicleCharging, false, custom);
        Assert.IsTrue(composition.IsHidden(TabItemId.VehicleCharging, custom));
        Assert.IsFalse(composition.IsHidden(TabItemId.VehicleCharging, TabRef.Vehicle));
    }

    [TestMethod]
    public void AHiddenTabLeavesTheBarButKeepsItsCardsAndSettingsCannotHide()
    {
        var composition = TabComposition.Default;
        composition.SetTab(BuiltInTab.Info, false);

        Assert.IsFalse(composition.IsVisible(TabRef.Info));
        Assert.AreEqual(0, composition.VisibleItems(TabRef.Info).Count);
        Assert.AreEqual(TabCatalog.DefaultItems(BuiltInTab.Info).Count, composition.Items(TabRef.Info).Count);
        CollectionAssert.AreEqual(
            new[] { TabRef.Vehicle, TabRef.Controls, TabRef.History },
            composition.VisibleTabs().ToArray());
        CollectionAssert.AreEqual(
            new[] { TabRef.Vehicle, TabRef.Controls, TabRef.History, TabRef.Settings },
            composition.VisibleTabs(includeSettings: true).ToArray());

        composition.SetTab(BuiltInTab.Settings, false);
        Assert.IsFalse(composition.HiddenTabs.Contains(BuiltInTab.Settings));
        composition.HiddenTabs.Add(BuiltInTab.Settings);
        Assert.IsFalse(composition.Normalized().HiddenTabs.Contains(BuiltInTab.Settings));
    }

    [TestMethod]
    public void FeatureGatingIsIndependentOfComposition()
    {
        var composition = TabComposition.Default;
        var placed = composition.Items(TabRef.Vehicle).ToArray();
        var hidden = composition.HiddenItems.Count;

        Assert.AreEqual(PlacementMode.Drawable,
            composition.Availability(TabItemId.VehicleCharging, true, true, TabRef.Vehicle));

        composition.SetFeature(AppFeature.ChargingDetails, false);

        Assert.AreEqual(PlacementMode.SwitchedOff,
            composition.Availability(TabItemId.VehicleCharging, true, true, TabRef.Vehicle));
        CollectionAssert.AreEqual(placed, composition.Items(TabRef.Vehicle).ToArray());
        Assert.AreEqual(hidden, composition.HiddenItems.Count);
        Assert.IsFalse(composition.HiddenItems.Contains(TabItemId.VehicleCharging));
        Assert.IsFalse(composition.IsHidden(TabItemId.VehicleCharging, TabRef.Vehicle));

        // A card with no primary permission is unaffected by the feature switch.
        Assert.AreEqual(PlacementMode.Drawable,
            composition.Availability(TabItemId.VehicleAttention, true, true, TabRef.Vehicle));
    }

    [TestMethod]
    public void AvailabilityUsesTheSourcePrecedence()
    {
        Assert.AreEqual(PlacementMode.NotSignedIn,
            TabAvailability.Evaluate(TabItemId.VehicleHero, false, false, false, PlacementMode.SwitchedOff));
        Assert.AreEqual(PlacementMode.Unsupported,
            TabAvailability.Evaluate(TabItemId.VehicleHero, false, false, true, PlacementMode.SwitchedOff));
        Assert.AreEqual(PlacementMode.SwitchedOff,
            TabAvailability.Evaluate(TabItemId.VehicleHero, false, true, true, PlacementMode.Drawable));
        Assert.AreEqual(PlacementMode.NotReported,
            TabAvailability.Evaluate(TabItemId.VehicleHero, true, true, true, PlacementMode.NotReported));
        Assert.AreEqual(PlacementMode.Drawable,
            TabAvailability.Evaluate(TabItemId.VehicleHero, true, true, true, PlacementMode.Drawable));
        Assert.AreEqual(PlacementMode.Unsupported,
            TabAvailability.Evaluate(TabItemId.VehicleMore, true, true, true, PlacementMode.Drawable));

        Assert.IsTrue(TabCatalog.RequiresSignIn(TabItemId.VehicleHomeCharger));
        Assert.IsTrue(TabCatalog.RequiresCapability(TabItemId.ControlsChargingPlanner));
        Assert.IsFalse(TabCatalog.RequiresCapability(TabItemId.VehicleHero));
    }

    [TestMethod]
    public void VersionUpgradeMovesControlsAndAddsTheHomeCharger()
    {
        var composition = TabComposition.Default with { Version = 2 };
        composition.TabContents[TabRef.Info.StorageKey] =
        [
            TabItemId.InfoNavBar, TabItemId.InfoOverview
        ];
        composition.TabContents[TabRef.Controls.StorageKey] =
        [
            TabItemId.ControlsBanners, TabItemId.ControlsReceipts,
            TabItemId.ControlsAccess, TabItemId.ControlsWindowsLocate, TabItemId.ControlsOta
        ];

        var fromTwo = composition.Normalized();
        foreach (var moved in new[]
        {
            TabItemId.ControlsAccess, TabItemId.ControlsWindowsLocate, TabItemId.ControlsOta
        })
        {
            Assert.IsTrue(fromTwo.Items(TabRef.Info).Contains(moved), moved.ToString());
            Assert.IsFalse(fromTwo.Items(TabRef.Controls).Contains(moved), moved.ToString());
        }

        Assert.AreEqual(TabComposition.CurrentVersion, fromTwo.Version);

        var fromFour = TabComposition.Default with { Version = 4 };
        fromFour.TabContents[TabRef.Vehicle.StorageKey] =
        [
            TabItemId.VehicleHero, TabItemId.VehicleCharging, TabItemId.VehicleReadiness
        ];
        fromFour.TabContents[TabRef.Controls.StorageKey] =
        [
            TabItemId.ControlsClimate, TabItemId.ControlsCharging
        ];
        fromFour.CustomTabs.Add(new CustomTab("mine", "Mine", "square.grid.2x2"));
        fromFour.TabContents["custom:mine"] =
        [
            TabItemId.VehicleCharging, TabItemId.VehicleHero
        ];

        var upgraded = fromFour.Normalized();
        CollectionAssert.AreEqual(
            new[]
            {
                TabItemId.VehicleHero, TabItemId.VehicleCharging,
                TabItemId.VehicleHomeCharger, TabItemId.VehicleReadiness
            },
            upgraded.Items(TabRef.Vehicle).ToArray());
        CollectionAssert.AreEqual(
            new[] { TabItemId.ControlsClimate, TabItemId.ControlsCharging, TabItemId.VehicleHomeCharger },
            upgraded.Items(TabRef.Controls).ToArray());
        CollectionAssert.AreEqual(
            new[] { TabItemId.VehicleCharging, TabItemId.VehicleHomeCharger, TabItemId.VehicleHero },
            upgraded.Items(TabRef.Custom("mine")).ToArray());
        Assert.AreEqual(TabComposition.CurrentVersion, upgraded.Version);
    }

    [TestMethod]
    public void JsonPreservesPersistentCustomTabIdsAndPlacementState()
    {
        var composition = TabComposition.Default;
        var tab = composition.AddCustomTab("Charging", "bolt.fill");
        Assert.IsNotNull(tab.CustomId);
        composition.AddItem(TabItemId.VehicleCharging, tab);
        composition.SetItem(TabItemId.VehicleTyres, false);
        composition.SetTab(BuiltInTab.History, false);
        composition.SetFeature(AppFeature.RemoteCharging, true);

        var reloaded = TabComposition.FromJson(composition.ToJson());

        Assert.AreEqual(composition.Version, reloaded.Version);
        Assert.AreEqual(1, reloaded.CustomTabs.Count);
        Assert.AreEqual(tab.CustomId, reloaded.CustomTabs[0].Id);
        Assert.AreEqual("Charging", reloaded.CustomTabs[0].Name);
        Assert.AreEqual("bolt.fill", reloaded.CustomTabs[0].Symbol);
        Assert.IsTrue(reloaded.IsHidden(TabItemId.VehicleTyres));
        Assert.IsFalse(reloaded.IsVisible(TabRef.History));
        Assert.IsTrue(reloaded.IsFeatureEnabled(AppFeature.RemoteCharging));
        CollectionAssert.AreEqual(
            composition.VisibleItems(tab).ToArray(),
            reloaded.VisibleItems(TabRef.Custom(tab.CustomId!)).ToArray());
        Assert.AreEqual(composition.ToJson(), reloaded.ToJson());
    }

    [TestMethod]
    public void AStoredLayoutWithUnknownIdsKeepsTheKnownCards()
    {
        var json = """
        {
          "version": 5,
          "tabContents": { "builtin:info": ["info-overview", "controls-climate", "cardFromTheFuture", "info-overview"] },
          "hiddenPlacements": { "builtin:info": ["controls-climate", "cardFromTheFuture"] },
          "hiddenTabs": ["settings", "info", "unknown-tab"],
          "customTabs": [{ "id": "ghost-tab", "name": "Ghost" }],
          "tabOrder": ["custom:missing", "builtin:info", "builtin:info"]
        }
        """;

        var repaired = TabComposition.FromJson(json);

        Assert.AreEqual(TabComposition.CurrentVersion, repaired.Version);
        CollectionAssert.AreEqual(
            new[] { TabItemId.InfoOverview, TabItemId.ControlsClimate },
            repaired.Items(TabRef.Info).ToArray());
        Assert.IsTrue(repaired.IsHidden(TabItemId.ControlsClimate, TabRef.Info));
        Assert.IsFalse(repaired.HiddenTabs.Contains(BuiltInTab.Settings));
        Assert.IsTrue(repaired.HiddenTabs.Contains(BuiltInTab.Info));
        // An empty reader-built tab is still a tab; only content naming a missing one is dropped.
        Assert.AreEqual(1, repaired.CustomTabs.Count);
        Assert.AreEqual("ghost-tab", repaired.CustomTabs[0].Id);
        CollectionAssert.AreEqual(
            new[] { TabRef.Of(BuiltInTab.Info).StorageKey },
            repaired.TabOrder.ToArray());
        Assert.AreEqual(17, repaired.EnabledFeatures.Count);
    }

    [TestMethod]
    public void CorruptJsonRecoversTheShippedComposition()
    {
        var recovered = TabComposition.FromJson("not json");

        Assert.AreEqual(TabComposition.CurrentVersion, recovered.Version);
        Assert.AreEqual(0, recovered.TabContents.Count);
        Assert.AreEqual(0, recovered.CustomTabs.Count);
        Assert.AreEqual(0, recovered.HiddenTabs.Count);
        CollectionAssert.AreEqual(
            TabCatalog.DefaultItems(BuiltInTab.Vehicle).ToArray(),
            recovered.Items(TabRef.Vehicle).ToArray());
    }

    [TestMethod]
    public void FeatureDefaultsKeepRemoteCommandsAnExplicitChoice()
    {
        Assert.AreEqual(17, AppFeatures.DefaultEnabled.Count);
        Assert.IsFalse(AppFeatures.DefaultEnabled.Contains(AppFeature.RemoteCharging));
        Assert.AreEqual(8, AppFeatures.Remote.Count);
        Assert.IsTrue(AppFeatures.IsRemoteControl(AppFeature.RemoteLocks));
        Assert.IsFalse(AppFeatures.IsRemoteControl(AppFeature.VehicleImage));
        Assert.AreEqual("remote-honk-flash", AppFeatures.Id(AppFeature.RemoteHonkFlash));
        Assert.AreEqual(AppFeature.RemoteHonkFlash, AppFeatures.Resolve("remote-honk-flash"));
    }

    [TestMethod]
    public void PlanRenderedCardsCoverEveryPortableCard()
    {
        foreach (var portable in TabCatalog.PortableCards)
        {
            CollectionAssert.Contains(TabCatalog.PlanRenderedCards.ToArray(), portable, portable.ToString());
        }
    }

    [TestMethod]
    public void CustomTabsKeepTheirIdsAcrossReorderingAndDuplication()
    {
        var composition = TabComposition.Default;
        var first = composition.AddCustomTab("First");
        var second = composition.AddCustomTab("Second");
        var duplicateName = composition.AddCustomTab("First");

        Assert.AreEqual("First 2", composition.CustomTab(duplicateName.CustomId!)!.Name);

        composition.MoveTabToFirst(second);
        Assert.AreEqual(second, composition.OrderedTabs()[0]);
        composition.ResetTabOrder();
        CollectionAssert.AreEqual(
            new[] { TabRef.Vehicle, TabRef.Controls, TabRef.History, TabRef.Info, first, second, duplicateName },
            composition.OrderedTabs().ToArray());

        Assert.IsNotNull(first.CustomId);
        var copy = composition.DuplicateCustomTab(first.CustomId!);
        Assert.IsNotNull(copy);
        Assert.AreNotEqual(first, copy!.Value);
        Assert.AreEqual(4, composition.CustomTabs.Count);
        Assert.IsTrue(composition.CustomTabs.Any(tab => tab.Id == copy.Value.CustomId));
    }

    [TestMethod]
    public void PlanDefaultsExcludeCarOnlyControlsButKeepThemPlaceable()
    {
        var defaults = TabCatalog.DefaultItems(BuiltInTab.Controls);

        CollectionAssert.DoesNotContain(defaults.ToArray(), TabItemId.ControlsAccess);
        CollectionAssert.DoesNotContain(defaults.ToArray(), TabItemId.ControlsWindowsLocate);
        CollectionAssert.DoesNotContain(defaults.ToArray(), TabItemId.ControlsOta);
        CollectionAssert.DoesNotContain(defaults.ToArray(), TabItemId.VehicleOpenings);
        CollectionAssert.DoesNotContain(defaults.ToArray(), TabItemId.VehicleTyres);
        CollectionAssert.DoesNotContain(defaults.ToArray(), TabItemId.VehicleLocation);

        var plan = TabComposition.Default;
        var visible = plan.VisibleCards(TabRef.Controls);
        CollectionAssert.DoesNotContain(visible.ToArray(), TabItemId.ControlsAccess);
        CollectionAssert.DoesNotContain(visible.ToArray(), TabItemId.ControlsOta);

        foreach (var portable in new[]
                 {
                     TabItemId.ControlsAccess, TabItemId.ControlsWindowsLocate, TabItemId.ControlsOta,
                     TabItemId.VehicleOpenings, TabItemId.VehicleTyres, TabItemId.VehicleLocation
                 })
        {
            Assert.IsTrue(TabCatalog.PortableCards.Contains(portable), portable.ToString());
            Assert.IsTrue(TabCatalog.CanRender(portable, TabRef.Controls), portable.ToString());
            Assert.IsTrue(TabCatalog.PlanRenderedCards.Contains(portable), portable.ToString());
        }
    }

    [TestMethod]
    public void APlacedPortableCardAppearsOnlyOnTheTabThatPlacedIt()
    {
        var composition = TabComposition.Default;
        composition.AddItem(TabItemId.VehicleOpenings, TabRef.Controls);
        composition.AddItem(TabItemId.ControlsOta, TabRef.Controls);

        CollectionAssert.Contains(composition.VisibleCards(TabRef.Controls).ToArray(), TabItemId.VehicleOpenings);
        CollectionAssert.Contains(composition.VisibleCards(TabRef.Controls).ToArray(), TabItemId.ControlsOta);

        // The shipped layout is untouched: a later reset returns to the Plan macOS ships.
        CollectionAssert.DoesNotContain(
            TabCatalog.DefaultItems(BuiltInTab.Controls).ToArray(), TabItemId.VehicleOpenings);
        CollectionAssert.DoesNotContain(
            TabCatalog.DefaultItems(BuiltInTab.Controls).ToArray(), TabItemId.ControlsOta);

        var reset = new TabEditor(composition);
        Assert.IsTrue(reset.ResetTab(TabRef.Controls));
        CollectionAssert.DoesNotContain(
            composition.VisibleCards(TabRef.Controls).ToArray(), TabItemId.VehicleOpenings);
    }

    [TestMethod]
    public void PlanOrderAndPortableViewTypeComeFromTheSavedComposition()
    {
        var composition = TabComposition.Default;
        CollectionAssert.AreEqual(
            new[]
            {
                TabItemId.ControlsCharging, TabItemId.VehicleHomeCharger,
                TabItemId.VehicleReceipts, TabItemId.ControlsChargingPlanner, TabItemId.ControlsClimate,
                TabItemId.ControlsEngine, TabItemId.ControlsRoutines
            },
            composition.VisibleCards(TabRef.Controls).ToArray());

        composition.Move(TabItemId.ControlsRoutines, TabItemId.ControlsClimate, TabRef.Controls);
        var reordered = composition.VisibleCards(TabRef.Controls).ToArray();
        Assert.AreEqual(TabItemId.ControlsRoutines, reordered[4]);
        Assert.AreEqual(TabItemId.ControlsClimate, reordered[5]);

        composition.AddItem(TabItemId.VehicleLocation, TabRef.Controls);
        composition.SetViewType(CardViewType.Summary, TabItemId.VehicleLocation, TabRef.Controls);
        Assert.AreEqual(CardViewType.Summary, composition.ViewType(TabItemId.VehicleLocation, TabRef.Controls));
        Assert.IsTrue(composition.VisibleCards(TabRef.Controls).Contains(TabItemId.VehicleLocation));
    }
}
