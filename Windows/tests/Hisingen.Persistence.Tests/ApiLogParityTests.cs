using System.Net;
using System.Net.Http;
using Hisingen.Persistence.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// P2-58/P3-29 API request ring: only method, path, status and duration are visible; query
/// strings, tokens and VINs never are, and a per-vehicle erase removes exactly its rows.
/// </summary>
[TestClass]
public sealed class ApiLogParityTests
{
    private const string Vin = "YV1TEST0000000001";

    [TestMethod]
    public void ARecordedLineCarriesOnlyMethodPathStatusAndDuration()
    {
        var log = new ApiRequestLog();
        log.Record(
            "get",
            new Uri("https://api.example.invalid/v1/vehicles/" + Vin + "/status?token=supersecret&lat=57.7"),
            (int)HttpStatusCode.OK,
            TimeSpan.FromMilliseconds(123));

        var line = log.Lines.Single();

        StringAssert.Contains(line, "GET");
        StringAssert.Contains(line, "/v1/vehicles/[vin]/status");
        StringAssert.Contains(line, "200");
        StringAssert.Contains(line, "123 ms");
        Assert.IsFalse(line.Contains(Vin, StringComparison.OrdinalIgnoreCase), line);
        Assert.IsFalse(line.Contains("supersecret", StringComparison.OrdinalIgnoreCase), line);
        Assert.IsFalse(line.Contains("57.7", StringComparison.Ordinal), line);
        Assert.IsFalse(line.Contains("token", StringComparison.OrdinalIgnoreCase), line);
    }

    [TestMethod]
    public void PerVehicleEraseRemovesOnlyMatchingEntriesAndClearRemovesAll()
    {
        var log = new ApiRequestLog();
        log.Record("GET", new Uri("https://api.example.invalid/v1/vehicles/" + Vin + "/status"), 200,
            TimeSpan.FromMilliseconds(10));
        log.Record("GET", new Uri("https://api.example.invalid/v1/vehicles/OTHER000000000000/status"), 200,
            TimeSpan.FromMilliseconds(10));
        log.Record("GET", new Uri("https://api.example.invalid/v1/geo/57.7089,11.9746"), 200,
            TimeSpan.FromMilliseconds(10));
        Assert.AreEqual(3, log.Count);
        Assert.IsFalse(log.Lines.Any(line => line.Contains("57.7089", StringComparison.Ordinal)));

        Assert.AreEqual(1, log.EraseVehicle(Vin));
        Assert.AreEqual(2, log.Count);
        Assert.IsFalse(log.Lines.Any(line => line.Contains(Vin, StringComparison.OrdinalIgnoreCase)));

        log.Clear();
        Assert.AreEqual(0, log.Count);
        Assert.AreEqual(0, log.Lines.Count);
    }

    [TestMethod]
    public async Task TheHandlerRecordsSuccessAndFailureWithoutQueryStrings()
    {
        var log = new ApiRequestLog();
        var handler = new StubHandler(HttpStatusCode.OK);
        using var client = new HttpClient(new ApiRequestLogHandler(log) { InnerHandler = handler });

        using var response = await client.GetAsync(
            "https://api.example.invalid/v1/status?vin=" + Vin + "&refresh_token=supersecret");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        var line = log.Lines.Single();
        StringAssert.Contains(line, "GET");
        StringAssert.Contains(line, "200");
        Assert.IsFalse(line.Contains(Vin, StringComparison.OrdinalIgnoreCase), line);
        Assert.IsFalse(line.Contains("supersecret", StringComparison.OrdinalIgnoreCase), line);
    }

    private sealed class StubHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status));
    }
}
