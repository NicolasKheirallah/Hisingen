using Hisingen.App.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

[TestClass]
public sealed class PlanSurfaceStateTests
{
    [TestMethod]
    public void FullPlanShowsTheLoadingState()
    {
        var state = PlanSurfaceStateRules.Evaluate(
            isLoading: true,
            composedCardOnly: false,
            nothingReported: false,
            placedControls: true,
            anyControl: true);

        Assert.IsTrue(state.Loading);
        Assert.IsFalse(state.Empty);
        Assert.IsFalse(state.NoControls);
    }

    [TestMethod]
    public void ComposedCardDoesNotShowThePageLevelLoadingState()
    {
        var state = PlanSurfaceStateRules.Evaluate(
            isLoading: true,
            composedCardOnly: true,
            nothingReported: true,
            placedControls: true,
            anyControl: false);

        Assert.IsFalse(state.Loading);
    }

    [TestMethod]
    public void ComposedCardDoesNotShowThePageLevelEmptyOrNoControlStates()
    {
        var state = PlanSurfaceStateRules.Evaluate(
            isLoading: false,
            composedCardOnly: true,
            nothingReported: true,
            placedControls: true,
            anyControl: false);

        Assert.IsFalse(state.Loading);
        Assert.IsFalse(state.Empty);
        Assert.IsFalse(state.NoControls);
    }
}
