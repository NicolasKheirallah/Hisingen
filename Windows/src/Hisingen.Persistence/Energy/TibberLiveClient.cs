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
            if (url.Scheme is not ("wss" or "ws") || string.IsNullOrEmpty(url.Host))
            {
                throw new ArgumentException("A Tibber websocket must be an absolute ws or wss URL.", nameof(url));
            }

            socket.Options.AddSubProtocol("graphql-transport-ws");
            connecting = socket.ConnectAsync(url, CancellationToken.None);
        }

        public async Task SendAsync(string text, CancellationToken cancellationToken)
        {
            await connecting.ConfigureAwait(false);
            await socket.SendAsync(
                Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, cancellationToken)
                .ConfigureAwait(false);
        }

        public async Task<string?> ReceiveAsync(CancellationToken cancellationToken)
        {
            await connecting.ConfigureAwait(false);
            var buffer = new byte[16 * 1024];
            using var stream = new MemoryStream();
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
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

    /// <summary>Connects, authenticates and subscribes. A refused token or a malformed handshake
    /// throws a price-provider error; no token is included in the message.</summary>
    public static async Task<TibberLiveClient> OpenAsync(
        Uri? url, string token, string homeId, ITibberSocketConnector? connector = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentException.ThrowIfNullOrWhiteSpace(homeId);
        var address = url ?? SubscriptionUrl;
        if (address.Scheme is not ("wss" or "ws") || string.IsNullOrEmpty(address.Host))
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
            while (true)
            {
                var text = await socket.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                if (text is null)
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

            if (TibberPriceClient.ParseLiveFrame(text) is { } measurement)
            {
                return measurement;
            }

            using var frame = ParseFrame(text);
            if (frame is null)
            {
                continue;
            }

            switch (FrameType(frame.RootElement))
            {
                case "ping":
                    await socket.SendAsync("""{"type":"pong"}""", cancellationToken).ConfigureAwait(false);
                    break;
                case "complete":
                    return null;
                case "error":
                    throw new PriceProviderException(PriceError.Rejected(200, "Tibber ended the live stream."));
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
