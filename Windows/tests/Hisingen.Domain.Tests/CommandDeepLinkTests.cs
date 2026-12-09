using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>P1-12: command links name a fixed verb and carry no identity or value.</summary>
[TestClass]
public sealed class CommandDeepLinkTests
{
    [TestMethod]
    public void ParsesTheKnownCommandVerbs()
    {
        Assert.IsTrue(CommandDeepLinkParser.TryParse(
            new Uri("hisingen://command/lock"), out var lockCommand));
        Assert.AreEqual(CommandDeepLinkCommand.Lock, lockCommand);

        Assert.IsTrue(CommandDeepLinkParser.TryParse(
            new Uri("hisingen://command/stop-charging"), out var stop));
        Assert.AreEqual(CommandDeepLinkCommand.StopCharging, stop);
    }

    [TestMethod]
    public void RejectsUnknownCommandsAndQueries()
    {
        Assert.IsFalse(CommandDeepLinkParser.TryParse(
            new Uri("hisingen://command/self-destruct"), out _));
        Assert.IsFalse(CommandDeepLinkParser.TryParse(
            new Uri("hisingen://command/lock?vin=YV1ABCDEF1234567"), out _));
        Assert.IsFalse(CommandDeepLinkParser.TryParse(
            new Uri("hisingen://lock"), out _));
        Assert.IsFalse(CommandDeepLinkParser.TryParse(
            new Uri("https://example.test/command/lock"), out _));
    }

    [TestMethod]
    public void RejectsFragmentsAndUserInfo()
    {
        Assert.IsFalse(CommandDeepLinkParser.TryParse(
            new Uri("hisingen://command/lock#again"), out _));
        Assert.IsFalse(CommandDeepLinkParser.TryParse(
            new Uri("hisingen://owner@command/lock"), out _));
    }
}
