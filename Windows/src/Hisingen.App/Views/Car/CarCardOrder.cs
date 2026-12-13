using Hisingen.App.Platform;

namespace Hisingen.App.Views.Car;

/// <summary>
/// Merges the visible Info sections and command cards by the reader's composition rank. A rank
/// is the position of the item's anchor in the saved layout; unnamed items sort last and keep
/// the builder order, with a section winning a tie so the page does not shuffle on refresh.
/// </summary>
public static class CarCardOrder
{
    public static IReadOnlyList<object> Merge(
        IReadOnlyList<CarInfoSection> sections,
        IReadOnlyList<CarCommandCard> commands,
        Func<string, int> rank)
    {
        ArgumentNullException.ThrowIfNull(sections);
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(rank);

        var merged = new List<object>(sections.Count + commands.Count);
        var sectionIndex = 0;
        var commandIndex = 0;
        while (sectionIndex < sections.Count || commandIndex < commands.Count)
        {
            var takeSection = commandIndex >= commands.Count
                || (sectionIndex < sections.Count
                    && rank(sections[sectionIndex].AnchorId) <= rank(commands[commandIndex].Id));
            merged.Add(takeSection ? sections[sectionIndex++] : commands[commandIndex++]);
        }

        return merged;
    }
}

/// <summary>One entry in the Car jump menu: a section or a command card, in the page's order.</summary>
public sealed record CarJumpEntry(
    string Id,
    string Title,
    string AutomationName,
    string AutomationHelp,
    bool IsCommand);

/// <summary>
/// Builds the jump menu from every composed section and command card, not only the sections in
/// the active filter. The saved composition decides the order, exactly as it does for the page.
/// </summary>
public static class CarJumpMenu
{
    public static IReadOnlyList<CarJumpEntry> Build(
        IReadOnlyList<CarInfoSection> sections,
        IReadOnlyList<CarCommandCard> commands,
        Func<string, int> rank)
    {
        ArgumentNullException.ThrowIfNull(sections);
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(rank);

        return CarCardOrder.Merge(sections, commands, rank)
            .Select(item => item switch
            {
                CarInfoSection section => new CarJumpEntry(
                    section.AnchorId,
                    section.HeadingText,
                    section.AutomationName,
                    section.AutomationHelpText,
                    IsCommand: false),
                CarCommandCard card => new CarJumpEntry(
                    card.Id,
                    card.Title,
                    card.AutomationName,
                    card.Note ?? card.Status,
                    IsCommand: true),
                _ => throw new InvalidOperationException(AppStrings.Get("Parity.TheJumpMenuOnlyMergesCarCards", AppStrings.Get("Parity.TheJumpMenuOnlyMergesCarCards", "The jump menu only merges Car cards.")))
            })
            .ToArray();
    }
}

/// <summary>The header, VIN and factory figures follow the Overview card and the active filter.</summary>
public static class CarChromeRules
{
    public const string OverviewAnchor = "overview";

    public static bool ShowsHeader(
        bool canExposeIdentity, bool overviewComposed, CarInfoSegment segment) =>
        canExposeIdentity && overviewComposed
        && CarSectionComposition.Matches(segment, OverviewAnchor);

    /// <summary>
    /// Overview's jump target. The hero is static page chrome above the card list rather than a
    /// data-template item, so it cannot be moved between cards; this lightweight section gives the
    /// jump menu the same composition rank and visibility the pinned hero uses.
    /// </summary>
    public static CarInfoSection? OverviewSection(bool canExposeIdentity, bool overviewComposed) =>
        canExposeIdentity && overviewComposed
            ? new CarInfoSection(
                OverviewAnchor,
                CarPage.Text("Card.info-overview.AccessibleName", "Overview"),
                "Specifications",
                Array.Empty<CarInfoReading>())
            : null;
}
