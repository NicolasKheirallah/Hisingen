using Hisingen.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 107: closing or cancelling the embedded sign-in window was reported through
/// ReportFailure(SignInFailed), so an explicit user cancel presented as "Sign-in failed.
/// Try again." with Connect greyed out until Retry. A cancel now abandons the pending flow
/// (superseding its OAuth state, as AbandonSignIn does for a fresh Connect) and returns the
/// shared flow to a clean SignIn stage through the existing Disconnect/MarkDisconnected path:
/// selections stay, Connect is enabled, and no failure banner or Retry appears. Genuine
/// refusals keep the Failed stage exactly. The sign-in page cannot be hosted in this harness,
/// so the view-model seams are exercised directly (MarkDisconnected is flow.Disconnect plus
/// ClearCallback, pinned by source assertion) and the shell handler routing is pinned by
/// source assertions in the SignInRetryCollisionTests style.
/// </summary>
[TestClass]
public sealed class SignInCancelStateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);

    private static (WelcomePage.WelcomeViewModel Flow, SignInPage.SignInViewModel ViewModel)
        ConnectingSignIn(
            WelcomePage.VehicleBrandChoice brand, WelcomePage.SignInVariantChoice variant)
    {
        var flow = new WelcomePage.WelcomeViewModel();
        flow.ChooseBrand(brand);
        flow.ChoosePreset(WelcomePage.FeaturePresetChoice.Recommended);
        flow.OpenSignIn();
        flow.SelectVariant(variant);
        flow.SetAccountLabel("reader-account");
        var viewModel = new SignInPage.SignInViewModel(flow);
        if (brand == WelcomePage.VehicleBrandChoice.Polestar)
        {
            viewModel.PolestarVin = "YV1ABCDEFGH123456";
        }

        Assert.IsTrue(viewModel.CanConnect, $"{brand}/{variant}: Connect must start available.");
        Assert.IsTrue(flow.Connect(), $"{brand}/{variant}: the flow must accept Connect.");
        // What the shell shows when Begin succeeds: a live callback countdown while waiting.
        viewModel.ShowCallbackState("state-123", Now.AddMinutes(10), Now);
        Assert.IsTrue(viewModel.IsWaiting);
        Assert.IsTrue(viewModel.CountingDown);
        return (flow, viewModel);
    }

    [TestMethod]
    public void UserCancelReturnsToCleanSignInWithSelectionsPreserved()
    {
        foreach (var (brand, variant) in new[]
        {
            (WelcomePage.VehicleBrandChoice.Volvo, WelcomePage.SignInVariantChoice.WebLoopback),
            (WelcomePage.VehicleBrandChoice.Volvo, WelcomePage.SignInVariantChoice.DataPortal),
            (WelcomePage.VehicleBrandChoice.Polestar, WelcomePage.SignInVariantChoice.WebLoopback),
            (WelcomePage.VehicleBrandChoice.Polestar, WelcomePage.SignInVariantChoice.DataPortal)
        })
        {
            var (flow, viewModel) = ConnectingSignIn(brand, variant);

            // The transition SignInPage.MarkDisconnected performs for the shell's cancel report.
            flow.Disconnect();
            viewModel.ClearCallback();

            var state = $"{brand}/{variant}";
            Assert.AreEqual(WelcomePage.OnboardingStage.SignIn, flow.Flow.Stage,
                state + ": a cancel stays on the sign-in stage instead of moving to Failed.");
            Assert.AreEqual(WelcomePage.OnboardingFailure.None, flow.Flow.Failure, state);
            Assert.IsFalse(flow.Flow.ConnectRequested, state);
            Assert.IsFalse(flow.Flow.CanRetry, state + ": no Retry is offered for a cancel.");
            Assert.AreEqual(brand, flow.Flow.Brand, state + ": the brand selection survives.");
            Assert.AreEqual(variant, flow.Flow.SignInVariant, state + ": the variant survives.");
            Assert.AreEqual("reader-account", flow.Flow.AccountLabel, state);
            Assert.AreEqual(WelcomePage.FeaturePresetChoice.Recommended, flow.Flow.Preset, state);
            Assert.IsTrue(flow.Flow.CanConnect, state + ": Connect is enabled again at once.");
            Assert.IsTrue(viewModel.CanConnect, state);
            Assert.AreEqual(Visibility.Collapsed, viewModel.ErrorVisibility,
                state + ": the failure banner stays hidden for a cancel.");
            Assert.AreEqual(string.Empty, viewModel.FailureText, state);
            Assert.IsFalse(viewModel.IsWaiting, state);
            Assert.AreEqual(Visibility.Collapsed, viewModel.WaitingVisibility, state);
            Assert.IsFalse(viewModel.CountingDown,
                state + ": the abandoned attempt's countdown is cleared.");
            if (brand == WelcomePage.VehicleBrandChoice.Polestar)
            {
                Assert.AreEqual("YV1ABCDEFGH123456", viewModel.PolestarVin,
                    state + ": the typed VIN survives a cancel.");
            }
        }
    }

    [TestMethod]
    public void GenuineFailureStillShowsFailedStageAndRetryRecovers()
    {
        var (flow, viewModel) = ConnectingSignIn(
            WelcomePage.VehicleBrandChoice.Volvo, WelcomePage.SignInVariantChoice.WebLoopback);

        // What FailSignIn reports for a provider refusal (state mismatch, expired, error).
        flow.ReportFailure(WelcomePage.OnboardingFailure.SignInFailed);

        Assert.AreEqual(WelcomePage.OnboardingStage.Failed, flow.Flow.Stage);
        Assert.AreEqual(WelcomePage.OnboardingFailure.SignInFailed, flow.Flow.Failure);
        Assert.IsFalse(flow.Flow.CanConnect, "Connect stays greyed out behind Retry.");
        Assert.IsFalse(viewModel.CanConnect);
        Assert.AreEqual(Visibility.Visible, viewModel.ErrorVisibility,
            "The assertive failure banner shows for a genuine failure.");
        StringAssert.Contains(viewModel.FailureText, "Sign-in failed");
        Assert.IsTrue(flow.Flow.CanRetry);

        flow.Retry();

        Assert.AreEqual(WelcomePage.OnboardingStage.SignIn, flow.Flow.Stage);
        Assert.AreEqual(WelcomePage.OnboardingFailure.None, flow.Flow.Failure);
        Assert.AreEqual(Visibility.Collapsed, viewModel.ErrorVisibility);
        Assert.IsFalse(flow.Flow.CanRetry);
        Assert.IsTrue(viewModel.CanConnect, "Retry returns to a connectable sign-in stage.");
        Assert.AreEqual(WelcomePage.VehicleBrandChoice.Volvo, flow.Flow.Brand,
            "Retry keeps the reader's selections, as it did before.");
    }

    [TestMethod]
    public void CancelledWindowRoutesToAbandonAndCleanSignInNotFailure()
    {
        var shell = AppSource("MainWindow.SignIn.cs");
        var cancelled = Slice(shell,
            "browser.Cancelled += (_, _) =>",
            "signInBrowser = browser;");

        // The stale-window guard still runs first, and the field is cleared before abandoning
        // so the window's own close remains the only Close call.
        var guard = cancelled.IndexOf("ReferenceEquals(signInBrowser, browser)", StringComparison.Ordinal);
        var cleared = cancelled.IndexOf("signInBrowser = null;", StringComparison.Ordinal);
        var abandoned = cancelled.IndexOf("AbandonSignIn();", StringComparison.Ordinal);
        Assert.IsTrue(guard >= 0 && guard < abandoned,
            "A stale window's cancel must be drained before anything is abandoned.");
        Assert.IsTrue(cleared >= 0 && cleared < abandoned,
            "The field clears before AbandonSignIn so it cannot close this window twice.");
        StringAssert.Contains(cancelled, "ReportSignInCancelled();");
        Assert.IsFalse(cancelled.Contains("ReportFailure", StringComparison.Ordinal),
            "A user cancel must not reach the Failed stage.");
        Assert.IsFalse(cancelled.Contains("OnboardingWindowClosed", StringComparison.Ordinal),
            "The old failure notice for a closed window is gone.");
        Assert.IsFalse(cancelled.Contains("ShowOnboardingNotice", StringComparison.Ordinal),
            "A user cancel presents no notice banner.");
        Assert.IsFalse(cancelled.Contains("volvoSignIn?.Cancel()", StringComparison.Ordinal),
            "Host cancellation is AbandonSignIn's job now, not duplicated in the handler.");
        Assert.IsFalse(cancelled.Contains("interactiveSignIn?.Cancel()", StringComparison.Ordinal));

        var report = Slice(shell,
            "private void ReportSignInCancelled()",
            "private async void OnCallbackPasteRequested");
        StringAssert.Contains(report, "LogSignIn(\"sign-in cancelled\")");
        StringAssert.Contains(report, "signInPage?.MarkDisconnected();");
        StringAssert.Contains(report, "HideOnboardingNotice();");
        Assert.IsFalse(report.Contains("ReportFailure", StringComparison.Ordinal),
            "The cancel report never enters the failure stage or its live-region banner.");
    }

    [TestMethod]
    public void GenuineFailureGarageCancelAndBrowserFallbackRouting()
    {
        var shell = AppSource("MainWindow.SignIn.cs");

        // Genuine failures keep today's presentation exactly: Failed stage plus the notice.
        var fail = Slice(shell,
            "private void FailSignIn(string? reason)",
            "private void ReportSignInCancelled()");
        StringAssert.Contains(fail, "LogSignIn(\"failed: \" + (reason ?? \"unknown\"))");
        StringAssert.Contains(fail,
            "signInPage?.ReportFailure(WelcomePage.OnboardingFailure.SignInFailed);");
        StringAssert.Contains(fail, "ShowOnboardingNotice(Localized(\"OnboardingSignInRefused\"");

        // The Polestar car-picker cancel (also reached after a pasted callback) is an explicit
        // reader cancel, so it takes the same clean path instead of FailSignIn.
        var garage = Slice(shell, "if (garage.Cancelled)", "vin = garage.Vin;");
        StringAssert.Contains(garage, "AbandonSignIn();");
        StringAssert.Contains(garage, "ReportSignInCancelled();");
        Assert.IsFalse(garage.Contains("FailSignIn", StringComparison.Ordinal));

        // Embedded-unavailable is outcome (b), not a cancel and not yet a failure: the system
        // browser fallback runs first, and Failed is reported only if that also refuses.
        var unavailable = Slice(shell,
            "browser.BrowserUnavailable += async (_, _) =>",
            "browser.Cancelled += (_, _) =>");
        StringAssert.Contains(unavailable, "LogSignIn(\"embedded browser unavailable\")");
        StringAssert.Contains(unavailable, "await uriLauncher.Open(url)");
        var refused = unavailable.IndexOf("system browser fallback refused", StringComparison.Ordinal);
        var reported = unavailable.IndexOf(
            "ReportFailure(WelcomePage.OnboardingFailure.ConnectionUnavailable)", StringComparison.Ordinal);
        Assert.IsTrue(refused >= 0 && reported > refused,
            "Failed is reported only after the system-browser fallback also refuses.");
        Assert.AreEqual(2, CountOccurrences(unavailable,
                "ReportFailure(WelcomePage.OnboardingFailure.ConnectionUnavailable)"),
            "Both fallback refusal paths (refused launch and launcher exception) still report.");
        Assert.IsFalse(unavailable.Contains("ReportSignInCancelled", StringComparison.Ordinal),
            "A browser-unavailable fallback must not be presented as a user cancel.");
        Assert.IsFalse(unavailable.Contains("AbandonSignIn", StringComparison.Ordinal),
            "The fallback keeps the live flow pending for the paste/system-browser callback.");
    }

    [TestMethod]
    public void MarkDisconnectedAndFlowDisconnectKeepTheSignInStage()
    {
        var page = AppSource("Views/SignInPage.xaml.cs");
        var mark = Slice(page, "public void MarkDisconnected()", "private void OnFlowChanged");
        StringAssert.Contains(mark, "flow.Disconnect();");
        StringAssert.Contains(mark, "viewModel.ClearCallback();");
        StringAssert.Contains(mark, "expiryTimer.Stop();");
        Assert.IsFalse(mark.Contains("ReturnToWelcome", StringComparison.Ordinal),
            "Cancelling the embedded window stays on SignIn; returning to Welcome is the "
            + "page's own Cancel button (paste path), which must not change.");

        // The pure transition the page drives clears only the requested flag: the stage, and
        // with it every selection the stage carries, is untouched.
        var welcome = AppSource("Views/WelcomePage.xaml.cs");
        var disconnect = Slice(welcome,
            "public OnboardingFlow Disconnect()",
            "public OnboardingFlow ReportEmptyGarage()");
        StringAssert.Contains(disconnect, "ConnectRequested = false");
        Assert.IsFalse(disconnect.Contains("Stage =", StringComparison.Ordinal),
            "Disconnect keeps the SignIn stage, which is what re-enables Connect.");

        // The distinct cancelled signal already exists on the window (Cancel button, Escape and
        // title-bar close); no new event surface was needed for this fix.
        var window = AppSource("Views/SignInBrowserWindow.xaml.cs");
        StringAssert.Contains(window, "public event EventHandler? Cancelled;");
        Assert.AreEqual(2, CountOccurrences(window, "Cancelled?.Invoke(this, EventArgs.Empty)"),
            "CancelFlow and the title-bar OnClosed path both raise the one Cancelled event.");
        Assert.AreEqual(1, CountOccurrences(window, "BrowserUnavailable?.Invoke(this, UnavailableMessage)"),
            "BrowserUnavailable stays the separate fallback signal.");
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
