namespace Hisingen.Domain;

/// <summary>The shell banner a reading calls for. No notice is shown for an unselected or
/// onboarding shell; an expired sign-in outranks a cached reading, which outranks a stale one.</summary>
public enum ShellNoticeKind
{
    None,
    SignInExpired,
    RetainedData,
    StaleReading
}

/// <summary>Pure precedence for the one shell notice, shared by the host and its tests.</summary>
public static class ShellNoticePolicy
{
    public static ShellNoticeKind Choose(
        bool selected, bool signedIn, bool cached, bool stale, bool offline) =>
        Choose(selected, signedIn, cached, stale, offline, suppressStaleReading: false);

    /// <summary>
    /// The shell notice with the sign-in surface's gate applied: while the sign-in/onboarding
    /// surface is showing, only the stale-reading notice is suppressed — an expired sign-in
    /// or retained-data notice (the error/failure notices) is unaffected there and everywhere.
    /// </summary>
    public static ShellNoticeKind Choose(
        bool selected, bool signedIn, bool cached, bool stale, bool offline, bool suppressStaleReading)
    {
        if (!selected)
        {
            return ShellNoticeKind.None;
        }

        if (!signedIn)
        {
            return ShellNoticeKind.SignInExpired;
        }

        if (cached)
        {
            return ShellNoticeKind.RetainedData;
        }

        return stale || offline
            ? suppressStaleReading ? ShellNoticeKind.None : ShellNoticeKind.StaleReading
            : ShellNoticeKind.None;
    }
}
