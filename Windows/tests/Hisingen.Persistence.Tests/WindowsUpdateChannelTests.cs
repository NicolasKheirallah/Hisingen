using Hisingen.Persistence.Release;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class WindowsUpdateChannelTests
{
    [TestMethod]
    [DataRow("https://updates.example.invalid/x64/Hisingen.appinstaller", true)]
    [DataRow("https://updates.example.invalid/arm64/Hisingen.appinstaller", false)]
    [DataRow("https://updates.example.invalid/x64/hisingen.appinstaller", false)]
    [DataRow("http://updates.example.invalid/x64/Hisingen.appinstaller", false)]
    [DataRow("https://updates.example.invalid/x64/Hisingen.appinstaller?test", false)]
    [DataRow("Hisingen.appinstaller", false)]
    public void OnlyThePinnedHttpsAppInstallerChannelMatches(string channel, bool expected)
    {
        const string pin = "https://updates.example.invalid/x64/Hisingen.appinstaller";
        var uri = new Uri(channel, UriKind.RelativeOrAbsolute);
        Assert.AreEqual(expected, WindowsUpdateChannel.Matches(uri, pin));
        Assert.IsFalse(WindowsUpdateChannel.Matches(uri, null));
    }
}
