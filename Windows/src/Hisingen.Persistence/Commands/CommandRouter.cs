using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;

namespace Hisingen.Persistence.Commands;

/// <summary>
/// How far a provider got with an accepted write. The service may only have queued it, it may
/// have handed it to the car, or the car may have finished it. The distinction is shown, never
/// flattened into a single "delivered" claim.
/// </summary>
public enum ProviderCommandStage
{
    Accepted,
    Delivered,
    Completed
}

public readonly record struct ProviderDelivery(
    bool Accepted,
    string? RemoteReceipt,
    string? Error,
    ProviderCommandStage Stage = ProviderCommandStage.Delivered);

public interface IProviderCommandSink
{
    bool Supports(CommandCase command, TripHistoryScope scope) => false;

    Task<ProviderDelivery> SendAsync(
        CommandCase command,
        TripHistoryScope scope,
        IReadOnlyDictionary<string, string> parameters,
        CredentialGrant grant,
        CancellationToken cancellationToken);
}

/// <summary>
/// The provider-side delivery ceiling. A vehicle capability may select from this set, but it
/// cannot make an unimplemented provider case usable.
/// </summary>
public static class ProviderCommandDeliverySupport
{
    public static bool Supports(string provider, CommandCase command)
    {
        if (string.Equals(provider, PolestarProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
        {
            return PolestarCommandClient.Supported.Contains(command);
        }

        if (string.Equals(provider, VolvoCommandSink.ProviderName, StringComparison.OrdinalIgnoreCase))
        {
            return VolvoCommandSink.KnownEndpoints.ContainsKey(command);
        }

        return false;
    }
}

public readonly record struct ProviderCommandBinding(string Capability, CredentialGrant Grant, bool HasReversal);

/// <summary>
/// Maps each of the 33 command cases to its provider capability and grant. A write is never
/// dispatched with a read-only grant, and an unsupported vehicle variant is refused before the
/// provider sees the request.
/// </summary>
public static class ProviderCommandCatalog
{
    private static readonly Dictionary<CommandCase, ProviderCommandBinding> Bindings = Enum
        .GetValues<CommandCase>()
        .ToDictionary(command => command, command => new ProviderCommandBinding(
            command.ToString(),
            CredentialGrant.Write,
            Reversible(command)));

    public static ProviderCommandBinding? Binding(CommandCase command) =>
        Bindings.GetValueOrDefault(command);

    public static int Count => Bindings.Count;

    private static bool Reversible(CommandCase command) => command is
        CommandCase.Lock or CommandCase.Unlock or CommandCase.OpenWindows or CommandCase.CloseWindows
        or CommandCase.OpenTailgate or CommandCase.CloseTailgate
        or CommandCase.StartPreCleaning or CommandCase.StopPreCleaning
        or CommandCase.StartClimate or CommandCase.StopClimate;
}

/// <summary>
/// The application-level bridge from the command authority to a provider sink. It rechecks the
/// grant, reconciles the provider receipt and never sends a command the authority has not admitted.
/// </summary>
public sealed class CommandRouter
{
    private readonly CommandAuthority authority;
    private readonly IProtectedCredentialStore credentials;
    private readonly Func<DateTimeOffset> now;

    public CommandRouter(
        CommandAuthority authority,
        IProtectedCredentialStore credentials,
        Func<DateTimeOffset>? now = null)
    {
        this.authority = authority ?? throw new ArgumentNullException(nameof(authority));
        this.credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        this.now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Compatibility entry point for callers that already own an owner verifier.</summary>
    public async Task<CommandResult> DispatchAsync(
        CommandRequest request,
        IOwnerVerifier verifier,
        IProviderCommandSink sink,
        Func<CommandRequest, bool>? variantSupported = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(verifier);
        return await DispatchCoreAsync(request, sink, variantSupported,
            (bound, transport, token) => authority.ExecuteAsync(bound, verifier, transport, token),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Dispatches with a caller-supplied consent dialog. The shell owns the dialog and any owner
    /// challenge; the router only preflights the grant and forwards the prompt the authority made.
    /// </summary>
    public async Task<CommandResult> DispatchAsync(
        CommandRequest request,
        Func<CommandConfirmationRequest, CancellationToken, Task<bool>> confirmation,
        IProviderCommandSink sink,
        Func<CommandRequest, bool>? variantSupported = null,
        Func<bool>? requireConfirmationForEveryCommand = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(confirmation);
        return await DispatchCoreAsync(request, sink, variantSupported,
            (bound, transport, token) => authority.ExecuteAsync(
                bound, confirmation, transport, requireConfirmationForEveryCommand, token),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<CommandResult> DispatchCoreAsync(
        CommandRequest request,
        IProviderCommandSink sink,
        Func<CommandRequest, bool>? variantSupported,
        Func<CommandRequest, ICommandTransport, CancellationToken, Task<CommandResult>> execute,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (variantSupported is not null && !variantSupported(request))
        {
            return new CommandResult(CommandStatus.DeniedCapability, string.Empty, now());
        }

        if (!ProviderCommandDeliverySupport.Supports(request.Scope.Provider, request.Case)
            || !sink.Supports(request.Case, request.Scope))
        {
            return new CommandResult(CommandStatus.DeniedCapability, string.Empty, now());
        }

        var binding = ProviderCommandCatalog.Binding(request.Case);
        if (binding is null)
        {
            return new CommandResult(CommandStatus.DeniedParameters, string.Empty, now());
        }

        var scope = new CredentialScope(request.Scope.Provider, request.Scope.AccountId, binding.Value.Grant);
        if (credentials.Read(scope) is null)
        {
            return new CommandResult(CommandStatus.DeniedCapability, string.Empty, now());
        }

        // The authority remains the only gatekeeper; the sink adapter is injected by the provider layer.
        var admitted = await execute(
            request with { Capability = binding.Value.Capability },
            new SinkAdapter(sink, binding.Value.Grant), cancellationToken).ConfigureAwait(false);
        if (admitted.Status != CommandStatus.Delivered || string.IsNullOrEmpty(admitted.ReceiptId))
        {
            return admitted;
        }

        // Delivery is not observation. The telemetry adapter calls ConfirmObserved separately.
        return admitted;
    }

    /// <summary>
    /// Read-only view of every case including whether the required write grant is present. The
    /// reason is safe to render: it names a case or a grant, never a VIN, account or token.
    /// </summary>
    public IReadOnlyList<CommandCaseAvailability> DescribeAll() =>
        authority.DescribeAll().Select(WithGrant).ToArray();

    /// <summary>Read-only view of the concrete request, used before showing a control as enabled.</summary>
    public CommandCaseAvailability Describe(CommandRequest request)
    {
        ArgumentNullException.ThrowIfNull(request.Scope);
        return WithGrant(authority.Describe(request));
    }

    /// <summary>Read-only confirmation prompt for a case, before any dialog or send.</summary>
    public CommandConfirmationRequest? ConfirmationFor(CommandRequest request) =>
        authority.ConfirmationFor(request);

    public CommandStatus ConfirmObserved(string receiptId, DateTimeOffset observedAt, bool fresh = true) =>
        authority.ConfirmObserved(receiptId, observedAt, fresh);

    public Task<CommandResult> UndoAsync(
        string receiptId, IOwnerVerifier verifier, ICommandTransport transport,
        CancellationToken cancellationToken = default) =>
        authority.UndoAsync(receiptId, verifier, transport, cancellationToken);

    public bool CanUndo(string receiptId) => authority.CanUndo(receiptId);

    public TimeSpan UndoRemaining(string receiptId) => authority.UndoRemaining(receiptId);

    public TimeSpan ReceiptRemaining(string receiptId) => authority.ReceiptRemaining(receiptId);

    private CommandCaseAvailability WithGrant(CommandCaseAvailability availability)
    {
        var scope = authority.SelectedScope;
        var hasGrant = scope is not null
            && credentials.Read(new CredentialScope(scope.Provider, scope.AccountId,
                availability.RequiredGrant)) is not null;
        if (scope is not null
            && (!availability.Blocked
                || availability.BlockingStatus == CommandStatus.DeniedCapability)
            && !ProviderCommandDeliverySupport.Supports(scope.Provider, availability.Case))
        {
            return availability with
            {
                GrantAvailable = hasGrant,
                Blocked = true,
                BlockingStatus = CommandStatus.DeniedCapability,
                Reason = $"Hisingen for Windows cannot send {availability.CommandName} yet."
            };
        }

        if (hasGrant || (availability.Blocked && availability.BlockingStatus != CommandStatus.DeniedCapability))
        {
            return availability with { GrantAvailable = hasGrant };
        }

        return availability with
        {
            GrantAvailable = false,
            Blocked = true,
            BlockingStatus = CommandStatus.DeniedCapability,
            Reason = $"A {availability.RequiredGrant} grant is required before {availability.CommandName} can be sent."
        };
    }

    private sealed class SinkAdapter(
        IProviderCommandSink sink, CredentialGrant grant) : ICommandTransport
    {
        public ProviderCommandStage Stage { get; private set; } = ProviderCommandStage.Delivered;

        public async Task<bool> SendAsync(
            CommandRequest command, string receiptId, CancellationToken cancellationToken)
        {
            var delivery = await sink.SendAsync(command.Case, command.Scope, command.Parameters, grant,
                cancellationToken).ConfigureAwait(false);
            if (delivery.Accepted)
            {
                Stage = delivery.Stage;
            }

            return delivery.Accepted;
        }
    }
}
