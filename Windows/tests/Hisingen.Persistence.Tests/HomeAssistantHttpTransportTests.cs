using System.Net;
using System.Net.WebSockets;
using System.Text;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class HomeAssistantHttpTransportTests
{
    private static readonly Uri BaseUri = new("https://ha.example.invalid/");
    private const string Token = "fixture-token-do-not-echo";
    private const string CallerToken = "caller-token-do-not-forward";

    [TestMethod]
    public async Task RestRequestsCarryBearerTokenAndUseHomeAssistantPaths()
    {
        var handler = new FakeHandler(call => Json(
            call.Uri.AbsolutePath == "/api/states" ? "[]" : "{\"ok\":true}"));
        using var client = new HttpClient(handler);
        using var transport = new HomeAssistantHttpTransport(BaseUri, Token, client);

        foreach (var path in new[] { "/api/", "/api/config", "/api/states" })
        {
            var response = await transport.SendAsync(
                new HomeAssistantRequest("GET", new Uri(BaseUri, path), Headers(), null), CancellationToken.None);
            Assert.AreEqual(200, response.StatusCode);
        }

        var post = await transport.SendAsync(
            new HomeAssistantRequest(
                "POST", new Uri(BaseUri, "/api/services/switch/turn_on"), Headers("application/json"),
                "{\"entity_id\":\"switch.x\"}"),
            CancellationToken.None);
        Assert.AreEqual(200, post.StatusCode);

        var calls = handler.Calls;
        CollectionAssert.AreEqual(
            new[] { "/api/", "/api/config", "/api/states", "/api/services/switch/turn_on" },
            calls.Select(call => call.Uri.AbsolutePath).ToArray());
        Assert.IsTrue(calls.All(call => call.Headers["Authorization"] == $"Bearer {Token}"));
        Assert.IsTrue(calls.Take(3).All(call => call.Method == HttpMethod.Get && call.Body is null));
        Assert.AreEqual(HttpMethod.Post, calls[3].Method);
        Assert.AreEqual("{\"entity_id\":\"switch.x\"}", calls[3].Body);
        Assert.AreEqual("application/json", calls[3].Headers["Content-Type"]);
        Assert.AreEqual("application/json", calls[0].Headers["Accept"]);
        Assert.IsFalse(transport.ToString().Contains(Token, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ACallerSuppliedAuthorizationIsReplacedAndNeverEchoed()
    {
        var handler = new FakeHandler(_ => Json(
            $"{{\"message\":\"{CallerToken} and {Token}\"}}", HttpStatusCode.Unauthorized));
        using var client = new HttpClient(handler);
        using var transport = new HomeAssistantHttpTransport(BaseUri, Token, client);
        var headers = Headers();
        headers["Authorization"] = $"Bearer {CallerToken}";

        var response = await transport.SendAsync(
            new HomeAssistantRequest("GET", new Uri(BaseUri, "/api/"), headers, null), CancellationToken.None);

        Assert.AreEqual(401, response.StatusCode);
        Assert.AreEqual($"Bearer {Token}", handler.Calls[0].Headers["Authorization"]);
        Assert.IsFalse(handler.Calls[0].Headers["Authorization"].Contains(CallerToken, StringComparison.Ordinal));
        Assert.IsFalse(response.Body!.Contains(Token, StringComparison.Ordinal));
        Assert.IsFalse(response.Body!.Contains(CallerToken, StringComparison.Ordinal));
        Assert.IsFalse(transport.ToString().Contains(Token, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task A_service_not_found_message_survives_but_other_error_text_does_not()
    {
        var handler = new FakeHandler(call => call.Uri.AbsolutePath.EndsWith("/preview_plan", StringComparison.Ordinal)
            ? Json("""{"message":"Service hisingen_home_charging.preview_plan not found"}""",
                HttpStatusCode.BadRequest)
            : Json($$"""{"message":"bad token {{Token}}"}""", HttpStatusCode.BadRequest));
        using var client = new HttpClient(handler);
        using var transport = new HomeAssistantHttpTransport(BaseUri, Token, client);
        const string body = """{"plan_id":"plan-1"}""";

        var missing = await transport.SendAsync(
            new HomeAssistantRequest(
                "POST",
                new Uri(BaseUri, "/api/services/hisingen_home_charging/preview_plan?return_response"),
                Headers("application/json"), body),
            CancellationToken.None);
        var refused = await transport.SendAsync(
            new HomeAssistantRequest(
                "POST",
                new Uri(BaseUri, "/api/services/hisingen_home_charging/submit_plan?return_response"),
                Headers("application/json"), body),
            CancellationToken.None);

        Assert.AreEqual(400, missing.StatusCode);
        StringAssert.Contains(missing.Body!, "not found");
        StringAssert.Contains(refused.Body!, "Home Assistant rejected the request.");
        Assert.IsFalse(refused.Body!.Contains(Token, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ServiceResponseCallsAllowTheReturnResponseQueryAndKeepItOffTheBody()
    {
        var handler = new FakeHandler(_ => Json(
            """{"changed_states":[],"service_response":{"state":"scheduled"}}"""));
        using var client = new HttpClient(handler);
        using var transport = new HomeAssistantHttpTransport(BaseUri, Token, client);
        const string body = """{"plan_id":"plan-1"}""";

        var response = await transport.SendAsync(
            new HomeAssistantRequest(
                "POST",
                new Uri(BaseUri, "/api/services/hisingen_home_charging/preview_plan?return_response"),
                Headers("application/json"), body),
            CancellationToken.None);

        Assert.AreEqual(200, response.StatusCode);
        Assert.AreEqual(1, handler.Calls.Count);
        Assert.AreEqual("/api/services/hisingen_home_charging/preview_plan", handler.Calls[0].Uri.AbsolutePath);
        Assert.AreEqual("?return_response", handler.Calls[0].Uri.Query);
        Assert.AreEqual(body, handler.Calls[0].Body);
        Assert.IsFalse(handler.Calls[0].Body!.Contains("return_response", StringComparison.Ordinal));
        StringAssert.Contains(response.Body!, "service_response");
    }

    [TestMethod]
    public async Task TheClientAsksForServiceResponseOnTheQueryAndTheTransportAllowsIt()
    {
        var handler = new FakeHandler(call => Json(call.Uri.AbsolutePath switch
        {
            "/api/" => "{}",
            "/api/config" => """{"location_name":"Home","time_zone":"UTC","version":"2026.11.0","components":[]}""",
            _ => """{"changed_states":[],"service_response":{"state":"scheduled"}}"""
        }));
        using var http = new HttpClient(handler);
        using var transport = new HomeAssistantHttpTransport(BaseUri, Token, http);
        var subject = new HomeAssistantClient(new InMemoryCredentialStore(), transport);
        await subject.SetUpAsync(BaseUri, Token, "plan-account");

        var answer = await subject.CallServiceForResponseAsync(
            "hisingen_home_charging", "preview_plan", """{"plan_id":"plan-1"}""", CancellationToken.None);

        var call = handler.Calls.Single(item =>
            item.Uri.AbsolutePath == "/api/services/hisingen_home_charging/preview_plan");
        Assert.AreEqual("?return_response", call.Uri.Query);
        Assert.AreEqual("""{"plan_id":"plan-1"}""", call.Body);
        Assert.IsFalse(call.Body!.Contains("return_response", StringComparison.Ordinal));
        StringAssert.Contains(answer, "service_response");
    }

    [TestMethod]
    public async Task RequestsOutsideTheApiAreRefusedWithoutOpeningTheNetwork()
    {
        var handler = new FakeHandler(_ => Json("{}"));
        using var client = new HttpClient(handler);
        using var transport = new HomeAssistantHttpTransport(BaseUri, Token, client);
        var refused = new (string Method, Uri Uri)[]
        {
            ("GET", new Uri("https://evil.example.invalid/api/config")),
            ("GET", new Uri("http://ha.example.invalid/api/config")),
            ("GET", new Uri("https://ha.example.invalid/other")),
            ("GET", new Uri("https://ha.example.invalid/api/config?probe=1")),
            ("PUT", new Uri(BaseUri, "/api/config")),
            ("POST", new Uri(BaseUri, "/api/services/switch/turn_on?probe=1")),
            ("POST", new Uri(BaseUri, "/api/services/switch/turn_on?return_response=true")),
            ("POST", new Uri(BaseUri, "/api/services/switch/turn_on?return_response&probe=1")),
            ("GET", new Uri(BaseUri, "/api/services/switch/turn_on?return_response")),
            ("POST", new Uri(BaseUri, "/api/config?return_response"))
        };

        foreach (var (method, uri) in refused)
        {
            var response = await transport.SendAsync(
                new HomeAssistantRequest(method, uri, Headers(), null), CancellationToken.None);
            Assert.AreEqual(400, response.StatusCode);
            Assert.IsFalse(response.Body!.Contains(Token, StringComparison.Ordinal));
        }

        Assert.AreEqual(0, handler.Calls.Count);
    }

    [TestMethod]
    public async Task ErrorResponsesFailClosedThroughTheClientSeam()
    {
        var handler = new FakeHandler(_ => Json(
            $"{{\"message\":\"{Token}\"}}", HttpStatusCode.Unauthorized));
        using var client = new HttpClient(handler);
        using var transport = new HomeAssistantHttpTransport(BaseUri, Token, client);
        var credentials = new InMemoryCredentialStore();
        var subject = new HomeAssistantClient(credentials, transport);

        var failure = await Assert.ThrowsExactlyAsync<HomeAssistantException>(
            async () => await subject.SetUpAsync(BaseUri, Token, "seam-account"));
        var direct = await transport.SendAsync(
            new HomeAssistantRequest("GET", new Uri(BaseUri, "/api/states"), Headers(), null), CancellationToken.None);

        Assert.AreEqual(HomeAssistantFailure.Unauthorized, failure.Error.Kind);
        Assert.IsNull(credentials.Read(new CredentialScope("home-assistant", "seam-account", CredentialGrant.ApiKey)));
        Assert.IsFalse(failure.Message.Contains(Token, StringComparison.Ordinal));
        Assert.AreEqual(401, direct.StatusCode);
        Assert.IsFalse(direct.Body!.Contains(Token, StringComparison.Ordinal));
        Assert.AreEqual(2, handler.Calls.Count);
    }

    [TestMethod]
    public async Task OversizedResponsesDoNotReturnABody()
    {
        var body = new string('x', HomeAssistantHttpTransport.MaxResponseBytes + 1);
        var handler = new FakeHandler(_ => Json(body));
        using var client = new HttpClient(handler);
        using var transport = new HomeAssistantHttpTransport(BaseUri, Token, client);

        var failure = await Assert.ThrowsExactlyAsync<HttpRequestException>(async () => await transport.SendAsync(
            new HomeAssistantRequest("GET", new Uri(BaseUri, "/api/states"), Headers(), null), CancellationToken.None));

        Assert.IsFalse(failure.Message.Contains("xxx", StringComparison.Ordinal));
        Assert.IsFalse(failure.Message.Contains(Token, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task AStalledRequestIsCancelledByTheBoundedTimeout()
    {
        var handler = new FakeHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken);
            return Json("{}");
        });
        using var client = new HttpClient(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        using var transport = new HomeAssistantHttpTransport(BaseUri, Token, client, TimeSpan.FromMilliseconds(20));

        var failure = await Assert.ThrowsExactlyAsync<HttpRequestException>(async () => await transport.SendAsync(
            new HomeAssistantRequest("GET", new Uri(BaseUri, "/api/"), Headers(), null), CancellationToken.None));

        Assert.AreEqual("Home Assistant could not be reached.", failure.Message);
    }

    [TestMethod]
    public void SocketUrlsAreDerivedWithoutALiveConnection()
    {
        var http = HomeAssistantHttpTransport.WebSocketUri(new Uri("http://127.0.0.1:8123/"));
        var https = HomeAssistantHttpTransport.WebSocketUri(BaseUri);

        Assert.AreEqual("ws", http.Scheme);
        Assert.AreEqual(8123, http.Port);
        Assert.AreEqual("/api/websocket", http.AbsolutePath);
        Assert.AreEqual(string.Empty, http.Query);
        Assert.AreEqual("wss", https.Scheme);
        Assert.AreEqual("/api/websocket", https.AbsolutePath);

        using var transport = new HomeAssistantHttpTransport(BaseUri, Token);
        var socket = transport.OpenSocket(https);
        Assert.IsInstanceOfType<HomeAssistantWebSocket>(socket);
        socket.Dispose();
        Assert.ThrowsExactly<HomeAssistantException>(() =>
            transport.OpenSocket(new Uri("wss://evil.example.invalid/api/websocket")));
    }

    private static Dictionary<string, string> Headers(string? contentType = null)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Accept"] = "application/json"
        };
        if (contentType is not null)
        {
            headers["Content-Type"] = contentType;
        }

        return headers;
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed record CapturedRequest(
        HttpMethod Method, Uri Uri, string? Body, IReadOnlyDictionary<string, string> Headers);

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<CapturedRequest, CancellationToken, Task<HttpResponseMessage>> respond;

        public FakeHandler(Func<CapturedRequest, HttpResponseMessage> respond)
            : this((call, _) => Task.FromResult(respond(call)))
        {
        }

        public FakeHandler(Func<CapturedRequest, CancellationToken, Task<HttpResponseMessage>> respond) =>
            this.respond = respond;

        public List<CapturedRequest> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in request.Headers)
            {
                headers[header.Key] = string.Join(",", header.Value);
            }

            if (request.Content is not null)
            {
                foreach (var header in request.Content.Headers)
                {
                    headers[header.Key] = string.Join(",", header.Value);
                }
            }

            var captured = new CapturedRequest(request.Method, request.RequestUri!, body, headers);
            Calls.Add(captured);
            return await respond(captured, cancellationToken).ConfigureAwait(false);
        }
    }
}

[TestClass]
public sealed class HomeAssistantWebSocketTests
{
    private static readonly Uri SocketUrl = new("wss://ha.example.invalid/api/websocket");
    private const string Token = "fixture-websocket-token";
    private const string Greeting = "{\"type\":\"auth_required\"}";

    [TestMethod]
    public async Task ConnectUsesTheBearerTokenAndReceivesFrames()
    {
        var connection = new FakeConnection();
        connection.Frames.Enqueue(Greeting);
        using var socket = new HomeAssistantWebSocket(SocketUrl, Token, connection);

        var received = await socket.ReceiveAsync(CancellationToken.None);

        Assert.AreEqual(Greeting, received);
        Assert.AreEqual(1, connection.Connects.Count);
        Assert.AreEqual(SocketUrl, connection.Connects[0].Url);
        Assert.AreEqual(Token, connection.Connects[0].Token);
        Assert.IsFalse(socket.ToString().Contains(Token, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task SendConnectsOnceAndPassesJsonFramesToTheConnection()
    {
        var connection = new FakeConnection();
        using var socket = new HomeAssistantWebSocket(SocketUrl, Token, connection);

        await socket.SendAsync("{\"type\":\"auth\",\"access_token\":\"frame-token\"}", CancellationToken.None);
        await socket.SendAsync("{\"type\":\"subscribe_events\"}", CancellationToken.None);

        Assert.AreEqual(1, connection.Connects.Count);
        CollectionAssert.AreEqual(
            new[] { "{\"type\":\"auth\",\"access_token\":\"frame-token\"}", "{\"type\":\"subscribe_events\"}" },
            connection.Sent.ToArray());
    }

    [TestMethod]
    public async Task ConnectFailureReturnsNullWithoutThrowing()
    {
        var connection = new FakeConnection { FailConnect = true };
        using var socket = new HomeAssistantWebSocket(SocketUrl, Token, connection);

        Assert.IsNull(await socket.ReceiveAsync(CancellationToken.None));
        await socket.SendAsync("{}", CancellationToken.None);

        Assert.AreEqual(1, connection.Connects.Count);
        Assert.AreEqual(0, connection.Sent.Count);
    }

    [TestMethod]
    public async Task ReceiveFailuresAndOversizedFramesFailClosed()
    {
        var failing = new FakeConnection { FailReceive = true };
        using var broken = new HomeAssistantWebSocket(SocketUrl, Token, failing);
        Assert.IsNull(await broken.ReceiveAsync(CancellationToken.None));

        var large = new FakeConnection();
        large.Frames.Enqueue(new string('x', HomeAssistantWebSocket.MaxFrameBytes + 1));
        using var oversized = new HomeAssistantWebSocket(SocketUrl, Token, large);
        Assert.IsNull(await oversized.ReceiveAsync(CancellationToken.None));
    }

    [TestMethod]
    public async Task SendFailureIsSwallowedInsteadOfReachingTheClient()
    {
        var connection = new FakeConnection { FailSend = true };
        using var socket = new HomeAssistantWebSocket(SocketUrl, Token, connection);

        await socket.SendAsync("{}", CancellationToken.None);

        Assert.AreEqual(1, connection.Sent.Count);
    }

    [TestMethod]
    public async Task CancelledReceiveReturnsNullInsteadOfThrowing()
    {
        var connection = new FakeConnection();
        using var socket = new HomeAssistantWebSocket(SocketUrl, Token, connection);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.IsNull(await socket.ReceiveAsync(cancellation.Token));
        Assert.AreEqual(0, connection.Connects.Count);
    }

    [TestMethod]
    public void DisposeIsIdempotentAndClosesTheConnection()
    {
        var connection = new FakeConnection();
        var socket = new HomeAssistantWebSocket(SocketUrl, Token, connection);

        socket.Dispose();
        socket.Dispose();

        Assert.AreEqual(1, connection.DisposeCount);
    }

    [TestMethod]
    public void ARealClientWebSocketCanBeSuppliedAndDisposedWithoutNetwork()
    {
        var real = new ClientWebSocket();
        var socket = new HomeAssistantWebSocket(SocketUrl, Token, real);

        socket.Dispose();
        socket.Dispose();

        Assert.IsTrue(real.State is WebSocketState.None or WebSocketState.Closed or WebSocketState.Aborted);
        real.Dispose();
    }

    private sealed record ConnectCall(Uri Url, string Token);

    private sealed class FakeConnection : IHomeAssistantWebSocketConnection
    {
        public List<ConnectCall> Connects { get; } = [];

        public Queue<string> Frames { get; } = new();

        public List<string> Sent { get; } = [];

        public int DisposeCount { get; private set; }

        public bool FailConnect { get; init; }

        public bool FailSend { get; init; }

        public bool FailReceive { get; init; }

        public Task ConnectAsync(Uri url, string token, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Connects.Add(new ConnectCall(url, token));
            if (FailConnect)
            {
                throw new InvalidOperationException("connect failed");
            }

            return Task.CompletedTask;
        }

        public Task SendAsync(string frame, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Sent.Add(frame);
            if (FailSend)
            {
                throw new InvalidOperationException("send failed");
            }

            return Task.CompletedTask;
        }

        public Task<string?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FailReceive)
            {
                throw new InvalidOperationException("receive failed");
            }

            return Task.FromResult(Frames.Count > 0 ? Frames.Dequeue() : null);
        }

        public void Dispose() => DisposeCount++;
    }
}
