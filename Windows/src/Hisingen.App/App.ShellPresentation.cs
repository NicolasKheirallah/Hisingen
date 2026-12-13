using System.Globalization;
using Hisingen.App.Platform;
using Hisingen.App.Views;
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
        var lastKnown = FloatingIsLastKnown(now.IsCached, now.IsOffline, now.IsStale);
        // Compact.IsLiveCharging carries the sibling power>0 verdict (CompactReadoutProjection:
        // actively charging with a power figure above zero, never from a last-known reading);
        // the explicit cache/offline/stale gate here keeps a stale reading from ever reading
        // as live or breathing, even if that verdict was computed before the flags changed.
        var isLiveCharging = FloatingIsLiveCharging(
            now.IsCached, now.IsOffline, now.IsStale, now.ChargingState, snapshot.Compact.IsLiveCharging);
        var charging = now.DetailCards?.GetValueOrDefault(NowCardKind.Charging)?.Charging;
        var footnoteText = lastKnown
            ? Localized("CompactFlyoutLastKnown", "Last known readings")
            : now.RangeText ?? now.ReadinessText;

        panelController.SetFloatingContent(
            Localized("ChargingMiniPanelTitle.Text", "Charging"),
            FloatingDetailText(charging?.Metrics, now.BatteryText ?? now.ChargingStateText),
            footnoteText);
        floatingPanel?.SetExtras(FloatingCostText(snapshot), FloatingBottleneckText(snapshot));
        panelController.SetCharging(isLiveCharging);
    }

    /// <summary>Readings the car did not just report: cached, offline or stale by report age.</summary>
    internal static bool FloatingIsLastKnown(bool isCached, bool isOffline, bool isStale) =>
        isCached || isOffline || isStale;

    /// <summary>
    /// Live only from a current reading: not cached, offline or stale, in an actively charging
    /// state, with a power figure above zero already proved by the caller.
    /// </summary>
    internal static bool FloatingIsLiveCharging(
        bool isCached, bool isOffline, bool isStale, DomainChargingState chargingState, bool hasPositivePower) =>
        !FloatingIsLastKnown(isCached, isOffline, isStale)
        && chargingState.IsActivelyCharging()
        && hasPositivePower;

    /// <summary>
    /// The floating detail line with every segment labelled. The metric label is the localized
    /// stat title the projection already supplied (ChargingStatOrderSection.Title), so a bare
    /// figure never has to be guessed: "Target limit 80 % · Charging power 11 kW · Time to
    /// target 42 min · Current limit 16 A". Falls back verbatim when no metric is reported.
    /// </summary>
    internal static string? FloatingDetailText(
        IReadOnlyList<NowChargingMetric>? metrics, string? fallback)
    {
        var segments = new List<string>();
        foreach (var stat in new[]
                 {
                     ChargingStat.Target, ChargingStat.Power, ChargingStat.TimeToTarget,
                     ChargingStat.Limit
                 })
        {
            var metric = metrics?.FirstOrDefault(candidate => candidate.Stat == stat);
            if (metric is null || string.IsNullOrWhiteSpace(metric.Value))
            {
                continue;
            }

            segments.Add(string.IsNullOrWhiteSpace(metric.Label)
                ? metric.Value.Trim()
                : $"{metric.Label.Trim()} {metric.Value.Trim()}");
        }

        return segments.Count > 0 ? string.Join(" \u00B7 ", segments) : fallback;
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
        if (!now.ChargingState.IsActivelyCharging()
            || FloatingIsLastKnown(now.IsCached, now.IsOffline, now.IsStale))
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
        compactPanel?.SetTabData(BuildCompactTabData(snapshot));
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

    /// <summary>
    /// The read-only Plan/Log/Car models drawn inside the compact panel. Everything comes from
    /// the snapshot the host already projects (Figures, Schedules, the planner view model,
    /// ShellHistoryData and the Now detail cards); a missing reading simply adds no line, and
    /// cached/offline/stale readings are labelled last known by the panel.
    /// </summary>
    private CompactTabData BuildCompactTabData(ShellSnapshot snapshot) => new(
        Plan: BuildCompactPlan(snapshot),
        Log: BuildCompactLog(snapshot),
        Car: BuildCompactCar(snapshot));

    private static bool CompactIsLastKnown(ShellSnapshot snapshot) =>
        FloatingIsLastKnown(snapshot.Now.IsCached, snapshot.Now.IsOffline, snapshot.Now.IsStale);

    private static string CompactClock(DateTimeOffset at) =>
        TimeZoneInfo.ConvertTime(at, TimeZoneInfo.Local)
            .ToString("d MMM HH:mm", CultureInfo.CurrentCulture);

    private static string CompactCountdown(DateTimeOffset until, DateTimeOffset now)
    {
        var span = until - now;
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        return span.TotalDays >= 1
            ? string.Format(CultureInfo.CurrentCulture, LocalizedCompact("CompactCountdownDays", "in {0} d"), (int)span.TotalDays)
            : span.TotalHours >= 1
                ? string.Format(CultureInfo.CurrentCulture, LocalizedCompact("CompactCountdownHours", "in {0} h {1} min"), (int)span.TotalHours, span.Minutes)
                : string.Format(CultureInfo.CurrentCulture, LocalizedCompact("CompactCountdownMinutes", "in {0} min"), (int)span.TotalMinutes);
    }

    // Builders run on the UI thread inside Present, where Localized resolves; the countdown
    // helper above is static only for shape, so it reads through the same resource path.
    private static string LocalizedCompact(string uid, string fallback) =>
        NowResources.Get(uid, "Text", fallback);

    private CompactPlanData BuildCompactPlan(ShellSnapshot snapshot)
    {
        var lines = new List<CompactTabLine>();
        var now = snapshot.Now;
        var figures = snapshot.Figures;

        var target = snapshot.Compact.Target.HasValue
            ? snapshot.Compact.Target.Value
            : now.ChargeTargetPercentage is { } percent
                ? percent.ToString("0", CultureInfo.InvariantCulture) + " %"
                : null;
        if (!string.IsNullOrWhiteSpace(target))
        {
            lines.Add(new CompactTabLine(Localized("PlanChargeTargetLabel", "Charge target"), target!));
        }

        var currentLimit = figures?.ChargeCurrentAmps?.Value is { } amps && double.IsFinite(amps) && amps > 0
            ? amps.ToString("0.#", CultureInfo.CurrentCulture) + " A"
            : now.DetailCards?.GetValueOrDefault(NowCardKind.Charging)?.Charging?.Metrics?
                .FirstOrDefault(metric => metric.Stat == ChargingStat.Limit)?.Value;
        if (!string.IsNullOrWhiteSpace(currentLimit))
        {
            lines.Add(new CompactTabLine(Localized("CompactCurrentLimitLabel", "Current limit"), currentLimit.Trim()));
        }

        var next = (snapshot.Schedules ?? [])
            .Select(schedule => (Schedule: schedule, Start: PlanTimeline.NextStart(schedule, DateTimeOffset.UtcNow)))
            .Where(candidate => candidate.Start is not null)
            .OrderBy(candidate => candidate.Start)
            .FirstOrDefault();
        if (next.Start is { } nextStart)
        {
            var isDeparture = next.Schedule.Kind == ScheduleKind.Departure;
            var label = Localized(
                isDeparture ? "CompactNextDeparture" : "CompactNextTimer",
                isDeparture ? "Next departure" : "Next timer");
            lines.Add(new CompactTabLine(
                label,
                CompactClock(nextStart) + " · " + CompactCountdown(nextStart, DateTimeOffset.UtcNow)));
        }

        if (figures?.CheapestWindowStart?.Value is { } windowStart
            && figures.CheapestWindowEnd?.Value is { } windowEnd)
        {
            lines.Add(new CompactTabLine(
                Localized("CompactCheapestWindow", "Cheapest window"),
                CompactClock(windowStart) + "–" + CompactClock(windowEnd)));
        }

        if (figures?.ChargeLocations is { Count: > 0 } locations)
        {
            var names = locations
                .Select(location => !string.IsNullOrWhiteSpace(location.Name) ? location.Name!.Trim() : location.Id)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Take(3)
                .ToArray();
            lines.Add(new CompactTabLine(
                Localized("CompactSavedLocations", "Saved locations"),
                names.Length > 0 ? string.Join(", ", names) : locations.Count.ToString(CultureInfo.InvariantCulture)));
        }

        var planner = snapshot.Planner;
        var plannerStatus = planner is null
            ? null
            : string.Join(" \u00B7 ", new[]
              {
                  planner.WindowText, planner.DetailLineText, planner.SavingsLineText
              }.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part.Trim()))
            is { Length: > 0 } joined
                ? joined
                : planner.IsTomorrowNotPublished
                    ? ChargingPlannerViewModel.TomorrowStatusText(planner.TomorrowPublicationTimeText)
                    : null;

        return new CompactPlanData(lines, plannerStatus, CompactIsLastKnown(snapshot));
    }

    private CompactLogData BuildCompactLog(ShellSnapshot snapshot)
    {
        var now = DateTimeOffset.Now;
        var from = now.AddDays(-30);
        var sessions = snapshot.History.Sessions
            .Where(session => session.StartedAt >= from)
            .OrderByDescending(session => session.StartedAt)
            .ToArray();
        var fallbackPrice = preferences?.Get(PreferenceKeys.ElectricityPricePerKwh) ?? 0;

        var energy = 0d;
        var known = false;
        var estimated = false;
        double? cost = null;
        string? currency = null;
        var mixed = false;
        foreach (var session in sessions)
        {
            var attributed = HistoryInsights.SessionEnergy(session);
            if (session.HasKnownEnergy)
            {
                known = true;
                energy += attributed.Kwh;
                estimated |= attributed.Source == Attribution.Estimated;
            }

            var sessionCurrency = string.IsNullOrWhiteSpace(session.CurrencySymbol)
                ? preferences?.Get(PreferenceKeys.ElectricityCurrencySymbol) ?? "kr"
                : session.CurrencySymbol!;
            if (HistoryInsights.SessionCost(session, CurrentRatePolicy(), fallbackPrice, sessionCurrency) is { } priced)
            {
                if (currency is null)
                {
                    currency = priced.Currency;
                }
                else if (!string.Equals(currency, priced.Currency, StringComparison.OrdinalIgnoreCase))
                {
                    mixed = true;
                }

                cost = (cost ?? 0) + priced.Amount;
            }
        }

        var energyText = known
            ? energy.ToString("0.0", CultureInfo.CurrentCulture) + " kWh"
                + (estimated ? " \u00B7 " + Localized("CompactEstimatedEnergy", "Estimated energy") : string.Empty)
            : null;
        var costText = cost is { } amount && !mixed
            ? amount.ToString("0.00", CultureInfo.CurrentCulture) + " " + (currency ?? string.Empty)
            : null;

        var rows = sessions.Take(5).Select(session =>
        {
            var attributed = HistoryInsights.SessionEnergy(session);
            var sessionCurrency = string.IsNullOrWhiteSpace(session.CurrencySymbol)
                ? preferences?.Get(PreferenceKeys.ElectricityCurrencySymbol) ?? "kr"
                : session.CurrencySymbol!;
            var rowCost = HistoryInsights.SessionCost(session, CurrentRatePolicy(), fallbackPrice, sessionCurrency);
            return new CompactLogSessionRow(
                CompactClock(session.StartedAt),
                attributed.Kwh.ToString("0.0", CultureInfo.CurrentCulture) + " kWh"
                    + (attributed.Source == Attribution.Estimated
                        ? " \u00B7 " + Localized("CompactEstimatedEnergy", "Estimated energy")
                        : string.Empty),
                rowCost is { } priced ? priced.Amount.ToString("0.00", CultureInfo.CurrentCulture) + " " + priced.Currency : null);
        }).ToArray();

        var batteryLine = CompactBatteryHealthLine(snapshot)
            ?? (snapshot.Now.BatteryText is { Length: > 0 } batteryText
                ? Localized("CompactBatteryLine", "Battery {0}", batteryText)
                : null);

        return new CompactLogData(
            Localized("CompactLogPeriod30", "Last 30 days"),
            energyText,
            costText,
            rows,
            batteryLine,
            CompactIsLastKnown(snapshot));
    }

    private string? CompactBatteryHealthLine(ShellSnapshot snapshot) =>
        snapshot.History.BatteryHealthReadings?
            .Where(reading => double.IsFinite(reading.Value))
            .OrderByDescending(reading => reading.Timestamp)
            .FirstOrDefault() is { } latest
            ? Localized(
                "CompactBatteryHealthLine",
                "Battery health {0}",
                latest.Value.ToString("0.#", CultureInfo.CurrentCulture) + latest.Unit)
            : null;

    private CompactCarData BuildCompactCar(ShellSnapshot snapshot)
    {
        var lines = new List<CompactTabLine>();
        var now = snapshot.Now;
        var compact = snapshot.Compact;

        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                lines.Add(new CompactTabLine(label, value.Trim()));
            }
        }

        Add(Localized("CompactModelLabel", "Model"), compact.ModelName ?? now.ModelName);
        Add(Localized("NowBatteryLabel", "Battery"),
            compact.Battery.HasValue ? compact.Battery.Value : now.BatteryText);
        Add(Localized("NowRangeLabel", "Estimated range"),
            compact.Range.HasValue ? compact.Range.Value : now.RangeText);
        Add(Localized("CompactPanelChargeStateLabel", "Charging state"),
            compact.Charge.HasValue ? compact.Charge.Value : now.ChargingStateText);
        Add(Localized("PlanChargeTargetLabel", "Charge target"),
            compact.Target.HasValue ? compact.Target.Value : null);

        var odometer = snapshot.History.OdometerSamples?
            .Where(sample => sample.OdometerKm is { } km && double.IsFinite(km))
            .OrderByDescending(sample => sample.Timestamp)
            .FirstOrDefault()?.OdometerKm;
        Add(Localized("CompactOdometerLabel", "Odometer"),
            odometer is { } km ? km.ToString("0", CultureInfo.CurrentCulture) + " km" : null);

        var openings = now.DetailCards?.GetValueOrDefault(NowCardKind.Openings);
        if (openings?.Openings is { } detail)
        {
            var summary = NowOpeningsPresentation.Summarize(
                detail.Readings.Select(reading => reading.State), detail.Locked);
            Add(Localized("CompactOpeningsLabel", "Openings"),
                summary.OpenCount > 0
                    ? string.Format(CultureInfo.CurrentCulture,
                        Localized("CompactOpeningsOpen", "{0} open"), summary.OpenCount)
                    : summary.ReportedCount > 0
                        ? Localized("CompactOpeningsClosed", "All closed")
                        : null);
        }
        else
        {
            Add(Localized("CompactOpeningsLabel", "Openings"), openings?.Lines.FirstOrDefault());
        }

        var tyres = now.DetailCards?.GetValueOrDefault(NowCardKind.Tyres);
        Add(Localized("CompactTyresLabel", "Tyres"),
            tyres?.Tyres?.Summary ?? tyres?.Lines.FirstOrDefault(line => !string.IsNullOrWhiteSpace(line)));

        Add(Localized("CompactBatteryHealthLabel", "Battery health"), CompactBatteryHealthLine(snapshot));

        var weather = now.DetailCards?.GetValueOrDefault(NowCardKind.Weather);
        Add(Localized("CompactAmbientLabel", "Ambient"), weather?.Lines.FirstOrDefault());

        var location = now.DetailCards?.GetValueOrDefault(NowCardKind.Location);
        Add(Localized("CompactParkingLabel", "Parking"), location?.Lines.FirstOrDefault());

        return new CompactCarData(lines, CompactIsLastKnown(snapshot));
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
