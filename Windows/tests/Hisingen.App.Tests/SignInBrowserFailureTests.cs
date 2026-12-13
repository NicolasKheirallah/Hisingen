using Hisingen.App.Platform;
using Hisingen.App.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Regression coverage for the silent embedded sign-in failure: WebView2 load/prepare
/// failures were swallowed by catch blocks with no diagnostic line, so a sign-in that
/// opened no window left nothing to distinguish a locked profile from a missing runtime.
/// The failure reporters and the window-placement clamp are the pure seams the browser
/// window uses on those paths; the callback interception itself is untouched.
/// </summary>
[TestClass]
public sealed class SignInBrowserFailureTests
{
    private static List<string> CaptureSink(out Action restore)
    {
        var lines = new List<string>();
        var previous = StartupLog.Sink;
        StartupLog.Sink = lines.Add;
        restore = () => StartupLog.Sink = previous;
        return lines;
    }

    [TestMethod]
    public void WebView2LoadFailureIsLoggedWithItsStageInsteadOfSwallowed()
    {
        var lines = CaptureSink(out var restore);
        try
        {
            SignInBrowserWindow.ReportBrowserLoadFailure(
                new IOException("The sign-in profile folder is locked by another process."));
        }
        finally
        {
            restore();
        }

        Assert.AreEqual(1, lines.Count);
        StringAssert.Contains(lines[0], "signin-webview2-load");
        StringAssert.Contains(lines[0], "IOException");
        StringAssert.Contains(lines[0], "locked");
    }

    [TestMethod]
    public void WebView2PrepareFailureIsLoggedWithItsStage()
    {
        var lines = CaptureSink(out var restore);
        try
        {
            SignInBrowserWindow.ReportBrowserPrepareFailure();
        }
        finally
        {
            restore();
        }

        Assert.AreEqual(1, lines.Count);
        StringAssert.Contains(lines[0], "signin-webview2-prepare");
        StringAssert.Contains(lines[0], "InvalidOperationException");
        StringAssert.Contains(lines[0], "locked");
    }

    [TestMethod]
    public void WebView2InitFailureIsLoggedWithItsStage()
    {
        var lines = CaptureSink(out var restore);
        try
        {
            SignInBrowserWindow.ReportBrowserInitFailure(
                new InvalidOperationException("WebView2 runtime is unavailable."));
        }
        finally
        {
            restore();
        }

        Assert.AreEqual(1, lines.Count);
        StringAssert.Contains(lines[0], "signin-webview2-init");
        StringAssert.Contains(lines[0], "unavailable");
    }

    [TestMethod]
    public void BrowserFailureLogNeverCarriesATokenLikeValueVerbatim()
    {
        // The exception text is diagnostic only; a token-shaped run in it must be
        // redacted by StartupLog rather than written to the log file verbatim.
        const string token = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789abcd";
        var lines = CaptureSink(out var restore);
        try
        {
            SignInBrowserWindow.ReportBrowserLoadFailure(
                new IOException("environment failed for " + token));
        }
        finally
        {
            restore();
        }

        Assert.AreEqual(1, lines.Count);
        Assert.IsFalse(lines[0].Contains(token, StringComparison.Ordinal),
            "The failure line must not carry the token-like value verbatim: " + lines[0]);
        StringAssert.Contains(lines[0], "signin-webview2-load");
    }

    [TestMethod]
    public void PlacementCentresTheWindowInsideANormalWorkArea()
    {
        var placed = SignInBrowserWindow.PlaceInWorkArea(0, 0, 1920, 1040, 900, 700);

        Assert.AreEqual(510, placed.Left);
        Assert.AreEqual(170, placed.Top);
        Assert.AreEqual(900, placed.Width);
        Assert.AreEqual(700, placed.Height);
    }

    [TestMethod]
    public void PlacementClampsSizeAndOriginWhenTheDesiredWindowExceedsTheWorkArea()
    {
        // High scaling on a small work area previously centred the widowed size partly
        // off-screen, making the sign-in window look like it never opened.
        var placed = SignInBrowserWindow.PlaceInWorkArea(0, 0, 800, 600, 1800, 1400);

        Assert.AreEqual(0, placed.Left);
        Assert.AreEqual(0, placed.Top);
        Assert.AreEqual(800, placed.Width);
        Assert.AreEqual(600, placed.Height);
    }

    [TestMethod]
    public void PlacementRespectsANegativeOriginSecondaryMonitor()
    {
        var placed = SignInBrowserWindow.PlaceInWorkArea(-1280, 0, 1280, 1024, 900, 700);

        Assert.AreEqual(-1090, placed.Left);
        Assert.AreEqual(162, placed.Top);
        Assert.AreEqual(900, placed.Width);
        Assert.AreEqual(700, placed.Height);
    }

    [TestMethod]
    public void PlacementWithoutAWorkAreaKeepsTheDesiredSizeAtTheOrigin()
    {
        var placed = SignInBrowserWindow.PlaceInWorkArea(0, 0, 0, 0, 900, 700);

        Assert.AreEqual(0, placed.Left);
        Assert.AreEqual(0, placed.Top);
        Assert.AreEqual(900, placed.Width);
        Assert.AreEqual(700, placed.Height);
    }
}
