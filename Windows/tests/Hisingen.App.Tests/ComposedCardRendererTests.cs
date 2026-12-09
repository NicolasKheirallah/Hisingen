using System.Reflection;
using Hisingen.App.Views.Car;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Checks the card-to-renderer contract for reader-built tabs and the Plan surface. The tests stay
/// on the catalog so they run without a WinUI window or a vehicle. The renderer map is internal to
/// the app, so reflection keeps the public surface unchanged.
/// </summary>
[TestClass]
public sealed class ComposedCardRendererTests
{
    private static readonly Assembly AppAssembly = typeof(CarInfoBuilder).Assembly;

    private static string RendererFor(TabItemId item) =>
        AppAssembly.GetType("Hisingen.App.Views.ComposedCardRenderers", throwOnError: true)!
            .GetMethod("For", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [item])!.ToString()!;

    private static bool PlanDraws(TabItemId item) =>
        (bool)AppAssembly.GetType("Hisingen.App.Views.PlanCardSections", throwOnError: true)!
            .GetMethod("Draws", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [item])!;

    [TestMethod]
    public void EveryPortableCardMapsToALiveRenderer()
    {
        foreach (var item in TabCatalog.PortableCards.Where(TabCatalog.IsCard))
        {
            Assert.AreNotEqual("Unavailable", RendererFor(item), item.ToString());
        }
    }

    [TestMethod]
    public void EveryHeaderMapsToTheHeaderRenderer()
    {
        foreach (var header in TabCatalog.Headers)
        {
            Assert.AreEqual("Header", RendererFor(header), header.ToString());
        }
    }

    [TestMethod]
    public void CardsThatOwnAnotherTabsStateStayUnavailableOnCustomTabs()
    {
        foreach (var item in new[]
                 {
                     TabItemId.InfoOverview, TabItemId.InfoTyres, TabItemId.InfoSoftware,
                     TabItemId.ControlsCharging, TabItemId.ControlsEngine, TabItemId.ControlsRoutines,
                     TabItemId.HistoryOverview, TabItemId.HistoryTrips, TabItemId.VehicleMore
                 })
        {
            Assert.AreEqual("Unavailable", RendererFor(item), item.ToString());
        }
    }

    [TestMethod]
    public void PlanHasARendererForTheRequiredPortableCards()
    {
        foreach (var item in new[]
                 {
                     TabItemId.VehicleOpenings, TabItemId.VehicleTyres, TabItemId.VehicleLocation,
                     TabItemId.ControlsAccess, TabItemId.ControlsWindowsLocate, TabItemId.ControlsOta
                 })
        {
            Assert.IsTrue(PlanDraws(item), item.ToString());
        }

        Assert.AreEqual("NowDetail", RendererFor(TabItemId.VehicleOpenings));
        Assert.AreEqual("PlanControls", RendererFor(TabItemId.ControlsAccess));
        Assert.AreEqual("PlanControls", RendererFor(TabItemId.ControlsOta));
    }

    [TestMethod]
    public void TheDefaultPlanRosterDoesNotLeakCarOnlyControls()
    {
        var composition = TabComposition.Default;
        var visible = composition.VisibleCards(TabRef.Controls);

        CollectionAssert.DoesNotContain(visible.ToArray(), TabItemId.ControlsAccess);
        CollectionAssert.DoesNotContain(visible.ToArray(), TabItemId.ControlsWindowsLocate);
        CollectionAssert.DoesNotContain(visible.ToArray(), TabItemId.ControlsOta);

        // The renderer exists, so a reader may place them deliberately.
        Assert.IsTrue(PlanDraws(TabItemId.ControlsAccess));
        Assert.IsTrue(PlanDraws(TabItemId.ControlsWindowsLocate));
        Assert.IsTrue(PlanDraws(TabItemId.ControlsOta));
    }
}
