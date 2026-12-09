namespace Hisingen.Domain;

/// <summary>The one reason the Now status line names, in the order the reader must see it.</summary>
public enum NowStatusReason
{
    Loading = 1,
    Offline,
    Cached,
    Stale,
    NotSignedIn,
    SwitchedOff,
    Reported,
    Partial,
    NotReported
}

/// <summary>One expected Now readout. A card readout is skipped when its card is not placed.</summary>
public readonly record struct NowStatusReadout(NowCardKind? Card, bool HasReading);

/// <summary>
/// The Now status decision. Offline and cached readings outrank a sign-in prompt because the
/// reader can still act on what is drawn, and a card the reader removed from the composition
/// never makes the remaining readings look partial.
/// </summary>
public static class NowStatusDecision
{
    public static NowStatusReason Reason(
        bool isLoading,
        bool isOffline,
        bool isCached,
        bool isStale,
        bool isSignedIn,
        int enabledFeatureCount,
        IReadOnlyList<TabItemId>? composition,
        IEnumerable<NowStatusReadout> readouts)
    {
        ArgumentNullException.ThrowIfNull(readouts);

        if (isLoading)
        {
            return NowStatusReason.Loading;
        }

        if (isOffline)
        {
            return NowStatusReason.Offline;
        }

        if (isCached)
        {
            return NowStatusReason.Cached;
        }

        if (isStale)
        {
            return NowStatusReason.Stale;
        }

        if (!isSignedIn)
        {
            return NowStatusReason.NotSignedIn;
        }

        if (enabledFeatureCount == 0)
        {
            return NowStatusReason.SwitchedOff;
        }

        var visible = readouts
            .Where(readout => readout.Card is not { } card || IsPlaced(composition, card))
            .Select(readout => readout.HasReading);
        return FunctionalUxPresentation.ClassifyReadouts(visible) switch
        {
            FunctionalUxReadoutCompleteness.Complete => NowStatusReason.Reported,
            FunctionalUxReadoutCompleteness.Partial => NowStatusReason.Partial,
            _ => NowStatusReason.NotReported
        };
    }

    /// <summary>An absent composition means the shipped layout, which contains every card.</summary>
    public static bool IsPlaced(IReadOnlyList<TabItemId>? composition, NowCardKind card) =>
        composition is null || composition.Contains(card.VehicleItem());

    /// <summary>The composition slot a Now card is mounted under.</summary>
    public static TabItemId VehicleItem(this NowCardKind kind) => kind switch
    {
        NowCardKind.Hero => TabItemId.VehicleHero,
        NowCardKind.Receipts => TabItemId.VehicleReceipts,
        NowCardKind.Attention => TabItemId.VehicleAttention,
        NowCardKind.Exceptions => TabItemId.VehicleExceptions,
        NowCardKind.Weather => TabItemId.VehicleWeather,
        NowCardKind.Charging => TabItemId.VehicleCharging,
        NowCardKind.HomeCharger => TabItemId.VehicleHomeCharger,
        NowCardKind.FuelEngine => TabItemId.VehicleFuelEngine,
        NowCardKind.Readiness => TabItemId.VehicleReadiness,
        NowCardKind.Openings => TabItemId.VehicleOpenings,
        NowCardKind.Tyres => TabItemId.VehicleTyres,
        NowCardKind.Location => TabItemId.VehicleLocation,
        _ => TabItemId.VehicleHero
    };

    /// <summary>The stable token the page uses for its localized status line.</summary>
    public static string Key(this NowStatusReason reason) => reason switch
    {
        NowStatusReason.Loading => "loading",
        NowStatusReason.Offline => "offline",
        NowStatusReason.Cached => "cached",
        NowStatusReason.Stale => "stale",
        NowStatusReason.NotSignedIn => "not-signed-in",
        NowStatusReason.SwitchedOff => "switched-off",
        NowStatusReason.Partial => "partial",
        NowStatusReason.NotReported => "not-reported",
        _ => "reported"
    };
}
