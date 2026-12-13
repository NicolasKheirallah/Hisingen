namespace Hisingen.Persistence.Security;

public sealed class BrowserProfileCleanup(string directory)
{
    private readonly string directory = Path.GetFullPath(directory);

    private string Marker => directory + ".erase-pending";

    public bool Clear()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
            File.WriteAllText(Marker, string.Empty);
            return FinishPendingErase();
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public bool Prepare()
    {
        try
        {
            _ = File.GetAttributes(Marker);
            return FinishPendingErase();
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Prepares like <see cref="Prepare"/>, but waits bounded for a pending erase whose files are
    /// still locked — typically by the previous sign-in browser process for the time it takes to
    /// exit after its window closed. Retrying a sign-in a few seconds after closing the old
    /// window must not fail (and fall back) merely because that exit is still in flight. Polls
    /// the same marker/erase attempt on an interval; returns false when the timeout expires,
    /// leaving the marker for the next attempt. Throws <see cref="OperationCanceledException"/>
    /// when the token is cancelled. Never spins and never waits without a bound.
    /// </summary>
    public async Task<bool> PrepareAsync(
        TimeSpan timeout, TimeSpan pollInterval, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(pollInterval, TimeSpan.Zero);
        var deadline = Environment.TickCount64 + (long)Math.Ceiling(timeout.TotalMilliseconds);
        while (true)
        {
            if (Prepare())
            {
                return true;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
            {
                return false;
            }

            await Task.Delay(
                TimeSpan.FromMilliseconds(Math.Min(pollInterval.TotalMilliseconds, (double)remaining)),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private bool FinishPendingErase()
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }

            File.Delete(Marker);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
