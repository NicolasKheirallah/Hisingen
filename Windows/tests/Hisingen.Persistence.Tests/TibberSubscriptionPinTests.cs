using System.Text.Json;
using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The Tibber live subscription address is pinned at both seams: metadata that names a
/// plain-ws or foreign-host URL yields no URL (the documented constant fallback in
/// <see cref="TibberLiveClient.OpenAsync"/> is unchanged), and the connector refuses
/// anything but wss on tibber.com or a subdomain before a socket is opened.
/// </summary>
[TestClass]
public sealed class TibberSubscriptionPinTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task MetadataWithPlainWsIsRefused()
    {
        var stream = await FetchStreamAsync("ws://api.tibber.com/v1-beta/gql/subscriptions");

        Assert.IsTrue(stream.RealTimeEnabled);
        Assert.IsNull(stream.Url, "A plain-ws subscription URL must not be handed to the live client.");
    }

    [TestMethod]
    public async Task MetadataWithAForeignHostIsRefused()
    {
        Assert.IsNull((await FetchStreamAsync("wss://evil.example/subscriptions")).Url);
        Assert.IsNull((await FetchStreamAsync("wss://api.tibber.com.evil.example/subscriptions")).Url);
        Assert.IsNull((await FetchStreamAsync("wss://eviltibber.com/subscriptions")).Url);
    }

    [TestMethod]
    public async Task MetadataWithATibberHostIsAccepted()
    {
        var subdomain = await FetchStreamAsync("wss://api.tibber.com/v1-beta/gql/subscriptions");
        Assert.AreEqual("wss", subdomain.Url!.Scheme);
        Assert.AreEqual("api.tibber.com", subdomain.Url.Host);

        var apex = await FetchStreamAsync("wss://tibber.com/subscriptions");
        Assert.AreEqual("tibber.com", apex.Url!.Host);
    }

    [TestMethod]
    public async Task OpenAsyncRejectsPlainWsAndForeignHostsWithoutConnecting()
    {
        var socket = new FakeTibberSocket();
        socket.Frames.Enqueue("""{"type":"connection_ack"}""");
        var connector = new FakeTibberConnector(socket);

        var plain = await Assert.ThrowsExactlyAsync<PriceProviderException>(() =>
            TibberLiveClient.OpenAsync(
                new Uri("ws://api.tibber.com/v1-beta/gql/subscriptions"), "fixture-token", "home-1",
                connector, default));
        Assert.AreEqual(PriceFailure.InvalidAddress, plain.Error.Kind);

        var foreign = await Assert.ThrowsExactlyAsync<PriceProviderException>(() =>
            TibberLiveClient.OpenAsync(
                new Uri("wss://evil.example/subscriptions"), "fixture-token", "home-1",
                connector, default));
        Assert.AreEqual(PriceFailure.InvalidAddress, foreign.Error.Kind);

        Assert.AreEqual(0, connector.ConnectCount,
            "A refused address must never reach the connector.");
    }

    [TestMethod]
    public async Task OpenAsyncAcceptsATibberSubdomain()
    {
        var socket = new FakeTibberSocket();
        socket.Frames.Enqueue("""{"type":"connection_ack"}""");
        var connector = new FakeTibberConnector(socket);

        using var live = await TibberLiveClient.OpenAsync(
            new Uri("wss://live.tibber.com/subscriptions"), "fixture-token", "home-1",
            connector, default);

        Assert.AreEqual(1, connector.ConnectCount);
        StringAssert.Contains(socket.Sent[0], "connection_init");
        StringAssert.Contains(socket.Sent[1], "subscribe");
    }

    private static async Task<TibberLiveStream> FetchStreamAsync(string url)
    {
        var livePayload = "{\"data\":{\"viewer\":{\"websocketSubscriptionUrl\":"
            + JsonSerializer.Serialize(url)
            + ",\"home\":{\"features\":{\"realTimeConsumptionEnabled\":true}}}}}";
        var transport = new PriceFake((_, body) => body.Contains("websocketSubscriptionUrl", StringComparison.Ordinal)
            ? livePayload
            : """
              {"data":{"viewer":{"homes":[{"id":"home-1","timeZone":"Europe/Stockholm",
               "currentSubscription":{"priceInfo":{"current":{"currency":"SEK"}}}}]}}}
              """);
        var client = new TibberPriceClient(new InMemoryCredentialStore(), transport, now: () => Now);
        await client.SetUpAsync("fixture-token");
        return await client.FetchLiveStreamAsync("home-1");
    }

    private sealed class PriceFake(Func<PriceRequest, string, string> respond) : IPriceTransport
    {
        public Task<PriceResponse> SendAsync(PriceRequest request, CancellationToken cancellationToken)
        {
            var body = request.Body ?? string.Empty;
            return Task.FromResult(new PriceResponse(200, respond(request, body)));
        }
    }

    private sealed class FakeTibberConnector(FakeTibberSocket socket) : ITibberSocketConnector
    {
        public int ConnectCount { get; private set; }

        public ITibberSocket Connect(Uri url)
        {
            ConnectCount++;
            return socket;
        }
    }

    private sealed class FakeTibberSocket : ITibberSocket
    {
        public Queue<string?> Frames { get; } = new();
        public List<string> Sent { get; } = [];

        public Task SendAsync(string text, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Sent.Add(text);
            return Task.CompletedTask;
        }

        public Task<string?> ReceiveAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Frames.Count > 0 ? Frames.Dequeue() : null);
        }

        public void Dispose()
        {
        }
    }
}
