using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Updates;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel;

namespace Hisingen.App;

public sealed partial class App
{
    /// <summary>The last completed automatic check, so a restart respects the chosen interval.</summary>
    private static readonly PreferenceDescriptor<string> LastAutomaticUpdateCheck =
        new("last_automatic_update_check_v1", string.Empty,
            value => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out _)
                ? value
                : string.Empty,
            transferable: false);

    private readonly object automaticUpdateGate = new();
    private DispatcherTimer? automaticUpdateTimer;
    private WindowsPackageUpdater? automaticUpdateUpdater;
    private CancellationTokenSource? automaticUpdateCancellation;
    private DateTimeOffset? lastAutomaticUpdateCheckAt;
    // 0/1 flags touched from the UI tick and from threadpool continuations
    // (ConfigureAwait(false) below), so they are only accessed via
    // Interlocked/Volatile, never as plain bools outside automaticUpdateGate.
    private int automaticUpdateCheckRunning;
    private int automaticUpdateInstallRunning;
    private bool automaticUpdatesStarted;

    /// <summary>
    /// Starts the deferred automatic check loop. An unpackaged/unsigned build has no updater and
    /// stays a silent no-op; fixture and test launches return before a timer exists.
    /// </summary>
    private Task CheckForUpdateInBackgroundAsync(WindowsPackageUpdater updater)
    {
        StartAutomaticUpdates(updater);
        return Task.CompletedTask;
    }

    private void StartAutomaticUpdates(WindowsPackageUpdater updater)
    {
        ArgumentNullException.ThrowIfNull(updater);
        lock (automaticUpdateGate)
        {
            if (automaticUpdatesStarted)
            {
                return;
            }

            automaticUpdatesStarted = true;
            automaticUpdateUpdater = updater;
            if (!AutomaticUpdatesEnvironmentAllows() || preferences is not { } store)
            {
                return;
            }

            lastAutomaticUpdateCheckAt = ReadLastAutomaticUpdateCheck(store);
        }

        updater.ProgressChanged += OnAutomaticUpdateProgress;

        // The first tick is deferred: one minute after startup the due check runs, and every
        // minute after that consults the stored interval. A suspended machine stops ticking; the
        // first tick after resume sees the wall-clock gap and re-evaluates the interval against
        // the persisted last completed check, so sleep never triggers a second download.
        automaticUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        automaticUpdateTimer.Tick += (_, _) => AsyncFaults.FireAndForget("run-automatic-update-tick", () => RunAutomaticUpdateTickAsync());
        automaticUpdateTimer.Start();
    }

    private async Task RunAutomaticUpdateTickAsync()
    {
        WindowsPackageUpdater? updater;
        PreferencesStore? store;
        lock (automaticUpdateGate)
        {
            updater = automaticUpdateUpdater;
            store = preferences;
        }

        if (updater is null || store is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        AutomaticUpdateDecision decision;
        try
        {
            decision = AutomaticUpdatePolicy.Decide(
                updaterAvailable: true,
                featureEnabled: EnabledFeaturesOf().Contains(
                    AppFeatures.Id(AppFeature.UpdateChecks)),
                automaticallyCheck: store.Get(PreferenceKeys.AutomaticallyCheckForUpdates),
                automaticallyDownload: store.Get(SettingsPreferences.AutomaticallyDownloadUpdates),
                environmentAllows: AutomaticUpdatesEnvironmentAllows(),
                suspended: false,
                checkInFlight: Volatile.Read(ref automaticUpdateCheckRunning) != 0,
                installInFlight: Volatile.Read(ref automaticUpdateInstallRunning) != 0,
                state: updater.State,
                lastCompletedCheck: lastAutomaticUpdateCheckAt,
                now: now,
                intervalKey: store.Get(SettingsPreferences.UpdateCheckInterval));
        }
        catch (Exception exception)
        {
            StartupLog.Write("update-automatic-policy", exception);
            return;
        }

        if (decision.Install)
        {
            await InstallAutomaticUpdateAsync(updater, store).ConfigureAwait(false);
            return;
        }

        if (!decision.Check)
        {
            return;
        }

        // Set before the first await of the check (still on the UI tick), atomically:
        // a check that started between the decision above and here wins, and this
        // tick stands down instead of running a second concurrent check.
        if (Interlocked.CompareExchange(ref automaticUpdateCheckRunning, 1, 0) != 0)
        {
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        lock (automaticUpdateGate)
        {
            automaticUpdateCancellation = timeout;
        }

        try
        {
            var availability = await updater.CheckAsync(timeout.Token).ConfigureAwait(false);
            if (availability is not (PackageUpdateAvailability.Available
                or PackageUpdateAvailability.Required))
            {
                return;
            }

            if (store.Get(SettingsPreferences.AutomaticallyDownloadUpdates))
            {
                await InstallAutomaticUpdateAsync(updater, store).ConfigureAwait(false);
                return;
            }

            Enqueue(() => window?.ShowUpdateStatus(Localized(
                "TrayUpdateAvailable",
                "A Hisingen update is available. Open Settings, then Updates.")));
        }
        catch (OperationCanceledException)
        {
            // Suspend or shutdown cancels the check; the next tick re-evaluates the interval.
        }
        catch (Exception exception)
        {
            StartupLog.Write("update-automatic-check", exception);
        }
        finally
        {
            // An attempt counts even when it failed, so an offline machine is retried on the
            // chosen interval instead of probing the channel every timer tick.
            MarkAutomaticUpdateCheckCompleted(store);
            Volatile.Write(ref automaticUpdateCheckRunning, 0);
            lock (automaticUpdateGate)
            {
                if (ReferenceEquals(automaticUpdateCancellation, timeout))
                {
                    automaticUpdateCancellation = null;
                }
            }
        }
    }

    private async Task InstallAutomaticUpdateAsync(
        WindowsPackageUpdater updater, PreferencesStore store)
    {
        // Atomic test-and-set: this runs both on the UI tick and on threadpool
        // continuations after ConfigureAwait(false), so a plain read-then-write
        // could let two installs through. The winner sets the flag before its
        // first await, exactly as the plain bool did on the tick path.
        if (Interlocked.CompareExchange(ref automaticUpdateInstallRunning, 1, 0) != 0)
        {
            return;
        }
        try
        {
            var submitted = await updater.InstallAsync().ConfigureAwait(false);
            if (!submitted)
            {
                StartupLog.Write("update-automatic-install", new InvalidOperationException(
                    updater.LastError ?? "Windows did not accept the update package."));
                return;
            }

            MarkAutomaticUpdateCheckCompleted(store);
            Enqueue(() => window?.ShowUpdateStatus(Localized(
                "Settings.Updates.Submitted",
                "Windows accepted the update request.")));
        }
        catch (Exception exception)
        {
            StartupLog.Write("update-automatic-install", exception);
        }
        finally
        {
            Volatile.Write(ref automaticUpdateInstallRunning, 0);
        }
    }

    private void MarkAutomaticUpdateCheckCompleted(PreferencesStore store)
    {
        var completed = DateTimeOffset.UtcNow;
        lastAutomaticUpdateCheckAt = completed;
        try
        {
            store.Set(LastAutomaticUpdateCheck,
                completed.ToString("O", CultureInfo.InvariantCulture));
        }
        catch (Exception exception)
        {
            // A failed preference write only means the next startup checks sooner.
            StartupLog.Write("update-check-preference", exception);
        }
    }

    private static DateTimeOffset? ReadLastAutomaticUpdateCheck(PreferencesStore store)
    {
        try
        {
            var raw = store.Get(LastAutomaticUpdateCheck);
            return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var parsed)
                ? parsed
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void OnAutomaticUpdateProgress(WindowsUpdateProgress progress)
    {
        if (progress.Phase == WindowsUpdatePhase.Failed && progress.Detail is { Length: > 0 })
        {
            StartupLog.Write("update-automatic-state", new InvalidOperationException(progress.Detail));
        }
    }

    /// <summary>
    /// Fixture and test launches never touch the release channel. Packaged builds leave both
    /// variables unset, so the normal updater path is unaffected.
    /// </summary>
    private static bool AutomaticUpdatesEnvironmentAllows()
    {
        var configuration = Environment.GetEnvironmentVariable("HISINGEN_BUILD_CONFIGURATION");
        if (string.Equals(configuration, "fixture", StringComparison.OrdinalIgnoreCase)
            || string.Equals(configuration, "test", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var testMode = Environment.GetEnvironmentVariable("HISINGEN_TEST_MODE");
        return testMode is not ("1" or "true" or "TRUE" or "True");
    }
}
