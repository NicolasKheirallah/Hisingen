using Hisingen.App.Platform;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Preferences;

namespace Hisingen.App;

public sealed partial class App
{
    private ShellSnapshot? publishedSnapshot;
    private ShellSnapshot? lastSnapshot => Volatile.Read(ref publishedSnapshot);

    private void UpdatePresentation(Func<ShellSnapshot, ShellSnapshot> update) => Enqueue(() =>
    {
        if (lastSnapshot is { } current)
        {
            Present(update(current));
        }
    });

    /// <summary>
    /// Holds a system-required assertion only while a displayed charge window is ahead and both
    /// planner consents are on. The controller owns the hold/release decision and native request.
    /// </summary>
    private void UpdateKeepAwake()
    {
        if (keepAwake is null)
        {
            return;
        }

        var figures = lastSnapshot?.Figures;
        var start = figures?.CheapestWindowStart?.Value;
        var end = figures?.CheapestWindowEnd?.Value;
        var window = start is { } from && end is { } to && to > from
            ? new PlannerWindow?(new PlannerWindow(from, to))
            : null;
        keepAwake.Update(window,
            TryGetPreference(SettingsPreferences.PlannerAutoStart, false),
            TryGetPreference(SettingsPreferences.PlannerKeepAwake, false));
    }

    /// <summary>Feeds the floating charge readout from the same projection as the other surfaces.</summary>
    private void PresentFloatingPanel(ShellSnapshot snapshot)
    {
        if (panelController is null)
        {
            return;
        }

        var now = snapshot.Now;
        var isLiveCharging = !now.IsCached && !now.IsOffline
            && now.ChargingState is DomainChargingState.Charging or DomainChargingState.SmartCharging;
        panelController.SetFloatingContent(
            Localized("ChargingMiniPanelTitle.Text", "Charging"),
            now.BatteryText ?? now.ChargingStateText,
            now.RangeText ?? now.ReadinessText);
        panelController.SetCharging(
            isLiveCharging,
            now.BatteryText ?? now.ChargingStateText,
            now.RangeText ?? now.ReadinessText);
    }

    /// <summary>Applies one projection to both read surfaces. Neither surface re-derives a value.</summary>
    private void Present(ShellSnapshot snapshot)
    {
        if (dispatcher is null || !dispatcher.HasThreadAccess)
        {
            throw new InvalidOperationException(nameof(Present));
        }

        Volatile.Write(ref publishedSnapshot, snapshot);
        window?.PresentSession(snapshot);
        panelController?.SetReadouts(
            snapshot.Compact,
            snapshot.Now.CommandIntents,
            snapshot.Now,
            TrayQuickControls.ParseStored(
                TryGetPreference(
                    TrayControlsKey,
                    TrayControlsKey.Default)));
        PresentFloatingPanel(snapshot);
        UpdateTaskbarProgress(snapshot);
        UpdateJumpList();
        UpdateKeepAwake();
        window?.UpdateSettingsDiagnostics(BuildDiagnosticsSnapshot());
        window?.RefreshSettingsRemoteStatus();
    }

    /// <summary>Shows charge progress only on the main window's taskbar button, never on the tray.</summary>
    private void UpdateTaskbarProgress(ShellSnapshot snapshot)
    {
        if (taskbarProgress is null)
        {
            return;
        }

        var now = snapshot.Now;
        if (TryGetPreference(PreferenceKeys.TaskbarChargingProgress, true)
            && !now.IsCached
            && !now.IsOffline
            && now.ChargingState is DomainChargingState.Charging or DomainChargingState.SmartCharging
            && now.BatteryPercentage is { } battery)
        {
            taskbarProgress.SetProgress(
                (int)Math.Round(battery),
                Math.Max(1, now.ChargeTargetPercentage ?? 100),
                Localized("ChargingMiniPanelTitle.Text", "Charging"));
        }
        else
        {
            taskbarProgress.Clear();
        }
    }

    private void UpdateJumpList()
    {
        var generation = providers?.Fleet.Generation ?? -1;
        if (generation == jumpListGeneration)
        {
            return;
        }

        jumpListGeneration = generation;
        TryRun("jump-list", RefreshJumpList);
    }

    /// <summary>Before the first refresh every surface shows its explicit unavailable state.</summary>
    private void PresentUnavailable()
    {
        var snapshot = Project(SessionRefreshResult.NotSelected, new ShellHistoryData([], [], [], null));
        Enqueue(() => Present(snapshot));
    }

    /// <summary>Log's own refresh button rereads the stores without fetching the car again.</summary>
    private void RefreshHistoryAndPresent()
    {
        try
        {
            if (lastSnapshot is not { } previous)
            {
                return;
            }

            var history = ReadHistory(previous.Result);
            Enqueue(() =>
            {
                if (lastSnapshot is { } current && ReferenceEquals(current.Result, previous.Result))
                {
                    Present(current with { History = history });
                }
            });
        }
        catch (Exception exception)
        {
            StartupLog.Write("history-refresh", exception);
        }
    }

    private void ShowRefreshLoading() =>
        UpdatePresentation(previous => previous with
        {
            Now = previous.Now with { IsLoading = true, ErrorText = null }
        });

    /// <summary>Logs and surfaces an actionable failure; never treats it as a successful action.</summary>
    private void ReportFailure(string stage, string message)
    {
        StartupLog.Write(stage, new InvalidOperationException(message));
        Enqueue(() => window?.ShowFailureNotice(stage, message));
    }

    private void ShowRefreshFailure()
    {
        var message = Localized("NowRefreshFailed",
            "The vehicle could not be reached. No new readings were shown.");
        ReportFailure("refresh", message);
        UpdatePresentation(previous => previous with
        {
            Now = previous.Now with { IsLoading = false, ErrorText = message }
        });
    }

    private void ShowRefreshCancelled()
    {
        var message = Localized("NowRefreshCancelled",
            "Refresh cancelled. Last known readings are still shown.");
        UpdatePresentation(previous => previous with
        {
            Now = previous.Now with { IsLoading = false, ErrorText = message }
        });
    }

}
