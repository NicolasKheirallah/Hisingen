using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class VolvoCommandDiscoveryTests
{
    [TestMethod]
    public async Task DiscoveryUsesTheSelectedVinAndOnlyKnownAdvertisedCommands()
    {
        var transport = new FakeTransport(new VolvoHttpResponse(200, """
            {"data":[{"command":"UNLOCK","href":"/commands/lock"},
                     {"command":"HONK_AND_FLASH"}, {"command":"FUTURE_COMMAND"}]}
            """));
        var provider = Provider(transport);
        var commands = await provider.DiscoverCommandsAsync(new VolvoRequestScope("account", "VIN1"));

        Assert.IsTrue(commands.SetEquals(new[] { CommandCase.Lock, CommandCase.HonkAndFlash }));
        Assert.AreEqual("/command-list", transport.Path);
        Assert.AreEqual("VIN1", transport.Vin);
        Assert.IsNull(transport.Body);
    }

    [TestMethod]
    public async Task DiscoveryAcceptsABareRootCommandArray()
    {
        var transport = new FakeTransport(new VolvoHttpResponse(200, """
            [{"command":"UNLOCK","href":"/commands/lock"},
             {"command":"HONK_AND_FLASH"}, {"command":"FUTURE_COMMAND"}]
            """));
        var provider = Provider(transport);
        var commands = await provider.DiscoverCommandsAsync(new VolvoRequestScope("account", "VIN1"));

        Assert.IsTrue(commands.SetEquals(new[] { CommandCase.Lock, CommandCase.HonkAndFlash }));
        Assert.AreEqual("/command-list", transport.Path);

        var empty = Provider(new FakeTransport(new VolvoHttpResponse(200, "[]")));
        Assert.AreEqual(0, (await empty.DiscoverCommandsAsync(
            new VolvoRequestScope("account", "VIN1"))).Count);
    }

    [TestMethod]
    public async Task GarbageCommandListsStillNeverLookLikeSuccessfulEmptyDiscovery()
    {
        foreach (var body in new[] { "{\"data\":{}}", "123", "\"garbage\"", "not json" })
        {
            var provider = Provider(new FakeTransport(new VolvoHttpResponse(200, body)));
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                provider.DiscoverCommandsAsync(new VolvoRequestScope("account", "VIN1")));
        }
    }

    [TestMethod]
    public async Task UnreadableAndRefusedListsNeverLookLikeSuccessfulEmptyDiscovery()
    {
        var malformed = Provider(new FakeTransport(new VolvoHttpResponse(200, "{}")));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            malformed.DiscoverCommandsAsync(new VolvoRequestScope("account", "VIN1")));
        var denied = Provider(new FakeTransport(new VolvoHttpResponse(403, null)));
        await Assert.ThrowsExactlyAsync<VolvoDiscoveryException>(() =>
            denied.DiscoverCommandsAsync(new VolvoRequestScope("account", "VIN1")));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            denied.DiscoverCommandsAsync(new VolvoRequestScope("account")));
    }

    private static VolvoProvider Provider(FakeTransport transport) => new(
        transport, new InMemoryCredentialStore(),
        new TokenLifecycle(new TokenLifecycle.Policy(_ => 300, TimeSpan.Zero)),
        () => DateTimeOffset.UtcNow, fixtureMode: true);

    private sealed class FakeTransport(VolvoHttpResponse response) : IVolvoTransport
    {
        public string? Path { get; private set; }
        public string? Vin { get; private set; }
        public string? Body { get; private set; }

        public Task<VolvoHttpResponse> SendAsync(string path, IReadOnlyDictionary<string, string> headers,
            string? body, CancellationToken cancellationToken)
        {
            Path = path;
            Vin = headers.GetValueOrDefault("vin");
            Body = body;
            return Task.FromResult(response);
        }
    }
}
