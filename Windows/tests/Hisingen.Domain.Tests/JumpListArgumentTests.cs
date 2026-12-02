using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>
/// Tests the production jump-list contract. The Win32 writer and the second-launch parser both
/// use these domain types, so a change here changes what the shell actually stores and accepts.
/// </summary>
[TestClass]
public sealed class JumpListArgumentTests
{
    [TestMethod]
    public void FixedTokensAreNavigationOnly()
    {
        Assert.IsTrue(JumpListTokens.TryParseToken(JumpListTokens.RefreshToken, out var refresh));
        Assert.AreEqual(JumpListTokens.JumpAction.Refresh, refresh.Action);
        Assert.AreEqual(-1, refresh.CarIndex);

        Assert.IsTrue(JumpListTokens.TryParseToken(JumpListTokens.PlanToken, out var plan));
        Assert.AreEqual(JumpListTokens.JumpAction.Plan, plan.Action);
        Assert.AreEqual(-1, plan.CarIndex);
    }

    [TestMethod]
    public void WrittenCarTokensRoundTripThroughTheProductionParser()
    {
        foreach (var index in new[] { 0, 1, 9, 47 })
        {
            var token = JumpListTokens.CarToken(index);
            Assert.IsTrue(JumpListTokens.TryParseToken(token, out var parsed), token);
            Assert.AreEqual(JumpListTokens.JumpAction.SwitchCar, parsed.Action);
            Assert.AreEqual(index, parsed.CarIndex);
            StringAssert.StartsWith(token, JumpListTokens.CarTokenPrefix);
        }
    }

    [TestMethod]
    public void MalformedAndCaseChangedTokensAreRefused()
    {
        string[] invalid =
        [
            null!, string.Empty, "jump:REFRESH", "JUMP:plan", "jump:car:", "jump:car:-1",
            "jump:car:+1", "jump:car:1.5", "jump:car:999999999999999999999", "jump:car:1:extra",
            "https://example.test/jump:plan"
        ];
        foreach (var token in invalid)
        {
            Assert.IsFalse(JumpListTokens.TryParseToken(token, out _), token ?? "<null>");
        }
    }

    [TestMethod]
    public void TokensNeverCarryVehicleOrPlaceIdentifiers()
    {
        const string vin = "YV1FAKE0000000001";
        var token = JumpListTokens.CarToken(3);
        Assert.IsFalse(token.Contains(vin, StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(token.Contains("account", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(token.Contains("volvo", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(token.Contains("polestar", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void SafeLabelScrubsVinsControlCharactersAndLength()
    {
        Assert.AreEqual("[vin] morning", JumpListTokens.SafeLabel("YV1FAKE0000000001 morning"));
        Assert.AreEqual("carroute", JumpListTokens.SafeLabel("car\nroute", 64, "fallback"));
        Assert.AreEqual("fallback", JumpListTokens.SafeLabel("\n\t ", 64, "fallback"));
        Assert.AreEqual(5, JumpListTokens.SafeLabel("abcdefgh", 5, "fallback").Length);
    }
}
