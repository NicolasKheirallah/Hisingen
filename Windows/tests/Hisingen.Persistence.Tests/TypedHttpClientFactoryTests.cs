using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class TypedHttpClientFactoryTests
{
    [TestMethod]
    public void NamedClientsKeepTheSharedPolicyAndTheirOwnTimeouts()
    {
        var factory = new TypedHttpClientFactory();
        (string Name, TimeSpan Timeout, int Buffer)[] expected =
        [
            (ClientNames.Api, TimeSpan.FromSeconds(30), 1_000_000),
            (ClientNames.Volvo, TimeSpan.FromSeconds(20), 1_000_000),
            (ClientNames.Polestar, TimeSpan.FromSeconds(30), 1_000_000),
            (ClientNames.Image, TimeSpan.FromSeconds(20), 1_000_000),
            (ClientNames.Price, TimeSpan.FromSeconds(12), 1_000_000),
            (ClientNames.Spot, TimeSpan.FromSeconds(5), 256_000),
            (ClientNames.Weather, TimeSpan.FromSeconds(4), 64_000),
            (ClientNames.HomeAssistant, TimeSpan.FromSeconds(10), 1_048_576)
        ];

        foreach (var (name, timeout, buffer) in expected)
        {
            var client = factory.CreateClient(name);
            Assert.AreEqual(timeout, client.Timeout, name);
            Assert.AreEqual(buffer, client.MaxResponseContentBufferSize, name);
            Assert.IsTrue(TypedHttpClientFactory.TryGetConfiguration(name, out var policy), name);
            Assert.IsFalse(policy.AllowAutoRedirect, name);
            Assert.IsTrue(policy.UseProxy, name);
            Assert.AreEqual(TimeSpan.FromSeconds(10), policy.ConnectTimeout, name);
            Assert.AreSame(client, factory.CreateClient(name), name);
        }
    }

    [TestMethod]
    public void GrpcClientIsHttp2ExactWithoutAnOverallTimeout()
    {
        var factory = new TypedHttpClientFactory();
        var client = factory.CreateClient(ClientNames.Grpc);
        Assert.AreEqual(System.Threading.Timeout.InfiniteTimeSpan, client.Timeout);
        Assert.AreEqual(HttpVersion.Version20, client.DefaultRequestVersion);
        Assert.AreEqual(HttpVersionPolicy.RequestVersionExact, client.DefaultVersionPolicy);
        Assert.IsTrue(TypedHttpClientFactory.TryGetConfiguration(ClientNames.Grpc, out var policy));
        Assert.AreEqual(HttpVersion.Version20, policy.Version);
        Assert.AreEqual(HttpVersionPolicy.RequestVersionExact, policy.VersionPolicy);
        Assert.AreEqual(TimeSpan.Zero, policy.MaxRetryDelay);
    }

    [TestMethod]
    public void RetryAfterHandlesDeltaDateAndMissingValues()
    {
        var now = DateTimeOffset.Parse("2026-01-01T00:00:00+00:00", CultureInfo.InvariantCulture);
        var delta = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        delta.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(3));
        Assert.AreEqual(
            TimeSpan.FromSeconds(3), RetryAfterDelegatingHandler.ParseRetryAfter(delta.Headers, now));

        var future = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        future.Headers.RetryAfter = new RetryConditionHeaderValue(now.AddSeconds(2));
        Assert.AreEqual(
            TimeSpan.FromSeconds(2), RetryAfterDelegatingHandler.ParseRetryAfter(future.Headers, now));

        var elapsed = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        elapsed.Headers.RetryAfter = new RetryConditionHeaderValue(now.AddSeconds(-5));
        Assert.AreEqual(
            TimeSpan.Zero, RetryAfterDelegatingHandler.ParseRetryAfter(elapsed.Headers, now));

        var missing = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        Assert.IsNull(RetryAfterDelegatingHandler.ParseRetryAfter(missing.Headers, now));
    }

    [TestMethod]
    public async Task FakeHandlerStillServesFactoryClients()
    {
        var handler = new CountingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var client = new TypedHttpClientFactory(handler).CreateClient(ClientNames.Api);
        using var response = await client.GetAsync("https://example.invalid/data", CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual(1, handler.Calls);
    }

    [TestMethod]
    public async Task ReadRetriesOnceOnRetryAfterButWritesDoNot()
    {
        var handler = new CountingHandler(_ => TooManyWithRetryAfter(TimeSpan.Zero));
        var client = new TypedHttpClientFactory(handler).CreateClient(ClientNames.Api);

        // Always 429: one retry at most, and only for a GET.
        using var read = await client.GetAsync("https://example.invalid/data", CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.TooManyRequests, read.StatusCode);
        Assert.AreEqual(2, handler.Calls);
        CollectionAssert.AreEqual(new[] { HttpMethod.Get, HttpMethod.Get }, handler.Methods.ToArray());

        var writeHandler = new CountingHandler(_ => TooManyWithRetryAfter(TimeSpan.Zero));
        var writeClient = new TypedHttpClientFactory(writeHandler).CreateClient(ClientNames.Api);
        using var write = await writeClient.PostAsync(
            "https://example.invalid/data", new StringContent("{}"), CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.TooManyRequests, write.StatusCode);
        Assert.AreEqual(1, writeHandler.Calls);
        CollectionAssert.AreEqual(new[] { HttpMethod.Post }, writeHandler.Methods.ToArray());
    }

    [TestMethod]
    public async Task ShortBudgetAndHeaderless429AreNotRetried()
    {
        var headerless = new CountingHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        var api = new TypedHttpClientFactory(headerless).CreateClient(ClientNames.Api);
        using var first = await api.GetAsync("https://example.invalid/data", CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.TooManyRequests, first.StatusCode);
        Assert.AreEqual(1, headerless.Calls);

        var weatherHandler = new CountingHandler(_ => TooManyWithRetryAfter(TimeSpan.Zero));
        var weather = new TypedHttpClientFactory(weatherHandler).CreateClient(ClientNames.Weather);
        using var second = await weather.GetAsync("https://example.invalid/data", CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.AreEqual(1, weatherHandler.Calls);
    }

    [TestMethod]
    public async Task DisposingATransportDoesNotDisposeItsFactoryClient()
    {
        var handler = new CountingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var client = new HttpClient(handler);
        Func<string, HttpClient> factory = _ => client;
        var address = new Uri("https://ha.example.invalid/");
        var request = new HomeAssistantRequest(
            "GET", new Uri(address, "api/"), new Dictionary<string, string>(), null);

        using (var transport = new HomeAssistantHttpTransport(address, "fixture-token", factory))
        {
            var answer = await transport.SendAsync(request, CancellationToken.None);
            Assert.AreEqual(200, answer.StatusCode);
        }

        Assert.AreEqual(1, handler.Calls);
        using var afterDisposal = await client.GetAsync(address, CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.OK, afterDisposal.StatusCode);
        Assert.AreEqual(2, handler.Calls);
    }

    private static HttpResponseMessage TooManyWithRetryAfter(TimeSpan delay)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(delay);
        return response;
    }

    private sealed class CountingHandler(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private readonly List<HttpMethod> methods = [];

        public int Calls => methods.Count;

        public IReadOnlyList<HttpMethod> Methods => methods;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            methods.Add(request.Method);
            return Task.FromResult(respond(Calls));
        }
    }
}
