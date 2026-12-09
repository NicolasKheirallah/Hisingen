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
        bool selected, bool signedIn, bool cached, bool stale, bool offline)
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

        return stale || offline ? ShellNoticeKind.StaleReading : ShellNoticeKind.None;
    }
}
