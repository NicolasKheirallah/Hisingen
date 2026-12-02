using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;

namespace Hisingen.App.Platform;

/// <summary>
/// The command transport used by every entry point: it forwards one authorized request to the
/// provider sink selected for its scope. Grant, capability and receipt checks stay in the authority
/// and router; this class only carries the send. A remote receipt from the provider is required
/// before the send is reported as delivered; refusals and missing receipts stay explicit failures.
/// </summary>
public sealed class ProviderCommandTransport(
    TripHistoryScope scope, IProviderCommandSink sink, CredentialGrant grant) : ICommandTransport
{
    public TripHistoryScope Scope => scope;

    public CredentialGrant Grant => grant;

    public async Task<bool> SendAsync(
        CommandRequest command, string receiptId, CancellationToken cancellationToken) =>
        ProviderCommandPolicy.DeliveryAccepted(
            await DeliverAsync(command, receiptId, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// The observable form of one send. The host can use the returned provider receipt to file or
    /// confirm a durable receipt; a refused attempt never exposes a fabricated remote receipt.
    /// </summary>
    public async Task<ProviderDelivery> DeliverAsync(
        CommandRequest command, string receiptId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command.Scope);
        if (string.IsNullOrWhiteSpace(receiptId))
        {
            throw new ArgumentException("A send needs a receipt id.", nameof(receiptId));
        }

        var delivery = await sink.SendAsync(
            command.Case, scope, command.Parameters, grant, cancellationToken).ConfigureAwait(false);
        return ProviderCommandPolicy.DeliveryAccepted(delivery)
            ? delivery
            : new ProviderDelivery(false, null,
                ProviderCommandPolicy.Error(
                    delivery.Accepted
                        ? ProviderCommandRefusal.NoRemoteReceipt
                        : ProviderCommandRefusal.TransportFailed));
    }
}
