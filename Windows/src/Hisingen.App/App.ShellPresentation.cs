using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Providers;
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
        if (plannerController is not null)
        {
            // The controller owns the assertion: it holds only for a committed or planned window
            // while both consents are on, so a settings change just re-evaluates it.
            plannerController.RefreshKeepAwake();
            return;
        }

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
        var charging = now.DetailCards?.GetValueOrDefault(NowCardKind.Charging)?.Charging;
        var metrics = new List<string>();
        foreach (var stat in new[]
                 {
                     ChargingStat.Target, ChargingStat.Power, ChargingStat.TimeToTarget,
                     ChargingStat.Limit
                 })
        {
            if (charging?.Metrics.FirstOrDefault(metric => metric.Stat == stat) is { } metric)
            {
                metrics.Add(metric.Value);
            }
        }

        var lastKnown = now.IsCached || now.IsOffline;
        panelController.SetFloatingContent(
            Localized("ChargingMiniPanelTitle.Text", "Charging"),
            metrics.Count > 0 ? string.Join(" \u00B7 ", metrics) : now.BatteryText ?? now.ChargingStateText,
            lastKnown
                ? Localized("CompactFlyoutLastKnown", "Last known readings")
                : now.RangeText ?? now.ReadinessText);
        floatingPanel?.SetExtras(FloatingCostText(snapshot), FloatingBottleneckText(snapshot));
        panelController.SetCharging(
            isLiveCharging,
            metrics.Count > 0 ? string.Join(" \u00B7 ", metrics) : now.BatteryText ?? now.ChargingStateText,
            lastKnown
                ? Localized("CompactFlyoutLastKnown", "Last known readings")
                : now.RangeText ?? now.ReadinessText);
    }

    /// <summary>P2-08: only a priced live session produces a cost; an unpriced one stays absent.</summary>
    private string? FloatingCostText(ShellSnapshot snapshot)
    {
        var active = snapshot.History.Sessions.FirstOrDefault(session => session.IsActive);
        if (active is null)
        {
            return null;
        }

        var currency = string.IsNullOrWhiteSpace(active.CurrencySymbol)
            ? preferences?.Get(PreferenceKeys.ElectricityCurrencySymbol) ?? "kr"
            : active.CurrencySymbol!;
        var fallbackPrice = preferences?.Get(PreferenceKeys.ElectricityPricePerKwh) ?? 0;
        if (HistoryInsights.SessionCost(active, CurrentRatePolicy(), fallbackPrice, currency) is not { } cost
            || cost.Amount <= 0
            || (cost.Source != Attribution.Measured && cost.Note is not null && fallbackPrice <= 0))
        {
            return null;
        }

        return Localized(
            "ChargingMiniPanelCost",
            "Cost {0}",
            cost.Amount.ToString("0.00", CultureInfo.CurrentCulture) + " " + cost.Currency);
    }

    /// <summary>P2-08: a reported ceiling at the live draw is named; otherwise nothing is guessed.</summary>
    private string? FloatingBottleneckText(ShellSnapshot snapshot)
    {
        var now = snapshot.Now;
        if (!now.ChargingState.IsActivelyCharging() || now.IsCached || now.IsOffline)
        {
            return null;
        }

        var reading = snapshot.Result.Reading?.Snapshot;
        var limit = Number(reading, VolvoProvider.ChargingCurrentLimitKey);
        var draw = Number(reading, NowTelemetry.ChargingCurrent);
        if (limit is > 0 and <= 64 && draw is > 0 && Math.Abs(draw.Value - limit.Value) <= 1)
        {
            return Localized(
                "ChargingMiniPanelBottleneckCarLimit",
                "Car current limit {0} A",
                limit.Value.ToString("0.#", CultureInfo.CurrentCulture));
        }

        return now.HomeCharger?.PhaseLineText is { Length: > 0 } chargerLimit
            ? chargerLimit
            : null;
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
        window?.ApplyDiscoveryToOnboarding(snapshot.Selected);
        panelController?.SetReadouts(
            snapshot.Compact,
            snapshot.Now.CommandIntents,
            snapshot.Now,
            TrayQuickControls.ParseStored(
                TryGetPreference(
                    TrayControlsKey,
                    TrayControlsKey.Default)));
        compactPanel?.SetUpdateAvailable(UpdateNoticeShown);
        compactPanel?.SetContentDensity(CurrentShellPreset.ContentDensity);
        compactPanel?.SetTabs(CurrentCompactTabs());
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

    /// <summary>The compact tab strip reads the same saved composition as the expanded tab bar.</summary>
    private IReadOnlyList<TabRuntimeTab> CurrentCompactTabs()
    {
        try
        {
            return TabRuntimePlan.Build(TabComposition.FromJson(
                TryGetPreference(TabLayoutSection.CompositionKey, string.Empty)));
        }
        catch (Exception exception)
        {
            StartupLog.Write("compact-tabs", exception);
            return [];
        }
    }

}
