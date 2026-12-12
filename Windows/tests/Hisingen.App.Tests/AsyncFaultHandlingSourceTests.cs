using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Source scan that keeps fault handling from regressing: every <c>async void</c> method catches
/// and reports its own faults, every discarded task has a callee that owns a catch or goes through
/// <c>AsyncFaults.FireAndForget</c>, and an empty catch block exists only where
/// docs/windows/SILENT-CATCH-AUDIT.md records why. Comments and string literals are blanked before
/// matching, so text inside them never counts.
/// </summary>
[TestClass]
public sealed partial class AsyncFaultHandlingSourceTests
{
    private static readonly string[] SourceProjects =
    [
        "Hisingen.App", "Hisingen.Domain", "Hisingen.Persistence"
    ];

    /// <summary>
    /// Empty or comment-only catch blocks per file. A new one fails the test until the audit
    /// document explains it and this table is raised; a removed one lowers the expected count.
    /// </summary>
    private static readonly Dictionary<string, int> EmptyCatchAllowlist = new(StringComparer.Ordinal)
    {
        ["Hisingen.App/App.Automation.cs"] = 1,
        ["Hisingen.App/App.CarDetails.cs"] = 1,
        ["Hisingen.App/App.EnergyProviders.cs"] = 2,
        ["Hisingen.App/App.Refresh.cs"] = 1,
        ["Hisingen.App/App.RemoteCommands.cs"] = 1,
        ["Hisingen.App/App.SettingsData.cs"] = 2,
        ["Hisingen.App/App.Updates.cs"] = 1,
        ["Hisingen.App/MainWindow.Presentation.cs"] = 2,
        ["Hisingen.App/MainWindow.SignIn.cs"] = 1,
        ["Hisingen.App/Platform/AppEntryPoint.cs"] = 1,
        ["Hisingen.App/Platform/ThemeService.cs"] = 3,
        ["Hisingen.App/Platform/UnhandledExceptionHooks.cs"] = 2,
        ["Hisingen.App/Views/Car/CarExportService.cs"] = 1,
        ["Hisingen.App/Views/Car/CarHeroImageCache.cs"] = 4,
        ["Hisingen.App/Views/CarPage.xaml.cs"] = 1,
        ["Hisingen.App/Views/History/HistoryChartRendering.cs"] = 1,
        ["Hisingen.App/Views/History/LogChartCard.cs"] = 1,
        ["Hisingen.App/Views/History/LogObservationSection.cs"] = 1,
        ["Hisingen.App/Views/History/LogSummaryCard.cs"] = 1,
        ["Hisingen.App/Views/History/SessionPowerPriceChart.cs"] = 1,
        ["Hisingen.App/Views/LogPage.Data.cs"] = 1,
        ["Hisingen.App/Views/LogPage.Details.cs"] = 1,
        ["Hisingen.App/Views/LogPage.Navigation.cs"] = 1,
        ["Hisingen.App/Views/PlanPage.xaml.cs"] = 1,
        ["Hisingen.App/Views/PolestarSignInWindow.cs"] = 1,
        ["Hisingen.App/Views/SignInBrowserWindow.xaml.cs"] = 2,
        ["Hisingen.Domain/ChargingPlannerController.cs"] = 1,
        ["Hisingen.Domain/GridTariff.cs"] = 2,
        ["Hisingen.Domain/NowPresentation.cs"] = 2,
        ["Hisingen.Persistence/Auth/AccountSessions.cs"] = 1,
        ["Hisingen.Persistence/Commands/CommandAuthority.cs"] = 1,
        ["Hisingen.Persistence/Diagnostics/DiagnosticExporter.cs"] = 2,
        ["Hisingen.Persistence/Diagnostics/FileLog.cs"] = 2,
        ["Hisingen.Persistence/Energy/DirectChargerSession.cs"] = 1,
        ["Hisingen.Persistence/Energy/EnergyPriceCache.cs"] = 2,
        ["Hisingen.Persistence/Energy/EntsoeDayAheadClient.cs"] = 1,
        ["Hisingen.Persistence/Energy/HomeAssistantClient.cs"] = 2,
        ["Hisingen.Persistence/Energy/HomeAssistantSessionHost.cs"] = 1,
        ["Hisingen.Persistence/Energy/HomeAssistantWebSocket.cs"] = 6,
        ["Hisingen.Persistence/Energy/PerificPriceClient.cs"] = 1,
        ["Hisingen.Persistence/Energy/TibberPriceClient.cs"] = 1,
        ["Hisingen.Persistence/Export/LocalDataBackup.cs"] = 2,
        ["Hisingen.Persistence/Export/SettingsTransfer.cs"] = 1,
        ["Hisingen.Persistence/History/HistoryFamilyRecorder.cs"] = 5,
        ["Hisingen.Persistence/Preferences/PreferenceModel.cs"] = 1,
        ["Hisingen.Persistence/Providers/PolestarCommandClient.cs"] = 1,
        ["Hisingen.Persistence/Providers/PolestarHttpTransport.cs"] = 4,
        ["Hisingen.Persistence/Providers/PolestarImageClient.cs"] = 1,
        ["Hisingen.Persistence/Providers/PolestarNowClient.cs"] = 2,
        ["Hisingen.Persistence/Providers/PolestarProvider.cs"] = 3,
        ["Hisingen.Persistence/Providers/VolvoProvider.cs"] = 4,
        ["Hisingen.Persistence/Refresh/KeepAwakeController.cs"] = 1,
        ["Hisingen.Persistence/Refresh/RefreshScheduler.cs"] = 1,
        ["Hisingen.Persistence/Refresh/VehicleRefreshCoordinator.cs"] = 1,
        ["Hisingen.Persistence/Refresh/VehicleSessionHost.cs"] = 1,
        ["Hisingen.Persistence/Refresh/VolvoProviderAdapter.cs"] = 1,
        ["Hisingen.Persistence/Security/OAuthCallbackAuthority.cs"] = 1,
        ["Hisingen.Persistence/Security/ProtectedCredentialStore.cs"] = 2,
        ["Hisingen.Persistence/Security/TokenLifecycle.cs"] = 2,
        ["Hisingen.Persistence/Storage/DatabaseGuard.cs"] = 2,
    };

    /// <summary>
    /// Methods that are discarded with <c>_ = Method(...)</c> because their own body ends in a
    /// catch-all that logs. The test checks that each one still has that catch.
    /// </summary>
    private static readonly string[] SelfCatchingDiscardedCallees =
    [
        "LoadPlanChargerScheduleAsync", "RunManualRefreshAsync", "CheckForUpdateFromTrayAsync",
        "ObserveFirstSnapshotPolledAsync", "ShowAboutDialogAsync", "LoadAsync", "FireAsync",
        "EvaluateAsync", "Launch"
    ];

    /// <summary>An async void method whose single guard statement precedes the whole-body try.</summary>
    private static readonly string[] GuardThenTryAsyncVoid = ["EvaluateStoredRules"];

    [TestMethod]
    public void EveryAsyncVoidMethodHasAWholeBodyCatchThatReports()
    {
        var failures = new List<string>();
        var found = 0;
        foreach (var (path, text) in ReadSources())
        {
            foreach (Match match in AsyncVoid().Matches(text))
            {
                found++;
                var name = match.Groups["name"].Value;
                var where = $"{path}:{LineOf(text, match.Index)} {name}";
                var open = IndexOfBodyStart(text, match.Index + match.Length);
                if (open < 0)
                {
                    failures.Add(where + " has an expression body; use a block with try/catch.");
                    continue;
                }

                var close = MatchClose(text, open);
                var body = text[(open + 1)..close];
                var tryAt = TryKeyword().Match(body);
                if (!tryAt.Success)
                {
                    failures.Add(where + " has no try block.");
                    continue;
                }

                var leading = body[..tryAt.Index].Trim();
                if (leading.Length > 0 && !GuardThenTryAsyncVoid.Contains(name))
                {
                    failures.Add(where + " runs code before its try block.");
                }

                var afterTry = body[tryAt.Index..];
                var tail = afterTry[(afterTry.IndexOf('{') is var brace && brace >= 0
                    ? MatchClose(afterTry, brace) + 1
                    : 0)..];
                if (!CatchAll().IsMatch(tail))
                {
                    failures.Add(where + " has no catch (Exception) after its try block.");
                }
                else if (!Reports().IsMatch(tail))
                {
                    failures.Add(where + " catches without logging through StartupLog or AsyncFaults.");
                }
            }
        }

        Assert.IsTrue(found >= 30, $"The scan found only {found} async void methods; the pattern is stale.");
        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }

    [TestMethod]
    public void DiscardedAsyncCallsAreSelfCatchingOrGoThroughTheSharedHelper()
    {
        var sources = ReadSources().ToList();
        var failures = new List<string>();
        foreach (var (path, text) in sources.Where(source => source.Path != "Hisingen.App/AsyncFaults.cs"))
        {
            foreach (Match match in DiscardedCall().Matches(text))
            {
                var callee = match.Groups["name"].Value;
                if (!SelfCatchingDiscardedCallees.Contains(callee))
                {
                    failures.Add($"{path}:{LineOf(text, match.Index)} discards {callee}; wrap it in AsyncFaults.FireAndForget.");
                }
            }
        }

        foreach (var callee in SelfCatchingDiscardedCallees)
        {
            var definition = new Regex(@"\b(?:async\s+)?Task(?:<[^>]*>)?\s+" + callee + @"\s*(?:<[^>]*>)?\(");
            var checkedDefinitions = 0;
            foreach (var (path, text) in sources)
            {
                foreach (Match match in definition.Matches(text))
                {
                    var open = IndexOfBodyStart(text, match.Index + match.Length);
                    if (open < 0)
                    {
                        continue;
                    }

                    checkedDefinitions++;
                    var body = text[open..(MatchClose(text, open) + 1)];
                    if (!CatchAll().IsMatch(body))
                    {
                        failures.Add($"{path}:{LineOf(text, match.Index)} {callee} is discarded but has no catch (Exception).");
                    }
                }
            }

            if (checkedDefinitions == 0)
            {
                failures.Add($"No definition of {callee} was found; remove it from the allowlist.");
            }
        }

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }

    [TestMethod]
    public void EmptyCatchBlocksAreOnlyThoseTheAuditDocumentRecords()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (path, text) in ReadSources())
        {
            var count = CountEmptyCatches(text);
            if (count > 0)
            {
                counts[path] = count;
            }
        }

        var problems = new List<string>();
        foreach (var (path, count) in counts)
        {
            var allowed = EmptyCatchAllowlist.GetValueOrDefault(path);
            if (count > allowed)
            {
                problems.Add($"{path} has {count} empty catch block(s), {allowed} recorded. " +
                    "Log the fault, or record the reason in docs/windows/SILENT-CATCH-AUDIT.md and raise the allowlist.");
            }
            else if (count < allowed)
            {
                problems.Add($"{path} has {count} empty catch block(s), {allowed} recorded. Lower the allowlist and the audit table.");
            }
        }

        foreach (var path in EmptyCatchAllowlist.Keys.Where(path => !counts.ContainsKey(path)))
        {
            problems.Add($"{path} is allowlisted but has no empty catch block. Remove it from the allowlist and the audit table.");
        }

        Assert.AreEqual(0, problems.Count, string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    public void TheVolvoWriteGrantParseFaultNoLongerHidesBehindAnEmptyCatch()
    {
        var text = ReadSources().Single(source => source.Path == "Hisingen.Persistence/Providers/VolvoProvider.cs").Text;
        var stored = text.IndexOf("VolvoCommandGrant>(writeRaw)", StringComparison.Ordinal);
        Assert.IsTrue(stored > 0, "The write-grant read moved; update this test.");
        var catchAt = text.IndexOf("catch (JsonException)", stored, StringComparison.Ordinal);
        Assert.IsTrue(catchAt > stored && catchAt - stored < 300);
        var block = text[catchAt..(MatchClose(text, text.IndexOf('{', catchAt)) + 1)];
        StringAssert.Contains(block, "Debug.WriteLine");
        Assert.IsFalse(block.Contains("writeRaw", StringComparison.Ordinal),
            "The stored grant text is a credential and must never reach a log line.");
    }

    private static int CountEmptyCatches(string text)
    {
        var count = 0;
        foreach (Match match in CatchKeyword().Matches(text))
        {
            var at = match.Index + match.Length;
            at = SkipSpace(text, at);
            if (at < text.Length && text[at] == '(')
            {
                at = SkipSpace(text, MatchClose(text, at) + 1);
            }

            if (string.CompareOrdinal(text, at, "when", 0, 4) == 0 && !char.IsLetterOrDigit(text[at + 4]))
            {
                at = SkipSpace(text, at + 4);
                if (at < text.Length && text[at] == '(')
                {
                    at = SkipSpace(text, MatchClose(text, at) + 1);
                }
            }

            if (at >= text.Length || text[at] != '{')
            {
                continue;
            }

            var close = MatchClose(text, at);
            if (string.IsNullOrWhiteSpace(text[(at + 1)..close]))
            {
                count++;
            }
        }

        return count;
    }

    private static int SkipSpace(string text, int at)
    {
        while (at < text.Length && char.IsWhiteSpace(text[at]))
        {
            at++;
        }

        return at;
    }

    private static int IndexOfBodyStart(string text, int from)
    {
        var depth = 1;
        var at = from;
        while (at < text.Length && depth > 0)
        {
            depth += text[at] == '(' ? 1 : text[at] == ')' ? -1 : 0;
            at++;
        }

        at = SkipSpace(text, at);
        return at < text.Length && text[at] == '{' ? at : -1;
    }

    /// <summary>The index of the bracket that closes the one at <paramref name="open"/>.</summary>
    private static int MatchClose(string text, int open)
    {
        var opener = text[open];
        var closer = opener switch { '{' => '}', '(' => ')', _ => throw new ArgumentException("Not a bracket.") };
        var depth = 0;
        for (var at = open; at < text.Length; at++)
        {
            if (text[at] == opener)
            {
                depth++;
            }
            else if (text[at] == closer && --depth == 0)
            {
                return at;
            }
        }

        throw new InvalidOperationException("Unbalanced brackets in a scanned source file.");
    }

    private static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    private static IEnumerable<(string Path, string Text)> ReadSources()
    {
        var root = RepositoryRoot();
        foreach (var project in SourceProjects)
        {
            var directory = Path.Combine(root, "Windows", "src", project);
            foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(Path.Combine(root, "Windows", "src"), file)
                    .Replace('\\', '/');
                if (relative.Contains("/obj/", StringComparison.Ordinal)
                    || relative.Contains("/bin/", StringComparison.Ordinal)
                    || relative.EndsWith(".g.cs", StringComparison.Ordinal)
                    || relative.EndsWith(".g.i.cs", StringComparison.Ordinal))
                {
                    continue;
                }

                yield return (relative, Blank(File.ReadAllText(file)));
            }
        }
    }

    /// <summary>
    /// Replaces comments and the contents of string and character literals with spaces, keeping
    /// every line break and every other offset, so brackets and keywords found afterwards are code.
    /// </summary>
    private static string Blank(string source)
    {
        var result = new StringBuilder(source.Length);
        var at = 0;
        while (at < source.Length)
        {
            var c = source[at];
            var next = at + 1 < source.Length ? source[at + 1] : '\0';
            if (c == '/' && next == '/')
            {
                while (at < source.Length && source[at] != '\n')
                {
                    result.Append(source[at] == '\r' ? '\r' : ' ');
                    at++;
                }
            }
            else if (c == '/' && next == '*')
            {
                var end = source.IndexOf("*/", at + 2, StringComparison.Ordinal);
                end = end < 0 ? source.Length : end + 2;
                for (; at < end; at++)
                {
                    result.Append(source[at] is '\n' or '\r' ? source[at] : ' ');
                }
            }
            else if (c == '"' && source.AsSpan(at).StartsWith("\"\"\"") && !(at > 0 && source[at - 1] == '@'))
            {
                var quotes = 0;
                while (at + quotes < source.Length && source[at + quotes] == '"')
                {
                    quotes++;
                }

                var end = source.IndexOf(new string('"', quotes), at + quotes, StringComparison.Ordinal);
                end = end < 0 ? source.Length : end + quotes;
                for (; at < end; at++)
                {
                    result.Append(source[at] is '\n' or '\r' ? source[at] : ' ');
                }
            }
            else if (c == '"')
            {
                var verbatim = at > 0 && (source[at - 1] == '@' || (at > 1 && source[at - 1] == '$' && source[at - 2] == '@')
                    || (at > 1 && source[at - 1] == '@' && source[at - 2] == '$'));
                result.Append(' ');
                at++;
                while (at < source.Length)
                {
                    if (verbatim && source[at] == '"' && at + 1 < source.Length && source[at + 1] == '"')
                    {
                        result.Append("  ");
                        at += 2;
                        continue;
                    }

                    if (!verbatim && source[at] == '\\' && at + 1 < source.Length)
                    {
                        result.Append("  ");
                        at += 2;
                        continue;
                    }

                    if (source[at] == '"' || (!verbatim && source[at] == '\n'))
                    {
                        break;
                    }

                    result.Append(source[at] is '\n' or '\r' ? source[at] : ' ');
                    at++;
                }

                if (at < source.Length)
                {
                    result.Append(source[at] == '\n' ? '\n' : ' ');
                    at++;
                }
            }
            else if (c == '\'' && !(at > 0 && char.IsLetterOrDigit(source[at - 1])))
            {
                var end = at + 1;
                while (end < source.Length && source[end] != '\'' && source[end] != '\n')
                {
                    end += source[end] == '\\' ? 2 : 1;
                }

                end = Math.Min(end + 1, source.Length);
                result.Append(' ', end - at);
                at = end;
            }
            else
            {
                result.Append(c);
                at++;
            }
        }

        return result.ToString();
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
                if (Directory.Exists(Path.Combine(directory.FullName, "Windows", "src", "Hisingen.App")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root not found from the test assembly.");
    }

    [GeneratedRegex(@"\basync\s+void\s+(?<name>\w+)\s*\(")]
    private static partial Regex AsyncVoid();

    [GeneratedRegex(@"\btry\b")]
    private static partial Regex TryKeyword();

    [GeneratedRegex(@"\bcatch\b")]
    private static partial Regex CatchKeyword();

    [GeneratedRegex(@"\bcatch\s*\(\s*Exception\b|\bcatch\s*\{")]
    private static partial Regex CatchAll();

    [GeneratedRegex(@"StartupLog\.(?:Write|Info)\(|AsyncFaults\.Report\(|diagnostics\??\.(?:Warning|Error)\(")]
    private static partial Regex Reports();

    [GeneratedRegex(@"(?<![\w.])_\s*=\s*(?!await\b)(?:[A-Za-z_]\w*\.)*(?<name>[A-Za-z_]\w*(?:Async|Launch))\s*\(")]
    private static partial Regex DiscardedCall();
}
