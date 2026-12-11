using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Hisingen.Domain;

namespace Hisingen.Persistence.Energy;

/// <summary>One open Tibber websocket. The production connector wraps ClientWebSocket; a fixture
/// scripts the frames without opening a connection.</summary>
public interface ITibberSocket : IDisposable
{
    Task SendAsync(string text, CancellationToken cancellationToken);

    Task<string?> ReceiveAsync(CancellationToken cancellationToken);
}

public interface ITibberSocketConnector
{
    ITibberSocket Connect(Uri url);
}

/// <summary>The documented subscription address, used when the API publishes none.</summary>
public sealed class ClientWebSocketTibberConnector : ITibberSocketConnector
{
    public ITibberSocket Connect(Uri url) => new ClientWebSocketTibberSocket(url);

    private sealed class ClientWebSocketTibberSocket : ITibberSocket
    {
        private readonly ClientWebSocket socket = new();
        private readonly Task connecting;

        public ClientWebSocketTibberSocket(Uri url)
        {
            ArgumentNullException.ThrowIfNull(url);
            if (!TibberLiveClient.IsAllowedSubscriptionUrl(url))
            {
                throw new ArgumentException(
                    "A Tibber websocket must be a wss URL on tibber.com or a subdomain.", nameof(url));
            }

            socket.Options.AddSubProtocol("graphql-transport-ws");
            connecting = socket.ConnectAsync(url, CancellationToken.None);
        }

        public async Task SendAsync(string text, CancellationToken cancellationToken)
        {
            // The connect started in the constructor without a caller token (the connector
            // seam has none to pass); awaiting it under the caller's token makes OpenAsync's
            // cancellation abandon the wait, and its dispose-on-failure stops the socket.
            await connecting.WaitAsync(cancellationToken).ConfigureAwait(false);
            await socket.SendAsync(
                Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, cancellationToken)
                .ConfigureAwait(false);
        }

        public async Task<string?> ReceiveAsync(CancellationToken cancellationToken)
        {
            await connecting.WaitAsync(cancellationToken).ConfigureAwait(false);
            var buffer = new byte[16 * 1024];
            using var stream = new MemoryStream();
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }

                // Mirrors HomeAssistantWebSocket.MaxFrameBytes: an endless fragmented frame
                // must not accumulate without bound. Aborting the socket reads as a close.
                if (stream.Length + result.Count > TibberLiveClient.MaxFrameBytes)
                {
                    Dispose();
                    return null;
                }

                stream.Write(buffer, 0, result.Count);
                if (result.EndOfMessage)
                {
                    return Encoding.UTF8.GetString(stream.ToArray());
                }
            }
        }

        public void Dispose() => socket.Dispose();
    }
}

/// <summary>
/// Tibber's graphql-transport-ws live subscription. The token goes out once, inside
/// <c>connection_init</c>; <c>next</c> frames become measurements and the protocol's ping/pong
/// housekeeping is answered. The caller owns reconnects and the last-known display rule.
/// </summary>
public sealed class TibberLiveClient : IDisposable
{
    private readonly ITibberSocket socket;

    private TibberLiveClient(ITibberSocket socket)
    {
        this.socket = socket;
    }

    public static readonly Uri SubscriptionUrl =
        new("wss://api.tibber.com/v1-beta/gql/subscriptions");

    /// <summary>The only subscription addresses the live token may be sent to: wss on
    /// tibber.com itself or a subdomain. A metadata answer naming anything else (plain ws,
    /// or a foreign host) is refused instead of leaking the token to it.</summary>
    internal static bool IsAllowedSubscriptionUrl(Uri? address) =>
        address is { IsAbsoluteUri: true }
        && string.Equals(address.Scheme, "wss", StringComparison.OrdinalIgnoreCase)
        && IsTibberHost(address.Host);

    private static bool IsTibberHost(string? host) =>
        !string.IsNullOrEmpty(host)
        && (string.Equals(host, "tibber.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".tibber.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>Same 1 MiB frame bound as HomeAssistantWebSocket.MaxFrameBytes.</summary>
    public const int MaxFrameBytes = 1_048_576;

    /// <summary>Frames tolerated before connection_ack; pings are answered, never awaited forever.</summary>
    private const int MaxHandshakeFrames = 16;

    /// <summary>Consecutive non-measurement frames tolerated in one read, mirroring the
    /// handshake budget: pings are answered within the cap, but a stream that never yields a
    /// measurement is refused instead of being awaited forever. A measurement resets the count
    /// by returning, so the next read starts fresh.</summary>
    private const int MaxConsecutiveNonMeasurementFrames = 16;

    /// <summary>Connects, authenticates and subscribes. A refused token or a malformed handshake
    /// throws a price-provider error; no token is included in the message.</summary>
    public static async Task<TibberLiveClient> OpenAsync(
        Uri? url, string token, string homeId, ITibberSocketConnector? connector = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentException.ThrowIfNullOrWhiteSpace(homeId);
        var address = url ?? SubscriptionUrl;
        if (!IsAllowedSubscriptionUrl(address))
        {
            throw new PriceProviderException(PriceError.InvalidAddress);
        }

        var socket = (connector ?? new ClientWebSocketTibberConnector()).Connect(address);
        var client = new TibberLiveClient(socket);
        try
        {
            await socket.SendAsync(JsonSerializer.Serialize(new
            {
                type = "connection_init",
                payload = new { token }
            }), cancellationToken).ConfigureAwait(false);
            for (var handshakeFrames = 0; ; handshakeFrames++)
            {
                if (handshakeFrames >= MaxHandshakeFrames)
                {
                    throw new PriceProviderException(PriceError.Unreachable);
                }

                var text = await socket.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                if (text is null || Encoding.UTF8.GetByteCount(text) > MaxFrameBytes)
                {
                    throw new PriceProviderException(PriceError.Unreachable);
                }

                using var frame = ParseFrame(text);
                var type = frame is null ? null : FrameType(frame.RootElement);
                if (type == "connection_ack")
                {
                    break;
                }

                if (type == "ping")
                {
                    await socket.SendAsync("""{"type":"pong"}""", cancellationToken).ConfigureAwait(false);
                }
            }

            await socket.SendAsync(JsonSerializer.Serialize(new
            {
                payload = new
                {
                    query = TibberPriceClient.LiveSubscriptionQuery(homeId),
                    variables = new { },
                    extensions = new { }
                },
                type = "subscribe",
                id = "1"
            }), cancellationToken).ConfigureAwait(false);
            return client;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            client.Dispose();
            throw;
        }
        catch (PriceProviderException)
        {
            client.Dispose();
            throw;
        }
        catch (Exception)
        {
            client.Dispose();
            throw new PriceProviderException(PriceError.Unreachable);
        }
    }

    /// <summary>Reads until a measurement arrives. A normal completion returns null; an error
    /// frame becomes a provider exception. Protocol pings are answered here.</summary>
    public async Task<TibberLiveMeasurement?> ReadAsync(CancellationToken cancellationToken = default)
    {
        var consecutiveNonMeasurement = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            string? text;
            try
            {
                text = await socket.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                throw new PriceProviderException(PriceError.Unreachable);
            }

            if (text is null)
            {
                return null;
            }

            if (Encoding.UTF8.GetByteCount(text) > MaxFrameBytes)
            {
                throw new PriceProviderException(PriceError.Unreachable);
            }

            if (TibberPriceClient.ParseLiveFrame(text) is { } measurement)
            {
                return measurement;
            }

            using var frame = ParseFrame(text);
            var type = frame is null ? null : FrameType(frame.RootElement);
            if (type == "complete")
            {
                return null;
            }

            if (type == "error")
            {
                throw new PriceProviderException(PriceError.Rejected(200, "Tibber ended the live stream."));
            }

            if (++consecutiveNonMeasurement > MaxConsecutiveNonMeasurementFrames)
            {
                throw new PriceProviderException(PriceError.Unreachable);
            }

            if (type == "ping")
            {
                await socket.SendAsync("""{"type":"pong"}""", cancellationToken).ConfigureAwait(false);
            }
        }

        throw new OperationCanceledException(cancellationToken);
    }

    public void Dispose() => socket.Dispose();

    private static JsonDocument? ParseFrame(string text)
    {
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? FrameType(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
            ? type.GetString() : null;
}
