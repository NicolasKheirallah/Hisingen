using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Hisingen.Domain;
using Hisingen.Persistence.CLI;

namespace Hisingen.App.Platform;

/// <summary>
/// Process-facing shell around the pure <see cref="CliDispatcher"/>. It joins arguments into one
/// command line, renders the dispatcher's result as text or JSON on supplied writers, and returns
/// the same exit code the macOS surface returns for the same verdict. All streams are injected:
/// the host attaches the real handles, tests attach string writers. No argument value, receipt or
/// exception detail is echoed beyond the dispatcher's own sentence and the selected VIN.
/// </summary>
public static class CliEntryPoint
{
    public enum ExitCode
    {
        Success = 0,
        Failure = 1,
        Usage = 2,
        Refused = 3,
        ConfirmationRequired = 4,
        NotSent = 5,
        /// <summary>Sent but not confirmed. Distinct from NotSent so scripts never retry a command that may have landed.</summary>
        UnknownOutcome = 6
    }

    public enum ReportStatus
    {
        Sent,
        Refused,
        ConfirmationRequired,
        NotSent,
        Usage,
        UnknownOutcome,
        Failure
    }

    /// <summary>Pure mapping from a dispatcher verdict to the script-facing exit code.</summary>
    public static int MapExitCode(CliDispatchStatus status) => (int)ExitCodeFor(status);

    /// <summary>Pure mapping from a rendered report status to the script-facing exit code.</summary>
    public static int MapExitCode(ReportStatus status) => status switch
    {
        ReportStatus.Sent => (int)ExitCode.Success,
        ReportStatus.Usage => (int)ExitCode.Usage,
        ReportStatus.Refused => (int)ExitCode.Refused,
        ReportStatus.ConfirmationRequired => (int)ExitCode.ConfirmationRequired,
        ReportStatus.NotSent => (int)ExitCode.NotSent,
        ReportStatus.UnknownOutcome => (int)ExitCode.UnknownOutcome,
        _ => (int)ExitCode.Failure
    };

    /// <summary>The verdict-to-code table, kept separate so both mappings stay identical.</summary>
    public static ExitCode ExitCodeFor(CliDispatchStatus status) => status switch
    {
        CliDispatchStatus.Delivered or CliDispatchStatus.Observed or CliDispatchStatus.ReadOnly =>
            ExitCode.Success,
        CliDispatchStatus.Rejected => ExitCode.Usage,
        CliDispatchStatus.DeniedOptIn or CliDispatchStatus.DeniedCapability
            or CliDispatchStatus.DeniedScope or CliDispatchStatus.DeniedParameters => ExitCode.Refused,
        CliDispatchStatus.DeniedConfirmation or CliDispatchStatus.Cancelled => ExitCode.ConfirmationRequired,
        CliDispatchStatus.DeniedCooldown or CliDispatchStatus.Duplicate
            or CliDispatchStatus.TimedOut or CliDispatchStatus.TransportFailed => ExitCode.NotSent,
        CliDispatchStatus.UnknownOutcome => ExitCode.UnknownOutcome,
        _ => ExitCode.Failure
    };

    /// <summary>Runs one invocation and returns its exit code. Text failures go to error, JSON to output.</summary>
    public static Task<int> RunAsync(
        string[] args,
        CliDispatcher dispatcher,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default) =>
        RunAsync(args, dispatcher, TextReader.Null, output, error, cancellationToken);

    /// <summary>Overload for hosts that pass writers before the reader.</summary>
    public static Task<int> RunAsync(
        string[] args,
        CliDispatcher dispatcher,
        TextWriter output,
        TextWriter error,
        TextReader input,
        CancellationToken cancellationToken = default) =>
        RunAsync(args, dispatcher, input, output, error, cancellationToken);

    /// <summary>
    /// Runs one invocation. An empty argument list reads one command line from <paramref name="input"/>.
    /// The reader is only a source of command text; nothing is ever written to it.
    /// </summary>
    public static async Task<int> RunAsync(
        string[] args,
        CliDispatcher dispatcher,
        TextReader input,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var commandLine = CliDispatcher.NormalizeCommandLine(
            await CommandLineAsync(args, input).ConfigureAwait(false));
        var parsed = CliCommandTable.Parse(commandLine);
        var command = parsed is CliParseResult.Accepted accepted ? accepted.Request.Command.Name : string.Empty;
        var json = parsed is CliParseResult.Accepted jsonRequest && jsonRequest.Request.Json
            || parsed is CliParseResult.Rejected && Array.Exists(args, static token => token == "--json");

        if (cancellationToken.IsCancellationRequested)
        {
            await WriteAsync(
                json, ReportStatus.ConfirmationRequired, "The command was cancelled.",
                command, dispatcher, output, error).ConfigureAwait(false);
            return (int)ExitCode.ConfirmationRequired;
        }

        try
        {
            var result = await dispatcher.DispatchAsync(commandLine, cancellationToken).ConfigureAwait(false);
            var status = ReportStatusFor(result.Status);
            var message = string.IsNullOrWhiteSpace(result.Message)
                ? MessageFor(result.Status)
                : result.Message;
            if (result.Output is { Length: > 0 } rawOutput)
            {
                // Routines, chargers and an explicit export are already complete documents. The
                // source surface prints these verbatim, including an export JSON document that
                // was requested with --format rather than --json.
                await WriteRawAsync(rawOutput, output).ConfigureAwait(false);
            }
            else
            {
                await WriteAsync(
                    json, status, message, command, dispatcher, output, error,
                    result.Vehicles, result.Outcome).ConfigureAwait(false);
            }

            if (status == ReportStatus.Usage)
            {
                // The parser refused the line before anything was dispatched; repeat the usage
                // block so a terminal user can correct the invocation without a second command.
                await error.WriteLineAsync(CliReport.Usage).ConfigureAwait(false);
            }

            return MapExitCode(result.Status);
        }
        catch (OperationCanceledException)
        {
            await WriteAsync(
                json, ReportStatus.ConfirmationRequired, "The command was cancelled.",
                command, dispatcher, output, error).ConfigureAwait(false);
            return (int)ExitCode.ConfirmationRequired;
        }
        catch (Exception exception)
        {
            // The exception can carry a token, a URL or a local path: report only a fixed sentence
            // to the caller. StartupLog sanitizes the message (paths, credentials and long tokens
            // are masked) before it reaches a log, and the request itself is never logged.
            StartupLog.Write("cli-run", exception);
            await WriteAsync(
                json, ReportStatus.Failure, "The command could not be completed.",
                command, dispatcher, output, error).ConfigureAwait(false);
            return (int)ExitCode.Failure;
        }
    }

    private static async Task<string> CommandLineAsync(string[] args, TextReader input)
    {
        var tokens = args.Where(static token => !string.IsNullOrWhiteSpace(token)).ToArray();
        if (tokens.Length == 0)
        {
            return await input.ReadLineAsync().ConfigureAwait(false) ?? string.Empty;
        }

        var index = 0;
        if (string.Equals(tokens[index], "cli", StringComparison.OrdinalIgnoreCase))
        {
            index++;
        }

        if (index < tokens.Length && string.Equals(tokens[index], "send", StringComparison.OrdinalIgnoreCase))
        {
            index++;
        }

        return string.Join(" ", tokens.Skip(index).Select(static token =>
            token.Any(char.IsWhiteSpace) ? "\"" + token + "\"" : token));
    }

    private static async Task WriteRawAsync(string text, TextWriter output)
    {
        await output.WriteAsync(text).ConfigureAwait(false);
        if (!text.EndsWith('\n'))
        {
            await output.WriteLineAsync().ConfigureAwait(false);
        }
    }

    private static async Task WriteAsync(
        bool json,
        ReportStatus status,
        string message,
        string command,
        CliDispatcher dispatcher,
        TextWriter output,
        TextWriter error,
        IReadOnlyList<CliVehicleReport>? vehicles = null,
        string? outcome = null)
    {
        if (json)
        {
            // A read-only answer carries vehicle data, never a top-level VIN in its diagnostics.
            var readOnly = command is "help" or "status" or "list" or "refresh"
                or "vehicles" or "routines" or "chargers" or "export";
            var vin = readOnly ? null : dispatcher.Scope?.Vin;
            await output.WriteLineAsync(CliReport.Json(
                StatusText(status),
                command,
                vin,
                readOnly ? null : CliReport.VehicleName(vehicles ?? dispatcher.HostState.Vehicles, vin),
                readOnly ? null : outcome,
                message,
                vehicles)).ConfigureAwait(false);
            return;
        }

        var writer = status == ReportStatus.Sent ? output : error;
        await writer.WriteLineAsync(message).ConfigureAwait(false);
    }

    private static ReportStatus ReportStatusFor(CliDispatchStatus status) => status switch
    {
        CliDispatchStatus.Delivered or CliDispatchStatus.Observed or CliDispatchStatus.ReadOnly =>
            ReportStatus.Sent,
        CliDispatchStatus.DeniedConfirmation or CliDispatchStatus.Cancelled =>
            ReportStatus.ConfirmationRequired,
        CliDispatchStatus.DeniedOptIn or CliDispatchStatus.DeniedCapability
            or CliDispatchStatus.DeniedScope or CliDispatchStatus.DeniedParameters => ReportStatus.Refused,
        CliDispatchStatus.Rejected => ReportStatus.Usage,
        CliDispatchStatus.DeniedCooldown or CliDispatchStatus.Duplicate
            or CliDispatchStatus.TimedOut or CliDispatchStatus.TransportFailed => ReportStatus.NotSent,
        CliDispatchStatus.UnknownOutcome => ReportStatus.UnknownOutcome,
        _ => ReportStatus.Failure
    };

    private static string StatusText(ReportStatus status) => status switch
    {
        ReportStatus.Sent => "sent",
        ReportStatus.Refused => "refused",
        ReportStatus.ConfirmationRequired => "confirmation-required",
        ReportStatus.NotSent => "not-sent",
        ReportStatus.Usage => "usage",
        ReportStatus.UnknownOutcome => "unknown-outcome",
        _ => "failure"
    };

    private static string MessageFor(CliDispatchStatus status) => status switch
    {
        CliDispatchStatus.Delivered => "The command was sent.",
        CliDispatchStatus.Observed => "The command was observed.",
        CliDispatchStatus.ReadOnly => "OK.",
        CliDispatchStatus.DeniedOptIn => "Remote commands are turned off.",
        CliDispatchStatus.DeniedCapability => "This vehicle does not allow that command.",
        CliDispatchStatus.DeniedScope => "The selected vehicle or account changed.",
        CliDispatchStatus.DeniedParameters => "The command has invalid values.",
        CliDispatchStatus.DeniedCooldown => "That command is cooling down. Try again later.",
        CliDispatchStatus.Duplicate => "The same command is already in progress.",
        CliDispatchStatus.Cancelled => "The command was cancelled.",
        CliDispatchStatus.TimedOut => "The command timed out before delivery.",
        CliDispatchStatus.TransportFailed => "The command was not delivered.",
        CliDispatchStatus.UnknownOutcome => "The command may have reached the vehicle. It was not confirmed.",
        _ => "The command could not be completed."
    };

}

/// <summary>
/// Receives the reply to a CLI invocation forwarded directly to the running instance. Every
/// invocation owns a current-user-only random pipe, so a lost or stale reply cannot be confused
/// with another process's command.
/// </summary>
public sealed class CliReplyListener : IDisposable
{
    private const int MaximumReplyLength = 256 * 1024;
    private static readonly string PipePrefix =
        PipeIdentifier("Hisingen.Windows.CliReply.", "CLI reply pipe prefix");

    private static string PipeIdentifier(string key, string fallback) => key;

    private readonly NamedPipeServerStream pipe;
    private CliReplyListener(NamedPipeServerStream pipe, string pipeName)
    {
        this.pipe = pipe;
        PipeName = pipeName;
    }

    public string PipeName { get; }

    /// <summary>Creates a private, current-user-only reply endpoint for this invocation.</summary>
    public static CliReplyListener? TryCreate()
    {
        var pipeName = PipePrefix + Guid.NewGuid().ToString("N");
        try
        {
            return new CliReplyListener(new NamedPipeServerStream(
                pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly), pipeName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Waits for the running instance's reply. Null means the reply was unreadable.</summary>
    public async Task<CliReply?> ReceiveAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        await pipe.WaitForConnectionAsync(deadline.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var bytes = new byte[8192];
        var total = 0;
        while (true)
        {
            var read = await pipe.ReadAsync(bytes, deadline.Token).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > MaximumReplyLength)
            {
                return null;
            }

            buffer.Write(bytes, 0, read);
        }

        return CliReply.Decode(Encoding.UTF8.GetString(buffer.ToArray()));
    }

    public void Dispose() => pipe.Dispose();
}

/// <summary>Forwards one CLI invocation through the current user's app-owned intake pipe.</summary>
public static class CliCommandSender
{
    private static readonly string IntakePipeName =
        PipeIdentifier("Hisingen.Windows.Cli", "CLI intake pipe");
    private const int MaximumRequestLength = 256 * 1024;

    public static async Task<bool> SendAsync(
        string replyPipe, IReadOnlyList<string> arguments, TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(replyPipe);
        ArgumentNullException.ThrowIfNull(arguments);
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Wire(replyPipe, arguments)));
        if (bytes.Length > MaximumRequestLength)
        {
            return false;
        }

        try
        {
            using var client = new NamedPipeClientStream(
                ".", IntakePipeName, PipeDirection.Out,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);
            await client.ConnectAsync(deadline.Token).ConfigureAwait(false);
            await client.WriteAsync(bytes, deadline.Token).ConfigureAwait(false);
            await client.FlushAsync(deadline.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or OperationCanceledException)
        {
            return false;
        }
    }

    private sealed record Wire(string ReplyPipe, IReadOnlyList<string> Arguments);

    private static string PipeIdentifier(string key, string fallback) => key;
}

/// <summary>Sends one reply from the running instance to the claimed per-invocation launch.</summary>
public static class CliReplySender
{
    /// <summary>Returns false when the waiting launch has left, timed out or closed its endpoint.</summary>
    public static async Task<bool> SendAsync(
        string replyPipe, CliReply reply, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(replyPipe);
        ArgumentNullException.ThrowIfNull(reply);
        var encoded = Encoding.UTF8.GetBytes(reply.Encode());
        if (encoded.Length > 256 * 1024)
        {
            return false;
        }

        try
        {
            using var client = new NamedPipeClientStream(
                ".", replyPipe, PipeDirection.Out,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(5000, cancellationToken).ConfigureAwait(false);
            await client.WriteAsync(encoded, cancellationToken).ConfigureAwait(false);
            await client.FlushAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or OperationCanceledException)
        {
            return false;
        }
    }
}

/// <summary>
/// One current-user intake endpoint owned by the running GUI. Replies never use this shared name;
/// each accepted request carries a random, current-user-only reply pipe.
/// </summary>
internal sealed class CliCommandHost : IDisposable
{
    internal const int MaximumRequestLength = 256 * 1024;
    private static readonly string IntakePipeName =
        Identifier("Hisingen.Windows.Cli", "CLI intake pipe");
    private static readonly string ReplyPrefix =
        Identifier("Hisingen.Windows.CliReply.", "CLI reply prefix");

    private static string Identifier(string key, string fallback) => key;

    private static readonly TimeSpan DisposeTimeout = TimeSpan.FromSeconds(2);

    private readonly Func<string[], string, CancellationToken, Task> dispatch;
    private readonly CancellationTokenSource cancellation = new();
    private readonly TaskCompletionSource<bool> ready =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task worker;

    // Guards the dispose bookkeeping below. Never held while cancelling, waiting, or
    // disposing the token source, so continuations that take it cannot deadlock Dispose.
    private readonly object dispatchGate = new();
    private int inFlightDispatches;
    private bool disposeRequested;
    private bool cancelRequested;
    private bool workerStopped;
    private bool cancellationDisposed;

    private CliCommandHost(Func<string[], string, CancellationToken, Task> dispatch)
    {
        this.dispatch = dispatch;
        worker = Task.Run(RunAsync);
    }

    public static CliCommandHost Start(
        Func<string[], string, CancellationToken, Task> dispatch)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        return new CliCommandHost(dispatch);
    }

    public Task<bool> Ready => ready.Task;

    private async Task RunAsync()
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                using var pipe = new NamedPipeServerStream(
                    IntakePipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                ready.TrySetResult(true);
                await pipe.WaitForConnectionAsync(cancellation.Token).ConfigureAwait(false);
                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellation.Token);
                readTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                Wire? request;
                try
                {
                    request = await ReadRequestAsync(
                        pipe, readTimeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                    when (readTimeout.IsCancellationRequested
                        && !cancellation.IsCancellationRequested)
                {
                    continue;
                }

                if (request is null || !ValidReplyPipe(request.ReplyPipe))
                {
                    continue;
                }

                _ = DispatchAsync(request);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            ready.TrySetResult(false);
        }
        catch (Exception)
        {
            ready.TrySetResult(false);
            throw;
        }
        finally
        {
            lock (dispatchGate)
            {
                workerStopped = true;
            }

            DisposeCancellationIfDrained();
        }
    }

    private async Task DispatchAsync(Wire request)
    {
        // Counted synchronously before the delegate can touch the token; once disposal is
        // requested no new dispatch starts, so a late start cannot outlive the source.
        lock (dispatchGate)
        {
            if (disposeRequested)
            {
                return;
            }

            inFlightDispatches++;
        }

        try
        {
            await dispatch(request.Arguments.ToArray(), request.ReplyPipe, cancellation.Token)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // Dispatch reports its own bounded reply. A malformed or cancelled request never
            // escapes this background worker, but the failure is logged (sanitized by
            // StartupLog) instead of vanishing silently.
            StartupLog.Write("cli-host-dispatch", exception);
        }
        finally
        {
            lock (dispatchGate)
            {
                inFlightDispatches--;
                Monitor.PulseAll(dispatchGate);
            }

            DisposeCancellationIfDrained();
        }
    }

    /// <summary>
    /// Disposes the token source only once cancellation was requested, the worker stopped,
    /// and no dispatch can still touch the token. Called by Dispose and by whichever of
    /// the worker or the last dispatch finishes after a timed-out Dispose gave up waiting.
    /// </summary>
    private void DisposeCancellationIfDrained()
    {
        bool shouldDispose;
        lock (dispatchGate)
        {
            shouldDispose = cancelRequested
                && workerStopped
                && inFlightDispatches == 0
                && !cancellationDisposed;
            if (shouldDispose)
            {
                cancellationDisposed = true;
            }
        }

        if (shouldDispose)
        {
            cancellation.Dispose();
        }
    }

    private static async Task<Wire?> ReadRequestAsync(
        PipeStream pipe, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var read = await pipe.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > MaximumRequestLength)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        try
        {
            var request = JsonSerializer.Deserialize<Wire>(
                Encoding.UTF8.GetString(buffer.ToArray()));
            return request is { Arguments: not null }
                && request.Arguments.Count is > 0 and <= 256
                && request.Arguments.All(argument => argument is not null && argument.Length <= 8192)
                    ? request
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool ValidReplyPipe(string? pipeName) =>
        pipeName is { Length: > 0 }
        && pipeName.StartsWith(ReplyPrefix, StringComparison.Ordinal)
        && pipeName[ReplyPrefix.Length..] is { Length: 32 } suffix
        && suffix.All(character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f');

    public void Dispose()
    {
        bool firstDispose;
        lock (dispatchGate)
        {
            firstDispose = !disposeRequested;
            disposeRequested = true;
        }

        if (!firstDispose)
        {
            return;
        }

        cancellation.Cancel();
        lock (dispatchGate)
        {
            cancelRequested = true;
        }

        ready.TrySetResult(false);
        var deadline = DateTime.UtcNow.Add(DisposeTimeout);
        try
        {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining > TimeSpan.Zero)
            {
                _ = worker.Wait(remaining);
            }

            if (!worker.IsCompleted)
            {
                StartupLog.Write("cli-host-stop", new TimeoutException(
                    "The command listener did not stop on time."));
            }
        }
        catch (AggregateException exception)
        {
            StartupLog.Write("cli-host-stop", exception.GetBaseException());
        }

        bool drained;
        lock (dispatchGate)
        {
            while (inFlightDispatches > 0)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero || !Monitor.Wait(dispatchGate, remaining))
                {
                    break;
                }
            }

            drained = inFlightDispatches == 0;
        }

        if (!drained)
        {
            StartupLog.Write("cli-host-stop", new TimeoutException(
                "A command dispatch did not stop on time."));
        }

        // Disposes the source when drained. When anything is still running the source is
        // left alive: the worker's or last dispatch's finally disposes it via the same
        // check, since no one may touch a disposed token in the meantime.
        DisposeCancellationIfDrained();
    }

    private sealed record Wire(string ReplyPipe, IReadOnlyList<string> Arguments);
}

/// <summary>
/// Attaches a windowed (WinExe) process to the terminal that launched a CLI invocation, so its
/// output and exit code reach that terminal. A GUI launch never calls this, so it opens no console.
/// </summary>
internal static class ConsoleAttachment
{
    private const int AttachParentProcess = -1;
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const uint GenericReadWrite = 0xC0000000;
    private const uint FileShareWrite = 0x2;
    private const uint OpenExisting = 3;

    // The CONOUT$ handle stays owned by this process for its lifetime. A SafeFileHandle releases
    // it exactly once (at process exit) instead of leaking a raw handle on every CLI launch.
    private static SafeFileHandle? consoleScreen;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetStdHandle(int standardHandle, IntPtr handle);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string fileName, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    /// <summary>Attaches to the parent console when one exists; without one the process stays silent.</summary>
    public static void AttachToParentForCli()
    {
        if (!AttachConsole(AttachParentProcess))
        {
            return;
        }

        var invalid = new IntPtr(-1);
        var output = GetStdHandle(StdOutputHandle);
        var error = GetStdHandle(StdErrorHandle);
        if (output == IntPtr.Zero || output == invalid || error == IntPtr.Zero || error == invalid)
        {
            // CONOUT$ is the attached console's screen buffer; redirected handles are left untouched.
            var screen = CreateFile("CONOUT$", GenericReadWrite, FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (!screen.IsInvalid)
            {
                consoleScreen = screen;
                var handle = screen.DangerousGetHandle();
                if (output == IntPtr.Zero || output == invalid)
                {
                    SetStdHandle(StdOutputHandle, handle);
                }

                if (error == IntPtr.Zero || error == invalid)
                {
                    SetStdHandle(StdErrorHandle, handle);
                }
            }
            else
            {
                screen.Dispose();
            }
        }

        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
        Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true });
    }
}
