using Hisingen.Persistence.Security;

namespace Hisingen.Persistence.Energy;

/// <summary>
/// The Home Assistant transport used until a charger account is configured. It opens no socket and
/// returns an explicit rejected response for every request, so the client stays reachable without
/// ever contacting a host or inventing a charger reading. Replaced by
/// <see cref="HomeAssistantHttpTransport"/> once setup supplies an address and token.
/// </summary>
public sealed class UnconfiguredHomeAssistantTransport : IHomeAssistantTransport
{
    public Task<HomeAssistantResponse> SendAsync(
        HomeAssistantRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new HomeAssistantResponse(0, "{\"message\":\"Home Assistant is not configured.\"}"));

    public IHomeAssistantSocket OpenSocket(Uri url) =>
        throw new InvalidOperationException(
            "Home Assistant is not configured; no socket is opened until setup supplies an address.");
}
