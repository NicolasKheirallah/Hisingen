using Hisingen.Persistence.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 101: rapid sign-in retries collided with the previous attempt. A retry ~4 s after a
/// failed attempt hit the pending WebView2 profile erase still locked by the previous window's
/// exiting browser process and fell back to the system browser; stale callbacks then reportedly
/// failed the fresh attempt (state-mismatch). The prepare wait is exercised against a real
/// file lock at the <see cref="BrowserProfileCleanup"/> seam, the superseded-state classification
/// is the pure seam <see cref="Hisingen.App.MainWindow"/> completes through, and the WinUI
/// handler/teardown ordering (no host in this harness) is pinned by source assertions in the
/// SignInBrowserFailureTests / VolvoCredentialEntryTests style.
/// </summary>
[TestClass]
public sealed class SignInRetryCollisionTests
{
    [TestMethod]
    public async Task PrepareAsyncWaitsForThePendingEraseLockToClear()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = TempRoot();
        FileStream? locked = null;
        try
        {
            var profile = Path.Combine(root, "WebView2");
            Directory.CreateDirectory(profile);
            var file = Path.Combine(profile, "cookie");
            File.WriteAllText(file, "session");
            var cleanup = new BrowserProfileCleanup(profile);
            locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.IsFalse(cleanup.Clear(), "The erase cannot finish while the profile is locked.");
            Assert.IsTrue(File.Exists(profile + ".erase-pending"));

            var prepare = cleanup.PrepareAsync(
                TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(25));
            await Task.Delay(250);
            locked.Dispose();
            locked = null;

            Assert.IsTrue(await prepare.WaitAsync(TimeSpan.FromSeconds(10)),
                "Prepare must succeed once the lock clears instead of failing the retry at once.");
            Assert.IsFalse(Directory.Exists(profile));
            Assert.IsFalse(File.Exists(profile + ".erase-pending"));
        }
        finally
        {
            locked?.Dispose();
            DeleteRoot(root);
        }
    }

    [TestMethod]
    public async Task PrepareAsyncTimesOutBoundedWhileTheLockIsHeld()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = TempRoot();
        FileStream? locked = null;
        try
        {
            var profile = Path.Combine(root, "WebView2");
            Directory.CreateDirectory(profile);
            var file = Path.Combine(profile, "cookie");
            File.WriteAllText(file, "session");
            var cleanup = new BrowserProfileCleanup(profile);
            locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.IsFalse(cleanup.Clear());

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            Assert.IsFalse(await cleanup
                .PrepareAsync(TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(25))
                .WaitAsync(TimeSpan.FromSeconds(10)),
                "A still-locked profile must report unavailable after the bounded wait.");
            stopwatch.Stop();
            Assert.IsTrue(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
                "The wait is bounded; it must not hang sign-in indefinitely.");
            Assert.IsTrue(File.Exists(profile + ".erase-pending"),
                "The marker stays so the next attempt can finish the erase.");

            locked.Dispose();
            locked = null;
            Assert.IsTrue(await cleanup.PrepareAsync(
                TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(25)));
        }
        finally
        {
            locked?.Dispose();
            DeleteRoot(root);
        }
    }

    [TestMethod]
    public async Task PrepareAsyncStopsWhenCancelledWhileWaiting()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = TempRoot();
        using var cancellation = new CancellationTokenSource();
        FileStream? locked = null;
        try
        {
            var profile = Path.Combine(root, "WebView2");
            Directory.CreateDirectory(profile);
            var file = Path.Combine(profile, "cookie");
            File.WriteAllText(file, "session");
            var cleanup = new BrowserProfileCleanup(profile);
            locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.IsFalse(cleanup.Clear());

            var prepare = cleanup.PrepareAsync(
                TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(25), cancellation.Token);
            await Task.Delay(150);
            cancellation.Cancel();
            // TaskCanceledException (an OperationCanceledException) is what a cancelled
            // Task.Delay surfaces as; the browser window catches the base type.
            await Assert.ThrowsAsync<OperationCanceledException>(
                () => prepare.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            locked?.Dispose();
            DeleteRoot(root);
        }
    }

    [TestMethod]
    public void PrepareAsyncSucceedsAtOnceWithNoPendingErase()
    {
        var root = TempRoot();
        try
        {
            var cleanup = new BrowserProfileCleanup(Path.Combine(root, "WebView2"));
            Assert.IsTrue(cleanup.PrepareAsync(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(10))
                .Wait(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [TestMethod]
    public void SupersededStateIsStaleOnlyWhenItIsNotTheLiveState()
    {
        var superseded = new List<string> { "state-old-1", "state-old-2" };

        Assert.IsTrue(Hisingen.App.MainWindow.IsSupersededSignInState(
            "state-old-1", "state-live", superseded));
        Assert.IsFalse(Hisingen.App.MainWindow.IsSupersededSignInState(
            "state-live", "state-live", superseded),
            "The live flow's own callback must never drain as stale.");
        Assert.IsFalse(Hisingen.App.MainWindow.IsSupersededSignInState(
            "state-live", "state-live", new List<string> { "state-live" }),
            "Even a listed state is live while it is the current one.");
        Assert.IsFalse(Hisingen.App.MainWindow.IsSupersededSignInState(
            "state-unknown", "state-live", superseded),
            "An unknown state keeps the provider's rejection path untouched.");
        Assert.IsFalse(Hisingen.App.MainWindow.IsSupersededSignInState(
            string.Empty, "state-live", superseded));
        Assert.IsFalse(Hisingen.App.MainWindow.IsSupersededSignInState(
            "STATE-OLD-1", "state-live", superseded),
            "State comparison stays ordinal, exactly as the provider compares it.");
    }

    [TestMethod]
    public void EmbeddedHandlersRejectStaleWindowsBeforeTouchingTheLiveBrowser()
    {
        var shell = AppSource("MainWindow.SignIn.cs");
        var tryOpen = Slice(shell,
            "private async void TryOpenEmbeddedSignIn",
            "internal async Task<bool> HandleProtocolActivationAsync");

        Assert.AreEqual(4, CountOccurrences(tryOpen, "ReferenceEquals(signInBrowser, browser)"),
            "CallbackCaptured, BrowserUnavailable, Cancelled and the failure catch must all "
            + "refuse to act on a window the field no longer points at.");
        Assert.AreEqual(4, CountOccurrences(tryOpen, "generation != signInGeneration"),
            "Every embedded handler and the post-teardown recheck test the captured generation.");
        StringAssert.Contains(tryOpen, "LogSignIn(\"stale callback ignored\")");
        StringAssert.Contains(tryOpen, "LogSignIn(\"stale browser failure ignored\")");
        StringAssert.Contains(tryOpen,
            "AsyncFaults.FireAndForget(\"complete-sign-in\", () => CompleteSignInAsync(callback, generation));");

        // The stale callback branch returns before any completion or field write.
        var callbackHandler = Slice(tryOpen,
            "browser.CallbackCaptured += ",
            "browser.BrowserUnavailable += ");
        Assert.IsTrue(
            callbackHandler.IndexOf("stale callback ignored", StringComparison.Ordinal)
            < callbackHandler.IndexOf("CompleteSignInAsync(callback, generation)", StringComparison.Ordinal),
            "A stale callback must be drained before a completion is started.");
    }

    [TestMethod]
    public void NewWindowSerializesBehindPreviousTeardownAndAbandonInvalidatesIt()
    {
        var shell = AppSource("MainWindow.SignIn.cs");
        var tryOpen = Slice(shell,
            "private async void TryOpenEmbeddedSignIn",
            "internal async Task<bool> HandleProtocolActivationAsync");

        var teardownAwait = tryOpen.IndexOf("await teardown;", StringComparison.Ordinal);
        var construction = tryOpen.IndexOf("new SignInBrowserWindow(url, redirect)", StringComparison.Ordinal);
        Assert.IsTrue(teardownAwait >= 0 && construction > teardownAwait,
            "The previous window's teardown completes before the new window is constructed.");
        StringAssert.Contains(tryOpen, "await CloseSignInBrowserAsync(previous);");
        StringAssert.Contains(tryOpen, "LogSignIn(\"stale sign-in window ignored\")");

        var abandon = Slice(shell, "private void AbandonSignIn()", "private async Task CloseSignInBrowserAsync");
        StringAssert.Contains(abandon, "signInGeneration++;");
        StringAssert.Contains(abandon, "SupersedeCurrentSignInState();");
        StringAssert.Contains(abandon, "signInBrowserTeardown = CloseSignInBrowserAsync(browser);");

        var close = Slice(shell,
            "private async Task CloseSignInBrowserAsync",
            "/// <summary>Records the live attempt's state");
        StringAssert.Contains(close, "browser.WhenClosed.WaitAsync(TimeSpan.FromSeconds(10))");
        StringAssert.Contains(close, "catch (TimeoutException)");
    }

    [TestMethod]
    public void CompletionDrainsSupersededCallbacksAndTracksEveryBegin()
    {
        var shell = AppSource("MainWindow.SignIn.cs");
        var complete = Slice(shell,
            "private async Task<bool> CompleteSignInAsync",
            "/// <summary>\n    /// Lists the freshly signed-in account's cars");

        var drain = complete.IndexOf("IsSupersededSignInState(", StringComparison.Ordinal);
        var routing = complete.IndexOf("volvoSignIn is { } volvo", StringComparison.Ordinal);
        Assert.IsTrue(drain >= 0 && routing > drain,
            "Superseded callbacks drain before routing to the live provider flow.");
        StringAssert.Contains(complete, "expectedGeneration != signInGeneration");
        Assert.AreEqual(2, CountOccurrences(complete, "LogSignIn(\"stale callback ignored\")"),
            "Both the generation path and the superseded-state path log the drain stage only.");

        // Every Begin (Polestar, Volvo, narrower-scope retry) records its state as live.
        Assert.AreEqual(3, CountOccurrences(shell, "TrackSignInState(StateOf("));
        StringAssert.Contains(shell, "TrackSignInState(StateOf(url));");
        StringAssert.Contains(shell, "TrackSignInState(StateOf(volvoUrl));");
        StringAssert.Contains(shell, "TrackSignInState(StateOf(retry));");
    }

    [TestMethod]
    public void BrowserWindowWaitsBoundedForPrepareAndSignalsItsClose()
    {
        var window = AppSource("Views/SignInBrowserWindow.xaml.cs");
        StringAssert.Contains(window, "await WebView2Profile.PrepareAsync(loadCancellation.Token)");
        StringAssert.Contains(window, "loadCancellation.Cancel();");
        StringAssert.Contains(window, "closedCompletion.TrySetResult();");
        StringAssert.Contains(window, "internal Task WhenClosed => closedCompletion.Task;");
        StringAssert.Contains(window, "catch (OperationCanceledException)");

        var profile = AppSource("Platform/WebView2Profile.cs");
        StringAssert.Contains(profile, "internal static Task<bool> PrepareAsync");
        StringAssert.Contains(profile, "TimeSpan.FromSeconds(5)");
        StringAssert.Contains(profile, "TimeSpan.FromMilliseconds(100)");

        var cleanup = PersistenceSource("Security/BrowserProfileCleanup.cs");
        StringAssert.Contains(cleanup, "public async Task<bool> PrepareAsync(");
        StringAssert.Contains(cleanup, "await Task.Delay(");
        Assert.IsFalse(cleanup.Contains("Thread.Sleep", StringComparison.Ordinal),
            "The prepare wait must yield, never block a thread.");
        Assert.IsFalse(cleanup.Contains("SpinWait", StringComparison.Ordinal),
            "The prepare wait must poll on an interval, not spin.");
    }

    private static string TempRoot() =>
        Path.Combine(Path.GetTempPath(), "hisingen-retry-test-" + Guid.NewGuid());

    private static void DeleteRoot(string root)
    {
        try
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort temp cleanup; a lingering temp dir cannot affect the result above.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static int CountOccurrences(string source, string needle)
    {
        var count = 0;
        var at = 0;
        while ((at = source.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
        {
            count++;
            at += needle.Length;
        }

        return count;
    }

    private static string Slice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Start marker not found: {startMarker}");
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"End marker not found after {startMarker}: {endMarker}");
        return source[start..end];
    }

    private static string AppSource(string relativePath) =>
        File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App",
            relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static string PersistenceSource(string relativePath) =>
        File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.Persistence",
            relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static string RepositoryRoot()
    {
        var roots = new List<string?>
        {
            Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"),
            AppContext.BaseDirectory
        };
        foreach (var start in roots)
        {
            var directory = start is null ? null : new DirectoryInfo(start);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(
                        directory.FullName, "Windows", "src", "Hisingen.App")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root not found from the test assembly.");
    }
}
