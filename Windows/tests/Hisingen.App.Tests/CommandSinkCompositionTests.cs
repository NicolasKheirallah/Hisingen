using Hisingen.App.Platform;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

[TestClass]
public sealed class CommandSinkCompositionTests
{
    private static readonly TripHistoryScope Volvo = new("volvo", "account-1", "VIN-1");
    private static readonly TripHistoryScope Polestar = new("polestar", "account-1", "VIN-1");
    private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>();

    [TestMethod]
    public void NoProviderProducesNoSinkInsteadOfADefaultThatMasksAWiringOmission()
    {
        Assert.IsNull(ProviderCommandSink.Create(null, null));

        var onlyVolvo = ProviderCommandSink.Create(new FakeSink("volvo"), null);
        Assert.IsNotNull(onlyVolvo);
        Assert.IsTrue(onlyVolvo!.Supports(CommandCase.Lock, Volvo));
        Assert.IsFalse(onlyVolvo.Supports(CommandCase.Lock, Polestar));

        var onlyPolestar = ProviderCommandSink.Create(null, new FakeSink("polestar"));
        Assert.IsNotNull(onlyPolestar);
        Assert.IsTrue(onlyPolestar!.Supports(CommandCase.Lock, Polestar));
        Assert.IsFalse(onlyPolestar.Supports(CommandCase.Lock, Volvo));
    }

    [TestMethod]
    public async Task TheCompositeCallsTheLiveSinkForTheScopeProvider()
    {
        var volvo = new FakeSink("volvo");
        var polestar = new FakeSink("polestar");
        var sink = ProviderCommandSink.Create(volvo, polestar)!;

        await sink.SendAsync(CommandCase.Lock, Volvo, None, CredentialGrant.Write, CancellationToken.None);
        await sink.SendAsync(CommandCase.Lock, Polestar, None, CredentialGrant.Write, CancellationToken.None);

        Assert.AreEqual(1, volvo.Calls);
        Assert.AreEqual(1, polestar.Calls);
    }

    private sealed class FakeSink(string provider) : IProviderCommandSink
    {
        public int Calls { get; private set; }

        public bool Supports(CommandCase command, TripHistoryScope scope) =>
            string.Equals(scope.Provider, provider, StringComparison.OrdinalIgnoreCase);

        public Task<ProviderDelivery> SendAsync(
            CommandCase command,
            TripHistoryScope scope,
            IReadOnlyDictionary<string, string> parameters,
            CredentialGrant grant,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new ProviderDelivery(true, "receipt", null));
        }
    }
}
