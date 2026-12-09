using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>
/// The C3 optional-read cache, its coalescing and the endpoint ladders. A request-counting fake
/// transport is the only seam; no live call is made.
/// </summary>
[TestClass]
public sealed class PolestarOptionalReadCacheTests
{
    private const string Vin = "YSMVSEDE6PL147228";
    private static readonly DateTimeOffset Start = new(2026, 11, 20, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task EquipmentIsReadOnceAcrossRefreshesUntilItsStaticLifetimeEnds()
    {
        var clock = Start;
        var handler = new RecordingHandler(request =>
            request.Method == HttpMethod.Get
                ? Discovery()
                : Method(request) == "GetMyCars"
                    ? Reply(EquipmentResponse())
                    : throw new InvalidOperationException("Unexpected request " + request.RequestUri));
        var client = new PolestarCarDataClient(Transport(handler), now: () => clock);
        var features = new HashSet<string> { AppFeatures.Id(AppFeature.VehicleIdentity) };

        var first = await client.ReadAsync(Vin, "token", null, features, default);
        Assert.AreEqual("SE", first.Equipment?.Market);

        clock = Start.AddMinutes(30);
        var second = await client.ReadAsync(Vin, "token", null, features, default);
        Assert.AreEqual("SE", second.Equipment?.Market);
        Assert.AreEqual(1, handler.Count("GetMyCars"), "A static read must not repeat inside its lifetime.");

        clock = Start.AddMinutes(91);
        _ = await client.ReadAsync(Vin, "token", null, features, default);
        Assert.AreEqual(2, handler.Count("GetMyCars"), "The static read is refreshed once its 90-minute life ends.");
    }

    [TestMethod]
    public async Task LiveReadsAreCachedForFiveMinutesAndThenAskedAgain()
    {
        var clock = Start;
        var handler = new RecordingHandler(request =>
            request.Method == HttpMethod.Get
                ? Discovery()
                : Method(request) == "GetHealth"
                    ? Reply(Envelope(new ProtoWriter().Int(3, 180).ToArray()))
                    : throw new InvalidOperationException("Unexpected request " + request.RequestUri));
        var client = new PolestarNowClient(Transport(handler), () => clock);
        var features = new HashSet<string> { AppFeatures.Id(AppFeature.VehicleHealth) };

        var first = await client.ReadDetailedAsync(Vin, "token", features, default);
        Assert.AreEqual(180d, first.Values["daysToService"].GetValueOrDefault(), 1e-6);

        clock = Start.AddMinutes(4);
        _ = await client.ReadDetailedAsync(Vin, "token", features, default);
        Assert.AreEqual(1, handler.Count("GetHealth"), "A live read is served from cache for five minutes.");

        clock = Start.AddMinutes(6);
        _ = await client.ReadDetailedAsync(Vin, "token", features, default);
        Assert.AreEqual(2, handler.Count("GetHealth"), "The live read is refreshed after its lifetime.");
    }

    [TestMethod]
    public async Task ConcurrentRefreshesShareOneInFlightRequest()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var handler = new AsyncHandler(async request =>
        {
            if (IsDiscovery(request))
            {
                return Discovery();
            }

            if (Method(request) != "GetHealth")
            {
                throw new InvalidOperationException("Unexpected request " + request.RequestUri);
            }

            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            await release.Task;
            return Reply(Envelope(new ProtoWriter().Int(3, 180).ToArray()));
        });
        var client = new PolestarNowClient(Transport(handler), () => Start);
        var features = new HashSet<string> { AppFeatures.Id(AppFeature.VehicleHealth) };

        var first = client.ReadDetailedAsync(Vin, "token", features, default);
        await entered.Task;
        var second = client.ReadDetailedAsync(Vin, "token", features, default);
        release.TrySetResult();
        var results = await Task.WhenAll(first, second);

        Assert.AreEqual(1, Volatile.Read(ref calls), "Two concurrent refreshes must share one request.");
        Assert.AreEqual(180d, results[0].Values["daysToService"].GetValueOrDefault(), 1e-6);
        Assert.AreEqual(180d, results[1].Values["daysToService"].GetValueOrDefault(), 1e-6);
    }

    [TestMethod]
    public async Task OneRefreshAsksEachEndpointOnce()
    {
        var handler = new RecordingHandler(request =>
        {
            if (IsDiscovery(request))
            {
                return Discovery();
            }

            return Method(request) switch
            {
                "GetHealth" => Reply(Envelope(new ProtoWriter().Int(3, 120).ToArray())),
                "GetLatestAvailability" => Reply(Envelope(
                    new ProtoWriter().Int(3, 2).Int(5, 2).ToArray())),
                _ => throw new InvalidOperationException("Unexpected request " + request.RequestUri)
            };
        });
        var client = new PolestarNowClient(Transport(handler), () => Start);
        var features = new HashSet<string>
        {
            AppFeatures.Id(AppFeature.VehicleHealth), AppFeatures.Id(AppFeature.VehicleAvailability)
        };

        _ = await client.ReadDetailedAsync(Vin, "token", features, default);

        Assert.AreEqual(1, handler.Count("GetLatestAvailability"));
        Assert.AreEqual(1, handler.Count("GetHealth"));
    }

    [TestMethod]
    public async Task LocationFallsBackToTheSecondSpellingWhenThePrimaryIsUnimplemented()
    {
        var handler = new RecordingHandler(request =>
        {
            if (IsDiscovery(request))
            {
                return Discovery();
            }

            return Method(request) switch
            {
                "GetLastKnownLocation" => Refusal(12, "This car's service does not offer this reading."),
                "GetLatestLocation" => Reply(new ProtoWriter()
                    .Float(1, 11.97456f).Float(2, 57.70887f)
                    .Int(3, 1_790_000_000).ToArray()),
                _ => throw new InvalidOperationException("Unexpected request " + request.RequestUri)
            };
        });
        var client = new PolestarNowClient(Transport(handler), () => Start);
        var features = new HashSet<string> { AppFeatures.Id(AppFeature.VehicleLocation) };

        var result = await client.ReadDetailedAsync(Vin, "token", features, default);

        Assert.AreEqual(57.70887d, result.Values["latitude"].GetValueOrDefault(), 1e-6);
        Assert.AreEqual(11.97456d, result.Values["longitude"].GetValueOrDefault(), 1e-6);
        Assert.AreEqual(1, handler.Count("GetLastKnownLocation"));
        Assert.AreEqual(1, handler.Count("GetLatestLocation"));
    }

    [TestMethod]
    public async Task WeatherFallsBackToTheVehicleStateSpelling()
    {
        var handler = new RecordingHandler(request =>
        {
            if (IsDiscovery(request))
            {
                return Discovery();
            }

            return Method(request) switch
            {
                "GetWeatherReport" => Refusal(12, "This car's service does not offer this reading."),
                "GetLatestWeather" => Reply(Envelope(new ProtoWriter().Float(2, 12.5f).ToArray())),
                _ => throw new InvalidOperationException("Unexpected request " + request.RequestUri)
            };
        });
        var client = new PolestarNowClient(Transport(handler), () => Start);
        var features = new HashSet<string> { AppFeatures.Id(AppFeature.VehicleWeather) };

        var result = await client.ReadDetailedAsync(Vin, "token", features, default);

        Assert.AreEqual(12.5d, result.Values[NowTelemetry.AmbientTemperature].GetValueOrDefault(), 1e-6);
        Assert.AreEqual(1, handler.Count("GetWeatherReport"));
        Assert.AreEqual(1, handler.Count("GetLatestWeather"));
    }

    [TestMethod]
    public async Task AirQualityFallsBackToTheAirQualityServiceAndKeepsItsPayload()
    {
        var handler = new RecordingHandler(request =>
        {
            if (IsDiscovery(request))
            {
                return Discovery();
            }

            return Method(request) switch
            {
                "GetPreCleaning" => Refusal(12, "This car's service does not offer this reading."),
                "GetLatestPreCleaning" => Refusal(12, "This car's service does not offer this reading."),
                "GetLatestAirQuality" => Reply(Envelope(new ProtoWriter()
                    .Int(6, 2).Int(9, 25).Int(10, 8).ToArray())),
                _ => throw new InvalidOperationException("Unexpected request " + request.RequestUri)
            };
        });
        var client = new PolestarCarDataClient(Transport(handler), now: () => Start);
        var features = new HashSet<string> { AppFeatures.Id(AppFeature.AirQuality) };

        var data = await client.ReadAsync(Vin, "token", null, features, default);

        Assert.AreEqual(25, data.AirQuality?.Index);
        Assert.AreEqual(8, data.AirQuality?.Pm25);
        Assert.AreEqual("Off", data.AirQuality?.CleaningState);
        Assert.AreEqual(1, handler.Count("GetPreCleaning"));
        Assert.AreEqual(1, handler.Count("GetLatestAirQuality"));
    }

    [TestMethod]
    public async Task APermissionRefusalStopsTheLadderInsteadOfTryingEverySpelling()
    {
        var handler = new RecordingHandler(request =>
        {
            if (IsDiscovery(request))
            {
                return Discovery();
            }

            return Method(request) switch
            {
                "GetLastKnownLocation" => Refusal(7, "Your Polestar account is not permitted to read this vehicle."),
                "GetLatestLocation" => Reply(Envelope(new ProtoWriter().Float(1, 11f).Float(2, 57f).ToArray())),
                _ => throw new InvalidOperationException("Unexpected request " + request.RequestUri)
            };
        });
        var client = new PolestarNowClient(Transport(handler), () => Start);
        var features = new HashSet<string> { AppFeatures.Id(AppFeature.VehicleLocation) };

        var result = await client.ReadDetailedAsync(Vin, "token", features, default);

        Assert.IsFalse(result.Values.ContainsKey("latitude"));
        Assert.AreEqual(1, handler.Count("GetLastKnownLocation"));
        Assert.AreEqual(0, handler.Count("GetLatestLocation"));
    }

    private static PolestarCommandClient Transport(HttpMessageHandler handler) =>
        new(new HttpClient(handler), zone: TimeZoneInfo.Utc);

    private static byte[] EquipmentResponse() =>
        new ProtoWriter().Message(1,
            new ProtoWriter().Message(1,
                new ProtoWriter().String(1, Vin).String(10, "SE").String(9, "3.3.0"))).ToArray();

    private static byte[] Envelope(byte[] payload) => new ProtoWriter()
        .String(2, Vin).Bytes(3, payload).ToArray();

    private static HttpResponseMessage Discovery() => new(HttpStatusCode.OK)
    {
        Content = new StringContent("{\"c3\":{\"grpcHost\":\"c3.example.invalid\",\"grpcPort\":443}}")
    };

    private static string Method(HttpRequestMessage request) =>
        request.RequestUri!.Segments[^1];

    private static HttpResponseMessage Reply(byte[] message)
    {
        var frame = new byte[5 + message.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1, 4), (uint)message.Length);
        message.CopyTo(frame, 5);
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(frame)
        };
        response.TrailingHeaders.TryAddWithoutValidation("grpc-status", "0");
        return response;
    }

    private static HttpResponseMessage Refusal(int status, string message)
    {
        _ = message;
        // A 404/403 is how the real gRPC gateway answers an unimplemented spelling or a missing
        // permission; the provider's CallAsync turns either into a refusal.
        var response = new HttpResponseMessage(status switch
        {
            7 => HttpStatusCode.Forbidden,
            _ => HttpStatusCode.NotFound
        });
        return response;
    }

    private static bool IsDiscovery(HttpRequestMessage request) =>
        string.Equals(request.RequestUri?.Host, "cnepmob.volvocars.com", StringComparison.OrdinalIgnoreCase);

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<string, int> counts = new(StringComparer.Ordinal);

        public int Count(string method) => counts
            .Where(pair => pair.Key.EndsWith(method, StringComparison.Ordinal))
            .Sum(pair => pair.Value);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsDiscovery(request))
            {
                counts.AddOrUpdate(Method(request), 1, (_, value) => value + 1);
            }

            return Task.FromResult(respond(request));
        }
    }

    private sealed class AsyncHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<string, int> counts = new(StringComparer.Ordinal);

        public int Count(string method) => counts
            .Where(pair => pair.Key.EndsWith(method, StringComparison.Ordinal))
            .Sum(pair => pair.Value);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsDiscovery(request))
            {
                counts.AddOrUpdate(Method(request), 1, (_, value) => value + 1);
            }

            return respond(request);
        }
    }
}
