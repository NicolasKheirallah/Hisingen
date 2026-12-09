namespace Hisingen.App.Views;

/// <summary>Which page-level Plan state is shown: a loading pass, an empty plan, or no controls.</summary>
public readonly record struct PlanSurfaceState(bool Loading, bool Empty, bool NoControls);

/// <summary>
/// Pure rules for the Plan page's three fallback states. A composed single-card host and a normal
/// page share the same answer, so no surface can show a blank canvas or a dash card instead of
/// naming what is missing.
/// </summary>
public static class PlanSurfaceStateRules
{
    public static PlanSurfaceState Evaluate(
        bool isLoading,
        bool composedCardOnly,
        bool nothingReported,
        bool placedControls,
        bool anyControl) =>
        new(
            // The composed card owns its planner's loading line; the page-level notice belongs
            // to the full Plan surface only.
            Loading: isLoading && !composedCardOnly,
            Empty: !isLoading && !composedCardOnly && nothingReported,
            NoControls: !isLoading && !composedCardOnly && !nothingReported
                && placedControls && !anyControl);
}
