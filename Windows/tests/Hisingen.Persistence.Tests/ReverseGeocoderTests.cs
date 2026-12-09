using System.Net;
using System.Text;
using Hisingen.Persistence.Places;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class ReverseGeocoderTests
{
    [TestMethod]
    public async Task AddressPrefersStreetCityCountryAndSendsOnlyRoundedLocation()
    {
        string? url = null;
        string? agent = null;
        var handler = new Handler(request =>
        {
            url = request.RequestUri?.ToString();
            agent = request.Headers.UserAgent.ToString();
            return Json("""
                {"display_name":"Long form","address":{"house_number":"1","road":"Kungsgatan",
                 "city":"Göteborg","country":"Sverige"}}
                """);
        });
        using var http = new HttpClient(handler);
        var geocoder = new ReverseGeocoder(http, () => "sv");

        var address = await geocoder.LookupAsync(57.7089123, 11.9746123);

        Assert.AreEqual("Kungsgatan 1, Göteborg, Sverige", address);
        Assert.IsNotNull(url);
        StringAssert.Contains(url, "lat=57.70891");
        StringAssert.Contains(url, "lon=11.97461");
        StringAssert.Contains(url, "accept-language=sv");
        Assert.IsNotNull(agent);
        StringAssert.Contains(agent, "Hisingen");
    }

    [TestMethod]
    public async Task DisplayNameIsUsedWhenTheServiceHasNoBreakdown()
    {
        using var http = new HttpClient(new Handler(_ => Json(
            """{"display_name":"  Somewhere  by   the sea  "}""")));
        var geocoder = new ReverseGeocoder(http, () => "en");

        Assert.AreEqual("Somewhere by the sea", await geocoder.LookupAsync(57.7, 11.9));
    }

    [TestMethod]
    public async Task MissingOrUnsafeAnswersStayUnknown()
    {
        var calls = 0;
        using var http = new HttpClient(new Handler(_ =>
        {
            calls++;
            return calls == 1
                ? Json("""{"display_name":"bad\u0001place"}""")
                : new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        }));
        var geocoder = new ReverseGeocoder(http, () => "en");

        Assert.IsNull(await geocoder.LookupAsync(57.7, 11.9));
        Assert.IsNull(await geocoder.LookupAsync(57.7, 11.9));
        Assert.IsNull(await geocoder.LookupAsync(0, 0));
        Assert.AreEqual(2, calls, "A zero position is not sent.");
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
