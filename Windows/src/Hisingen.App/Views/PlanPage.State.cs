using Hisingen.Domain;

namespace Hisingen.App.Views;

/// <summary>Which page-level Plan state is shown: a loading pass, an empty plan, or no controls.</summary>
public readonly record struct PlanSurfaceState(bool Loading, bool Empty, bool NoControls);

/// <summary>
/// Pure rules for the Plan page's three fallback states. A composed single-card host shares the
/// empty/no-controls answer with the full page but keeps its own planner loading line, so no
/// surface shows a blank canvas or a dash card instead of naming what is missing.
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

/// <summary>
/// Pure placement rules for the two cards whose readings are display data independent of the
/// matching remote permission. A card leaves the page only when the reader switched it off in
/// composition; a permission the reader turned off keeps the card and disables its controls with
/// a visible reason instead of hiding readings the car already reported.
/// </summary>
public static class PlanCardModeRules
{
    public static PlacementMode Charging(
        bool placed, bool featureEnabled, bool capability, bool signedIn, bool reportedOrSchedules) =>
        !placed
            ? PlacementMode.SwitchedOff
            : TabAvailability.Evaluate(
                TabItemId.ControlsCharging, featureEnabled, capability, signedIn,
                reportedOrSchedules ? PlacementMode.Drawable : PlacementMode.NotReported);

    public static PlacementMode Planner(
        bool placed, bool featureEnabled, bool capability, bool signedIn, bool reportedOrFigures) =>
        !placed
            ? PlacementMode.SwitchedOff
            : TabAvailability.Evaluate(
                TabItemId.ControlsChargingPlanner, featureEnabled, capability, signedIn,
                reportedOrFigures ? PlacementMode.Drawable : PlacementMode.NotReported);
}

/// <summary>
/// What the climate card may claim. A temperature nobody reported is shown as missing, never as
/// the 21-degree default the steppers start from, and "off" is only claimed when some climate
/// reading actually arrived with the snapshot.
/// </summary>
public static class PlanClimateDisplayRules
{
    public static double? TemperatureToShow(double? saved, double? requested) => saved ?? requested;

    public static bool StatusReported(PlanClimateState state) =>
        state.CabinCelsius is not null
        || state.RequestedCelsius is not null
        || state.ExteriorCelsius is not null
        || state.MinutesRemaining is not null
        || state.PreCleaningActive
        || !string.IsNullOrWhiteSpace(state.StartReason)
        || state.SessionStartedAt is not null
        || state.SessionEndsAt is not null;
}

/// <summary>Whether the saved-locations list was reported at all, reported empty, or has rows.</summary>
public enum PlanSavedLocationsEmptyKind
{
    NotReported,
    Empty,
    HasRows
}

public static class PlanSavedLocationsRules
{
    public static PlanSavedLocationsEmptyKind EmptyKind(bool placesReported, int count) =>
        !placesReported
            ? PlanSavedLocationsEmptyKind.NotReported
            : count == 0 ? PlanSavedLocationsEmptyKind.Empty : PlanSavedLocationsEmptyKind.HasRows;
}

/// <summary>
/// A reported timer whose kind the account cannot author is read-only. The page says so beside
/// the list instead of silently offering Details where an Edit used to be.
/// </summary>
public static class PlanScheduleReadOnlyRules
{
    public static bool AnyReadOnly(
        IEnumerable<ScheduleKind> reportedKinds, IReadOnlySet<ScheduleKind> authoringKinds)
    {
        ArgumentNullException.ThrowIfNull(reportedKinds);
        ArgumentNullException.ThrowIfNull(authoringKinds);
        return reportedKinds.Any(kind =>
            kind != ScheduleKind.Departure && !authoringKinds.Contains(kind));
    }
}
