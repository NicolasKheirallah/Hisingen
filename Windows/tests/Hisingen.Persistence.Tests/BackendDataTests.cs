using System.Net;
using System.Text;
using Hisingen.Domain;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

/// <summary>Readings the pages show: charging time, report time, service data, factory details and
/// the car render. Every VIN here is invented and no test reaches a network.</summary>
[TestClass]
public sealed class BackendDataTests
{
    private const string Account = "account-1";
    private const string Vin = "YSMTEST0000000042";
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TripHistoryScope Car = new(PolestarProvider.ProviderName, Account, Vin);

    [TestMethod]
    public void RenderCodesSeparatePicturesWithAndWithoutBackground()
    {
        Assert.IsFalse(CarRenderCode.IsOpaque(5));
        Assert.IsTrue(CarRenderCode.IsOpaque(106));
        Assert.AreEqual(6, CarRenderCode.Angle(106));
    }

    [TestMethod]
    public async Task ChargingTimeReportTimeAndServiceReadingsAreDecoded()
    {
        var result = await Read(Document("""
            {"data":{"carTelematicsV2":{
              "battery":[{"vin":"VIN","batteryChargeLevelPercentage":56,"estimatedDistanceToEmptyKm":160,
                          "chargingStatusV2":"CHARGING_STATUS_CHARGING","estimatedChargingTimeToFullMinutes":95,
                          "timestamp":{"seconds":"1780315200"}}],
              "odometer":[{"vin":"VIN","odometerMeters":18422000}],
              "health":[{"vin":"VIN","daysToService":120,"distanceToServiceKm":9000,
                         "serviceWarning":"SERVICE_WARNING_NO_WARNING",
                         "brakeFluidLevelWarning":"BRAKE_FLUID_LEVEL_WARNING_TOO_LOW",
                         "oilLevelWarning":"OIL_LEVEL_WARNING_UNSPECIFIED"}]}}}
            """));

        Assert.AreEqual(95d, result.Values["minutesToFull"]);
        Assert.AreEqual(1_780_315_200d, result.Values["reportedAtUnixSeconds"]);
        Assert.AreEqual(120d, result.Values["daysToService"]);
        Assert.AreEqual(9000d, result.Values["distanceToServiceKm"]);
        Assert.AreEqual(0d, result.Values["serviceWarning"]);
        Assert.AreEqual(1d, result.Values["brakeFluidWarning"]);
        // Unspecified is not "no warning".
        Assert.IsFalse(result.Values.ContainsKey("oilWarning"));
    }

    [TestMethod]
    public async Task UnreportedOptionalReadingsAreNeitherZeroNorMissing()
    {
        var result = await Read(Document("""
            {"data":{"carTelematicsV2":{
              "battery":[{"vin":"VIN","batteryChargeLevelPercentage":56,"estimatedDistanceToEmptyKm":160,
                          "estimatedChargingTimeToFullMinutes":0}]}}}
            """));

        foreach (var key in new[] { "minutesToFull", "reportedAtUnixSeconds", "daysToService", "serviceWarning" })
        {
            Assert.IsFalse(result.Values.ContainsKey(key), key);
            CollectionAssert.DoesNotContain(result.Missing.ToArray(), key);
        }
    }

    [TestMethod]
    public void TheRegistryKeepsWhatDiscoveryReportedAboutTheCar()
    {
        var build = new FactoryBuild(Vin, ModelName: "Polestar 2", ModelYear: "2023");
        var vehicle = new FleetVehicle("polestar", Account, Vin, "Polestar 2", build: build);
        Assert.AreEqual("2023", vehicle.Build?.ModelYear);
    }

    [TestMethod]
    public async Task TheCarRenderUsesTheKeyOnlyForTheLookupAndPrefersTheWantedAngle()
    {
        var handler = new FakeHandler(request => request.Method == HttpMethod.Post
            ? Json("""
                {"data":{"getCarImages":{"transparent":[
                  {"url":"http://images.example.invalid/plain.png","angle":1},
                  {"url":"https://images.example.invalid/side.png","angle":0},
                  {"url":"https://images.example.invalid/front.png","angle":1}],"opaque":[]}}}
                """)
            : Picture("image/png", [1, 2, 3]));
        var client = new PolestarImageClient(new HttpClient(handler), "test-key");

        var image = await client.FetchAsync(Build());

        Assert.IsNotNull(image);
        Assert.AreEqual(1, image.Angle);
        Assert.AreEqual(".png", image.Extension);
        Assert.AreEqual("https://images.example.invalid/front.png", handler.Requests[1].Url);
        Assert.IsTrue(handler.Requests[0].HasKey);
        Assert.IsFalse(handler.Requests[1].HasKey);
        Assert.IsFalse(handler.Requests[0].Body.Contains(Vin, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task NoKeyOrNoFactoryDetailsMeansNoRequestAtAll()
    {
        var handler = new FakeHandler(_ => throw new InvalidOperationException("No request expected."));
        var previous = Environment.GetEnvironmentVariable(PolestarImageClient.ApiKeyVariable);
        Environment.SetEnvironmentVariable(PolestarImageClient.ApiKeyVariable, null);
        try
        {
            var unconfigured = new PolestarImageClient(new HttpClient(handler));
            Assert.IsFalse(unconfigured.IsConfigured);
            Assert.IsNull(await unconfigured.FetchAsync(Build()));
        }
        finally
        {
            Environment.SetEnvironmentVariable(PolestarImageClient.ApiKeyVariable, previous);
        }

        var keyed = new PolestarImageClient(new HttpClient(handler), "test-key");
        Assert.IsNull(await keyed.FetchAsync(new FactoryBuild(Vin)));
        Assert.AreEqual(0, handler.Requests.Count);
    }

    [TestMethod]
    public async Task ADownloadThatIsNotAPictureIsRefused()
    {
        var handler = new FakeHandler(request => request.Method == HttpMethod.Post
            ? Json("""{"data":{"getCarImages":{"transparent":[{"url":"https://images.example.invalid/a","angle":1}]}}}""")
            : Picture("text/html", [1]));
        var client = new PolestarImageClient(new HttpClient(handler), "test-key");

        Assert.IsNull(await client.FetchAsync(Build()));
    }

    [TestMethod]
    public void TheImageCacheKeepsTheVinOutOfThePath()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"hisingen-images-{Guid.NewGuid():N}");
        try
        {
            var cache = new VehicleImageCache(directory);
            Assert.IsNull(cache.Find(Vin));

            var path = cache.Save(Vin, new CarImage([1, 2, 3], ".png", 1));

            Assert.AreEqual(path, cache.Find(Vin));
            Assert.IsFalse(path.Contains(Vin, StringComparison.OrdinalIgnoreCase));
            var side = cache.Save(Vin, new CarImage([4], ".png", 0), angle: 0);
            Assert.AreEqual(side, cache.Find(Vin, 0));
            Assert.AreEqual(path, cache.Find(Vin));
            Assert.IsNull(cache.Find(Vin, 4));
            Assert.IsNotNull(cache.FindAny(Vin, 4));
            cache.Remove(Vin);
            Assert.IsNull(cache.Find(Vin));
            Assert.IsNull(cache.FindAny(Vin, 0));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    public void TheImageCacheCanEraseEveryCarWithoutTouchingUnrelatedFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"hisingen-images-{Guid.NewGuid():N}");
        try
        {
            var cache = new VehicleImageCache(directory);
            cache.Save(Vin, new CarImage([1], ".png", 1));
            cache.Save("SECOND-VIN", new CarImage([2], ".jpg", 1));
            var unrelated = System.IO.Path.Combine(directory, "notes.txt");
            File.WriteAllText(unrelated, "keep");

            Assert.AreEqual(2, cache.RemoveAll());
            Assert.IsNull(cache.Find(Vin));
            Assert.IsNull(cache.Find("SECOND-VIN"));
            Assert.IsTrue(File.Exists(unrelated));
            Assert.AreEqual(0, cache.RemoveAll());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static FactoryBuild Build() =>
        new(Vin, ModelYear: "2023", FactorySpecificationCode: "pno-1", StructureWeek: "202318");

    private static string Document(string json) => json.Replace("VIN", Vin, StringComparison.Ordinal);

    private static async Task<ReadingSnapshot> Read(string telemetry)
    {
        var tokens = new TokenLifecycle(new TokenLifecycle.Policy(_ => 60, TimeSpan.FromMinutes(1)));
        tokens.Adopt(new TokenLifecycle.Grant("access-1", null, 3600), Now);
        var provider = new PolestarProvider(
            new Transport(telemetry), new InMemoryCredentialStore(), tokens, () => Now, PolestarMode.Consumer);
        return await provider.ReadTelemetryAsync(Car);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage Picture(string type, byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(type);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private sealed class Transport(string telemetry) : IPolestarTransport
    {
        public Task<PolestarHttpResponse> SendAsync(
            Uri uri, IReadOnlyDictionary<string, string> headers, string? body,
            CancellationToken cancellationToken) =>
            Task.FromResult(PolestarHttpResponse.Json(200, telemetry));
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Url, bool HasKey, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!.AbsoluteUri, request.Headers.Contains("x-api-key"), body));
            return respond(request);
        }
    }
}
