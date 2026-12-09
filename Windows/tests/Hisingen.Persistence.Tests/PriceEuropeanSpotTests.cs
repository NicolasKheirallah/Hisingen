using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>The ENTSO-E A44 client: request shape, strict XML reading and the outcome classes.</summary>
[TestClass]
public sealed class PriceEuropeanSpotTests
{
    private const string Token = "fixture-entsoe-token-not-real";
    private static readonly DateTimeOffset Now = new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);

    private const string ValidXml = """
        <Publication_MarketDocument xmlns="urn:iec62325.351:tc57wg16:451-3:publicationdocument:7:3">
          <type>A44</type>
          <TimeSeries>
            <in_Domain.mRID>10YNO-1--------2</in_Domain.mRID>
            <out_Domain.mRID>10YNO-1--------2</out_Domain.mRID>
            <currency_Unit.name>NOK</currency_Unit.name>
            <price_Measure_Unit.name>MWH</price_Measure_Unit.name>
            <curveType>A01</curveType>
            <Period>
              <timeInterval>
                <start>2026-11-16T00:00Z</start>
                <end>2026-11-16T02:00Z</end>
              </timeInterval>
              <resolution>PT60M</resolution>
              <Point><position>1</position><price.amount>500</price.amount></Point>
              <Point><position>2</position><price.amount>620.5</price.amount></Point>
            </Period>
          </TimeSeries>
        </Publication_MarketDocument>
        """;

    [TestMethod]
    public async Task FetchReadsTheZonePricesInMwhAndDividesByAThousand()
    {
        var transport = new FakeTransport(_ => new PriceResponse(200, ValidXml));
        var client = new EntsoeDayAheadClient(transport, () => Now);

        var prices = await client.FetchAsync(EuropeanSpotZone.No1, Token);

        Assert.IsNotNull(prices);
        Assert.AreEqual("NOK", prices!.Currency);
        Assert.AreEqual(2, prices.Points.Count);
        Assert.AreEqual(0.5, prices.Points[0].PricePerKwh, 1e-9);
        Assert.AreEqual(0.6205, prices.Points[1].PricePerKwh, 1e-9);
        Assert.AreEqual(TimeSpan.FromHours(1), prices.Points[0].End - prices.Points[0].Start);
        Assert.AreEqual(prices.Points[0].End, prices.Points[1].Start);

        var request = transport.Requests.Single();
        Assert.AreEqual("web-api.tp.entsoe.eu", request.Uri.IdnHost);
        StringAssert.Contains(request.Uri.Query, "documentType=A44");
        StringAssert.Contains(request.Uri.Query, "in_Domain=10YNO-1--------2");
        StringAssert.Contains(request.Uri.Query, "securityToken=" + Token);
        Assert.IsFalse(request.Uri.Query.Contains(" "));
    }

    [TestMethod]
    public async Task AnEmptyTokenRefusesWithoutARequest()
    {
        var transport = new FakeTransport(_ => new PriceResponse(200, ValidXml));
        var client = new EntsoeDayAheadClient(transport, () => Now);

        Assert.IsNull(await client.FetchAsync(EuropeanSpotZone.No1, "   "),
            "A missing token is not answered with a Swedish or invented series.");
        var outcome = await client.VerifyAsync(EuropeanSpotZone.No1, string.Empty);
        Assert.AreEqual(EntsoeDayAheadOutcome.Unavailable, outcome.Outcome);
        Assert.AreEqual(0, transport.Requests.Count);
    }

    [TestMethod]
    public async Task ACachedAnswerIsReusedUntilItsLifetimeEnds()
    {
        var transport = new FakeTransport(_ => new PriceResponse(200, ValidXml));
        var clock = Now;
        var client = new EntsoeDayAheadClient(transport, () => clock);

        Assert.IsNotNull(await client.FetchAsync(EuropeanSpotZone.No1, Token));
        clock = clock.AddMinutes(10);
        Assert.IsNotNull(await client.FetchAsync(EuropeanSpotZone.No1, Token));
        Assert.AreEqual(1, transport.Requests.Count);

        clock = clock.AddMinutes(10);
        Assert.IsNotNull(await client.FetchAsync(EuropeanSpotZone.No1, Token));
        Assert.AreEqual(2, transport.Requests.Count);
    }

    [TestMethod]
    public async Task ARejectedTokenAndAnOutageAreDifferentOutcomes()
    {
        var rejected = new FakeTransport(_ => new PriceResponse(401, string.Empty));
        var client = new EntsoeDayAheadClient(rejected, () => Now);
        var outcome = await client.VerifyAsync(EuropeanSpotZone.Fi,
            Token);
        Assert.AreEqual(EntsoeDayAheadOutcome.Rejected, outcome.Outcome);
        Assert.IsNull(outcome.Prices);

        var outage = new FakeTransport(_ => new PriceResponse(503, string.Empty));
        var down = await new EntsoeDayAheadClient(outage, () => Now)
            .VerifyAsync(EuropeanSpotZone.Fi, Token);
        Assert.AreEqual(EntsoeDayAheadOutcome.Unavailable, down.Outcome);
    }

    [TestMethod]
    public void ParseKeepsOnlyTheRequestedZoneAndItsOwnCurrency()
    {
        Assert.IsNull(EntsoeDayAheadClient.ParseXml(ValidXml, EuropeanSpotZone.No2),
            "A series for another zone is not this zone's price.");
        Assert.IsNull(EntsoeDayAheadClient.ParseXml(
            ValidXml.Replace("NOK", "XYZ", StringComparison.Ordinal), EuropeanSpotZone.No1),
            "A three-letter code is not automatically a real currency.");
        Assert.IsNull(EntsoeDayAheadClient.ParseXml(
            ValidXml.Replace("MWH", "KWH", StringComparison.Ordinal), EuropeanSpotZone.No1));
        Assert.IsNull(EntsoeDayAheadClient.ParseXml(
            ValidXml.Replace("<type>A44</type>", "<type>A01</type>", StringComparison.Ordinal),
            EuropeanSpotZone.No1));
        Assert.IsNull(EntsoeDayAheadClient.ParseXml(
            "<!DOCTYPE x [<!ENTITY y \"z\">]>" + ValidXml, EuropeanSpotZone.No1));
    }

    [TestMethod]
    public void RepeatingCurveCarriesTheLastPriceForwardAndPlainCurveDoesNot()
    {
        var repeating = ValidXml
            .Replace("<curveType>A01</curveType>", "<curveType>A03</curveType>", StringComparison.Ordinal)
            .Replace("<Point><position>2</position><price.amount>620.5</price.amount></Point>",
                string.Empty, StringComparison.Ordinal);
        var carried = EntsoeDayAheadClient.ParseXml(repeating, EuropeanSpotZone.No1);
        Assert.IsNotNull(carried);
        Assert.AreEqual(2, carried!.Points.Count);
        Assert.AreEqual(0.5, carried.Points[1].PricePerKwh, 1e-9);

        var plain = ValidXml.Replace(
            "<Point><position>2</position><price.amount>620.5</price.amount></Point>",
            string.Empty, StringComparison.Ordinal);
        Assert.IsNull(EntsoeDayAheadClient.ParseXml(plain, EuropeanSpotZone.No1),
            "A01 without every position leaves a hole the planner could plan through.");
    }

    [TestMethod]
    public void ConflictingOrOverlappingSeriesAreRefusedRatherThanAveraged()
    {
        var conflicting = ValidXml.Replace("</Publication_MarketDocument>",
            """
            <TimeSeries>
              <in_Domain.mRID>10YNO-1--------2</in_Domain.mRID>
              <out_Domain.mRID>10YNO-1--------2</out_Domain.mRID>
              <currency_Unit.name>NOK</currency_Unit.name>
              <price_Measure_Unit.name>MWH</price_Measure_Unit.name>
              <curveType>A01</curveType>
              <Period>
                <timeInterval><start>2026-11-16T00:00Z</start><end>2026-11-16T01:00Z</end></timeInterval>
                <resolution>PT60M</resolution>
                <Point><position>1</position><price.amount>999</price.amount></Point>
              </Period>
            </TimeSeries>
            </Publication_MarketDocument>
            """, StringComparison.Ordinal);
        Assert.IsNull(EntsoeDayAheadClient.ParseXml(conflicting, EuropeanSpotZone.No1));

        var overlapping = ValidXml.Replace("<start>2026-11-16T00:00Z</start>",
            "<start>2026-11-15T23:30Z</start>", StringComparison.Ordinal)
            .Replace("<end>2026-11-16T02:00Z</end>",
                "<end>2026-11-16T01:30Z</end>", StringComparison.Ordinal)
            .Replace("<resolution>PT60M</resolution>", "<resolution>PT30M</resolution>", StringComparison.Ordinal);
        Assert.IsNull(EntsoeDayAheadClient.ParseXml(overlapping, EuropeanSpotZone.No1),
            "Half-hour slots need three points from 23:30 to 01:30, so this window is unreadable.");
    }

    [TestMethod]
    public void TheRequestTimeIsWrittenInUtcAndTheWindowMustMoveForward()
    {
        Assert.AreEqual("202611160000",
            EntsoeDayAheadClient.FormatRequestTime(
                new DateTimeOffset(2026, 11, 16, 1, 0, 0, TimeSpan.FromHours(1))));
        Assert.IsNull(EntsoeDayAheadClient.BuildUrl(
            EuropeanSpotZone.No1, Token, Now, Now));
        Assert.IsNull(EntsoeDayAheadClient.BuildUrl(
            EuropeanSpotZone.No1, string.Empty, Now, Now.AddHours(1)));
        Assert.IsNotNull(EntsoeDayAheadClient.BuildUrl(
            EuropeanSpotZone.No1, Token, Now, Now.AddHours(1)));
    }

    private sealed class FakeTransport : IPriceTransport
    {
        private readonly Func<PriceRequest, PriceResponse> respond;

        public FakeTransport(Func<PriceRequest, PriceResponse> respond)
        {
            this.respond = respond;
        }

        public List<PriceRequest> Requests { get; } = [];

        public Task<PriceResponse> SendAsync(PriceRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }
}
