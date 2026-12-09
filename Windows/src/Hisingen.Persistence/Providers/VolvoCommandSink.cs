using System.Collections.ObjectModel;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Providers;

/// <summary>A command path a command-capable transport can post to.</summary>
public readonly record struct VolvoCommandEndpoint(string Path);

/// <summary>
/// Volvo implementation of <see cref="IProviderCommandSink"/>. VolvoHttpTransport dispatches only
/// /oauth/token, /vehicles, /energy, /status and /vehicles/{vin}; every one of those is a token
/// exchange or a read. No command POST exists in that transport, so the production endpoint table
/// is empty and all 33 cases return an explicit unsupported delivery. Read-versus-write grants,
/// capabilities, cooldowns and receipts remain the router's responsibility.
/// </summary>
public sealed class VolvoCommandSink : IProviderCommandSink
{
    public const string ProviderName = VolvoProviderOptions.DefaultProviderName;

    private static readonly Dictionary<CommandCase, VolvoCommandEndpoint> ProductionEndpoints = [];

    internal static readonly IReadOnlyDictionary<CommandCase, VolvoCommandEndpoint> KnownEndpoints =
        new Dictionary<CommandCase, VolvoCommandEndpoint>
        {
            [CommandCase.Lock] = new("lock"),
            [CommandCase.Unlock] = new("unlock"),
            [CommandCase.LockReducedGuard] = new("lock-reduced-guard"),
            [CommandCase.StartClimate] = new("climatization-start"),
            [CommandCase.StopClimate] = new("climatization-stop"),
            [CommandCase.StartEngine] = new("engine-start"),
            [CommandCase.StopEngine] = new("engine-stop"),
            [CommandCase.HonkAndFlash] = new("honk-flash"),
            [CommandCase.FlashLights] = new("flash"),
            [CommandCase.HonkHorn] = new("honk")
        };

    // Adding a path here without adding the matching POST to VolvoHttpTransport would turn a
    // refusal into a fabricated success. Keep the table empty until a command transport exists.
    public static IReadOnlyDictionary<CommandCase, VolvoCommandEndpoint> SupportedEndpoints { get; } =
        new ReadOnlyDictionary<CommandCase, VolvoCommandEndpoint>(ProductionEndpoints);

    private readonly IReadOnlyDictionary<CommandCase, VolvoCommandEndpoint> endpoints;
    private readonly Func<VolvoCommandEndpoint, TripHistoryScope,
        IReadOnlyDictionary<string, string>, CancellationToken, Task<ProviderDelivery>> post;

    /// <summary>The shipped sink. Every case is refused explicitly; no transport is contacted.</summary>
    public VolvoCommandSink()
        : this(SupportedEndpoints, static (_, _, _, _) =>
            Task.FromResult(new ProviderDelivery(false, null, "command_transport_unavailable")))
    {
    }

    /// <summary>Binds endpoints to a transport that really posts them. The caller supplies the
    /// paths; this sink never invents one. Grant checks stay with the router.</summary>
    public VolvoCommandSink(
        IReadOnlyDictionary<CommandCase, VolvoCommandEndpoint> endpoints,
        Func<VolvoCommandEndpoint, TripHistoryScope, IReadOnlyDictionary<string, string>,
            CancellationToken, Task<ProviderDelivery>> post)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(post);
        this.endpoints = new Dictionary<CommandCase, VolvoCommandEndpoint>(
            endpoints.Where(pair => !string.IsNullOrWhiteSpace(pair.Value.Path)));
        this.post = post;
    }

    public static bool Supports(CommandCase command) => SupportedEndpoints.ContainsKey(command);

    /// <summary>
    /// True only for a path in the production endpoint table. The default sink refuses writes.
    /// </summary>
    public static bool AllowedEndpoint(string path) => AllowedEndpoint(path, SupportedEndpoints);

    internal static bool AllowedEndpoint(
        string path, IReadOnlyDictionary<CommandCase, VolvoCommandEndpoint> endpoints) =>
        !string.IsNullOrWhiteSpace(path) && endpoints.Values.Any(endpoint =>
            string.Equals(endpoint.Path, path, StringComparison.OrdinalIgnoreCase));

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
            if (!delivery.Accepted)
            {
                // Keep a provider's own rejection detail (a 422 reason, a missing grant, an
                // unsupported endpoint) instead of flattening every answer into transport_failed.
                return Refused(delivery.Error ?? "transport_failed");
            }

            if (string.IsNullOrWhiteSpace(delivery.RemoteReceipt))
            {
                throw new CommandOutcomeUnknownException("The service accepted the request without a usable receipt.");
            }

            return delivery;
        }
        catch (CommandOutcomeUnknownException)
        {
            throw;
        }
        catch (VolvoCredentialPreparationException)
        {
            return Refused("credential_preparation_failed");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new CommandOutcomeUnknownException("The service did not respond before the timeout.");
        }
        catch
        {
            throw new CommandOutcomeUnknownException("The service did not confirm whether the vehicle acted.");
        }
    }

    public bool Supports(CommandCase command, TripHistoryScope scope) =>
        string.Equals(scope.Provider, ProviderName, StringComparison.OrdinalIgnoreCase)
        && endpoints.ContainsKey(command);

    private static ProviderDelivery Refused(string error) => new(false, null, error);
}
