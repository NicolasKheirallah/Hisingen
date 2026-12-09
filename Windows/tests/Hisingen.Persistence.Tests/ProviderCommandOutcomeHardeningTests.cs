using System.Text.Json;
using System.Net;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class ProviderCommandOutcomeHardeningTests
{
    private static readonly TripHistoryScope VolvoScope =
        new("volvo", "account", "YV1TEST0000000001");
    private static readonly DateTimeOffset Now =
        new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task VolvoAcceptsOnlyDocumentedCommandAcknowledgements()
    {
        foreach (var status in new[]
                 {
                     "COMPLETED", "SUCCESS", "DELIVERED",
                     "RUNNING", "WAITING", "ACCEPTED", "SENT"
                 })
        {
            var sink = VolvoSink(status);
            var delivery = await sink.SendAsync(
                CommandCase.Lock, VolvoScope, new Dictionary<string, string>(),
                CredentialGrant.Write, CancellationToken.None);

            Assert.IsTrue(delivery.Accepted, status);
            StringAssert.StartsWith(delivery.RemoteReceipt!, "volvo-acknowledged-", status);
        }
    }

    [TestMethod]
    public async Task VolvoDocumentedRefusalsStayRefusals()
    {
        foreach (var status in new[]
                 {
                     "REJECTED", "NOT_ALLOWED", "FAILED", "NOT_SUPPORTED", "EXPIRED",
                     "CAR_IN_SLEEP_MODE", "VEHICLE_IN_SLEEP", "CAR_ERROR",
                     "NOT_ALLOWED_PRIVACY_ENABLED", "NOT_ALLOWED_WRONG_USAGE_MODE",
                     "UNABLE_TO_LOCK_DOOR_OPEN", "UNLOCK_TIME_FRAME_PASSED",
                     "INVOCATION_SPECIFIC_ERROR"
                 })
        {
            var delivery = await VolvoSink(status).SendAsync(
                CommandCase.Lock, VolvoScope, new Dictionary<string, string>(),
                CredentialGrant.Write, CancellationToken.None);

            Assert.IsFalse(delivery.Accepted, status);
            Assert.IsNull(delivery.RemoteReceipt, status);
            Assert.AreEqual("transport_failed", delivery.Error, status);
        }
    }

    [TestMethod]
    public async Task VolvoUnknownAndMalformedOutcomesNeverCreateSuccess()
    {
        foreach (var status in new[] { "UNKNOWN", "TIMEOUT", "CONNECTION_FAILURE",
                     "DELIVERY_TIMEOUT", "CAR_TIMEOUT", "FORGED", "", null })
        {
            await Assert.ThrowsExactlyAsync<CommandOutcomeUnknownException>(() =>
                VolvoSink(status).SendAsync(
                    CommandCase.Lock, VolvoScope, new Dictionary<string, string>(),
                    CredentialGrant.Write, CancellationToken.None));
        }
    }

    [TestMethod]
    public async Task EveryVolvoAdvertisedCaseHasARealEncodedDeliveryPath()
    {
        foreach (var command in VolvoCommandSink.KnownEndpoints.Keys)
        {
            var values = command == CommandCase.StartEngine
                ? new Dictionary<string, string> { ["minutes"] = "15" }
                : new Dictionary<string, string>();
            Assert.IsTrue(CommandParameters.Validate(
                new CommandRequest(command, VolvoScope, values, "remoteCommands", command.ToString(), false),
                out var reason), $"{command}: {reason}");

            var delivery = await VolvoSink("COMPLETED", command).SendAsync(
                command, VolvoScope, values, CredentialGrant.Write, CancellationToken.None);

            Assert.IsTrue(delivery.Accepted, $"{command}: {delivery.Error}");
            Assert.IsFalse(string.IsNullOrWhiteSpace(delivery.RemoteReceipt), command.ToString());
        }
    }

    [TestMethod]
    public async Task PolestarRefusalDetailsCannotEchoCallbackOrCredentialData()
    {
        const string secret = "never-print-this-token";
        var handler = new FixedHandler(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([])
            };
            response.Headers.TryAddWithoutValidation("grpc-status", "9");
            response.Headers.TryAddWithoutValidation(
                "grpc-message",
                Uri.EscapeDataString(
                    $"https://callback.invalid/complete?code={secret}&state=callback-state"));
            return response;
        });
        var client = new PolestarCommandClient(new HttpClient(handler));

        var result = await client.ReadVehicleReplyAsync(
            new Uri("https://c3.example.invalid"),
            "/service/GetLatestExterior",
            VolvoScope.Vin,
            "access-token",
            new ProtoWriter(),
            CancellationToken.None);

        Assert.IsNull(result.Message);
        Assert.IsNotNull(result.Refusal);
        Assert.IsFalse(result.Refusal!.Contains(secret, StringComparison.Ordinal));
        Assert.IsFalse(result.Refusal.Contains("callback-state", StringComparison.Ordinal));
        Assert.AreEqual(
            "The car is not in a state where this reading is available.",
            result.Refusal);
    }

    [TestMethod]
    public async Task PolestarRefusalDetailsNeverEchoOpaqueBareCredentials()
    {
        foreach (var opaque in new[]
                 {
                     "opaque-access-token-value",
                     "opaque-callback-state-value",
                     "opaque-pkce-verifier-value"
                 })
        {
            var handler = new FixedHandler(() =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                response.Headers.TryAddWithoutValidation("grpc-status", "7");
                response.Headers.TryAddWithoutValidation("grpc-message", opaque);
                return response;
            });
            var client = new PolestarCommandClient(new HttpClient(handler));

            var result = await client.ReadVehicleReplyAsync(
                new Uri("https://c3.example.invalid"),
                "/service/GetLatestExterior",
                VolvoScope.Vin,
                "access-token",
                new ProtoWriter(),
                CancellationToken.None);

            Assert.IsFalse(result.Refusal!.Contains(opaque, StringComparison.Ordinal));
            Assert.AreEqual(
                "Your Polestar account is not permitted to read this vehicle.",
                result.Refusal);
        }
    }

    private static IProviderCommandSink VolvoSink(
        string? invokeStatus, CommandCase command = CommandCase.Lock)
    {
        var transport = new FixedVolvoTransport(invokeStatus, command);
        var store = new InMemoryCredentialStore();
        store.Write(
            new CredentialScope("volvo", VolvoScope.AccountId, CredentialGrant.Identity),
            "subject");
        store.Write(
            new CredentialScope("volvo", VolvoScope.AccountId, CredentialGrant.Read),
            "read-refresh");
        store.Write(
            new CredentialScope("volvo", VolvoScope.AccountId, CredentialGrant.Write),
            JsonSerializer.Serialize(new
            {
                RefreshToken = "command-refresh",
                Subject = "subject",
                Scopes = new[]
                {
                    "conve:lock", "conve:unlock", "conve:engine_start_stop",
                    "conve:honk_flash", "conve:climatization_start_stop"
                }
            }));
        var tokens = new TokenLifecycle(
            new TokenLifecycle.Policy(_ => 60, TimeSpan.Zero));
        tokens.Adopt(new TokenLifecycle.Grant("read-access", "read-refresh", 3600), Now);
        return new VolvoProvider(transport, store, tokens, () => Now).CreateCommandSink();
    }

    private sealed class FixedVolvoTransport(string? invokeStatus, CommandCase command) : IVolvoTransport
    {
        public Task<VolvoHttpResponse> SendAsync(
            string path,
            IReadOnlyDictionary<string, string> headers,
            string? body,
            CancellationToken cancellationToken)
        {
            var json = path switch
            {
                "/command-list" =>
                    JsonSerializer.Serialize(new
                    {
                        data = new[] { new { command = VolvoCommandSink.KnownEndpoints[command].Path } }
                    }),
                "/oauth/token" =>
                    """{"access_token":"write-access","refresh_token":"rotated-refresh","expires_in":3600,"scope":"conve:lock conve:unlock conve:engine_start_stop conve:honk_flash conve:climatization_start_stop"}""",
                "/oauth/userinfo" =>
                    """{"sub":"subject"}""",
                _ when path.StartsWith("/command/", StringComparison.Ordinal) => invokeStatus is null
                    ? """{"data":{}}"""
                    : JsonSerializer.Serialize(new { data = new { invokeStatus } }),
                _ => throw new InvalidOperationException("Unexpected Volvo path.")
            };
            return Task.FromResult(new VolvoHttpResponse(200, json));
        }
    }

    private sealed class FixedHandler(Func<HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(response());
    }
}
