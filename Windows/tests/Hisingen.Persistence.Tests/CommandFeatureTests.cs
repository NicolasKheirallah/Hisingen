using Hisingen.Domain;
using Hisingen.Persistence.Commands;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class CommandFeatureTests
{
    [TestMethod]
    public void EveryCommandUsesItsOwnFeatureAndUnknownCommandsAreDenied()
    {
        Assert.IsTrue(Enum.GetValues<CommandCase>().All(command => CommandFeature.For(command) is not null));
        Assert.AreEqual(AppFeature.RemoteClimate, CommandFeature.For(CommandCase.StartClimate));
        Assert.AreEqual(AppFeature.RemoteCharging, CommandFeature.For(CommandCase.SetChargeTarget));
        Assert.AreEqual(AppFeature.RemoteSchedules, CommandFeature.For(CommandCase.SetClimateTimer));
        Assert.AreEqual(AppFeature.RemoteCharging,
            CommandFeature.For(CommandCase.CreateChargeLocationAtCar));
        Assert.AreEqual(AppFeature.RemoteCharging,
            CommandFeature.For(CommandCase.UpdateChargeLocationMinimumSoc));
        Assert.AreEqual(AppFeature.RemoteHonkFlash, CommandFeature.For(CommandCase.HonkAndFlash));
        Assert.AreEqual(AppFeature.RemoteLocks, CommandFeature.For(CommandCase.Lock));
        Assert.IsNull(CommandFeature.For((CommandCase)int.MaxValue));
    }
}
