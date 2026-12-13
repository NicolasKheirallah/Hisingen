using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.CLI;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Http;
using Hisingen.Persistence.Lifecycle;
using Hisingen.Persistence.Notifications;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Storage;
using Hisingen.Domain.Trips;
using Hisingen.Persistence.Trips;
using System.Globalization;
using System.Net.Http;
using System.Reflection;
using System.Net.NetworkInformation;
using Windows.Graphics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Windows.ApplicationModel.Resources;
using WinRT.Interop;
using TrayCommandModel = Hisingen.App.Platform.TrayMenuModel;

namespace Hisingen.App;

public sealed partial class App
{
    // The tray icon's fixed compact-row text is a constructor-supplied field with no setter
    // (TrayIcon is owned by the defer work and read-only here). It is refreshed in place on
    // every menu build below, which TrayIcon invokes before it appends that row.
    private static readonly FieldInfo? CompactLabelField = typeof(TrayIcon).GetField(
        "compactLabel", BindingFlags.NonPublic | BindingFlags.Instance);

    private void WireTray(MainWindow main, WindowsPackageUpdater? updater)
    {
        var tray = main.Tray;
        if (tray is null)
        {
            return;
        }

        ApplyTrayAnimations(tray);
        compactPanel?.SetTrayActions(() => main.BuildTrayAccessibilityActions(this, OnRefreshRequested));
        compactPanel?.TabActivated += key => Enqueue(() =>
        {
            ShowExpanded();
            window?.OpenTab(key);
        });

        // Select and KeySelect drive the controller, never the expanded window. A Select
        // toggle reaches here when the tray icon's double-click defer expires (or at once
        // for KeySelect); capture the shell state at that fire time so a surface opened by
        // another queued path before dispatch runs drops the stale toggle instead of
        // being displaced by it.
        tray.TogglePanel += anchor =>
        {
            var token = panelController?.CaptureDeferredToggleToken();
            Enqueue(() =>
            {
                if (panelController is { } controller && token is { } captured)
                {
                    controller.ToggleDeferredIfUnchanged(
                        new ShellPoint(anchor.Point.X, anchor.Point.Y),
                        new ShellRect(anchor.Bounds.X, anchor.Bounds.Y, anchor.Bounds.Width, anchor.Bounds.Height),
                        captured,
                        anchor.ClickedAt);
                }
            });
        };
        // The menu row is a toggle: re-invoking it while compact is open closes compact
        // (and never routes to the expanded window); while hidden it opens compact.
        tray.OpenCompactPanel += anchor => Enqueue(() => panelController?.ToggleCompact(
            new ShellPoint(anchor.Point.X, anchor.Point.Y),
            new ShellRect(anchor.Bounds.X, anchor.Bounds.Y, anchor.Bounds.Width, anchor.Bounds.Height)));
        tray.OpenMainWindow += () => Enqueue(() =>
        {
            main.EnsureWindowOnScreen();
            ShowExpanded();
        });
        tray.RefreshRequested += () => Enqueue(OnRefreshRequested);
        tray.SettingsRequested += () => Enqueue(() =>
        {
            main.EnsureWindowOnScreen();
            ShowExpanded();
            main.OpenSettings();
        });
        tray.SwitchCarRequested += id => Enqueue(() => SwitchCar(id));
        tray.SignInRequested += _ => Enqueue(() =>
        {
            main.EnsureWindowOnScreen();
            ShowExpanded();
            main.OpenSettings();
        });
        tray.Quit += Quit;

        if (updater is not null)
        {
            tray.UpdateCheckRequested += () =>
                Enqueue(() => _ = CheckForUpdateFromTrayAsync(main, updater, showExpanded: true));
            compactPanel?.UpdateRequested += () =>
                Enqueue(() => _ = CheckForUpdateFromTrayAsync(main, updater, showExpanded: true));
            compactPanel?.SetUpdateAvailable(UpdateNoticeShown);
            AsyncFaults.FireAndForget("check-for-tray-update-state", () => CheckForTrayUpdateStateAsync(updater, explicitCheck: false));
        }
    }

    private static string CarId(FleetVehicle vehicle) => CarId(vehicle.Scope);

    private static string CarId(TripHistoryScope scope) =>
        string.Join('\u001f', scope.Provider, scope.AccountId, scope.Vin);

    /// <summary>
    /// Switches car through the session host, the one selection path the app has, then refreshes
    /// so every surface shows the chosen car. An id that no longer names a car does nothing.
    /// </summary>
    private void SwitchCar(string id)
    {
        try
        {
            if (session is not { } active || providers is not { } registry)
            {
                return;
            }

            var target = registry.Fleet.VisibleVehicles.FirstOrDefault(vehicle => CarId(vehicle) == id);
            if (target.Scope is null || registry.Fleet.Selected is { } current && CarId(current) == id)
            {
                return;
            }

            if (active.Select(target.Provider, target.AccountId, target.Vin))
            {
                SyncRemoteCommandConsent();
                OnRefreshRequested();
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-switch-car", exception);
        }
    }

    /// <summary>
    /// The command rows the context menu offers. Quick controls are reduced to the one direction
    /// the reported state makes useful; timers, software and saved locations get their own
    /// submenus. A row whose provider or feature can never send it is left out; a row that is
    /// temporarily blocked stays visible with its reason.
    /// </summary>
    internal TrayCommandModel BuildTrayCommandModel(NowVehicleSnapshot? now)
    {
        // The tray icon builds its menu after this source returns, so refreshing the
        // compact row's label here makes it follow the panel's live visibility on every
        // menu open instead of staying at its construction-time "Open" text.
        RefreshCompactTrayLabel();
        var compactVisible = panelController?.CompactVisible == true;
        var compactLabel = CompactTrayLabelText(compactVisible);
        var updateGroup = TrayUpdateGroup();
        var layoutGroups = TrayLayoutGroups();
        var scope = session?.SelectedScope();
        if (scope is null || lastSnapshot is not { } snapshot || snapshot.Result.Scope != scope
            || now is not { IsSignedIn: true } || now.SelectedCarId != CarId(scope))
        {
            var idle = new List<TrayCommandGroup>(layoutGroups);
            if (updateGroup is not null)
            {
                idle.Add(updateGroup);
            }

            return new TrayCommandModel(idle, [], [], null, compactVisible, compactLabel);
        }

        var vehicleId = CarId(scope);
        var groups = new List<TrayCommandGroup>(layoutGroups);
        if (updateGroup is not null)
        {
            groups.Add(updateGroup);
        }

        var quick = TrayQuickControlRows(scope, vehicleId);
        if (quick.Count > 0)
        {
            groups.Add(new TrayCommandGroup(
                Localized("TrayMenuQuickControls", "Quick Controls"), quick));
        }

        if (TrayTimersGroup(scope, vehicleId) is { } timers)
        {
            groups.Add(timers);
        }

        if (TraySoftwareGroup(scope, vehicleId) is { } software)
        {
            groups.Add(software);
        }

        if (TrayChargeLocationsGroup(scope, vehicleId) is { } locations)
        {
            groups.Add(locations);
        }

        if (TrayIdentityGroup(scope, snapshot.Result.Reading?.Snapshot) is { } identity)
        {
            groups.Add(identity);
        }

        var fleet = TrayFleetEntries(scope);
        return new TrayCommandModel(groups, fleet, [], TraySignInHint(fleet), compactVisible, compactLabel);
    }

    private string CompactTrayLabelText(bool compactVisible) =>
        TrayCommandModel.CompactToggleLabel(
            compactVisible,
            Localized("OpenCompactPanel", "Open compact panel"),
            Localized("CloseCompactPanel", "Close compact panel"));

    /// <summary>
    /// Points the tray icon's fixed compact row at its toggle label for the panel's current
    /// visibility. Safe to call on every menu build: an unchanged label is left alone, and
    /// any failure is logged and leaves the previous text in place.
    /// </summary>
    private void RefreshCompactTrayLabel()
    {
        if (window?.Tray is not { } tray || CompactLabelField is null)
        {
            return;
        }

        try
        {
            var label = CompactTrayLabelText(panelController?.CompactVisible == true);
            if (!string.Equals(CompactLabelField.GetValue(tray) as string, label, StringComparison.Ordinal))
            {
                CompactLabelField.SetValue(tray, label);
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-compact-label", exception);
        }
    }

    /// <summary>
    /// The context-menu equivalents of the macOS Panel Size, Content Density, label and animation
    /// switches. They are available before a car is selected because they only change local
    /// presentation; the check mark and accessible name keep the current value explicit.
    /// </summary>
    private IReadOnlyList<TrayCommandGroup> TrayLayoutGroups()
    {
        var panel = preferences?.Get(PreferenceKeys.PanelSize) ?? "standard";
        var density = preferences?.Get(PreferenceKeys.ContentDensity) ?? "standard";
        var display = preferences?.Get(SettingsPreferences.StatusbarDisplayOption) ?? "battery";
        var animations = preferences?.Get(SettingsPreferences.TrayAnimations) ?? true;
        return new TrayCommandGroup[]
        {
            new TrayCommandGroup(
                Localized("Settings.Panel.Size", "Panel size"),
                TrayLayoutChoices(
                    panel,
                    value => SetLayoutPreference(PreferenceKeys.PanelSize, value),
                    ("compact", "Settings.Panel.SizeCompact", Localized("Settings.Panel.SizeCompact", "Compact")),
                    ("standard", "Settings.Panel.SizeStandard", Localized("Settings.Panel.SizeStandard", "Standard")),
                    ("large", "Settings.Panel.SizeLarge", Localized("Settings.Panel.SizeLarge", "Large (tall)")),
                    ("wide", "Settings.Panel.SizeWide", Localized("Settings.Panel.SizeWide", "Wide")),
                    ("grand", "Settings.Panel.SizeGrand", Localized("Settings.Panel.SizeGrand", "Grand (wide and tall)")))),
            new TrayCommandGroup(
                Localized("Settings.Panel.Density", "Content density"),
                TrayLayoutChoices(
                    density,
                    value => SetLayoutPreference(PreferenceKeys.ContentDensity, value),
                    ("compact", "Settings.Panel.DensityCompact", Localized("Settings.Panel.DensityCompact", "Compact")),
                    ("standard", "Settings.Panel.DensityStandard", Localized("Settings.Panel.DensityStandard", "Standard")),
                    ("relaxed", "Settings.Panel.DensityRelaxed", Localized("Settings.Panel.DensityRelaxed", "Relaxed")))),
            new TrayCommandGroup(
                Localized("Settings.Tray.Display", "Tray label"),
                TrayLayoutChoices(
                    display,
                    value => SetLayoutPreference(SettingsPreferences.StatusbarDisplayOption, value),
                    ("battery", "Settings.Tray.DisplayBattery", Localized("Settings.Tray.DisplayBattery", "Battery percentage")),
                    ("battery-and-range", "Settings.Tray.DisplayBatteryRange", Localized("Settings.Tray.DisplayBatteryRange", "Battery and range")),
                    ("range", "Settings.Tray.DisplayRange", Localized("Settings.Tray.DisplayRange", "Range")),
                    ("icon-only", "Settings.Tray.DisplayIconOnly", Localized("Settings.Tray.DisplayIconOnly", "Icon only")))),
            new TrayCommandGroup(
                Localized("Settings.Tray.Animations", "Animate the tray icon"),
                new TrayCommandRequest[]
                {
                    TrayLayoutRow(
                        Localized("Settings.Tray.AnimationsOn", "On"), animations,
                        () => SetTrayAnimationPreference(true)),
                    TrayLayoutRow(
                        Localized("Settings.Tray.AnimationsOff", "Off"), !animations,
                        () => SetTrayAnimationPreference(false))
                })
        };
    }

    private IReadOnlyList<TrayCommandRequest> TrayLayoutChoices(
        string current,
        Action<string> apply,
        params (string Value, string Key, string Fallback)[] choices) =>
        choices.Select(choice => TrayLayoutRow(
            Localized(choice.Key, choice.Fallback),
            string.Equals(choice.Value, current, StringComparison.Ordinal),
            () => apply(choice.Value))).ToArray();

    private TrayCommandRequest TrayLayoutRow(string label, bool selected, Action apply) =>
        new(
            CommandCase.Lock,
            string.Empty,
            (selected ? "✓ " : string.Empty) + label,
            accessibilityName: label,
            helpText: selected
                ? Localized("Notification.Tray.Current", "Current setting")
                : null,
            invoke: apply);

    private void SetLayoutPreference(PreferenceDescriptor<string> key, string value)
    {
        preferences?.Set(key, value);
        PresentSettingsChange();
    }

    private void SetTrayAnimationPreference(bool enabled)
    {
        preferences?.Set(SettingsPreferences.TrayAnimations, enabled);
        ApplyTrayAnimations();
        PresentSettingsChange();
    }

    internal void ApplyTrayAnimations() => ApplyTrayAnimations(window?.Tray);

    private void ApplyTrayAnimations(TrayIcon? tray) =>
        tray?.SetChargingAnimation(
            TryGetPreference(SettingsPreferences.TrayAnimations, true));

    private IReadOnlyList<TrayCommandRequest> TrayQuickControlRows(
        TripHistoryScope scope, string vehicleId)
    {
        if (lastSnapshot is not { } snapshot)
        {
            return [];
        }

        var reading = snapshot.Result.Reading?.Snapshot;
        var rows = new List<TrayCommandRequest>();

        void Add(TrayQuickDirection direction)
        {
            var (key, label) = TrayDirectionLabel(direction);
            var definition = TrayCommandCatalog.Find(key);
            if (definition is null || !TrayCommandOffered(definition.Command, scope))
            {
                return;
            }

            rows.Add(TrayCommandRow(key, scope, vehicleId, label,
                direction == TrayQuickDirection.StartClimate
                    ? new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["temperature"] = (preferences?.Get(PreferenceKeys.RemoteClimateTemperature)
                            ?? 21.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)
                    }
                    : null));
        }

        Add(TrayQuickDirections.Lock(NowTelemetry.Flag(reading, NowTelemetry.Locked)));
        Add(TrayQuickDirections.Climate(
            NowTelemetry.Flag(reading, TraySignals.ClimateActiveKey) == true));
        Add(TrayQuickDirections.AirCleaning(
            NowTelemetry.Flag(reading, NowTelemetry.Cleaning) == true));

        if (snapshot.Result.Powertrain is VehiclePowertrain.BatteryElectric
            or VehiclePowertrain.PlugInHybrid or VehiclePowertrain.MildHybrid)
        {
            Add(TrayQuickDirections.Charging(
                NowTelemetry.Flag(reading, NowTelemetry.ChargingOverride) == true));
        }

        var windows = NowTelemetry.Openings
            .Where(key => key.EndsWith("Window", StringComparison.Ordinal))
            .Select(key => NowTelemetry.Opening(reading, key))
            .ToArray();
        if (windows.Any(state => state != DomainOpeningState.Unknown))
        {
            Add(TrayQuickDirections.Windows(
                windows.Any(IsOpen),
                windows.All(state => state == DomainOpeningState.Closed)));
        }

        var tailgate = NowTelemetry.Opening(reading, "tailgate");
        if (tailgate != DomainOpeningState.Unknown)
        {
            var supportsOpen = TrayCommandOffered(CommandCase.OpenTailgate, scope);
            var supportsUnlock = TrayCommandOffered(CommandCase.UnlockTrunk, scope);
            if (supportsOpen || supportsUnlock)
            {
                Add(TrayQuickDirections.Tailgate(
                    tailgate is DomainOpeningState.Open or DomainOpeningState.Ajar,
                    supportsOpen, supportsUnlock));
            }
        }

        if (TrayCommandOffered(CommandCase.UnlockTrunk, scope)
            && rows.All(row => row.Command != CommandCase.UnlockTrunk))
        {
            Add(TrayQuickDirection.UnlockTrunk);
        }

        AddCommand(CommandCase.FlashLights, TrayCommandCatalog.Flash);
        AddCommand(CommandCase.HonkAndFlash, TrayCommandCatalog.HonkFlash);
        AddCommand(CommandCase.HonkHorn, TrayCommandCatalog.Honk);
        return rows;

        void AddCommand(CommandCase command, string key)
        {
            if (TrayCommandOffered(command, scope)
                && rows.All(row => row.Command != command))
            {
                rows.Add(TrayCommandRow(key, scope, vehicleId));
            }
        }
    }

    private TrayCommandGroup? TrayTimersGroup(TripHistoryScope scope, string vehicleId)
    {
        if (lastSnapshot is not { } snapshot || snapshot.Schedules is not { } schedules
            || !EnabledFeature(snapshot, AppFeature.ChargingSchedule))
        {
            return null;
        }

        if (commandSink is { } sink
            && !sink.Supports(CommandCase.SetGlobalChargeTimer, scope)
            && !sink.Supports(CommandCase.SetClimateTimer, scope))
        {
            return null;
        }

        var rows = TrayTimerRows(scope);
        if (rows.Count == 0 && schedules.Count == 0)
        {
            var label = Localized("TrayNoTimers", "No timers reported.");
            rows = new[]
            {
                new TrayCommandRequest(
                    CommandCase.SetGlobalChargeTimer, vehicleId, label, disabledReason: label)
            };
        }

        return rows.Count == 0
            ? null
            : new TrayCommandGroup(Localized("TrayMenuTimers", "Timers"), rows);
    }

    private TrayCommandGroup? TraySoftwareGroup(TripHistoryScope scope, string vehicleId)
    {
        if (lastSnapshot is not { } snapshot || !EnabledFeature(snapshot, AppFeature.RemoteOta)
            || CarDataOf(scope)?.Software is not { } software)
        {
            return null;
        }

        var rows = new List<TrayCommandRequest>();
        switch (software.State)
        {
            case "Downloaded" or "Deferred":
                Add(TrayCommandCatalog.InstallOta);
                Add(TrayCommandCatalog.ScheduleOtaTwoHours);
                Add(TrayCommandCatalog.ScheduleOtaEightHours);
                Add(TrayCommandCatalog.ScheduleOtaTwelveHours);
                break;
            case "Scheduled":
                Add(TrayCommandCatalog.InstallOta);
                Add(TrayCommandCatalog.CancelOta);
                break;
            default:
                return null;
        }

        return rows.Count == 0
            ? null
            : new TrayCommandGroup(
                Localized("TrayMenuSoftwareUpdates", "Software Updates"), rows);

        void Add(string key)
        {
            var definition = TrayCommandCatalog.Find(key);
            if (definition is not null && TrayCommandOffered(definition.Command, scope))
            {
                rows.Add(TrayCommandRow(key, scope, vehicleId));
            }
        }
    }

    private TrayCommandGroup? TrayChargeLocationsGroup(TripHistoryScope scope, string vehicleId)
    {
        if (lastSnapshot is not { } snapshot || !EnabledFeature(snapshot, AppFeature.ChargeLocations))
        {
            return null;
        }

        var rows = new List<TrayCommandRequest>();
        if (TrayCommandOffered(CommandCase.CreateChargeLocationAtCar, scope))
        {
            var label = Localized("TraySaveCurrentLocation", "Save Current Location…");
            var probe = TrayCommandRow(
                TrayCommandCatalog.SaveCurrentLocation, scope, vehicleId, label,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["alias"] = "location" });
            rows.Add(probe.IsEnabled && window is { } main
                ? new TrayCommandRequest(
                    probe.Command, probe.VehicleId, probe.Label, probe.Parameters,
                    accessibilityName: probe.AccessibilityName,
                    invoke: () => main.BeginTrayLocationEditor(scope))
                : probe);
        }

        var places = CarDataOf(scope)?.ChargeLocations
            ?? Array.Empty<CarChargeLocation>();
        foreach (var place in places)
        {
            if (string.IsNullOrWhiteSpace(place.Id)
                || !TrayCommandOffered(CommandCase.SetChargeLocationOptimisedCharging, scope))
            {
                continue;
            }

            var name = PrivacyRedactionEnabled || string.IsNullOrWhiteSpace(place.Name)
                ? Localized("TraySavedChargeLocation", "Saved charge location")
                : place.Name;
            var label = Localized("TrayOptimisedCharging", "Optimised charging") + " · " + name;
            var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["id"] = place.Id,
                ["enabled"] = (!place.OptimisedCharging).ToString().ToLowerInvariant()
            };
            rows.Add(TrayCommandRow(
                TrayCommandCatalog.SetChargeLocationOptimisedCharging,
                scope, vehicleId, label, parameters));
        }

        return rows.Count == 0
            ? null
            : new TrayCommandGroup(
                Localized("TrayMenuChargeLocations", "Charge Locations"), rows);
    }

    private TrayCommandRequest TrayCommandRow(
        string key,
        TripHistoryScope scope,
        string vehicleId,
        string? label = null,
        IReadOnlyDictionary<string, string>? overrides = null,
        Action? invoke = null,
        string? disabledReason = null)
    {
        var definition = TrayCommandCatalog.Find(key)
            ?? throw new ArgumentException("Unknown tray command key.", nameof(key));
        var row = TrayCommandCatalog.Create(
            key, vehicleId, label ?? TrayCommandLabel(key), disabledReason, overrides);
        var reason = row.DisabledReason
            ?? (invoke is null ? TrayGateReason(row.Command, scope, row.Parameters) : null);
        return new TrayCommandRequest(
            row.Command, row.VehicleId, row.Label, row.Parameters, reason,
            row.KeyHint, row.HelpText, row.AccessibilityName, invoke);
    }

    private bool TrayCommandOffered(CommandCase command, TripHistoryScope scope) =>
        CommandFeature.For(command) is not null
        && commandSink?.Supports(command, scope) != false;

    /// <summary>The live gate reason, or null when the same send would be admitted now.</summary>
    private string? TrayGateReason(
        CommandCase command, TripHistoryScope scope, IReadOnlyDictionary<string, string> parameters)
    {
        var unavailable = Localized(
            "QuickControlUnavailable",
            "Remote commands aren't connected in this session. Nothing was sent.");
        if (commandRouter is not { } router || ownerVerifier is null || commandSink is not { } sink
            || CommandFeature.For(command) is not { } feature)
        {
            return unavailable;
        }

        try
        {
            if (!sink.Supports(command, scope))
            {
                return Localized(
                    "QuickControlProviderUnavailable",
                    "The selected car service cannot send this command in this build. Nothing will be sent.");
            }

            var request = new CommandRequest(
                command, scope, parameters, AppFeatures.Id(feature), command.ToString(), false);
            var availability = router.Describe(request);
            if (availability.BlockingStatus == CommandStatus.DeniedCapability
                && availability.GrantAvailable)
            {
                return CommandDiscoveryBlocker() ?? availability.Reason ?? unavailable;
            }

            return availability.Blocked ? availability.Reason ?? unavailable : null;
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-command-availability", exception);
            return unavailable;
        }
    }

    private static (string Key, string Label) TrayDirectionLabel(TrayQuickDirection direction) =>
        direction switch
        {
            TrayQuickDirection.Lock => (TrayCommandCatalog.Lock, Text("RemoteCommand.Lock", "Lock")),
            TrayQuickDirection.Unlock => (TrayCommandCatalog.Unlock, Text("RemoteCommand.Unlock", "Unlock")),
            TrayQuickDirection.StartClimate => (TrayCommandCatalog.StartClimate,
                Text("RemoteCommand.StartClimate", "Start climate")),
            TrayQuickDirection.StopClimate => (TrayCommandCatalog.StopClimate,
                Text("RemoteCommand.StopClimate", "Stop climate")),
            TrayQuickDirection.StartAirCleaning => (TrayCommandCatalog.StartAirCleaning,
                Text("RemoteCommand.StartPreCleaning", "Start air cleaning")),
            TrayQuickDirection.StopAirCleaning => (TrayCommandCatalog.StopAirCleaning,
                Text("RemoteCommand.StopPreCleaning", "Stop air cleaning")),
            TrayQuickDirection.ChargeNow => (TrayCommandCatalog.ChargeNow,
                Text("RemoteCommand.StartChargingOverride", "Charge now")),
            TrayQuickDirection.StopCharging => (TrayCommandCatalog.StopCharging,
                Text("RemoteCommand.StopChargingOverride", "Stop charging")),
            TrayQuickDirection.CloseWindows => (TrayCommandCatalog.CloseWindows,
                Text("RemoteCommand.CloseWindows", "Close windows")),
            TrayQuickDirection.VentWindows => (TrayCommandCatalog.VentWindows,
                Text("RemoteCommand.OpenWindows", "Open windows")),
            TrayQuickDirection.OpenTailgate => (TrayCommandCatalog.OpenTailgate,
                Text("RemoteCommand.OpenTailgate", "Open tailgate")),
            TrayQuickDirection.CloseTailgate => (TrayCommandCatalog.CloseTailgate,
                Text("RemoteCommand.CloseTailgate", "Close tailgate")),
            _ => (TrayCommandCatalog.UnlockTrunk,
                Text("RemoteCommand.UnlockTrunk", "Unlock trunk"))
        };

    private static string Text(string key, string fallback) =>
        AppStrings.Get(key, fallback);

    private string TrayCommandLabel(string key)
    {
        var definition = TrayCommandCatalog.Find(key);
        var label = definition is null ? key : key switch
        {
            TrayCommandCatalog.Lock => Localized("RemoteCommand.Lock", "Lock"),
            TrayCommandCatalog.Unlock => Localized("RemoteCommand.Unlock", "Unlock"),
            TrayCommandCatalog.StartClimate => Localized("RemoteCommand.StartClimate", "Start climate"),
            TrayCommandCatalog.StopClimate => Localized("RemoteCommand.StopClimate", "Stop climate"),
            TrayCommandCatalog.StartAirCleaning => Localized("RemoteCommand.StartPreCleaning", "Start air cleaning"),
            TrayCommandCatalog.StopAirCleaning => Localized("RemoteCommand.StopPreCleaning", "Stop air cleaning"),
            TrayCommandCatalog.Flash => Localized("RemoteCommand.FlashLights", "Flash lights"),
            TrayCommandCatalog.Honk => Localized("RemoteCommand.HonkHorn", "Honk"),
            TrayCommandCatalog.HonkFlash => Localized("RemoteCommand.HonkAndFlash", "Honk and flash"),
            TrayCommandCatalog.UnlockTrunk => Localized("RemoteCommand.UnlockTrunk", "Unlock trunk"),
            TrayCommandCatalog.OpenTailgate => Localized("RemoteCommand.OpenTailgate", "Open tailgate"),
            TrayCommandCatalog.CloseTailgate => Localized("RemoteCommand.CloseTailgate", "Close tailgate"),
            TrayCommandCatalog.CloseWindows => Localized("RemoteCommand.CloseWindows", "Close windows"),
            TrayCommandCatalog.VentWindows => Localized("RemoteCommand.OpenWindows", "Open windows"),
            TrayCommandCatalog.ChargeNow => Localized("RemoteCommand.StartChargingOverride", "Charge now"),
            TrayCommandCatalog.StopCharging => Localized("RemoteCommand.StopChargingOverride", "Stop charging"),
            TrayCommandCatalog.ChargeTimer => Localized("RemoteCommand.SetGlobalChargeTimer", "Set charge timer"),
            TrayCommandCatalog.ClimateTimer => Localized("RemoteCommand.SetClimateTimer", "Set climate timer"),
            TrayCommandCatalog.DeleteClimateTimer => Localized(
                "RemoteCommand.DeleteClimateTimer", "Delete climate timer"),
            TrayCommandCatalog.ScheduleOtaTwoHours =>
                Localized("RemoteCommand.ScheduleOta", "Schedule software update") + " · 2 h",
            TrayCommandCatalog.ScheduleOtaEightHours =>
                Localized("RemoteCommand.ScheduleOta", "Schedule software update") + " · 8 h",
            TrayCommandCatalog.ScheduleOtaTwelveHours =>
                Localized("RemoteCommand.ScheduleOta", "Schedule software update") + " · 12 h",
            TrayCommandCatalog.InstallOta => Localized("RemoteCommand.InstallOtaNow", "Install software now"),
            TrayCommandCatalog.CancelOta => Localized(
                "RemoteCommand.CancelOta", "Cancel software installation"),
            TrayCommandCatalog.SaveCurrentLocation => Localized(
                "RemoteCommand.CreateChargeLocationAtCar", "Save current location"),
            TrayCommandCatalog.SetChargeLocationOptimisedCharging => Localized(
                "TrayOptimisedCharging", "Optimised charging"),
            _ => definition.Command.ToString()
        };
        return label;
    }

    private static bool EnabledFeature(ShellSnapshot snapshot, AppFeature feature) =>
        snapshot.EnabledFeatures.Contains(AppFeatures.Id(feature));

    /// <summary>Per-car lock, fuel, range and sign-in state for the Switch Vehicle rows and tooltip.</summary>
    private IReadOnlyList<TrayFleetEntry> TrayFleetEntries(TripHistoryScope? selected)
    {
        if (providers?.Fleet is not { } fleet)
        {
            return [];
        }

        var signedIn = lastSnapshot?.SignedIn == true;
        var display = AppDisplayPreferences.CreateFormatPolicy(preferences);
        var trayStyle = preferences?.Get(SettingsPreferences.StatusbarDisplayOption) ?? "battery";
        var showBattery = trayStyle is "battery" or "battery-and-range";
        var showRange = trayStyle is "range" or "battery-and-range";
        var showReadouts = trayStyle is not "icon-only";
        return fleet.VisibleVehicles.Select(vehicle =>
        {
            var reading = refresh?.Read(vehicle.Scope)?.Snapshot;
            var battery = NowTelemetry.Number(reading, VolvoProvider.BatteryChargeLevelKey);
            var fuel = NowTelemetry.Number(reading, VolvoProvider.FuelLevelKey);
            var range = NowTelemetry.Number(reading, VolvoProvider.ElectricRangeKey)
                ?? NowTelemetry.Number(reading, NowTelemetry.FuelRange);
            var locked = NowTelemetry.Flag(reading, NowTelemetry.Locked);
            var batteryText = showReadouts && showBattery && battery is >= 0 and <= 100
                ? battery.Value.ToString("0.#", CultureInfo.CurrentCulture) + "%"
                : null;
            if (batteryText is not null
                && VehicleReadouts.ChargingStateOf(reading) is DomainChargingState.Charging
                    or DomainChargingState.SmartCharging)
            {
                batteryText += " · " + Localized("TrayFleetCharging", "charging");
            }

            return new TrayFleetEntry(
                CarId(vehicle),
                VehicleDisplayName(vehicle),
                PrivacyRedactionEnabled ? string.Empty : VinSuffix(vehicle.Vin),
                selected is { } scope && vehicle.Scope == scope,
                !signedIn,
                batteryText,
                showReadouts && showBattery && fuel is >= 0 and <= 100
                    ? Localized("TrayFleetFuelFormat", "{0}% fuel",
                        fuel.Value.ToString("0.#", CultureInfo.CurrentCulture))
                    : null,
                showReadouts && showRange && range is >= 0
                    ? display.FormatDistance(range.Value)
                    : null,
                showReadouts
                    ? locked switch
                    {
                        true => Localized("TrayMenuLocked", "Locked"),
                        false => Localized("TrayMenuUnlocked", "Unlocked"),
                        _ => null
                    }
                    : null);
        }).ToArray();
    }

    private string? TraySignInHint(IReadOnlyList<TrayFleetEntry> entries) =>
        entries.Count > 0 && lastSnapshot?.SignedIn == false
            ? Localized("TraySignInAgain", "Sign in again: Hisingen cannot refresh")
            : null;

    private static string VinSuffix(string vin) =>
        string.IsNullOrWhiteSpace(vin)
            ? string.Empty
            : vin.Length <= 4 ? vin.ToUpperInvariant() : vin[^4..].ToUpperInvariant();

    /// <summary>The fleet tooltip for the tray icon. Null leaves the single-car tooltip in charge.</summary>
    internal TrayFleetTooltip? TrayFleetTooltipFor(string title)
    {
        var entries = TrayFleetEntries(providers?.Fleet.Selected?.Scope);
        return entries.Count == 0
            ? null
            : new TrayFleetTooltip(title, entries, [], TraySignInHint(entries));
    }

    /// <summary>
    /// Whether a tray outcome banner may post under one notification snapshot: the snapshot
    /// folds the Notifications feature gate and the master switch into its families, so no
    /// enabled family reads as master-off (feature or master off), and quiet hours still apply.
    /// </summary>
    internal static bool ShouldPostTrayOutcome(NotificationPolicy policy, DateTimeOffset now) =>
        policy.AnyEventEnabled && !policy.IsQuietHour(now);

    /// <summary>The scrubbed tray outcome body, with the reader's private-details choice from
    /// the same snapshot instead of a hardcoded always-scrub.</summary>
    internal static string TrayOutcomeBody(
        NotificationPolicy policy, string title, string text, string? vehicleId) =>
        Redactor.Redact(
            new NotificationDraft(
                NotificationKind.VehicleWarning, title, text, false, vehicleId ?? string.Empty),
            privateDetailsEnabled: policy.PrivateDetails).Body;

    /// <summary>
    /// A native banner for a tray command whose outcome would otherwise land in a hidden
    /// window. The text is scrubbed first; the snapshot's effective master switch (the
    /// Notifications feature gate folded into the raw master switch) and quiet hours apply.
    /// </summary>
    internal void NotifyTrayCommandOutcome(string text, string? vehicleId = null)
    {
        if (string.IsNullOrWhiteSpace(text) || preferences is not { } store)
        {
            return;
        }

        if (vehicleId is { Length: > 0 } vin && IsNotificationMuted(vin))
        {
            return;
        }

        try
        {
            var policy = NotificationPreferences.Snapshot(store);
            if (!ShouldPostTrayOutcome(policy, DateTimeOffset.Now))
            {
                return;
            }

            var title = Localized("TrayCommandOutcomeTitle", "Hisingen");
            var body = TrayOutcomeBody(policy, title, text, vehicleId);
            var notification = new AppNotificationBuilder()
                .AddText(title)
                .AddText(body)
                .SetTag("hisingen.tray")
                .SetGroup("hisingen.notices")
                .BuildNotification();
            notification.ExpiresOnReboot = false;
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception exception)
        {
            StartupLog.Write("tray-outcome-notification", exception);
        }
    }

    /// <summary>
    /// The tray's charge-finish instant, anchored to the report time exactly like the compact
    /// panel's <see cref="CompactMinutesToTarget"/>: the estimate was made when the car
    /// reported, so the fetch lag is subtracted instead of restarting the countdown at fetch
    /// time. An estimate already elapsed at the report anchor shows no finish. Without a
    /// report time the fetch instant stays the anchor, as on the compact panel.
    /// </summary>
    internal static DateTimeOffset? ChargeFinishAtOf(
        ReadingSnapshot? reading, double? minutesToTarget, DateTimeOffset now)
    {
        if (reading is not { } read || minutesToTarget is not { } minutes
            || minutes < 0 || minutes > 10080)
        {
            return null;
        }

        if (NewestReportTime(reading) is { } reported)
        {
            var anchored = minutes - (read.FetchedAt - reported).TotalMinutes;
            if (anchored <= 0)
            {
                return null;
            }

            var finish = reported.AddMinutes(minutes);
            return finish > now ? finish : null;
        }

        var estimate = read.FetchedAt.AddMinutes(minutes);
        return estimate > now ? estimate : null;
    }

    private TrayMenuInputs TrayMenuInputsOf(
        SessionRefreshResult result, NowVehicleSnapshot now, ReadingSnapshot? reading,
        double? minutesToTarget, bool exterior)
    {
        var finish = !result.IsCached && !result.IsOffline && result.Tray.IsCharging
            ? ChargeFinishAtOf(reading, minutesToTarget, DateTimeOffset.UtcNow)
            : null;

        var renderedCarId = now.SelectedCarId;
        var cars = providers?.Fleet.VisibleVehicles
            .Select(vehicle => new TrayCarInput(
                CarId(vehicle),
                VehicleDisplayName(vehicle),
                CarId(vehicle) == renderedCarId))
            .ToArray() ?? Array.Empty<TrayCarInput>();
        var display = preferences?.Get(SettingsPreferences.StatusbarDisplayOption) ?? "battery";
        var showBattery = display is not ("range" or "icon-only");
        var showRange = display is "battery-and-range" or "range" or "battery-and-power"
            or "charging-aware" or "compact-charging";
        return new TrayMenuInputs
        {
            HasCar = result.Selected,
            CarName = now.ModelName,
            BatteryText = showBattery ? now.BatteryText : null,
            RangeText = showRange ? now.RangeText : null,
            IsOffline = result.IsOffline || result.IsCached,
            CriticalText = result.Tray.AlarmTriggered
                ? Localized("TrayCriticalAlarm", "Alarm triggered")
                : VehicleReadouts.ChargingStateOf(reading) == DomainChargingState.Fault
                    || ConnectionOf(reading) == DomainChargerConnection.Fault
                        ? Localized("TrayCriticalChargingFault", "Charging fault")
                        : null,
            IsLocked = exterior ? NowTelemetry.Flag(reading, NowTelemetry.Locked) : null,
            CheckedAt = reading?.FetchedAt,
            ChargeFinishAt = finish,
            Cars = cars
        };
    }
}
