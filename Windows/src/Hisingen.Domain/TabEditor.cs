namespace Hisingen.Domain;

/// <summary>
/// The facts the editor reads when it says why a card can or cannot be drawn. A false reading is
/// an absent reading, not a zero: the editor reports it without inventing data.
/// </summary>
public readonly record struct TabEditorContext(
    bool SignedIn = true,
    bool Capability = true,
    bool Reported = true)
{
    public static TabEditorContext Available => new(true, true, true);
}

/// <summary>Stable keys for the reason a row is presented the way it is.</summary>
public static class TabEditorReason
{
    public const string Drawable = "drawable";
    public const string SwitchedOff = "switched-off";
    public const string NotReported = "not-reported";
    public const string Unsupported = "unsupported";
    public const string NotSignedIn = "not-signed-in";
}

/// <summary>
/// One row of the editor: its persistent identifier, its state on this tab, and what the reader
/// is allowed to do with it. Aliases keep their stored spelling; interpretation is canonical.
/// </summary>
public readonly record struct TabEditorPlacement(
    TabItemId Item,
    TabRef Tab,
    PlacementMode Mode,
    string StableId,
    bool Placed,
    bool CanAdd,
    bool CanToggle,
    string Reason)
{
    public bool IsDrawable => Mode == PlacementMode.Drawable;

    public bool IsUnavailable => Mode is PlacementMode.Unsupported
        or PlacementMode.NotSignedIn or PlacementMode.NotReported;
}

/// <summary>
/// The tab/card editor surface over a composition. It keeps the catalog's raw identifiers,
/// resolves aliases to the card readers see today, and never changes a feature opt-in when it
/// writes a placement. The caller's composition is edited in place, so saves keep one owner.
/// </summary>
public sealed class TabEditor
{
    public TabEditor(TabComposition composition)
    {
        ArgumentNullException.ThrowIfNull(composition);
        Composition = composition;
    }

    public TabEditor() : this(TabComposition.Default)
    {
    }

    public TabComposition Composition { get; }

    // MARK: - Identifiers

    public string StableId(TabItemId item) => TabCatalog.Id(item);

    public TabItemId? ResolveItem(string? stableId) => TabCatalog.Resolve(stableId);

    public TabRef? ResolveTab(string? storageKey) => TabRef.FromStorageKey(storageKey);

    public string StorageKey(TabRef tab) => tab.StorageKey;

    public TabItemId Canonical(TabItemId item) => TabCatalog.Canonical(item);

    public bool IsAlias(TabItemId item) => TabCatalog.IsAlias(item);

    public bool IsRetired(TabItemId item) => TabCatalog.IsRetired(TabCatalog.Canonical(item));

    // MARK: - Placement

    /// <summary>
    /// What the Settings row may say about an item. Source precedence is not signed in, then
    /// unsupported, then switched off; a card with no reported reading is reported last.
    /// </summary>
    public PlacementMode Mode(TabItemId item, TabRef tab, TabEditorContext context)
    {
        var canonical = TabCatalog.Canonical(item);
        if (TabCatalog.Entry(canonical) is null || TabCatalog.IsRetired(canonical))
        {
            return PlacementMode.Unsupported;
        }

        var feature = TabCatalog.PrimaryFeature(canonical);
        var featureEnabled = feature is null || Composition.IsFeatureEnabled(feature.Value);
        var placement = Composition.IsHidden(canonical, tab)
            ? PlacementMode.SwitchedOff
            : PlacementMode.Drawable;
        var mode = TabAvailability.Evaluate(
            canonical, featureEnabled, context.Capability, context.SignedIn, placement);
        return mode == PlacementMode.Drawable && !context.Reported
            ? PlacementMode.NotReported
            : mode;
    }

    /// <summary>The full presentation of a row, including its usable actions.</summary>
    public TabEditorPlacement Describe(TabItemId item, TabRef tab, TabEditorContext context)
    {
        var canonical = TabCatalog.Canonical(item);
        var mode = Mode(canonical, tab, context);
        var renderable = CanPlace(canonical, tab);
        var placed = Composition.Items(tab).Contains(canonical);
        var actionable = mode is PlacementMode.Drawable or PlacementMode.SwitchedOff;
        return new TabEditorPlacement(
            item,
            tab,
            mode,
            StableId(item),
            placed,
            renderable && actionable && !placed,
            renderable && placed && actionable,
            ReasonFor(mode));
    }

    /// <summary>Puts an item on a tab or takes it off. An alias is stored as its current card.</summary>
    public bool SetPlaced(TabItemId item, TabRef tab, bool placed)
    {
        var canonical = TabCatalog.Canonical(item);
        if (!CanPlace(canonical, tab))
        {
            return false;
        }

        var before = IsPlaced(canonical, tab);
        if (placed)
        {
            Composition.AddItem(canonical, tab);
        }
        else
        {
            Composition.RemoveItem(canonical, tab);
        }

        return before != IsPlaced(canonical, tab);
    }

    /// <summary>Flips the placement switch without moving an item between tabs.</summary>
    public bool SetShown(TabItemId item, TabRef tab, bool shown)
    {
        var canonical = TabCatalog.Canonical(item);
        if (!Composition.Items(tab).Contains(canonical))
        {
            return false;
        }

        var before = Composition.Shows(canonical, tab);
        Composition.SetItem(canonical, shown, tab);
        return before != Composition.Shows(canonical, tab);
    }

    public bool ToggleShown(TabItemId item, TabRef tab) =>
        SetShown(item, tab, !Composition.Shows(TabCatalog.Canonical(item), tab));

    public bool SetViewType(CardViewType type, TabItemId item, TabRef tab)
    {
        var canonical = TabCatalog.Canonical(item);
        var before = Composition.StoredViewType(canonical, tab);
        Composition.SetViewType(type, canonical, tab);
        return before != Composition.StoredViewType(canonical, tab);
    }

    // MARK: - Order

    public IReadOnlyList<TabItemId> CanonicalOrder(IEnumerable<TabItemId> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return TabCatalog.CanonicalOrder(items);
    }

    /// <summary>Sorts the items already on a tab; retired ids and duplicate aliases fall away.</summary>
    public bool RestoreCanonicalOrder(TabRef tab)
    {
        var current = Composition.Items(tab);
        var ordered = TabCatalog.CanonicalOrder(current);
        if (ordered.SequenceEqual(current.Select(TabCatalog.Canonical)))
        {
            return false;
        }

        Composition.SetItems(ordered, tab);
        return true;
    }

    /// <summary>Restores a shipped tab's original cards, order, switches and card forms.</summary>
    public bool ResetTab(TabRef tab)
    {
        if (tab.BuiltIn is not { } builtIn || builtIn == BuiltInTab.Settings)
        {
            return false;
        }

        var shipped = TabCatalog.DefaultItems(builtIn);
        Composition.SetItems(shipped, tab);
        Composition.ClearViewTypes(tab);
        foreach (var item in shipped)
        {
            Composition.SetItem(item, true, tab);
        }

        return true;
    }

    // MARK: - Custom tabs

    /// <summary>
    /// Creates a tab with the given stable id. A supplied id is refused if it is blank or already
    /// used, so a restored layout cannot create two tabs under one storage key.
    /// </summary>
    public TabRef? AddCustomTab(string name, string? id = null, string symbol = "square.grid.2x2")
    {
        if (id is null)
        {
            return Composition.AddCustomTab(name, symbol);
        }

        if (string.IsNullOrWhiteSpace(id)
            || Composition.CustomTabs.Any(tab => string.Equals(tab.Id, id, StringComparison.Ordinal)))
        {
            return null;
        }

        var proposed = name.Trim();
        var custom = new CustomTab(id, UniqueName(proposed.Length == 0 ? "My Tab" : proposed), symbol);
        Composition.CustomTabs.Add(custom);
        return custom.Reference;
    }

    /// <summary>Renames the label only: the id, storage key and placed cards are untouched.</summary>
    public bool RenameCustomTab(string id, string name)
    {
        if (string.IsNullOrWhiteSpace(id)
            || string.IsNullOrWhiteSpace(name)
            || Composition.CustomTab(id) is not { } tab)
        {
            return false;
        }

        Composition.Rename(id, name);
        return Composition.CustomTab(id)?.Name != tab.Name;
    }

    /// <summary>Deletes a tab and every placement stored under its stable key.</summary>
    public bool DeleteCustomTab(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || Composition.CustomTab(id) is null)
        {
            return false;
        }

        var key = TabRef.Custom(id).StorageKey;
        Composition.RemoveCustomTab(id);
        return Composition.CustomTab(id) is null && !Composition.TabContents.ContainsKey(key);
    }

    // MARK: - Features

    public bool IsFeatureEnabled(AppFeature feature) => Composition.IsFeatureEnabled(feature);

    /// <summary>
    /// Writes a permission alone. No tab, card, placement, switch, view type or order is changed.
    /// </summary>
    public bool SetFeature(AppFeature feature, bool enabled)
    {
        var before = Composition.IsFeatureEnabled(feature);
        Composition.SetFeature(feature, enabled);
        return before != Composition.IsFeatureEnabled(feature);
    }

    // MARK: - Snapshots and moves

    public TabComposition Snapshot() => new(Composition);

    /// <summary>Copies a captured composition back without replacing the caller's instance.</summary>
    public void Restore(TabComposition snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        CopyInto(Composition, snapshot);
    }

    public TabEditorMove MoveCard(TabItemId item, TabRef tab, int offset) =>
        TabEditorMove.Card(this, item, tab, offset);

    public TabEditorMove MoveCardTo(TabItemId item, TabItemId target, TabRef tab) =>
        TabEditorMove.CardTo(this, item, target, tab);

    public TabEditorMove MoveTab(TabRef tab, int offset) => TabEditorMove.Tab(this, tab, offset);

    public TabEditorMove MoveTabTo(TabRef tab, TabRef target) => TabEditorMove.TabTo(this, tab, target);

    private bool IsPlaced(TabItemId canonical, TabRef tab) =>
        Composition.Items(tab).Contains(canonical) && Composition.Shows(canonical, tab);

    private static bool CanPlace(TabItemId canonical, TabRef tab) =>
        TabCatalog.Entry(canonical) is not null
        && !TabCatalog.IsRetired(canonical)
        && TabCatalog.CanRender(canonical, tab)
        && (tab.BuiltIn is not null || TabCatalog.StandaloneItems.Contains(canonical));

    private static string ReasonFor(PlacementMode mode) => mode switch
    {
        PlacementMode.Drawable => TabEditorReason.Drawable,
        PlacementMode.SwitchedOff => TabEditorReason.SwitchedOff,
        PlacementMode.NotReported => TabEditorReason.NotReported,
        PlacementMode.Unsupported => TabEditorReason.Unsupported,
        PlacementMode.NotSignedIn => TabEditorReason.NotSignedIn,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private string UniqueName(string proposed)
    {
        if (Composition.CustomTabs.All(tab => tab.Name != proposed))
        {
            return proposed;
        }

        var index = 2;
        while (Composition.CustomTabs.Any(tab => tab.Name == proposed + " " + index))
        {
            index++;
        }

        return proposed + " " + index;
    }

    private static void CopyInto(TabComposition target, TabComposition source)
    {
        target.Version = source.Version;
        target.TabContents = source.TabContents.ToDictionary(
            entry => entry.Key, entry => new List<TabItemId>(entry.Value), StringComparer.Ordinal);
        target.HiddenItems = new HashSet<TabItemId>(source.HiddenItems);
        target.HiddenPlacements = source.HiddenPlacements.ToDictionary(
            entry => entry.Key, entry => new HashSet<TabItemId>(entry.Value), StringComparer.Ordinal);
        target.CardViewTypes = source.CardViewTypes.ToDictionary(
            entry => entry.Key,
            entry => new Dictionary<TabItemId, CardViewType>(entry.Value),
            StringComparer.Ordinal);
        target.HiddenTabs = new HashSet<BuiltInTab>(source.HiddenTabs);
        target.CustomTabs = source.CustomTabs.Select(tab => tab with { }).ToList();
        target.TabOrder = new List<string>(source.TabOrder);
        target.EnabledFeatures = new HashSet<AppFeature>(source.EnabledFeatures);
    }
}

/// <summary>Whether a move rearranges cards or tabs.</summary>
public enum TabEditorMoveKind
{
    Card,
    Tab
}

/// <summary>
/// A reversible editor move. The tab and target are stored as stable keys, not positions, and
/// undo restores the composition captured before the move.
/// </summary>
public sealed record TabEditorMove
{
    private TabEditorMove(
        TabEditorMoveKind kind,
        string tabStorageKey,
        TabItemId? item,
        string? targetStorageKey,
        TabItemId? targetItem,
        int offset,
        TabComposition before)
    {
        Kind = kind;
        TabStorageKey = tabStorageKey;
        Item = item;
        TargetStorageKey = targetStorageKey;
        TargetItem = targetItem;
        Offset = offset;
        Before = before;
    }

    public TabEditorMoveKind Kind { get; }

    public string TabStorageKey { get; }

    public TabItemId? Item { get; }

    public string? TargetStorageKey { get; }

    public TabItemId? TargetItem { get; }

    public int Offset { get; }

    public TabComposition Before { get; }

    public bool Applied { get; private set; }

    public static TabEditorMove Card(TabEditor editor, TabItemId item, TabRef tab, int offset)
    {
        ArgumentNullException.ThrowIfNull(editor);
        var canonical = TabCatalog.Canonical(item);
        var move = new TabEditorMove(
            TabEditorMoveKind.Card, tab.StorageKey, canonical, null, null, offset, editor.Snapshot());
        if (offset != 0 && TabRef.FromStorageKey(move.TabStorageKey) is { } target
            && editor.Composition.CanMove(canonical, target, offset))
        {
            editor.Composition.Move(canonical, target, offset);
            move.Applied = true;
        }

        return move;
    }

    public static TabEditorMove CardTo(TabEditor editor, TabItemId item, TabItemId target, TabRef tab)
    {
        ArgumentNullException.ThrowIfNull(editor);
        var canonical = TabCatalog.Canonical(item);
        var destination = TabCatalog.Canonical(target);
        var move = new TabEditorMove(
            TabEditorMoveKind.Card, tab.StorageKey, canonical, null, destination, 0, editor.Snapshot());
        if (canonical != destination
            && TabRef.FromStorageKey(move.TabStorageKey) is { } placedOn
            && editor.Composition.Items(placedOn).Contains(canonical)
            && editor.Composition.Items(placedOn).Contains(destination))
        {
            editor.Composition.Move(canonical, destination, placedOn);
            move.Applied = true;
        }

        return move;
    }

    public static TabEditorMove Tab(TabEditor editor, TabRef tab, int offset)
    {
        ArgumentNullException.ThrowIfNull(editor);
        var move = new TabEditorMove(
            TabEditorMoveKind.Tab, tab.StorageKey, null, null, null, offset, editor.Snapshot());
        if (offset != 0 && TabRef.FromStorageKey(move.TabStorageKey) is { } source
            && editor.Composition.CanMoveTab(source, offset))
        {
            editor.Composition.MoveTab(source, offset);
            move.Applied = true;
        }

        return move;
    }

    public static TabEditorMove TabTo(TabEditor editor, TabRef tab, TabRef target)
    {
        ArgumentNullException.ThrowIfNull(editor);
        var move = new TabEditorMove(
            TabEditorMoveKind.Tab, tab.StorageKey, null, target.StorageKey, null, 0, editor.Snapshot());
        var order = editor.Composition.OrderedTabs();
        if (TabRef.FromStorageKey(move.TabStorageKey) is { } source
            && move.TargetStorageKey is { } targetKey
            && TabRef.FromStorageKey(targetKey) is { } destination
            && source != destination && order.Contains(source) && order.Contains(destination))
        {
            editor.Composition.MoveTab(source, destination);
            move.Applied = true;
        }

        return move;
    }

    /// <summary>Restores the captured composition; a move that never applied is left alone.</summary>
    public void Undo(TabEditor editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        if (!Applied)
        {
            return;
        }

        editor.Restore(Before);
        Applied = false;
    }
}
