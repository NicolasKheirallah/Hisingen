using System.Buffers.Binary;
using System.Net;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class ProviderCommandCapabilityHardeningTests
{
    private static readonly TripHistoryScope Polestar =
        new(PolestarProvider.ProviderName, "account", "YSMTEST0000000042");

    [TestMethod]
    public void AdvertisedDeliveryMatrixMatchesImplementedTransports()
    {
        var polestar = new PolestarLiveCommandSink(
            new PolestarCommandClient(new HttpClient(new NeverHandler())), (_, _, _) =>
                Task.FromResult(new PolestarCommandTokens("read", "write")));
        var volvo = new VolvoCommandSink(
            VolvoCommandSink.KnownEndpoints, (_, _, _, _) =>
                Task.FromResult(new ProviderDelivery(true, "receipt", null)));

        foreach (var command in Enum.GetValues<CommandCase>())
        {
            var polestarSupported = PolestarCommandClient.Supported.Contains(command);
            var volvoSupported = VolvoCommandSink.KnownEndpoints.ContainsKey(command);
            Assert.AreEqual(polestarSupported,
                ProviderCommandDeliverySupport.Supports(Polestar.Provider, command), command.ToString());
            Assert.AreEqual(volvoSupported,
                ProviderCommandDeliverySupport.Supports("volvo", command), command.ToString());
            Assert.AreEqual(polestarSupported, polestar.Supports(command, Polestar), command.ToString());
            Assert.AreEqual(volvoSupported,
                volvo.Supports(command, new TripHistoryScope("volvo", "account", Polestar.Vin)),
                command.ToString());
        }

        Assert.AreEqual(30, PolestarCommandClient.Supported.Count);
        Assert.AreEqual(10, VolvoCommandSink.KnownEndpoints.Count);
    }

    [TestMethod]
    public async Task AnUnimplementedCaseIsUnavailableBeforeTransportAndReceiptCreation()
    {
        var credentials = new InMemoryCredentialStore();
        credentials.Write(
            new CredentialScope(Polestar.Provider, Polestar.AccountId, CredentialGrant.Write), "write");
        var authority = new CommandAuthority();
        authority.Select(Polestar.Provider, Polestar.AccountId, Polestar.Vin);
        authority.SetOptIn(CommandAuthority.RemoteCommandsFeature, true);
        authority.SetCapability(Polestar, nameof(CommandCase.StartEngine), true);
        var router = new CommandRouter(authority, credentials);
        var sink = new RecordingSink();
        var request = new CommandRequest(
            CommandCase.StartEngine,
            Polestar,
            CommandParameters.DefaultsFor(CommandCase.StartEngine),
            CommandAuthority.RemoteCommandsFeature,
            nameof(CommandCase.StartEngine),
            false);

        var availability = router.Describe(request);
        var dispatch = await router.DispatchAsync(request, new Approve(), sink);
        Assert.IsTrue(availability.Blocked);
        Assert.AreEqual(CommandStatus.DeniedCapability, availability.BlockingStatus);
        Assert.AreEqual(CommandStatus.DeniedCapability, dispatch.Status);
        Assert.AreEqual(string.Empty, dispatch.ReceiptId);
        Assert.AreEqual(0, sink.Calls);
    }

    [TestMethod]
    public async Task AReadGrantCannotReachThePolestarLiveCommandTransport()
    {
        var tokenRequests = 0;
        var sink = new PolestarLiveCommandSink(
            new PolestarCommandClient(new HttpClient(new NeverHandler())), (_, _, _) =>
            {
                tokenRequests++;
                return Task.FromResult(new PolestarCommandTokens("read", "write"));
            });

        var delivery = await sink.SendAsync(
            CommandCase.Lock, Polestar, new Dictionary<string, string>(),
            CredentialGrant.Read, CancellationToken.None);

        Assert.IsFalse(delivery.Accepted);
        Assert.AreEqual("write_grant_required", delivery.Error);
        Assert.AreEqual(0, tokenRequests);
    }

    [TestMethod]
    public async Task AReadGrantReachesPolestarChargingWithTheReadToken()
    {
        var handler = new AcceptedPolestarHandler();
        var tokenRequests = new List<bool>();
        var sink = new PolestarLiveCommandSink(
            new PolestarCommandClient(new HttpClient(handler)), (_, needsCommandClient, _) =>
            {
                tokenRequests.Add(needsCommandClient);
                return Task.FromResult(new PolestarCommandTokens("read", null));
            });

        var delivery = await sink.SendAsync(
            CommandCase.SetChargeTarget, Polestar,
            new Dictionary<string, string> { ["percent"] = "80" },
            CredentialGrant.Read, CancellationToken.None);

        Assert.IsTrue(delivery.Accepted);
        Assert.IsFalse(string.IsNullOrWhiteSpace(delivery.RemoteReceipt));
        CollectionAssert.AreEqual(new[] { false }, tokenRequests);
        Assert.IsTrue(handler.Requests.Any(uri => uri.AbsolutePath.Contains("TargetSoc", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ADefaultSinkContractCannotTurnScheduleOtaIntoAnAttemptedDelivery()
    {
        var scope = new TripHistoryScope("volvo", "account", "YV1TEST0000000001");
        var credentials = new InMemoryCredentialStore();
        credentials.Write(
            new CredentialScope(scope.Provider, scope.AccountId, CredentialGrant.Write), "write");
        var authority = new CommandAuthority();
        authority.Select(scope.Provider, scope.AccountId, scope.Vin);
        authority.SetOptIn(CommandAuthority.RemoteCommandsFeature, true);
        authority.SetCapability(scope, nameof(CommandCase.ScheduleOta), true);
        var router = new CommandRouter(authority, credentials);
        var sink = new SendOnlySink();
        Assert.IsFalse(
            ((IProviderCommandSink)sink).Supports(CommandCase.Lock, scope),
            "A sink that only implements delivery must not implicitly advertise support.");
        var request = new CommandRequest(
            CommandCase.ScheduleOta,
            scope,
            CommandParameters.DefaultsFor(CommandCase.ScheduleOta),
            CommandAuthority.RemoteCommandsFeature,
            nameof(CommandCase.ScheduleOta),
            false);

        var result = await router.DispatchAsync(request, new Approve(), sink);

        Assert.AreEqual(CommandStatus.DeniedCapability, result.Status);
        Assert.AreEqual(string.Empty, result.ReceiptId);
        Assert.AreEqual(0, sink.Calls);
    }

    [TestMethod]
    public async Task ProviderAllowlistStillRefusesScheduleOtaWhenTheSinkAdvertisesEverything()
    {
        var scope = new TripHistoryScope("volvo", "account", "YV1TEST0000000001");
        var credentials = new InMemoryCredentialStore();
        credentials.Write(
            new CredentialScope(scope.Provider, scope.AccountId, CredentialGrant.Write), "write");
        var authority = new CommandAuthority();
        authority.Select(scope.Provider, scope.AccountId, scope.Vin);
        authority.SetOptIn(CommandAuthority.RemoteCommandsFeature, true);
        authority.SetCapability(scope, nameof(CommandCase.ScheduleOta), true);
        var sink = new AllowAllSink();
        var request = new CommandRequest(
            CommandCase.ScheduleOta,
            scope,
            CommandParameters.DefaultsFor(CommandCase.ScheduleOta),
            CommandAuthority.RemoteCommandsFeature,
            nameof(CommandCase.ScheduleOta),
            false);

        var result = await new CommandRouter(authority, credentials)
            .DispatchAsync(request, new Approve(), sink);

        Assert.AreEqual(CommandStatus.DeniedCapability, result.Status);
        Assert.AreEqual(string.Empty, result.ReceiptId);
        Assert.AreEqual(0, sink.Calls);
    }

    [TestMethod]
    public async Task EveryPolestarAdvertisedCaseHasARealEncodedDeliveryPath()
    {
        foreach (var command in PolestarCommandClient.Supported)
        {
            var handler = new AcceptedPolestarHandler();
            var client = new PolestarCommandClient(new HttpClient(handler));
            var values = command switch
            {
                CommandCase.SetChargeTarget =>
                    new Dictionary<string, string> { ["percent"] = "80" },
                CommandCase.SetAmpLimit =>
                    new Dictionary<string, string> { ["amps"] = "16" },
                CommandCase.SetGlobalChargeTimer =>
                    new Dictionary<string, string>
                    {
                        ["hour"] = "22",
                        ["minute"] = "30",
                        ["start"] = "22:30",
                        ["stop"] = "06:15",
                        ["active"] = "true"
                    },
                CommandCase.SetClimateTimer =>
                    new Dictionary<string, string>
                    {
                        ["hour"] = "7",
                        ["minute"] = "45",
                        ["start"] = "07:45",
                        ["active"] = "true"
                    },
                CommandCase.DeleteClimateTimer =>
                    new Dictionary<string, string> { ["id"] = "timer-1" },
                CommandCase.CreateChargeLocationAtCar =>
                    new Dictionary<string, string>
                    {
                        ["alias"] = "Home",
                        ["amps"] = "16",
                        ["soc"] = "40",
                        ["optimisedCharging"] = "true"
                    },
                CommandCase.UpdateChargeLocationAlias =>
                    new Dictionary<string, string> { ["id"] = "location-1", ["alias"] = "Work" },
                CommandCase.UpdateChargeLocationAmpLimit =>
                    new Dictionary<string, string> { ["id"] = "location-1", ["amps"] = "12" },
                CommandCase.UpdateChargeLocationMinimumSoc =>
                    new Dictionary<string, string> { ["id"] = "location-1", ["percent"] = "35" },
                CommandCase.SetChargeLocationOptimisedCharging =>
                    new Dictionary<string, string> { ["id"] = "location-1", ["enabled"] = "false" },
                CommandCase.DeleteChargeLocation =>
                    new Dictionary<string, string> { ["id"] = "location-1" },
                CommandCase.ScheduleOta =>
                    new Dictionary<string, string> { ["minutes"] = "120" },
                _ => new Dictionary<string, string>()
            };

            Assert.IsTrue(CommandParameters.Validate(
                new CommandRequest(command, Polestar, values, "remoteCommands", command.ToString(), false),
                out var reason), $"{command}: {reason}");
            var delivery = await client.SendAsync(
                command, Polestar.Vin, values,
                new PolestarCommandTokens("read-token", "command-token"),
                CancellationToken.None);

            Assert.IsTrue(delivery.Accepted, $"{command}: {delivery.Refusal}");
            Assert.IsFalse(string.IsNullOrWhiteSpace(delivery.Receipt), command.ToString());
            Assert.IsNotEmpty(handler.Requests, command.ToString());
        }
    }

    private sealed class Approve : IOwnerVerifier
    {
        public Task<bool> VerifyAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class RecordingSink : IProviderCommandSink
    {
        public int Calls { get; private set; }

        public bool Supports(CommandCase command, TripHistoryScope scope) => false;

        public Task<ProviderDelivery> SendAsync(
            CommandCase command,
            TripHistoryScope scope,
            IReadOnlyDictionary<string, string> parameters,
            CredentialGrant grant,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new ProviderDelivery(true, "unexpected", null));
        }
    }

    private sealed class SendOnlySink : IProviderCommandSink
    {
        public int Calls { get; private set; }

        public Task<ProviderDelivery> SendAsync(
            CommandCase command,
            TripHistoryScope scope,
            IReadOnlyDictionary<string, string> parameters,
            CredentialGrant grant,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new ProviderDelivery(true, "fabricated", null));
        }
    }

    private sealed class AllowAllSink : IProviderCommandSink
    {
        public int Calls { get; private set; }

        public bool Supports(CommandCase command, TripHistoryScope scope) => true;

        public Task<ProviderDelivery> SendAsync(
            CommandCase command,
            TripHistoryScope scope,
            IReadOnlyDictionary<string, string> parameters,
            CredentialGrant grant,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new ProviderDelivery(true, "fabricated", null));
        }
    }

    private sealed class NeverHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The test must not enter the transport.");
    }

    private sealed class AcceptedPolestarHandler : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            if (request.Method == HttpMethod.Get)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"c3":{"grpcHost":"c3.example.invalid","grpcPort":443}}""")
                });
            }

            var message = request.RequestUri!.AbsolutePath switch
            {
                var path when path.EndsWith("/GetSoftwareInfo", StringComparison.Ordinal) =>
                    new ProtoWriter().Message(1,
                        new ProtoWriter().String(1, "sw-1").Int(4, 3)).ToArray(),
                var path when path.EndsWith("/GetSchedule", StringComparison.Ordinal) =>
                    new ProtoWriter().Message(1,
                        new ProtoWriter().Int(1, 2).String(4, "sw-1")).ToArray(),
                var path when path.Contains("ota_mobcache.SchedulerService/", StringComparison.Ordinal) =>
                    new ProtoWriter().Message(1, new ProtoWriter().Int(1, 3)).ToArray(),
                var path when path.Contains("/invocation.InvocationService/", StringComparison.Ordinal) =>
                    new ProtoWriter().Int(3, 1).ToArray(),
                _ => new ProtoWriter().Int(1, 1).Int(2, 1).Int(3, 1).ToArray()
            };
            var frame = new byte[5 + message.Length];
            BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1, 4), (uint)message.Length);
            message.CopyTo(frame, 5);
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(frame)
            };
            response.TrailingHeaders.TryAddWithoutValidation("grpc-status", "0");
            return Task.FromResult(response);
        }
    }
}
