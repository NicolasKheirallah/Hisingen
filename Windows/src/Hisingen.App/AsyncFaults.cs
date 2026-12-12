using Hisingen.App.Platform;

namespace Hisingen.App;

/// <summary>
/// The one place an <c>async void</c> handler or a fire-and-forget task reports a fault. A fault
/// that escapes an <c>async void</c> method is raised on the UI thread and ends the process, and a
/// fault in a discarded task is never observed, so every such entry point catches and calls here.
/// Cancellation is expected, so it is noted at information level and never shown to the user.
/// Only the exception's type, sanitized message and stack are logged, never request or account data.
/// </summary>
internal static class AsyncFaults
{
    /// <summary>
    /// Logs the fault under <paramref name="stage"/> and, for a real failure, runs
    /// <paramref name="notify"/> so the person who started the action sees that it did not finish.
    /// Never throws.
    /// </summary>
    internal static void Report(string stage, Exception exception, Action? notify = null)
    {
        if (exception is OperationCanceledException)
        {
            StartupLog.Info(stage, "canceled");
            return;
        }

        StartupLog.Write(stage, exception);
        if (notify is null)
        {
            return;
        }

        try
        {
            notify();
        }
        catch (Exception noticeException)
        {
            StartupLog.Write(stage + "-notice", noticeException);
        }
    }

    /// <summary>
    /// Starts <paramref name="work"/> without awaiting it and routes any fault to
    /// <see cref="Report"/>. Use it in place of <c>_ = WorkAsync()</c> when the callee has no
    /// catch of its own.
    /// </summary>
    internal static void FireAndForget(string stage, Func<Task> work, Action? notify = null)
    {
        _ = RunAsync(stage, work, notify);
    }

    private static async Task RunAsync(string stage, Func<Task> work, Action? notify)
    {
        try
        {
            await work();
        }
        catch (Exception exception)
        {
            Report(stage, exception, notify);
        }
    }
}
