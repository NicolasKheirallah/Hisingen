using System.Collections.ObjectModel;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Providers;

/// <summary>A command path a command-capable transport can post to.</summary>
public readonly record struct PolestarCommandEndpoint(string Path);

/// <summary>
/// The injected-endpoint fallback for <see cref="IProviderCommandSink"/>. The shipped live Polestar
/// command path is <see cref="PolestarLiveCommandSink"/>; this sink stays empty unless a caller
/// supplies an endpoint and a real delegate.
/// </summary>
public sealed class PolestarCommandSink : IProviderCommandSink
{
    public const string ProviderName = PolestarProvider.ProviderName;

    private static readonly Dictionary<CommandCase, PolestarCommandEndpoint> ProductionEndpoints = [];

    // No PolestarHttpTransport call is a vehicle write. Adding a path without a transport that
    // posts it would report success for a command that never reached the car.
    public static IReadOnlyDictionary<CommandCase, PolestarCommandEndpoint> SupportedEndpoints { get; } =
        new ReadOnlyDictionary<CommandCase, PolestarCommandEndpoint>(ProductionEndpoints);

    private readonly IReadOnlyDictionary<CommandCase, PolestarCommandEndpoint> endpoints;
    private readonly Func<PolestarCommandEndpoint, TripHistoryScope,
        IReadOnlyDictionary<string, string>, CancellationToken, Task<ProviderDelivery>> post;

    /// <summary>The shipped sink. Every case is refused explicitly; no transport is contacted.</summary>
    public PolestarCommandSink()
        : this(SupportedEndpoints, static (_, _, _, _) =>
            Task.FromResult(new ProviderDelivery(false, null, "command_transport_unavailable")))
    {
    }

    /// <summary>Binds endpoints to a transport that really posts them. The caller supplies the
    /// paths; this sink never invents one. Grant checks stay with the router.</summary>
    public PolestarCommandSink(
        IReadOnlyDictionary<CommandCase, PolestarCommandEndpoint> endpoints,
        Func<PolestarCommandEndpoint, TripHistoryScope, IReadOnlyDictionary<string, string>,
            CancellationToken, Task<ProviderDelivery>> post)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(post);
        this.endpoints = new Dictionary<CommandCase, PolestarCommandEndpoint>(
            endpoints.Where(pair => !string.IsNullOrWhiteSpace(pair.Value.Path)));
        this.post = post;
    }

    public static bool Supports(CommandCase command) => SupportedEndpoints.ContainsKey(command);

    public async Task<ProviderDelivery> SendAsync(
        CommandCase command,
        TripHistoryScope scope,
        IReadOnlyDictionary<string, string> parameters,
        CredentialGrant grant,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();

        if (!string.Equals(scope.Provider, ProviderName, StringComparison.OrdinalIgnoreCase))
        {
            return Refused("wrong_provider");
        }

        if (!endpoints.TryGetValue(command, out var endpoint))
        {
            return Refused($"unsupported:{ProviderName}:{command}");
        }

        var requiredGrant = ProviderCommandCatalog.Binding(ProviderName, command)?.Grant
            ?? CredentialGrant.Write;
        if (!ProviderCommandCatalog.SatisfiesGrant(grant, requiredGrant))
        {
            return Refused(requiredGrant == CredentialGrant.Write
                ? "write_grant_required"
                : "read_grant_required");
        }

        try
        {
            var delivery = await post(endpoint, scope, parameters, cancellationToken).ConfigureAwait(false);
            if (!delivery.Accepted || string.IsNullOrWhiteSpace(delivery.RemoteReceipt))
            {
                return Refused("transport_failed");
            }

            return delivery;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Refused("transport_timeout");
        }
        catch
        {
            return Refused("transport_failed");
        }
    }

    public bool Supports(CommandCase command, TripHistoryScope scope) =>
        string.Equals(scope.Provider, ProviderName, StringComparison.OrdinalIgnoreCase)
        && endpoints.ContainsKey(command);

    private static ProviderDelivery Refused(string error) => new(false, null, error);
}
