using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

[TestClass]
public sealed class HistoryDeepLinkTests
{
    [TestMethod]
    public void ParsesASessionAndSection()
    {
        var link = LogDeepLinkParser.TryParse(
            new Uri("hisingen://log?section=sessions&session=session-42&period=all&group=charging"));

        Assert.IsNotNull(link);
        Assert.AreEqual("sessions", link.SectionId);
        Assert.AreEqual("session-42", link.SessionId);
        Assert.AreEqual(HistoryPeriod.All, link.Period);
        Assert.AreEqual(HistoryGroup.Charging, link.Group);
    }

    [TestMethod]
    public void AcceptsPathSectionsAndIgnoresUnknownValues()
    {
        var link = LogDeepLinkParser.TryParse(
            new Uri("hisingen://log/report?period=last-year&group=nonsense"));

        Assert.IsNotNull(link);
        Assert.AreEqual("report", link.SectionId);
        Assert.IsNull(link.Period);
        Assert.IsNull(link.Group);
    }

    [TestMethod]
    public void RejectsOtherSchemesAndEmptyLogLinks()
    {
        Assert.IsNull(LogDeepLinkParser.TryParse(new Uri("https://example.com/log")));
        Assert.IsNull(LogDeepLinkParser.TryParse(new Uri("hisingen://oauth/callback?code=x")));
        Assert.IsNull(LogDeepLinkParser.TryParse(new Uri("hisingen://log")));
    }

    [TestMethod]
    public void UnknownSectionsAreDroppedButASessionStillOpens()
    {
        var link = LogDeepLinkParser.TryParse(
            new Uri("hisingen://log?section=nowhere&trip=trip-1"));

        Assert.IsNotNull(link);
        Assert.IsNull(link.SectionId);
        Assert.AreEqual("trip-1", link.TripId);
    }
}
