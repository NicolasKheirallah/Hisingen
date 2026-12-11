using Hisingen.App.Views;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The Log summary-card registration rules: which group shows which card, and whether the
/// reader's saved placement and switches are honoured. Fixture compositions only; no page
/// is constructed.
/// </summary>
[TestClass]
public sealed class LogCompositionPlanTests
{
    private static readonly TabItemId[] SummaryCards =
    [
        TabItemId.HistoryOverview,
        TabItemId.HistoryChargingHistory,
        TabItemId.HistoryMonth,
        TabItemId.HistoryDrivingPatterns,
        TabItemId.HistoryEmissions,
        TabItemId.HistoryEfficiency,
        TabItemId.HistoryConsumption,
        TabItemId.HistoryTyrePressure,
        TabItemId.HistoryAirQuality,
        TabItemId.HistoryBatteryHealth
    ];

    [TestMethod]
    public void AllGroupContainsEverySummaryCard()
    {
        foreach (var id in SummaryCards)
        {
            Assert.IsTrue(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.All, id), id.ToString());
        }
    }

    [TestMethod]
    public void NamedGroupsContainOnlyTheirOwnSections()
    {
        // Emissions is an Energy & Fuel section in the Domain mapping, not a Driving one.
        Assert.IsTrue(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.EnergyAndFuel, TabItemId.HistoryEmissions));
        Assert.IsFalse(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.Driving, TabItemId.HistoryEmissions));
        Assert.IsFalse(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.Charging, TabItemId.HistoryEmissions));

        Assert.IsTrue(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.Charging, TabItemId.HistoryChargingHistory));
        Assert.IsFalse(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.EnergyAndFuel, TabItemId.HistoryChargingHistory));

        Assert.IsTrue(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.Driving, TabItemId.HistoryDrivingPatterns));
        Assert.IsFalse(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.Charging, TabItemId.HistoryDrivingPatterns));

        Assert.IsTrue(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.EnergyAndFuel, TabItemId.HistoryEfficiency));
        Assert.IsTrue(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.EnergyAndFuel, TabItemId.HistoryConsumption));
        Assert.IsFalse(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.Driving, TabItemId.HistoryEfficiency));

        Assert.IsTrue(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.Status, TabItemId.HistoryTyrePressure));
        Assert.IsFalse(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.Cabin, TabItemId.HistoryTyrePressure));

        Assert.IsTrue(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.Cabin, TabItemId.HistoryAirQuality));
        Assert.IsFalse(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.Status, TabItemId.HistoryAirQuality));

        Assert.IsTrue(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.Status, TabItemId.HistoryBatteryHealth));
        Assert.IsFalse(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.Charging, TabItemId.HistoryBatteryHealth));

        Assert.IsTrue(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.Charging, TabItemId.HistoryMonth));
        Assert.IsTrue(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.Driving, TabItemId.HistoryMonth));
        Assert.IsFalse(LogCompositionPlan.SummaryCardInGroup(HistoryGroup.Cabin, TabItemId.HistoryMonth));

        foreach (var group in Enum.GetValues<HistoryGroup>())
        {
            Assert.IsTrue(LogCompositionPlan.SummaryCardInGroup(group, TabItemId.HistoryOverview), group.ToString());
        }
    }

    [TestMethod]
    public void RemovedCardIsNotComposedEvenWhenNotHidden()
    {
        var composition = TabComposition.Default;
        var items = composition.Items(TabRef.History).ToList();
        items.Remove(TabItemId.HistoryEmissions);
        composition.TabContents[TabRef.History.StorageKey] = items;

        Assert.IsFalse(LogCompositionPlan.IsComposed(composition, TabItemId.HistoryEmissions));
        Assert.IsTrue(LogCompositionPlan.IsComposed(composition, TabItemId.HistoryOverview));
    }

    [TestMethod]
    public void HiddenCardIsNotComposed()
    {
        var composition = TabComposition.Default;
        composition.HiddenItems.Add(TabItemId.HistoryPeriodPicker);

        Assert.IsFalse(LogCompositionPlan.IsComposed(composition, TabItemId.HistoryPeriodPicker));
        Assert.IsTrue(LogCompositionPlan.IsComposed(composition, TabItemId.HistoryOverview));
    }

    [TestMethod]
    public void DefaultCompositionComposesEverySummaryCard()
    {
        var composition = TabComposition.Default;

        foreach (var id in SummaryCards)
        {
            Assert.IsTrue(LogCompositionPlan.IsComposed(composition, id), id.ToString());
        }
    }

    [TestMethod]
    public void OrderFollowsTheSavedLogComposition()
    {
        var composition = TabComposition.Default;
        var items = composition.Items(TabRef.History).ToList();
        items.RemoveAll(id => id is TabItemId.HistoryBatteryHealth or TabItemId.HistoryOverview or TabItemId.HistoryEmissions);
        items.InsertRange(0,
        new[]
        {
            TabItemId.HistoryBatteryHealth,
            TabItemId.HistoryOverview,
            TabItemId.HistoryEmissions
        });
        composition.TabContents[TabRef.History.StorageKey] = items;

        var ordered = LogCompositionPlan.InCompositionOrder(
            composition,
            new[] { TabItemId.HistoryEmissions, TabItemId.HistoryBatteryHealth, TabItemId.HistoryOverview });

        CollectionAssert.AreEqual(
            new[] { TabItemId.HistoryBatteryHealth, TabItemId.HistoryOverview, TabItemId.HistoryEmissions },
            ordered.ToArray());
    }

    [TestMethod]
    public void UnplacedCandidateKeepsItsGivenOrderAtTheEnd()
    {
        var composition = TabComposition.Default;
        var items = composition.Items(TabRef.History).ToList();
        items.Remove(TabItemId.HistoryTyrePressure);
        composition.TabContents[TabRef.History.StorageKey] = items;

        var ordered = LogCompositionPlan.InCompositionOrder(
            composition,
            new[] { TabItemId.HistoryTyrePressure, TabItemId.HistoryOverview });

        CollectionAssert.AreEqual(
            new[] { TabItemId.HistoryOverview, TabItemId.HistoryTyrePressure },
            ordered.ToArray());
    }
}
