using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class AppBugFixTests
{
    // BUG-29: a command line forwarded from a second launch is split the way Windows splits argv,
    // so quoted values, escaped quotes and literal backslashes reach the CLI unchanged.
    [TestMethod]
    public void ForwardedArgumentLineSplitsQuotedValuesLikeWindowsArgv()
    {
        var tokens = CliArgumentLine.Split(@"cli send --name ""Front door"" C:\tmp\x ""a\""b""");

        CollectionAssert.AreEqual(
            new[] { "cli", "send", "--name", "Front door", @"C:\tmp\x", "a\"b" },
            tokens);
    }

    [TestMethod]
    public void EmptyForwardedArgumentLineYieldsNoTokens()
    {
        Assert.AreEqual(0, CliArgumentLine.Split("   ").Length);
        Assert.AreEqual(0, CliArgumentLine.Split(string.Empty).Length);
        Assert.AreEqual(0, CliArgumentLine.Split(null).Length);
    }

    [TestMethod]
    public void EmptyQuotedTokenIsKept()
    {
        CollectionAssert.AreEqual(new[] { "send", string.Empty }, CliArgumentLine.Split(@"send """""));
    }

    // BUG-29: only a `cli` or `send` token routes a launch through the CLI path.
    [TestMethod]
    public void InvocationDetectionMatchesCliOrSendTokensOnly()
    {
        Assert.IsTrue(CliInvocation.IsCliInvocation(["cli", "lock"]));
        Assert.IsTrue(CliInvocation.IsCliInvocation(["SEND", "x"]));
        Assert.IsFalse(CliInvocation.IsCliInvocation(["--minimized"]));
        Assert.IsFalse(CliInvocation.IsCliInvocation([]));
    }

    [TestMethod]
    public void ForwardedInvocationDropsTheExecutablePrefix()
    {
        CollectionAssert.AreEqual(
            new[] { "cli", "send", "start-climate", "--confirm" },
            CliInvocation.FromForwardedArguments(
                [@"C:\Program Files\Hisingen\Hisingen.App.exe", "cli", "send", "start-climate", "--confirm"]));
    }

    [TestMethod]
    public void ForwardedNonCliInvocationYieldsNoCommand()
    {
        Assert.IsEmpty(CliInvocation.FromForwardedArguments(
            [@"C:\Program Files\Hisingen\Hisingen.App.exe", "--minimized"]));
    }

    // BUG-29: the running instance returns the exit code and text to the waiting second launch.
    [TestMethod]
    public void ReplyRoundTripsExitCodeAndText()
    {
        var reply = new CliReply(3, "out line\n", "err line\n");

        var decoded = CliReply.Decode(reply.Encode());

        Assert.IsNotNull(decoded);
        Assert.AreEqual(3, decoded.ExitCode);
        Assert.AreEqual("out line\n", decoded.Stdout);
        Assert.AreEqual("err line\n", decoded.Stderr);
    }

    [TestMethod]
    public void MalformedOrOutOfRangeReplyIsRejected()
    {
        Assert.IsNull(CliReply.Decode(string.Empty));
        Assert.IsNull(CliReply.Decode(null));
        Assert.IsNull(CliReply.Decode("not json"));
        Assert.IsNull(CliReply.Decode("{\"exitCode\":42,\"stdout\":\"\",\"stderr\":\"\"}"));
        Assert.IsNull(CliReply.Decode("{\"exitCode\":0,\"stdout\":null,\"stderr\":\"\"}"));
    }

    [TestMethod]
    public void VolvoRemoteAuthorizationPublishesProtocolHandoffBeforeOpeningTheBrowser()
    {
        var authorization = Slice(
            AppSource("MainWindow.RemoteAuthorization.cs"),
            "private async Task<SettingsActionResult> AuthorizeVolvoCommandsAsync",
            "private void OnSessionExpired");
        var activation = Slice(
            AppSource("MainWindow.SignIn.cs"),
            "internal async Task<bool> HandleProtocolActivationAsync",
            "private async Task<bool> CompleteSignInAsync");

        var create = authorization.IndexOf(
            "new TaskCompletionSource<Uri?>", StringComparison.Ordinal);
        var publish = authorization.IndexOf(
            "remoteProtocolCallback = protocol;", StringComparison.Ordinal);
        var begin = authorization.IndexOf(
            "host.BeginCommandsAsync", StringComparison.Ordinal);
        var open = authorization.IndexOf(
            "uriLauncher.Open(url)", StringComparison.Ordinal);
        var completedCallback = authorization.IndexOf(
            "!opened && !protocol.Task.IsCompleted", StringComparison.Ordinal);
        var accept = activation.IndexOf(
            "pending.TrySetResult(callback)", StringComparison.Ordinal);
        var stateMatch = activation.IndexOf(
            "MatchesPendingCallback(callback)", StringComparison.Ordinal);
        var fallback = activation.IndexOf(
            "CompleteSignInAsync(callback)", accept, StringComparison.Ordinal);

        Assert.IsTrue(create >= 0, "The handoff must be created.");
        Assert.IsTrue(begin >= 0, "The sign-in must be started.");
        Assert.IsTrue(open >= 0, "The authorization URL must be opened.");
        Assert.IsTrue(create > begin,
            "Pending provider state must exist before a callback handoff is created.");
        Assert.IsTrue(publish > create, "The created handoff must be published.");
        Assert.IsTrue(completedCallback > open,
            "A callback completed during launch must still reach the dialog flow.");
        Assert.IsTrue(publish < open,
            "A protocol callback must be routable before the browser is opened.");
        Assert.IsTrue(accept >= 0,
            "Protocol activation must directly complete the published handoff.");
        Assert.IsTrue(stateMatch >= 0 && stateMatch < accept,
            "Protocol activation must reject a callback before completing a state-unmatched handoff.");
        Assert.IsTrue(fallback > accept,
            "The direct handoff path must run before the ordinary sign-in fallback.");
    }

    [TestMethod]
    public void StartupLogUsesTheCompleteDiagnosticParserForAuthorizationAliases()
    {
        var themeService = AppSource(Path.Combine("Platform", "ThemeService.cs"));
        StringAssert.Contains(
            themeService,
            "internal static string Sanitize(string? message)");
        StringAssert.Contains(
            themeService,
            "DiagnosticRedaction.SingleLine(message)");

        foreach (var alias in new[]
        {
            "authorizationCode",
            "authorization_code",
            "authorization-code"
        })
        {
            var secret = "credential-" + alias + "-abcdefghijklmnopqrstuvwxyz";
            var fixture =
                "{\"" + alias + "\":\"say \\\"" + secret + "\\\" then stop\",\"owner\":\"visible\"}";
            var redacted = DiagnosticRedaction.SingleLine(fixture);

            Assert.IsFalse(redacted.Contains(secret, StringComparison.Ordinal), alias);
            Assert.IsFalse(redacted.Contains("then stop", StringComparison.Ordinal), alias);
            StringAssert.Contains(redacted, "\"" + alias + "\":\"[redacted]\"");
            StringAssert.Contains(redacted, "\"owner\":\"visible\"");
        }
    }

    private static string Slice(string source, string start, string end)
    {
        var first = source.IndexOf(start, StringComparison.Ordinal);
        var last = source.IndexOf(end, first, StringComparison.Ordinal);
        Assert.IsTrue(first >= 0, $"Missing source marker: {start}");
        Assert.IsTrue(last > first, $"Missing source marker: {end}");
        return source[first..last];
    }

    private static string AppSource(string relativePath)
    {
        if (Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT") is { Length: > 0 } root)
        {
            var rooted = Path.Combine(root, "Windows", "src", "Hisingen.App", relativePath);
            if (File.Exists(rooted))
            {
                return File.ReadAllText(rooted);
            }
        }

        var roots = new List<string?>
        {
            Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"),
            AppContext.BaseDirectory
        };
        foreach (var searchRoot in roots.Where(candidate => !string.IsNullOrWhiteSpace(candidate)))
        {
            for (var directory = new DirectoryInfo(searchRoot!);
                 directory is not null;
                 directory = directory.Parent)
            {
                var candidate = Path.Combine(
                    directory.FullName, "Windows", "src", "Hisingen.App", relativePath);
                if (File.Exists(candidate))
                {
                    return File.ReadAllText(candidate);
                }
            }
        }

        Assert.Fail("Could not locate Windows/src/Hisingen.App/" + relativePath);
        return string.Empty;
    }
}
