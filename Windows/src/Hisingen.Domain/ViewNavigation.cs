namespace Hisingen.Domain;

/// <summary>The four shipped surfaces that own a native page. Settings is managed elsewhere.</summary>
public enum ViewSurface
{
    Now = 1,
    Plan = 2,
    Log = 3,
    Car = 4
}

/// <summary>
/// Stable surface tokens and their accessible names. The tokens are the shipped tab titles in
/// lower case, so a link written by an earlier build still resolves after a title edit.
/// </summary>
public static class ViewSurfaces
{
    public static ViewSurface FromTab(BuiltInTab tab) => tab switch
    {
        BuiltInTab.Vehicle => ViewSurface.Now,
        BuiltInTab.Controls => ViewSurface.Plan,
        BuiltInTab.History => ViewSurface.Log,
        BuiltInTab.Info => ViewSurface.Car,
        _ => throw new ArgumentOutOfRangeException(nameof(tab), tab, "The tab has no page.")
    };

    public static BuiltInTab Tab(ViewSurface surface) => surface switch
    {
        ViewSurface.Now => BuiltInTab.Vehicle,
        ViewSurface.Plan => BuiltInTab.Controls,
        ViewSurface.Log => BuiltInTab.History,
        ViewSurface.Car => BuiltInTab.Info,
        _ => throw new ArgumentOutOfRangeException(nameof(surface), surface, "Unknown surface.")
    };

    /// <summary>Accepts page tokens and the raw tab ids kept in saved layouts.</summary>
    public static bool TryParse(string? token, out ViewSurface surface)
    {
        surface = default;
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        switch (token.Trim().ToLowerInvariant())
        {
            case "now":
            case "vehicle":
                surface = ViewSurface.Now;
                return true;
            case "plan":
            case "controls":
                surface = ViewSurface.Plan;
                return true;
            case "log":
            case "history":
                surface = ViewSurface.Log;
                return true;
            case "car":
            case "info":
                surface = ViewSurface.Car;
                return true;
            default:
                return false;
        }
    }

    public static string Token(ViewSurface surface) => surface switch
    {
        ViewSurface.Now => "now",
        ViewSurface.Plan => "plan",
        ViewSurface.Log => "log",
        ViewSurface.Car => "car",
        _ => string.Empty
    };

    public static string AccessibleName(ViewSurface surface) => BuiltInTabs.Title(Tab(surface));
}

/// <summary>Where the reader ended up, with the card or section anchor when there is one.</summary>
public readonly record struct NavigationEntry(ViewSurface Surface, string? AnchorId);

/// <summary>A parsed deep link held until the reader explicitly confirms it.</summary>
public readonly record struct DeepLinkRequest(string Link, ViewSurface Surface, string? AnchorId);

public enum DeepLinkStatus
{
    Ignored = 1,
    NeedsConfirmation = 2,
    Navigated = 3
}

public readonly record struct DeepLinkResult(ViewNavigation State, DeepLinkStatus Status);

/// <summary>
/// Pure navigation state for the four native pages. Every operation returns a state; nothing
/// reads live data, platform APIs or the clipboard. A deep link never moves the reader until it
/// is confirmed, matching the banner activation gate.
/// </summary>
public sealed record ViewNavigation
{
    public const int HistoryLimit = 32;

    public static ViewNavigation Initial { get; } = new(
        new NavigationEntry(ViewSurface.Now, null), [], [], null);

    private ViewNavigation(
        NavigationEntry current,
        IReadOnlyList<NavigationEntry> backStack,
        IReadOnlyList<NavigationEntry> forwardStack,
        DeepLinkRequest? pendingDeepLink)
    {
        Current = current;
        BackStack = Array.AsReadOnly<NavigationEntry>([.. backStack]);
        ForwardStack = Array.AsReadOnly<NavigationEntry>([.. forwardStack]);
        PendingDeepLink = pendingDeepLink;
    }

    public NavigationEntry Current { get; }

    public ViewSurface SelectedTab => Current.Surface;

    public string? AnchorId => Current.AnchorId;

    public IReadOnlyList<NavigationEntry> BackStack { get; }

    public IReadOnlyList<NavigationEntry> ForwardStack { get; }

    public DeepLinkRequest? PendingDeepLink { get; init; }

    public bool CanGoBack => BackStack.Count > 0;

    public bool CanGoForward => ForwardStack.Count > 0;

    public ViewNavigation SelectTab(ViewSurface surface, string? anchorId = null) =>
        MoveTo(new NavigationEntry(surface, Anchor(anchorId)));

    public ViewNavigation SelectTab(BuiltInTab tab, string? anchorId = null) =>
        SelectTab(ViewSurfaces.FromTab(tab), anchorId);

    public ViewNavigation GoBack()
    {
        if (!CanGoBack)
        {
            return CancelPending();
        }

        var previous = BackStack[^1];
        var back = new List<NavigationEntry>(BackStack);
        back.RemoveAt(back.Count - 1);
        var forward = new List<NavigationEntry>(ForwardStack) { Current };
        return new ViewNavigation(previous, back, forward, null);
    }

    public ViewNavigation GoForward()
    {
        if (!CanGoForward)
        {
            return CancelPending();
        }

        var next = ForwardStack[^1];
        var forward = new List<NavigationEntry>(ForwardStack);
        forward.RemoveAt(forward.Count - 1);
        var back = new List<NavigationEntry>(BackStack) { Current };
        return new ViewNavigation(next, back, forward, null);
    }

    /// <summary>
    /// Parses <c>hisingen://now</c> or <c>hisingen://car/powertrain</c>. A bare surface token is
    /// accepted for in-app links. Anything with a query, a second path segment or an unknown
    /// surface is ignored, so a banner cannot smuggle a command into a navigation.
    /// </summary>
    public DeepLinkResult OpenDeepLink(string? link, bool confirmed = false)
    {
        if (!TryParseDeepLink(link, out var surface, out var anchor))
        {
            return new DeepLinkResult(this, DeepLinkStatus.Ignored);
        }

        var request = new DeepLinkRequest(link!.Trim(), surface, anchor);
        if (!confirmed)
        {
            return new DeepLinkResult(this with { PendingDeepLink = request }, DeepLinkStatus.NeedsConfirmation);
        }

        return new DeepLinkResult(MoveTo(new NavigationEntry(surface, anchor)), DeepLinkStatus.Navigated);
    }

    /// <summary>Applies the link the reader just confirmed; a second confirmation does nothing.</summary>
    public ViewNavigation ConfirmPending() =>
        PendingDeepLink is { } pending
            ? MoveTo(new NavigationEntry(pending.Surface, pending.AnchorId))
            : this;

    /// <summary>Explicit selection, back or forward dismisses an unconfirmed link.</summary>
    public ViewNavigation CancelPending() =>
        PendingDeepLink is null ? this : this with { PendingDeepLink = null };

    public static bool TryParseDeepLink(string? link, out ViewSurface surface, out string? anchorId)
    {
        surface = default;
        anchorId = null;
        if (string.IsNullOrWhiteSpace(link))
        {
            return false;
        }

        var value = link.Trim();
        const string scheme = "hisingen://";
        if (value.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            value = value[scheme.Length..];
        }

        var parts = value.Split('/', 2);
        if (!ViewSurfaces.TryParse(parts[0], out surface))
        {
            return false;
        }

        if (parts.Length == 1)
        {
            return true;
        }

        anchorId = Anchor(parts[1]);
        return anchorId is not null;
    }

    private ViewNavigation MoveTo(NavigationEntry entry)
    {
        if (entry == Current)
        {
            return CancelPending();
        }

        var back = new List<NavigationEntry>(BackStack) { Current };
        if (back.Count > HistoryLimit)
        {
            back.RemoveAt(0);
        }

        return new ViewNavigation(entry, back, [], null);
    }

    private static string? Anchor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var anchor = value.Trim();
        foreach (var character in anchor)
        {
            if (!char.IsLetterOrDigit(character) && character is not ('-' or '_' or '.'))
            {
                return null;
            }
        }

        return anchor;
    }
}

/// <summary>What a surface may draw. Loading, empty and unavailable are never a value.</summary>
public enum SurfaceDataState
{
    Loading = 1,
    Empty = 2,
    Unavailable = 3,
    Ready = 4
}

/// <summary>A value with the reason it can be shown, or a state with no value at all.</summary>
public readonly record struct SurfaceReadout(SurfaceDataState State, string? Value, string Reason)
{
    public bool HasValue => State == SurfaceDataState.Ready && Value is not null;

    public string DisplayText => HasValue
        ? Value!
        : State switch
        {
            SurfaceDataState.Loading => "Loading",
            SurfaceDataState.Empty => "No content",
            _ => "Unavailable"
        };
}

/// <summary>
/// The shared rendering gate for the native surfaces. A missing reading stays unavailable: no
/// zero, no stale number and no empty claim. An empty history is a true empty state, not an
/// unknown reading, and a cached observation may carry a value only with its provenance reason.
/// </summary>
public static class SurfaceReadouts
{
    public static SurfaceReadout Loading() => new(SurfaceDataState.Loading, null, "loading");

    public static SurfaceReadout Empty() => new(SurfaceDataState.Empty, null, "empty");

    public static SurfaceReadout Ready(string? value, string reason = "reported")
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text)
            ? Unavailable("not-reported")
            : new SurfaceReadout(SurfaceDataState.Ready, text, Token(reason));
    }

    public static SurfaceReadout Unavailable(string reason) =>
        new(SurfaceDataState.Unavailable, null, Token(reason));

    public static SurfaceReadout FromNowCard(NowCardAvailability availability, string? value) =>
        availability == NowCardAvailability.Drawable
            ? Ready(value)
            : Unavailable(availability switch
            {
                NowCardAvailability.NotSignedIn => "not-signed-in",
                NowCardAvailability.SwitchedOff => "switched-off",
                NowCardAvailability.NotSupported => "not-supported",
                _ => "not-reported"
            });

    public static SurfaceReadout FromNowCard(
        NowCardKind kind,
        NowPlacementContext context,
        IReadOnlySet<NowFeatureFlag> enabledFeatures,
        string? value) =>
        FromNowCard(kind.PlacementAvailability(enabledFeatures, context), value);

    public static SurfaceReadout FromSpecification(SpecificationAvailabilityVerdict verdict, string? value) =>
        verdict.IsRenderable
            ? Ready(value, verdict.CodeText)
            : Unavailable(verdict.CodeText);

    public static SurfaceReadout FromHistory(int recordCount, string? value) =>
        recordCount > 0 ? Ready(value) : Empty();

    public static SurfaceReadout FromSettings(
        SettingsDestination destination,
        bool signedIn,
        IReadOnlySet<string> enabledFeatures)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return SettingsCatalog.Visible([destination], signedIn, enabledFeatures).Count == 1
            ? Ready(destination.LabelKey)
            : Unavailable("gated");
    }

    private static string Token(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return "not-reported";
        }

        return reason.Trim().ToLowerInvariant().Replace(' ', '-');
    }
}
