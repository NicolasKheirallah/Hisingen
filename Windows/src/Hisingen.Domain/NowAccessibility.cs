namespace Hisingen.Domain;

/// <summary>The lock glyph a card draws; an unreported lock still gets its own explicit drawing.</summary>
public static class NowLockGlyph
{
    public const string Locked = "NowIconLocks";
    public const string Unlocked = "NowIconLocksOpen";
    public const string Unknown = "NowIconLocksUnknown";

    public static string For(bool? isLocked) => isLocked switch
    {
        true => Locked,
        false => Unlocked,
        _ => Unknown
    };
}

/// <summary>
/// The value an assistive-technology range action may request. Values outside the vehicle's
/// admitted range are ignored rather than clamped, so an adjuster can never ask for a limit the
/// car did not advertise.
/// </summary>
public static class NowLimitAutomation
{
    public static int? Requested(double value, IntegerRange range)
    {
        if (!double.IsFinite(value))
        {
            return null;
        }

        var rounded = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        return rounded >= range.Lower && rounded <= range.Upper ? rounded : null;
    }
}
