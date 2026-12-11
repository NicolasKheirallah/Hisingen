using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Fix agent 83 wiring: the App-side construction sites pass agent 82's optional diagnostic
/// callbacks to StartupLog at their stage, and the Persistence layers only forward the
/// callback they were given (never a StartupLog reference). The planner host and the
/// coordinator's lifecycle have no seam reachable from a test (private host/lifecycle
/// instances), so those two sites are pinned by source assertion like the other
/// app-layer sites; the Domain hook semantics themselves are covered by
/// ChargingPlannerDiagnosticCallbackTests and the socket forwarding by
/// DiagnosticCallbackTests.
/// </summary>
[TestClass]
public sealed class DiagnosticCallbackWiringTests
{
    [TestMethod]
    public void PlannerHostReportsAFaultedPassToStartupLog()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "App.PlannerController.cs");
        var host = Slice(
            source,
            "private sealed class AppChargingPlannerHost",
            "public void Publish(PlannerNotice notice)");

        StringAssert.Contains(host, "AppChargingPlannerHost(App app) : IChargingPlannerHost");
        StringAssert.Contains(source, "public void ReportDiagnostic(Exception exception)");
        StringAssert.Contains(source,
            "StartupLog.Write(\"planner-pass\", exception);");
    }

    [TestMethod]
    public void RefreshSchedulerIsConstructedWithTheScheduledRefreshStage()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "App.Refresh.cs");
        var construction = Slice(source, "private void StartRefreshSchedule()", "private void OnNetworkAvailabilityChanged");

        StringAssert.Contains(construction, "new RefreshScheduler(");
        StringAssert.Contains(construction,
            "report: exception => StartupLog.Write(\"scheduled-refresh\", exception));");
    }

    [TestMethod]
    public void HomeAssistantSocketReportFlowsFromCompositionThroughTheTransport()
    {
        var composition = ReadSource("Windows", "src", "Hisingen.App", "App.Composition.cs");
        var construction = Slice(
            composition,
            "homeAssistantSession = new HomeAssistantSessionHost(",
            "RestoreDirectChargers();");
        StringAssert.Contains(construction, "new HomeAssistantHttpTransport(");
        StringAssert.Contains(construction,
            "report: exception => StartupLog.Write(\"home-assistant-socket\", exception)));");

        var transport = ReadSource(
            "Windows", "src", "Hisingen.Persistence", "Energy", "HomeAssistantHttpTransport.cs");
        StringAssert.Contains(transport,
            "return new HomeAssistantWebSocket(url, token, report: report);");
        Assert.IsFalse(transport.Contains("StartupLog", StringComparison.Ordinal),
            "Persistence must forward the caller's callback, never reference the App logger.");
    }

    [TestMethod]
    public void SettingsCredentialStoreReportsAtTheCredentialStoreStage()
    {
        var source = ReadSource(
            "Windows", "src", "Hisingen.App", "Views", "Settings", "HomeChargingSection.cs");
        var construction = Slice(
            source,
            "private DpapiCredentialStore? CredentialStore()",
            "private async Task<bool> ConfirmDirectDisconnectAsync()");

        StringAssert.Contains(construction, "new DpapiCredentialStore(directory,");
        StringAssert.Contains(construction,
            "report: exception => StartupLog.Write(\"credential-store\", exception));");
    }

    [TestMethod]
    public void SignInReportFlowsFromCompositionThroughTheCoordinatorToTheLifecycleFactory()
    {
        var composition = ReadSource("Windows", "src", "Hisingen.App", "App.Composition.cs");
        var construction = Slice(
            composition,
            "signIn = new SignInCoordinator(",
            "// Interactive Polestar sign-in");
        StringAssert.Contains(construction,
            "report: exception => StartupLog.Write(\"signin-token-lifecycle\", exception));");

        var coordinator = ReadSource(
            "Windows", "src", "Hisingen.Persistence", "Auth", "SignInCoordinator.cs");
        StringAssert.Contains(coordinator, "Action<Exception>? report = null");
        var factoryCall = Slice(
            coordinator,
            "lifecycle = TokenLifecycle.ForProtectedStore(",
            "lifecycles[key] = lifecycle;");
        StringAssert.Contains(factoryCall, "report: report");
        Assert.IsFalse(coordinator.Contains("StartupLog", StringComparison.Ordinal),
            "Persistence must forward the caller's callback, never reference the App logger.");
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
        var roots = new System.Collections.Generic.List<string?>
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
