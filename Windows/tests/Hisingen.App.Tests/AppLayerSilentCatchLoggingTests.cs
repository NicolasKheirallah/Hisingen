using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Hisingen.App.Platform;
using Hisingen.Domain;
using Hisingen.Persistence.Energy;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 81 (agent 78 audit P1 items 3-6): every app-layer silent catch that falls back
/// now logs the exception object once at its stage before the fallback, with the fallback
/// itself unchanged. The Tibber live consume is pinned through its seam and StartupLog sink;
/// the private Http/COM/UI sites are pinned by source assertions on the log-before-fallback
/// order. Expected cancellations stay at INFO (type only) or silent, never at fault level.
/// </summary>
[TestClass]
public sealed class AppLayerSilentCatchLoggingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task TibberLiveConsumeFaultLogsEnergyPricesAndReturnsNull()
    {
        var lines = new List<string>();
        var previousSink = StartupLog.Sink;
        var previousInfoSink = StartupLog.InfoSink;
        StartupLog.Sink = lines.Add;
        StartupLog.InfoSink = lines.Add;
        try
        {
            var measurement = await App.ConsumeTibberLiveMeasurementAsync(
                new App.TibberLiveStreamCache(), "home-1", "fixture-token",
                (_, _) => throw new IOException("fixture offline"),
                connector: null, () => Now, default);

            Assert.IsNull(measurement, "The fault fallback stays absent, exactly as before.");
        }
        finally
        {
            StartupLog.Sink = previousSink;
            StartupLog.InfoSink = previousInfoSink;
        }

        Assert.AreEqual(1, lines.Count, string.Join(" | ", lines));
        StringAssert.Contains(lines[0], "energy-prices");
        StringAssert.Contains(lines[0], "IOException");
        StringAssert.Contains(lines[0], "fixture offline");
        Assert.IsFalse(lines[0].Contains("fixture-token", StringComparison.Ordinal),
            "The token must never reach the log line: " + lines[0]);
    }

    [TestMethod]
    public async Task TibberLiveConsumeCancellationStaysSilentAndReturnsNull()
    {
        var lines = new List<string>();
        var previousSink = StartupLog.Sink;
        var previousInfoSink = StartupLog.InfoSink;
        StartupLog.Sink = lines.Add;
        StartupLog.InfoSink = lines.Add;
        try
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            var fetches = 0;
            var measurement = await App.ConsumeTibberLiveMeasurementAsync(
                new App.TibberLiveStreamCache(), "home-1", "fixture-token",
                (_, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    fetches++;
                    return Task.FromResult(new TibberLiveStream(true, null));
                },
                connector: null, () => Now, cancellation.Token);

            Assert.IsNull(measurement);
            Assert.AreEqual(0, fetches);
        }
        finally
        {
            StartupLog.Sink = previousSink;
            StartupLog.InfoSink = previousInfoSink;
        }

        Assert.AreEqual(0, lines.Count,
            "Expected cancellation is not a fault line: " + string.Join(" | ", lines));
    }

    [TestMethod]
    public void HomeChargerRestoreAndRefreshLogBeforeTheirFallbacks()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "App.NowHomeCharging.cs");

        var restore = Slice(
            source,
            "private async Task RestoreHomeAssistantAsync()",
            "private async Task RefreshHomeChargerAsync");
        StringAssert.Contains(restore, "catch (HomeAssistantException exception)");
        StringAssert.Contains(restore, "StartupLog.Write(\"home-charger-restore\", exception);");
        StringAssert.Contains(restore, "Enqueue(PresentSettingsChange);");

        var refresh = Slice(
            source,
            "private async Task RefreshHomeChargerAsync",
            "private async Task ImportDirectChargerSessionsAsync");
        // Inner linked-timeout cancellation: INFO with the type only, never a fault Write.
        StringAssert.Contains(refresh,
            "StartupLog.Info(\"home-charger-refresh\", exception.GetType().Name);");
        // Home Assistant / plan faults and every other fault share the fault stage.
        Assert.AreEqual(2, CountOccurrences(refresh,
            "StartupLog.Write(\"home-charger-refresh\", exception);"),
            "The HA/plan catch and the generic catch both log at home-charger-refresh.");
        StringAssert.Contains(refresh, "await RefreshEnergyAuxiliaryAsync(scope, token)");
    }

    [TestMethod]
    public void HomeChargingPlanEditorLogsOpenAndActionFaultsBeforeStatusFallbacks()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "App.NowHomeCharging.cs");
        var editor = Slice(
            source,
            "private async Task ShowHomeChargingPlanEditorAsync",
            "private static HomePlanTargetKind? SelectedPlanTargetKind");

        StringAssert.Contains(editor, "StartupLog.Write(\"home-charging-plan-open\", exception);");
        Assert.IsTrue(
            CountOccurrences(editor, "StartupLog.Write(\"home-charging-plan-open\", exception);") >= 2,
            "Both the plan-specific and generic catches log at home-charging-plan-open.");

        // Adjacent P2 status-text sites in the same method: the plan-action failure text and
        // the timeout text stay exactly as shown, now with a log behind them.
        StringAssert.Contains(editor, "StartupLog.Write(\"home-charging-plan-action\", exception);");
        StringAssert.Contains(editor,
            "StartupLog.Info(\"home-charging-plan-action\", exception.GetType().Name);");
        StringAssert.Contains(editor, "status.Text = PlanFailureText(exception);");
        AssertOrderAfter(editor, "catch (HomeChargingPlanException exception)",
            "StartupLog.Write(\"home-charging-plan-action\", exception);",
            "status.Text = PlanFailureText(exception);");
    }

    [TestMethod]
    public void PlannerAndWeatherFaultsLogBeforeReturningEmpty()
    {
        var planner = ReadSource("Windows", "src", "Hisingen.App", "App.NowPlanner.cs");
        var spotDay = Slice(
            planner,
            "private static async Task<IReadOnlyList<PlannerPriceSlot>> ReadSpotDayAsync(",
            "private PlanFigures ApplyPlanContext");
        AssertOrderAfter(spotDay, "catch (Exception exception) when (!token.IsCancellationRequested",
            "Platform.StartupLog.Write(\"planner-prices\", exception);",
            "return [];");

        var weather = ReadSource("Windows", "src", "Hisingen.App", "App.NowWeather.cs");
        var refresh = Slice(
            weather,
            "private async Task RefreshNowWeatherAsync",
            "private string? NowWeatherCondition");
        StringAssert.Contains(refresh, "StartupLog.Write(\"vehicle-weather\", exception);");

        var airQuality = Slice(
            weather,
            "private static async Task<(int? Index, DateTimeOffset? ObservedAt, bool European)> AirQualityOfAsync(",
            "private static IReadOnlyList<HourlyWeather> HourlyOf");
        AssertOrderAfter(airQuality, "catch (Exception exception) when (!token.IsCancellationRequested",
            "StartupLog.Write(\"vehicle-weather\", exception);",
            "return (null, null, false);");
    }

    [TestMethod]
    public void NotificationShowAndRetryLogBeforeTheirFallbacks()
    {
        var source = ReadSource(
            "Windows", "src", "Hisingen.App", "Platform", "NativeNotificationPublisher.cs");

        var post = Slice(
            source,
            "private PublishDecision Post(",
            "internal static void PruneConfirmedActivations(");
        AssertOrderAfter(post, "catch (COMException exception)",
            "StartupLog.Write(\"notification-show\", exception);",
            "confirmedActivations.TryRemove(tag, out _);");
        StringAssert.Contains(post, "Status = ActivationStatus.Suppressed");

        var retry = Slice(
            source,
            "private void RetryDeferred()",
            "private void OnNotificationInvoked");
        AssertOrderAfter(retry, "catch (Exception exception)",
            "StartupLog.Write(\"notification-retry\", exception);",
            "deferred.Clear();");
    }

    [TestMethod]
    public void EnergyProviderFaultsLogBeforeFailAndNullFallbacks()
    {
        var source = ReadSource("Windows", "src", "Hisingen.App", "App.EnergyProviders.cs");

        var handler = Slice(
            source,
            "private async Task<SettingsActionResult> HandleEnergyProvider",
            "private async Task RestoreTibberAsync");
        AssertOrderAfter(handler, "catch (Exception exception) when (exception is PriceProviderException",
            "StartupLog.Write(\"energy-prices\", exception);",
            "return SettingsActionResult.Fail(");

        var perific = Slice(
            source,
            "private async Task<PerificPriceSummary?> PerificDaySummaryAsync(",
            "private string PerificReadingStatus");
        // Non-cancellation faults log once here; a cancelled token is logged once by the
        // caller's provider Fail above, so it stays silent in this method.
        StringAssert.Contains(perific, "if (exception is not OperationCanceledException)");
        AssertOrderAfter(perific, "catch (Exception exception) when (exception is PriceProviderException",
            "StartupLog.Write(\"energy-prices\", exception);",
            "return null;");
    }

    private static void AssertOrderAfter(string slice, string anchor, string first, string second)
    {
        var anchorAt = slice.IndexOf(anchor, StringComparison.Ordinal);
        Assert.IsTrue(anchorAt >= 0, $"Missing source anchor: {anchor}");
        var firstAt = slice.IndexOf(first, anchorAt, StringComparison.Ordinal);
        var secondAt = slice.IndexOf(second, anchorAt, StringComparison.Ordinal);
        Assert.IsTrue(firstAt > anchorAt, $"Missing log call after {anchor}: {first}");
        Assert.IsTrue(secondAt > firstAt,
            $"Fallback must follow the log call: {second} after {first}");
    }

    private static int CountOccurrences(string source, string value)
    {
        var count = 0;
        var at = 0;
        while (source.IndexOf(value, at, StringComparison.Ordinal) is var found && found >= 0)
        {
            count++;
            at = found + value.Length;
        }

        return count;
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
