using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;

namespace Hisingen.App.Platform;

/// <summary>
/// Routes all 33 command cases through one mapped, validated transport call. The mapping, value
/// checks, gate decisions and attempt record live in the testable
/// <see cref="ProviderCommandExecutor"/>; this class supplies the only provider call. With no
/// injected policy it uses an explicit default: a present account, a write grant, a catalogued
/// capability and the two shipped sinks as transport. Those sinks have no command endpoints, so a
/// real attempt ends in <c>command_transport_unavailable</c> and is never fabricated as delivered.
/// </summary>
public sealed class ProviderCommandSink : IProviderCommandSink
{
    private readonly IProviderCommandSink? volvo;
    private readonly IProviderCommandSink? polestar;
    private readonly ProviderCommandSinkPolicy? policy;

    /// <summary>
    /// Composes the providers that actually exist. A null provider stays null (its commands are
    /// refused), and two nulls return no sink at all. There is deliberately no default empty sink:
    /// a wiring omission must surface as "commands are unavailable", not as a working sink that
    /// answers every command with an invented unsupported result.
    /// </summary>
    public static ProviderCommandSink? Create(
        IProviderCommandSink? volvo,
        IProviderCommandSink? polestar,
        ProviderCommandSinkPolicy? policy = null) =>
        volvo is null && polestar is null ? null : new ProviderCommandSink(volvo, polestar, policy);

    private ProviderCommandSink(
        IProviderCommandSink? volvo,
        IProviderCommandSink? polestar,
        ProviderCommandSinkPolicy? policy = null)
    {
        this.volvo = volvo;
        this.polestar = polestar;
        // The default gates are explicit rather than assumed: a missing account or an uncatalogued
        // command still refuses before any provider is called. The router passes the exact grant
        // the provider-aware catalog selected; a read grant is admitted here for Polestar charging,
        // timers and OTA, while each sink still refuses a read grant for a write-only invocation.
        this.policy = policy ?? new ProviderCommandSinkPolicy(
            (scope, _) => !string.IsNullOrWhiteSpace(scope.AccountId),
            (_, grant) => grant is CredentialGrant.Read or CredentialGrant.Write,
            (_, command) => ProviderCommandCatalog.Binding(command) is not null,
            LegacyAsync);
    }

    /// <summary>Every case this sink can name. Labels are not provider endpoints.</summary>
    public static IReadOnlyDictionary<CommandCase, string> Operations => ProviderCommandPolicy.Operations;

    public async Task<ProviderDelivery> SendAsync(
        CommandCase command,
        TripHistoryScope scope,
        IReadOnlyDictionary<string, string> parameters,
        CredentialGrant grant,
        CancellationToken cancellationToken) =>
        (await AttemptAsync(command, scope, parameters, grant, cancellationToken).ConfigureAwait(false)).Delivery;

    public bool Supports(CommandCase command, TripHistoryScope scope) =>
        SinkFor(scope)?.Supports(command, scope) == true;

    /// <summary>
    /// Dispatches one case and returns an attempt record even when it refuses. Valid values and
    /// all three gates are checked before the transport is entered.
    /// </summary>
    public Task<ProviderCommandAttempt> AttemptAsync(
        CommandCase command,
        TripHistoryScope scope,
        IReadOnlyDictionary<string, string> parameters,
        CredentialGrant grant,
        CancellationToken cancellationToken) =>
        ProviderCommandExecutor.ExecuteAsync(
            policy, command, scope, parameters, grant, cancellationToken, LegacyAsync);

    private Task<ProviderDelivery> LegacyAsync(
        ProviderCommandPlan plan, CancellationToken cancellationToken)
    {
        var sink = SinkFor(plan.Scope);
        if (sink is null || !sink.Supports(plan.Case, plan.Scope))
        {
            return Task.FromResult(new ProviderDelivery(
                false, null, ProviderCommandPolicy.Error(
                    ProviderCommandRefusal.MissingCapability)));
        }

        return sink.SendAsync(plan.Case, plan.Scope, plan.Parameters, plan.Grant, cancellationToken);
    }

    private IProviderCommandSink? SinkFor(TripHistoryScope scope) =>
        scope.Provider.Equals(
            ProviderRegistry.PolestarProviderName, StringComparison.OrdinalIgnoreCase)
                ? polestar
                : scope.Provider.Equals(
                    ProviderRegistry.VolvoProviderName, StringComparison.OrdinalIgnoreCase)
                        ? volvo
                        : null;
}
