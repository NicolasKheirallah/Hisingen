using Hisingen.Domain;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class ShellNoticePolicyTests
{
    [TestMethod]
    public void AnUnselectedShellShowsNoNotice()
    {
        Assert.AreEqual(ShellNoticeKind.None,
            ShellNoticePolicy.Choose(false, false, true, true, true));
    }

    [TestMethod]
    public void AnExpiredSignInOutranksEveryReadingState()
    {
        Assert.AreEqual(ShellNoticeKind.SignInExpired,
            ShellNoticePolicy.Choose(true, false, true, true, true));
    }

    [TestMethod]
    public void RetainedDataOutranksAStaleReading()
    {
        Assert.AreEqual(ShellNoticeKind.RetainedData,
            ShellNoticePolicy.Choose(true, true, true, true, true));
    }

    [TestMethod]
    public void StaleOrOfflineDataShowsTheStaleReadingNotice()
    {
        Assert.AreEqual(ShellNoticeKind.StaleReading,
            ShellNoticePolicy.Choose(true, true, false, true, false));
        Assert.AreEqual(ShellNoticeKind.StaleReading,
            ShellNoticePolicy.Choose(true, true, false, false, true));
    }

    [TestMethod]
    public void SignInSurfaceSuppressesOnlyTheStaleReadingNotice()
    {
        // Agent 134: while the sign-in/onboarding surface is showing, the stale-reading
        // notice is suppressed; expired-sign-in and retained-data notices are unaffected.
        Assert.AreEqual(ShellNoticeKind.None,
            ShellNoticePolicy.Choose(true, true, false, true, false, suppressStaleReading: true));
        Assert.AreEqual(ShellNoticeKind.None,
            ShellNoticePolicy.Choose(true, true, false, false, true, suppressStaleReading: true));
        Assert.AreEqual(ShellNoticeKind.RetainedData,
            ShellNoticePolicy.Choose(true, true, true, true, true, suppressStaleReading: true));
        Assert.AreEqual(ShellNoticeKind.SignInExpired,
            ShellNoticePolicy.Choose(true, false, true, true, true, suppressStaleReading: true));

        // Without the gate (every other surface) the stale notice is unchanged.
        Assert.AreEqual(ShellNoticeKind.StaleReading,
            ShellNoticePolicy.Choose(true, true, false, true, false, suppressStaleReading: false));
        Assert.AreEqual(ShellNoticeKind.StaleReading,
            ShellNoticePolicy.Choose(true, true, false, true, false));
    }

    [TestMethod]
    public void AFreshReadingShowsNoNotice()
    {
        Assert.AreEqual(ShellNoticeKind.None,
            ShellNoticePolicy.Choose(true, true, false, false, false));
    }
}
