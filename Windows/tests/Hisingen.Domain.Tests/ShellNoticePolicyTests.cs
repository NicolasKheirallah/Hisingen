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
    public void AFreshReadingShowsNoNotice()
    {
        Assert.AreEqual(ShellNoticeKind.None,
            ShellNoticePolicy.Choose(true, true, false, false, false));
    }
}
