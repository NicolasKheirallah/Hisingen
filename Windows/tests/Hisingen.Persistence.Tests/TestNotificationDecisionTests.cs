using Hisingen.Persistence.Notifications;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class TestNotificationDecisionTests
{
    private static readonly DateTimeOffset Daytime = new(2026, 7, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset QuietTime = new(2026, 7, 15, 23, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void MasterSwitchAndQuietHoursPreventPosting()
    {
        var policy = new NotificationPolicy { QuietHours = true, ChargingStarted = false };
        var switchedOff = TestNotificationDecision.Evaluate(policy, false, "Test", "Body", Daytime);
        var quiet = TestNotificationDecision.Evaluate(policy, true, "Test", "Body", QuietTime);

        Assert.AreEqual(ActivationStatus.Suppressed, switchedOff.Status);
        Assert.AreEqual(ActivationStatus.Deferred, quiet.Status);
        Assert.IsFalse(switchedOff.ShouldPost);
        Assert.IsFalse(quiet.ShouldPost);
        Assert.IsFalse(policy.ChargingStarted);
    }

    [TestMethod]
    public void TestIgnoresIndividualChargingSwitchWithoutChangingItOrCreatingActivation()
    {
        var policy = new NotificationPolicy { ChargingStarted = false };

        var decision = TestNotificationDecision.Evaluate(policy, true, "Test", "Body", Daytime);

        Assert.AreEqual(ActivationStatus.Allowed, decision.Status);
        Assert.IsTrue(decision.ShouldPost);
        Assert.IsNull(decision.Activation);
        Assert.IsFalse(policy.ChargingStarted);
    }
}
