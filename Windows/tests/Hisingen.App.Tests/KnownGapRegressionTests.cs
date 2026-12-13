using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Trips;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>Account health, weather retry, Volvo refusals, tray scale, Settings focus, the Now
/// page's repeated wording and the vehicle image note.</summary>
[TestClass]
public sealed class KnownGapRegressionTests
{
    [TestMethod]
    public void AWriteGrantThatOutlivedTheReadGrantDoesNotReadAsConnected()
    {
        Assert.AreEqual(SettingsAccountHealthState.SignInRequired,
            App.AccountHealthOf(hasRead: false, hasWrite: true, registered: true));
        Assert.AreEqual(SettingsAccountHealthState.SignInRequired,
            App.AccountHealthOf(hasRead: false, hasWrite: false, registered: true));
        Assert.AreEqual(SettingsAccountHealthState.Connected,
            App.AccountHealthOf(hasRead: true, hasWrite: true, registered: true));
        Assert.AreEqual(SettingsAccountHealthState.ReadOnly,
            App.AccountHealthOf(hasRead: true, hasWrite: false, registered: true));
        Assert.AreEqual(SettingsAccountHealthState.Unavailable,
            App.AccountHealthOf(hasRead: true, hasWrite: true, registered: false));
        StringAssert.Contains(Source("App.Accounts.cs"), "Settings.Account.HealthReadExpiredDetail");
    }

    [TestMethod]
    public void AFailedForecastWaitsBeforeItIsAskedAgain()
    {
        var now = new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        var retryAt = now + EnergyFreshness.FailureRetry;

        Assert.IsTrue(App.WeatherBacksOff(retryAt, now));
        Assert.IsTrue(App.WeatherBacksOff(retryAt, retryAt.AddSeconds(-1)));
        Assert.IsFalse(App.WeatherBacksOff(retryAt, retryAt));
        Assert.IsFalse(App.WeatherBacksOff(default, now));
        Assert.IsFalse(App.WeatherBacksOff(retryAt, now.AddDays(-1)), "A clock set back must not stall reads.");

        var source = Source("App.NowWeather.cs");
        var refresh = Between(source,
            "private async Task RefreshNowWeatherAsync",
            "private string? NowWeatherCondition");
        Assert.IsTrue(refresh.IndexOf("WeatherBacksOff(weatherRetryAt", StringComparison.Ordinal)
            < refresh.IndexOf("NowWeatherHttp.GetAsync", StringComparison.Ordinal));
        Assert.AreEqual(3, refresh.Split("weatherRetryAt = DateTimeOffset.UtcNow").Length - 1,
            "A refused, unreadable and unreachable forecast each set the retry time.");
    }

    [TestMethod]
    public void OnlyARefusedVolvoDiscoveryGetsThePortalAdvice()
    {
        const string volvo = ProviderRegistry.VolvoProviderName;
        Assert.AreEqual(401, App.VolvoRefusalStatus(new VolvoDiscoveryException(401, "x"), volvo));
        Assert.AreEqual(403, App.VolvoRefusalStatus(new VolvoDiscoveryException(403, "x"), null));
        Assert.IsNull(App.VolvoRefusalStatus(new VolvoDiscoveryException(500, "x"), volvo));
        Assert.IsNull(App.VolvoRefusalStatus(new VolvoDiscoveryException(403, "x"), "polestar"));
        Assert.IsNull(App.VolvoRefusalStatus(new InvalidOperationException(), volvo));
        Assert.IsNull(App.VolvoRefusalStatus(null, volvo));
    }

    [TestMethod]
    public void AFailedVolvoRestoreIsNotReportedOverASelectedPolestarCar()
    {
        var polestar = new ConnectedAccount("polestar", "default");
        var volvo = new ConnectedAccount("volvo", "default");
        var selected = new TripHistoryScope("polestar", "default", "YSMYKEAE7NB000000");

        var working = App.RestoreOutcomeToPresent(
            Restored((volvo, AccountConnection.Unavailable), (polestar, AccountConnection.Connected)), selected);
        Assert.AreEqual(AccountConnection.Connected, working!.Value.Result);

        Assert.IsNull(App.RestoreOutcomeToPresent(Restored((volvo, AccountConnection.Unavailable)), selected));

        var own = App.RestoreOutcomeToPresent(
            Restored((volvo, AccountConnection.Unavailable), (polestar, AccountConnection.SignInRequired)),
            selected);
        Assert.AreEqual(polestar, own!.Value.Account);

        var alone = App.RestoreOutcomeToPresent(Restored((volvo, AccountConnection.Unavailable)), null);
        Assert.AreEqual(volvo, alone!.Value.Account);
        Assert.IsNull(App.RestoreOutcomeToPresent(Restored(), null));
    }

    private static (ConnectedAccount Account, AccountConnection Result)[] Restored(
        params (ConnectedAccount Account, AccountConnection Result)[] entries) => entries;

    [TestMethod]
    public void ScaleChangesReloadTheTrayIcons()
    {
        Assert.IsTrue(TrayIcon.MayChangeDpi(0x02E0, 0));
        Assert.IsTrue(TrayIcon.MayChangeDpi(0x007E, 0));
        Assert.IsTrue(TrayIcon.MayChangeDpi(0x001A, 0x002F));
        Assert.IsFalse(TrayIcon.MayChangeDpi(0x001A, 0));
        Assert.IsFalse(TrayIcon.MayChangeDpi(0x0111, 0));

        var source = Source("Platform", "TrayIcon.cs");
        var apply = Between(source,
            "private void ApplyTaskbarDpi()",
            "private static bool IsThemeChange");
        StringAssert.Contains(apply, "tintedCache.HandlesAndClear()");
        StringAssert.Contains(apply, "glyphIcons.Clear();");
        Assert.IsTrue(apply.IndexOf("Native.NotifyIcon(ModifyIcon", StringComparison.Ordinal)
            < apply.IndexOf("DestroyIconLogged(handle", StringComparison.Ordinal),
            "The shell must get the new icon before the old handles are destroyed.");
    }

    [TestMethod]
    public void ARebuiltDiagnosticsSectionFindsTheFocusedControlAgain()
    {
        (Type, string)[] controls =
        [
            (typeof(string), "Filter log"), (typeof(int), "Clear log"),
            (typeof(int), "Export"), (typeof(int), "Export")
        ];
        Assert.AreEqual(1, SettingsPage.FindFocusMatch(controls, typeof(int), "Clear log", 0));
        Assert.AreEqual(3, SettingsPage.FindFocusMatch(controls, typeof(int), "Export", 1));
        Assert.AreEqual(-1, SettingsPage.FindFocusMatch(controls, typeof(string), "Clear log", 0));

        var source = Source("Views", "SettingsPage.xaml.cs");
        var setter = Between(source,
            "public DiagnosticsSnapshot? DiagnosticsSnapshot",
            "public Func<IReadOnlyList<HotkeyApplyResult>>? ApplyHotkeys");
        Assert.IsTrue(setter.IndexOf("CaptureFocus(content)", StringComparison.Ordinal)
            < setter.IndexOf("content.Child =", StringComparison.Ordinal));
        Assert.IsTrue(setter.IndexOf("content.Child =", StringComparison.Ordinal)
            < setter.IndexOf("RestoreFocus(content", StringComparison.Ordinal));
    }

    [TestMethod]
    public void TheNowPageSaysAStaleReadingOnce()
    {
        Assert.IsFalse(NowPage.ShowsStatusLine("cached"));
        Assert.IsFalse(NowPage.ShowsStatusLine("stale"));
        Assert.IsFalse(NowPage.ShowsStatusLine("reported"));
        Assert.IsTrue(NowPage.ShowsStatusLine("offline"));
        Assert.IsTrue(NowPage.ShowsStatusLine("partial"));

        var stale = new NowVehicleSnapshot(
            new NowPlacementContext(new NowVehicleContext(true, VehiclePowertrain.BatteryElectric), default),
            EnabledFeatures: new HashSet<NowFeatureFlag>(),
            Capabilities: new HashSet<NowCapability>(),
            ChosenControls: NowQuickControls.All,
            IsCached: true);
        Assert.IsTrue(NowPage.StatesStaleness(stale));
        Assert.IsFalse(NowPage.StatesStaleness(stale with { IsCached = false }));
        Assert.IsFalse(NowPage.StatesStaleness(stale with { Layout = new List<TabItemId>() }),
            "Without the hero there is no freshness line, so the shell notice stays.");

        Assert.IsFalse(Source("Views", "NowChargingCard.xaml.cs").Contains("NowChargingLastKnown"));
        StringAssert.Contains(Source("MainWindow.Presentation.cs"), "NowPage.StatesStaleness(snapshot.Now)");
    }

    [TestMethod]
    public void ARefusedCommandShowsAShortOutcomeOnItsCard()
    {
        Assert.AreEqual(MainWindow.CardOutcome.NotSent,
            MainWindow.CardOutcomeOf(CommandStatus.DeniedCapability, null));
        Assert.AreEqual(MainWindow.CardOutcome.NotSent,
            MainWindow.CardOutcomeOf(CommandStatus.TransportFailed, "command_transport_unavailable"));
        Assert.AreEqual(MainWindow.CardOutcome.NotAccepted,
            MainWindow.CardOutcomeOf(CommandStatus.TransportFailed, "rejected:no"));
        Assert.IsNull(MainWindow.CardOutcomeOf(CommandStatus.UnknownOutcome, null),
            "The warning not to resend stays on the card.");
        Assert.IsNull(MainWindow.CardOutcomeOf(CommandStatus.Delivered, null));
    }

    [TestMethod]
    public void AVolvoCarIsNotToldAboutPolestarStudioImages()
    {
        var volvo = SettingsPanelBuilder.VehicleImageNoteSource(ProviderRegistry.VolvoProviderName);
        Assert.AreEqual("Settings.VehicleImage.NoteVolvo", volvo.Key);
        Assert.IsFalse(volvo.Fallback.Contains("Polestar studio images"));
        Assert.AreEqual("Settings.VehicleImage.Note",
            SettingsPanelBuilder.VehicleImageNoteSource("polestar").Key);
    }

    private static string Between(string source, string from, string to) =>
        source[source.IndexOf(from, StringComparison.Ordinal)..source.IndexOf(to, StringComparison.Ordinal)];

    private static string Source(params string[] parts)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                var path = Path.Combine([directory.FullName, "Windows", "src", "Hisingen.App", .. parts]);
                if (File.Exists(path))
                {
                    return File.ReadAllText(path).Replace("\r\n", "\n");
                }
            }
        }

        throw new FileNotFoundException(string.Join('/', parts));
    }
}

[TestClass]
public sealed class ScorerFindingRegressionTests
{
    [TestMethod]
    [DataRow(ClockCycle.TwelveHour, "h:mm tt")]
    [DataRow(ClockCycle.TwentyFourHour, "HH:mm")]
    public void ChartReadoutUsesTheReadersHourCycle(ClockCycle clock, string pattern)
    {
        var previous = HistoryChartRendering.DisplayClock;
        var zone = HistoryChartRendering.DisplayZone;
        try
        {
            HistoryChartRendering.DisplayClock = clock;
            HistoryChartRendering.DisplayZone = TimeZoneInfo.Utc;
            var at = new DateTimeOffset(2026, 12, 12, 17, 5, 0, TimeSpan.Zero);
            StringAssert.EndsWith(HistoryChartRendering.ReadoutTime(at), at.ToString(pattern));
        }
        finally
        {
            HistoryChartRendering.DisplayClock = previous;
            HistoryChartRendering.DisplayZone = zone;
        }
    }
}
