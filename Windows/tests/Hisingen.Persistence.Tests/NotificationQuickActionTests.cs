using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Notifications;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// SHELL-01: the macOS quick-action categories are available as typed buttons, every button is an
/// explicit confirmation, and a command action still resolves to the shared command case.
/// </summary>
[TestClass]
public sealed class NotificationQuickActionTests
{
    private const string Vin = "YV1TESTVIN0001234";
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void SecurityNoticesOfferLockUnlockClimateAndMute()
    {
        foreach (var kind in new[]
                 {
                     NotificationKind.EveningUnlocked,
                     NotificationKind.OpeningsLeftOpen,
                     NotificationKind.RainWithWindows
                 })
        {
            CollectionAssert.AreEqual(
                new[]
                {
                    NotificationActivationRouter.LockAction,
                    NotificationActivationRouter.UnlockAction,
                    NotificationActivationRouter.StartClimateAction,
                    NotificationActivationRouter.MuteAction
                },
                NotificationActionCatalog.For(kind).Select(action => action.Action).ToArray());
        }
    }

    [TestMethod]
    public void ChargingProblemsOfferResumeWhileOtherVehicleNoticesOfferMute()
    {
        CollectionAssert.AreEqual(
            new[]
            {
                NotificationActivationRouter.ResumeScheduleAction,
                NotificationActivationRouter.MuteAction
            },
            NotificationActionCatalog.For(NotificationKind.ChargingProblem)
                .Select(action => action.Action).ToArray());

        CollectionAssert.AreEqual(
            new[] { NotificationActivationRouter.MuteAction },
            NotificationActionCatalog.For(NotificationKind.VehicleWarning)
                .Select(action => action.Action).ToArray());

        Assert.AreEqual(0, NotificationActionCatalog.For(NotificationKind.DailySummary).Count);
        Assert.AreEqual(0, NotificationActionCatalog.For(NotificationKind.PriceAlert).Count);
        Assert.AreEqual(0, NotificationActionCatalog.For(NotificationKind.PlannerPricesPublished).Count);
    }

    [TestMethod]
    public void EveryButtonHasAResourceKeyAndFallback()
    {
        foreach (var kind in Enum.GetValues<NotificationKind>())
        {
            foreach (var action in NotificationActionCatalog.For(kind))
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(action.LabelKey));
                Assert.IsFalse(string.IsNullOrWhiteSpace(action.FallbackLabel));
                StringAssert.StartsWith(action.LabelKey, "Notification.Action.");
            }
        }
    }

    [TestMethod]
    public void EveryButtonTokenRoundTrips()
    {
        foreach (var token in new[]
                 {
                     NotificationActivationRouter.LockAction,
                     NotificationActivationRouter.UnlockAction,
                     NotificationActivationRouter.StartClimateAction,
                     NotificationActivationRouter.ResumeScheduleAction,
                     NotificationActivationRouter.MuteAction
                 })
        {
            Assert.AreNotEqual(
                NotificationQuickAction.Body,
                NotificationActivationRouter.ParseAction(token),
                token);
        }

        Assert.AreEqual(
            NotificationQuickAction.Open,
            NotificationActivationRouter.ParseAction(NotificationActivationRouter.OpenAction));
        Assert.AreEqual(
            NotificationQuickAction.Dismiss,
            NotificationActivationRouter.ParseAction(NotificationActivationRouter.DismissAction));
        Assert.AreEqual(
            NotificationQuickAction.Body,
            NotificationActivationRouter.ParseAction("not-a-real-action"));
    }

    [TestMethod]
    public void QuickActionResolveIsConfirmedAndCarriesTheOpaqueReference()
    {
        var reference = NotificationVehicleReference.ForVin(Vin);
        var request = NotificationActivationRouter.Resolve(
            NotificationQuickAction.Lock,
            NotificationKind.EveningUnlocked,
            reference,
            "hisingen://car",
            inMemory: null,
            Now);

        Assert.IsNotNull(request);
        Assert.IsTrue(request.Value.Confirmed);
        Assert.AreEqual(NotificationQuickAction.Lock, request.Value.QuickAction);
        Assert.AreEqual(reference, request.Value.VehicleReference);
        Assert.AreEqual(string.Empty, request.Value.DeepLink);
        Assert.AreEqual(NotificationKind.EveningUnlocked, request.Value.Kind);
    }

    [TestMethod]
    public void MuteAndDismissKeepTheirOwnSemantics()
    {
        var reference = NotificationVehicleReference.ForVin(Vin);
        var mute = NotificationActivationRouter.Resolve(
            NotificationQuickAction.Mute,
            NotificationKind.LowBattery,
            reference,
            "hisingen://now",
            inMemory: null,
            Now);
        Assert.IsNotNull(mute);
        Assert.AreEqual(NotificationQuickAction.Mute, mute.Value.QuickAction);
        Assert.IsTrue(mute.Value.Confirmed);

        Assert.IsNull(NotificationActivationRouter.Resolve(
            NotificationQuickAction.Dismiss,
            NotificationKind.LowBattery,
            reference,
            "hisingen://now",
            inMemory: null,
            Now));
    }

    [TestMethod]
    public void CommandActionsMapToTheSharedCommandCases()
    {
        Assert.AreEqual(CommandCase.Lock,
            NotificationActionCommand.For(NotificationQuickAction.Lock));
        Assert.AreEqual(CommandCase.Unlock,
            NotificationActionCommand.For(NotificationQuickAction.Unlock));
        Assert.AreEqual(CommandCase.StartClimate,
            NotificationActionCommand.For(NotificationQuickAction.StartClimate));
        Assert.AreEqual(CommandCase.StartChargingOverride,
            NotificationActionCommand.For(NotificationQuickAction.ResumeChargeSchedule));
        Assert.IsNull(NotificationActionCommand.For(NotificationQuickAction.Mute));
        Assert.IsTrue(NotificationActionCommand.IsMute(NotificationQuickAction.Mute));
    }
}
