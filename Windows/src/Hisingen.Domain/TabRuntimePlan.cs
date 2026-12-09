namespace Hisingen.Domain;

/// <summary>One tab the running shell draws, with the cards it may show.</summary>
public sealed record TabRuntimeTab(
    TabRef Ref,
    string Title,
    ViewSurface? Surface,
    IReadOnlyList<TabItemId> Items)
{
    /// <summary>A reader-built tab has no shipped page; its cards are composed from the catalogue.</summary>
    public bool IsCustom => Surface is null;

    public IReadOnlyList<TabItemId> Cards => Items.Where(TabCatalog.IsCard).ToArray();
}

/// <summary>
/// Turns the saved <see cref="TabComposition"/> into the tab bar and the visible card list for
/// each tab. The shell owns the controls; this type only decides what a running window may draw,
/// so the same plan is testable without WinUI.
/// </summary>
public static class TabRuntimePlan
{
    public static IReadOnlyList<TabRuntimeTab> Build(TabComposition composition)
    {
        ArgumentNullException.ThrowIfNull(composition);
        return composition.VisibleTabs()
            .Select(tab => new TabRuntimeTab(
                tab,
                composition.Title(tab),
                tab.BuiltIn is { } builtIn && builtIn != BuiltInTab.Settings
                    ? ViewSurfaces.FromTab(builtIn)
                    : null,
                composition.VisibleItems(tab)))
            .ToArray();
    }

    /// <summary>The tab that owns one shipped surface, or null when the reader hid it.</summary>
    public static TabRuntimeTab? Surface(
        IReadOnlyList<TabRuntimeTab> plan, ViewSurface surface)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.FirstOrDefault(tab => tab.Surface == surface);
    }
}
