using System.Globalization;
using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// The consume-on-refresh Tibber live read behind the home-charger card: the first frame of a
/// fresh subscription is the measurement and the socket is closed again, a failed or cancelled
/// consume is absent instead of an exception or a stale frame, and the stream metadata is
/// fetched once per home, token and cache window rather than once per refresh.
/// </summary>
[TestClass]
public sealed class TibberLiveHomePowerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly Uri SubscriptionUrl = new("wss://api.tibber.com/v1-beta/gql/subscriptions");

    private static FakeTibberSocket SocketWithFrame(double powerW, double? productionW, DateTimeOffset observedAt)
    {
        var socket = new FakeTibberSocket();
        socket.Frames.Enqueue("""{"type":"connection_ack"}""");
        var timestamp = observedAt.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var production = productionW is { } watts
            ? watts.ToString("0", CultureInfo.InvariantCulture) : "null";
        socket.Frames.Enqueue(
            "{\"type\":\"next\",\"payload\":{\"data\":{\"liveMeasurement\":{" +
            $"\"timestamp\":\"{timestamp}\",\"power\":{powerW.ToString("0", CultureInfo.InvariantCulture)}," +
            $"\"powerProduction\":{production},\"currentL1\":4.0," +
            "\"currency\":\"SEK\"}}}}");
        return socket;
    }

    private static Func<string, CancellationToken, Task<TibberLiveStream>> StreamFetch(
        TibberLiveStream stream, Action onFetch) =>
        (homeId, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            onFetch();
            return Task.FromResult(stream);
        };

    [TestMethod]
    public async Task FirstFrameIsStoredAndTheSocketIsDisposed()
    {
        var fetches = 0;
        var socket = SocketWithFrame(1_250, 3_000, Now.AddSeconds(-5));
        var connector = new FakeTibberConnector(socket);
        var cache = new App.TibberLiveStreamCache();

        var measurement = await App.ConsumeTibberLiveMeasurementAsync(
            cache, "home-1", "fixture-token",
            StreamFetch(new TibberLiveStream(true, SubscriptionUrl), () => fetches++),
            connector, () => Now, default);

        Assert.IsNotNull(measurement);
        Assert.AreEqual(1.25, measurement.ImportKw, 1e-9);
        Assert.AreEqual(3d, measurement.ProductionKw!.Value, 1e-9);
        Assert.AreEqual(1, fetches);
        Assert.AreEqual(1, connector.ConnectCount);
        Assert.IsTrue(socket.Disposed);
        StringAssert.Contains(socket.Sent[0], "connection_init");
        StringAssert.Contains(socket.Sent[1], "liveMeasurement");
        StringAssert.Contains(socket.Sent[1], "home-1");
    }

    [TestMethod]
    public async Task OpenFailureIsAbsentAndNothingEscapes()
    {
        // No connection_ack and then a close: OpenAsync refuses and disposes the socket itself.
        var socket = new FakeTibberSocket();
        var connector = new FakeTibberConnector(socket);
        var cache = new App.TibberLiveStreamCache();

        var measurement = await App.ConsumeTibberLiveMeasurementAsync(
            cache, "home-1", "fixture-token",
            StreamFetch(new TibberLiveStream(true, SubscriptionUrl), () => { }),
            connector, () => Now, default);

        Assert.IsNull(measurement);
        Assert.IsTrue(socket.Disposed);
    }

    [TestMethod]
    public async Task PreCancelledTokenIsAbsentPromptlyWithoutFetchingOrConnecting()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var fetches = 0;
        var connector = new FakeTibberConnector(SocketWithFrame(900, null, Now));
        var cache = new App.TibberLiveStreamCache();

        var measurement = await App.ConsumeTibberLiveMeasurementAsync(
            cache, "home-1", "fixture-token",
            StreamFetch(new TibberLiveStream(true, SubscriptionUrl), () => fetches++),
            connector, () => Now, cancellation.Token);

        Assert.IsNull(measurement);
        Assert.AreEqual(0, fetches);
        Assert.AreEqual(0, connector.ConnectCount);
    }

    [TestMethod]
    public async Task MetadataIsFetchedOncePerWindowAndAgainAfterTheWindowOrTokenChanges()
    {
        var fetches = 0;
        var now = Now;
        var first = SocketWithFrame(900, null, now.AddSeconds(-5));
        var second = SocketWithFrame(950, null, now.AddSeconds(-5));
        var third = SocketWithFrame(975, null, now.AddMinutes(31).AddSeconds(-5));
        var fourth = SocketWithFrame(980, null, now.AddMinutes(31).AddSeconds(-5));
        var connector = new FakeTibberConnector(first, second, third, fourth);
        var cache = new App.TibberLiveStreamCache();
        Func<string, CancellationToken, Task<TibberLiveStream>> fetch =
            StreamFetch(new TibberLiveStream(true, SubscriptionUrl), () => fetches++);

        var measured = await App.ConsumeTibberLiveMeasurementAsync(
            cache, "home-1", "fixture-token", fetch, connector, () => now, default);
        Assert.IsNotNull(measured);
        Assert.AreEqual(1, fetches);

        // Same home, token and window: no second metadata fetch, but a fresh socket and frame.
        measured = await App.ConsumeTibberLiveMeasurementAsync(
            cache, "home-1", "fixture-token", fetch, connector, () => now, default);
        Assert.IsNotNull(measured);
        Assert.AreEqual(1, fetches);
        Assert.AreEqual(2, connector.ConnectCount);

        // Past the thirty-minute metadata window the answer is fetched again.
        now = Now.AddMinutes(31);
        measured = await App.ConsumeTibberLiveMeasurementAsync(
            cache, "home-1", "fixture-token", fetch, connector, () => now, default);
        Assert.IsNotNull(measured);
        Assert.AreEqual(2, fetches);

        // A changed token is a different credential: the cached metadata no longer applies.
        measured = await App.ConsumeTibberLiveMeasurementAsync(
            cache, "home-1", "rotated-token", fetch, connector, () => now, default);
        Assert.IsNotNull(measured);
        Assert.AreEqual(3, fetches);
    }

    [TestMethod]
    public async Task AnEmptyTokenConsumeClearsTheCachedMetadata()
    {
        var fetches = 0;
        var first = SocketWithFrame(900, null, Now.AddSeconds(-5));
        var second = SocketWithFrame(950, null, Now.AddSeconds(-5));
        var connector = new FakeTibberConnector(first, second);
        var cache = new App.TibberLiveStreamCache();
        Func<string, CancellationToken, Task<TibberLiveStream>> fetch =
            StreamFetch(new TibberLiveStream(true, SubscriptionUrl), () => fetches++);

        var measured = await App.ConsumeTibberLiveMeasurementAsync(
            cache, "home-1", "fixture-token", fetch, connector, () => Now, default);
        Assert.IsNotNull(measured);
        Assert.AreEqual(1, fetches);

        // The disconnected/empty-token path clears the cache instead of leaving the
        // previous token's metadata trusted for a later consume.
        measured = await App.ConsumeTibberLiveMeasurementAsync(
            cache, "home-1", "", fetch, connector, () => Now, default);
        Assert.IsNull(measured);
        Assert.AreEqual(1, fetches);
        Assert.AreEqual(1, connector.ConnectCount);

        measured = await App.ConsumeTibberLiveMeasurementAsync(
            cache, "home-1", "fixture-token", fetch, connector, () => Now, default);
        Assert.IsNotNull(measured);
        Assert.AreEqual(2, fetches,
            "After the empty-token clear the metadata must be fetched again.");
    }

    [TestMethod]
    public async Task ReaderDisabledIsAbsentOpensNoSocketAndStaysCached()
    {
        var fetches = 0;
        var connector = new FakeTibberConnector(SocketWithFrame(900, null, Now));
        var cache = new App.TibberLiveStreamCache();
        Func<string, CancellationToken, Task<TibberLiveStream>> fetch =
            StreamFetch(new TibberLiveStream(false, null), () => fetches++);

        for (var refresh = 0; refresh < 2; refresh++)
        {
            var measurement = await App.ConsumeTibberLiveMeasurementAsync(
                cache, "home-1", "fixture-token", fetch, connector, () => Now, default);
            Assert.IsNull(measurement);
        }

        Assert.AreEqual(1, fetches);
        Assert.AreEqual(0, connector.ConnectCount);
    }

    [TestMethod]
    public async Task StaleFirstFrameIsAbsentNotShownAsLive()
    {
        var socket = SocketWithFrame(1_250, null, Now.AddMinutes(-10));
        var connector = new FakeTibberConnector(socket);
        var cache = new App.TibberLiveStreamCache();

        var measurement = await App.ConsumeTibberLiveMeasurementAsync(
            cache, "home-1", "fixture-token",
            StreamFetch(new TibberLiveStream(true, SubscriptionUrl), () => { }),
            connector, () => Now, default);

        Assert.IsNull(measurement);
        Assert.IsTrue(socket.Disposed);
    }

    [TestMethod]
    public void LivePhraseReadsImportExportAndNothingForAnUnusablePower()
    {
        Assert.AreEqual("1.25 kW imported now", App.TibberLivePowerLine(
            new TibberLiveMeasurement(Now, 1_250),
            "{0} kW imported now", "{0} kW exported now", CultureInfo.InvariantCulture));

        Assert.AreEqual("0.5 kW exported now", App.TibberLivePowerLine(
            new TibberLiveMeasurement(Now, -500),
            "{0} kW imported now", "{0} kW exported now", CultureInfo.InvariantCulture));

        Assert.AreEqual(string.Empty, App.TibberLivePowerLine(
            new TibberLiveMeasurement(Now, double.NaN),
            "{0} kW imported now", "{0} kW exported now", CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void UnpairedConfiguredTibberPresentsItsOwnLineWithoutACharger()
    {
        // The unpaired branch of HomeChargerViewModelOf builds exactly this model from the
        // line, so a configured Tibber home with no paired wallbox still presents on Now.
        var line = App.TibberLiveLineFor(
            new TibberLiveMeasurement(Now.AddSeconds(-5), 1_250, ProductionW: 3_000), Now,
            "Home power: {0} kW imported now", "Home power: {0} kW exported now",
            "{0} kW produced now", CultureInfo.InvariantCulture);
        Assert.AreEqual("Home power: 1.25 kW imported now · 3 kW produced now", line);

        var model = App.TibberLiveOnlyModel("EX30", "Home power", line!);

        Assert.AreEqual("Home power", model.TitleText);
        Assert.AreEqual("EX30", model.VehicleLineText);
        Assert.AreEqual(line, model.TibberLiveText);
        Assert.IsTrue(model.HasTibberLive);
        Assert.AreEqual(string.Empty, model.SolarText);
        Assert.AreEqual(string.Empty, model.CarbonText);
        Assert.IsFalse(model.HasSolar);
        Assert.IsFalse(model.HasCarbon);
        Assert.IsFalse(model.NeedsSavedLogin);
        Assert.IsFalse(model.CanEditPlan);
        Assert.IsFalse(model.ShowEditPlan);
        Assert.IsFalse(model.CanSendCommands);
        Assert.AreEqual(string.Empty, model.NoticeText);
    }

    [TestMethod]
    public void PairedAuxiliaryLinesKeepSolarCarbonAndTibberSeparate()
    {
        var model = new HomeChargerViewModel();
        App.ApplyHomeChargerAuxiliaryLines(model,
            "Solar forecast: up to 500 W/m² in the next 12 hours",
            "Grid carbon: 42 g CO₂/kWh (low)",
            "Home power: 1.25 kW imported now");

        Assert.AreEqual("Solar forecast: up to 500 W/m² in the next 12 hours", model.SolarText);
        Assert.AreEqual("Grid carbon: 42 g CO₂/kWh (low)", model.CarbonText);
        Assert.AreEqual("Home power: 1.25 kW imported now", model.TibberLiveText);
        Assert.IsTrue(model.HasSolar);
        Assert.IsTrue(model.HasCarbon);
        Assert.IsTrue(model.HasTibberLive);

        // A paired card whose refresh read no Tibber frame simply has no live line; the
        // carbon sentence is unchanged either way.
        App.ApplyHomeChargerAuxiliaryLines(model,
            "Solar forecast: up to 500 W/m² in the next 12 hours",
            "Grid carbon: 42 g CO₂/kWh (low)", null);
        Assert.AreEqual("Grid carbon: 42 g CO₂/kWh (low)", model.CarbonText);
        Assert.AreEqual(string.Empty, model.TibberLiveText);
        Assert.IsFalse(model.HasTibberLive);
    }

    [TestMethod]
    public void LiveLineIsAbsentForMissingStaleOrUnusableMeasurement()
    {
        Assert.IsNull(App.TibberLiveLineFor(null, Now,
            "Home power: {0} kW imported now", "Home power: {0} kW exported now",
            "{0} kW produced now", CultureInfo.InvariantCulture));

        Assert.IsNull(App.TibberLiveLineFor(
            new TibberLiveMeasurement(Now.AddMinutes(-10), 1_250), Now,
            "Home power: {0} kW imported now", "Home power: {0} kW exported now",
            "{0} kW produced now", CultureInfo.InvariantCulture));

        Assert.IsNull(App.TibberLiveLineFor(
            new TibberLiveMeasurement(Now, double.NaN), Now,
            "Home power: {0} kW imported now", "Home power: {0} kW exported now",
            "{0} kW produced now", CultureInfo.InvariantCulture));
    }

    private sealed class FakeTibberConnector(params FakeTibberSocket[] sockets) : ITibberSocketConnector
    {
        private readonly Queue<FakeTibberSocket> pending = new(sockets);

        public int ConnectCount { get; private set; }

        public ITibberSocket Connect(Uri url)
        {
            ConnectCount++;
            Assert.AreEqual("wss", url.Scheme);
            return pending.Dequeue();
        }
    }

    private sealed class FakeTibberSocket : ITibberSocket
    {
        public Queue<string?> Frames { get; } = new();
        public List<string> Sent { get; } = [];
        public bool Disposed { get; private set; }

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

        public void Dispose() => Disposed = true;
    }
}
