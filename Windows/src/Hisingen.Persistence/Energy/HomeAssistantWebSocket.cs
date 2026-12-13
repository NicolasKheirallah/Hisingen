using System.Net.WebSockets;
using System.Text;

namespace Hisingen.Persistence.Energy;

/// <summary>
/// Injectable frame seam. <see cref="ClientWebSocket"/> is sealed, so the public socket constructor
/// cannot take a fake; tests implement this interface instead.
/// </summary>
public interface IHomeAssistantWebSocketConnection : IDisposable
{
    Task ConnectAsync(Uri url, string token, CancellationToken cancellationToken);

    Task SendAsync(string frame, CancellationToken cancellationToken);

    Task<string?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken);
}

/// <summary>Default connection: a bearer-authenticated ClientWebSocket with bounded text frames.</summary>
public sealed class ClientWebSocketConnection : IHomeAssistantWebSocketConnection
{
    private readonly ClientWebSocket socket;
    private readonly Action<Exception>? report;
    private int disposed;

    public ClientWebSocketConnection(ClientWebSocket? socket = null, Action<Exception>? report = null)
    {
        this.socket = socket ?? new ClientWebSocket();
        this.report = report;
    }

    public Task ConnectAsync(Uri url, string token, CancellationToken cancellationToken)
    {
        socket.Options.SetRequestHeader("Authorization", $"Bearer {token}");
        return socket.ConnectAsync(url, cancellationToken);
    }

    public async Task SendAsync(string frame, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(frame);
        await socket.SendAsync(
            new ArraySegment<byte>(bytes), WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<string?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken)
    {
        using var collected = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            WebSocketReceiveResult result;
            try
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                try
                {
                    report?.Invoke(exception);
                }
                catch (Exception)
                {
                }

                return null;
            }

            if (result.MessageType is WebSocketMessageType.Close or WebSocketMessageType.Binary ||
                result.Count == 0)
            {
                return null;
            }

            if (collected.Length + result.Count > maxBytes)
            {
                return null;
            }

            collected.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(collected.GetBuffer(), 0, (int)collected.Length);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        try
        {
            socket.Dispose();
        }
        catch (Exception)
        {
            // A socket that failed mid-handshake can still be released safely.
        }
    }
}

/// <summary>
/// One websocket handed to <see cref="HomeAssistantClient"/>. It connects lazily on the first
/// send or receive, and converts every connection, frame or cancellation failure into a closed
/// socket instead of throwing into the client's reconnect loop.
/// </summary>
public sealed class HomeAssistantWebSocket : IHomeAssistantSocket
{
    public const int MaxFrameBytes = 1_048_576;

    private readonly Uri url;
    private readonly string token;
    private readonly IHomeAssistantWebSocketConnection connection;
    private readonly Action<Exception>? report;
    private readonly SemaphoreSlim gate = new(1, 1);
    private Task? connectTask;
    private int disposed;

    /// <summary>Production constructor. The supplied socket, when present, becomes owned by this instance.</summary>
    public HomeAssistantWebSocket(
        Uri url, string token, ClientWebSocket? socket = null, Action<Exception>? report = null)
        : this(url, token, new ClientWebSocketConnection(socket, report), report)
    {
    }

    /// <summary>Offline seam for deterministic frame tests.</summary>
    public HomeAssistantWebSocket(
        Uri url, string token, IHomeAssistantWebSocketConnection connection, Action<Exception>? report = null)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentNullException.ThrowIfNull(connection);
        this.url = url;
        this.token = token;
        this.connection = connection;
        this.report = report;
    }

    /// <summary>A client printed into a log must not leak its token.</summary>
    public override string ToString() => $"HomeAssistantWebSocket({url.Host}, token=<redacted>)";

    public async Task<string?> ReceiveAsync(CancellationToken cancellationToken)
    {
        if (!await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        try
        {
            var frame = await connection.ReceiveAsync(MaxFrameBytes, cancellationToken).ConfigureAwait(false);
            if (frame is null || Encoding.UTF8.GetByteCount(frame) > MaxFrameBytes)
            {
                return null;
            }

            return frame;
        }
        catch (Exception exception)
        {
            try
            {
                report?.Invoke(exception);
            }
            catch (Exception)
            {
            }

            return null;
        }
    }

    public async Task SendAsync(string frame, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(frame) || !await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            await connection.SendAsync(frame, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // A closed socket is reported by the next receive; no exception crosses this seam.
            try
            {
                report?.Invoke(exception);
            }
            catch (Exception)
            {
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        try
        {
            connection.Dispose();
        }
        catch (Exception)
        {
            // Disposing a half-open socket must not take down sign-out or reconnect cleanup.
        }
    }

    private async Task<bool> EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return false;
        }

        try
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref disposed) != 0)
                {
                    return false;
                }

                if (connectTask is null)
                {
                    // A connection that throws synchronously still counts as the single attempt;
                    // caching the fault keeps later operations from opening a second socket. The
                    // outer client owns reconnect backoff and creates a fresh socket for that.
                    try
                    {
                        connectTask = connection.ConnectAsync(url, token, cancellationToken);
                    }
                    catch (Exception error)
                    {
                        connectTask = Task.FromException(error);
                    }
                }

                await connectTask.ConfigureAwait(false);
                return true;
            }
            finally
            {
                gate.Release();
            }
        }
        catch (Exception exception)
        {
            try
            {
                report?.Invoke(exception);
            }
            catch (Exception)
            {
            }

            return false;
        }
    }
}
