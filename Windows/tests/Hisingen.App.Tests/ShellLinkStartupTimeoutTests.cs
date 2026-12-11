using System;
using System.Collections.Generic;
using System.IO;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Regression (agent 54 A5 residual): a shell link that arrives while startup is still
/// pending must not be dropped when the 20-second startup wait times out. Like the jump,
/// navigation and protocol activations, it attaches a one-shot startup-ready continuation
/// so the link is handled once startup completes; a link that arrives in time is still
/// handled immediately, and duplicate deferred links coalesce onto one continuation.
/// </summary>
[TestClass]
public sealed class ShellLinkStartupTimeoutTests
{
    [TestMethod]
    public void ShellLinkTimeoutDefersInsteadOfDropping()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "App.ShellLinks.cs");
        var handler = Slice(
            source,
            "private async Task HandleShellLinkAsync(ShellDeepLink link)",
            "private void HandleShellLinkWhenReady(ShellDeepLink link)");

        StringAssert.Contains(handler, "catch (OperationCanceledException)");
        StringAssert.Contains(handler, "AttachStartupReadyContinuationOnce(");
        StringAssert.Contains(handler, "ShellLinkContinuationKey(deferredLink)");
        StringAssert.Contains(handler, "HandleShellLinkWhenReady(deferredLink)");
        StringAssert.Contains(handler, "ShowShellLinkFailure();");

        // The deferral is attached before any failure is shown: on timeout the link is
        // kept, and the failure notice only runs if startup itself then fails.
        var attach = handler.IndexOf("AttachStartupReadyContinuationOnce(", StringComparison.Ordinal);
        var failure = handler.IndexOf("ShowShellLinkFailure();", attach, StringComparison.Ordinal);
        Assert.IsTrue(attach >= 0 && failure > attach,
            "On timeout the continuation must be attached, not the link dropped with a failure notice.");

        // A link that arrives before startup completes within the timeout is unchanged:
        // it goes straight to the ready handling.
        StringAssert.Contains(handler, "HandleShellLinkWhenReady(link);");
    }

    [TestMethod]
    public void ShellLinkReadyHandlingKeepsPackagedGateAndEveryAction()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "App.ShellLinks.cs");
        var whenReady = Slice(
            source,
            "private void HandleShellLinkWhenReady(ShellDeepLink link)",
            "internal static string ShellLinkContinuationKey(ShellDeepLink link)");

        StringAssert.Contains(whenReady, "OAuthProtocolRegistration.HasPackagedIdentity()");
        StringAssert.Contains(whenReady, "ShowPackagedLinkFailure();");
        StringAssert.Contains(whenReady, "ShowExpanded();");
        StringAssert.Contains(whenReady, "case ShellDeepLinkAction.SelectCar:");
        StringAssert.Contains(whenReady, "case ShellDeepLinkAction.Refresh:");
        StringAssert.Contains(whenReady, "case ShellDeepLinkAction.Settings:");
        StringAssert.Contains(whenReady, "case ShellDeepLinkAction.ToggleSettings:");
        StringAssert.Contains(whenReady, "case ShellDeepLinkAction.Status:");
        StringAssert.Contains(whenReady, "case ShellDeepLinkAction.Command:");
        StringAssert.Contains(whenReady, "RequestShellCommand(link);");
    }

    [TestMethod]
    public void ShellLinkContinuationKeyCoalescesDuplicates()
    {
        var first = new ShellDeepLink(ShellDeepLinkAction.Refresh);
        var duplicate = new ShellDeepLink(ShellDeepLinkAction.Refresh);

        Assert.AreEqual(
            App.ShellLinkContinuationKey(first),
            App.ShellLinkContinuationKey(duplicate),
            "Identical deferred links must share one continuation key.");
        StringAssert.StartsWith(App.ShellLinkContinuationKey(first), "shell:");
    }

    [TestMethod]
    public void ShellLinkContinuationKeyDistinguishesDifferentLinks()
    {
        var timer = new ShellTimer(7, 30, 17, 0, new[] { "mon", "wed" }, true);
        var sameTimer = new ShellTimer(7, 30, 17, 0, new[] { "mon", "wed" }, true);
        var otherTimer = new ShellTimer(7, 30, 17, 0, new[] { "tue" }, true);

        var link = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.SetChargeTimer,
            Vin: "YV1TEST", Percent: 80, Timer: timer);
        var duplicate = new ShellDeepLink(
            ShellDeepLinkAction.Command, CommandDeepLinkCommand.SetChargeTimer,
            Vin: "YV1TEST", Percent: 80, Timer: sameTimer);

        Assert.AreEqual(
            App.ShellLinkContinuationKey(link),
            App.ShellLinkContinuationKey(duplicate),
            "Links whose timer weekdays merely wrap equal values still coalesce.");
        Assert.AreNotEqual(
            App.ShellLinkContinuationKey(link),
            App.ShellLinkContinuationKey(link with { Timer = otherTimer }));
        Assert.AreNotEqual(
            App.ShellLinkContinuationKey(link),
            App.ShellLinkContinuationKey(link with { Vin = "OTHER" }));
        Assert.AreNotEqual(
            App.ShellLinkContinuationKey(link),
            App.ShellLinkContinuationKey(link with { Percent = 90 }));
        Assert.AreNotEqual(
            App.ShellLinkContinuationKey(link),
            App.ShellLinkContinuationKey(new ShellDeepLink(ShellDeepLinkAction.Refresh)));
    }

    private static string Slice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Missing source marker: {startMarker}");
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"Missing source marker: {endMarker}");
        return source[start..end];
    }

    private static string ReadSource(params string[] parts)
    {
        var path = Path.Combine([RepositoryRoot(), .. parts]);
        Assert.IsTrue(File.Exists(path), $"Expected source file at {path}.");
        return File.ReadAllText(path);
    }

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
