using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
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
using System.Net.NetworkInformation;
using Windows.Graphics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Windows.ApplicationModel.Resources;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class App
{
    private void WireTray(MainWindow main, WindowsPackageUpdater? updater)
    {
        var tray = main.Tray;
        if (tray is null)
        {
            return;
        }

        tray.SetChargingAnimation(true);
        compactPanel?.SetTrayActions(() => main.BuildTrayAccessibilityActions(this, OnRefreshRequested));

        // Select and KeySelect drive the controller, never the expanded window.
        tray.TogglePanel += anchor => Enqueue(() => panelController?.Toggle(
            new ShellPoint(anchor.Point.X, anchor.Point.Y),
            new ShellRect(anchor.Bounds.X, anchor.Bounds.Y, anchor.Bounds.Width, anchor.Bounds.Height)));
        tray.OpenCompactPanel += anchor => Enqueue(() => panelController?.OpenCompact(
            new ShellPoint(anchor.Point.X, anchor.Point.Y),
            new ShellRect(anchor.Bounds.X, anchor.Bounds.Y, anchor.Bounds.Width, anchor.Bounds.Height)));
        tray.OpenMainWindow += () => Enqueue(ShowExpanded);
        tray.RefreshRequested += () => Enqueue(OnRefreshRequested);
        tray.SettingsRequested += () => Enqueue(() =>
        {
            ShowExpanded();
            main.OpenSettings();
        });
        tray.SwitchCarRequested += id => Enqueue(() => SwitchCar(id));
        tray.Quit += Quit;

        if (updater is not null)
        {
            tray.UpdateCheckRequested += () => Enqueue(async () =>
            {
                ShowExpanded();
                var result = await main.CheckForPackageUpdateAsync(updater);
                main.ShowUpdateStatus(result.Message);
            });
        }
    }

    private static string CarId(FleetVehicle vehicle) =>
        string.Join('', vehicle.Provider, vehicle.AccountId, vehicle.Vin);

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

    private TrayMenuInputs TrayMenuInputsOf(
        SessionRefreshResult result, NowVehicleSnapshot now, ReadingSnapshot? reading,
        double? minutesToTarget, bool exterior)
    {
        if (PrivacyRedactionEnabled)
        {
            return TrayMenuInputs.Empty;
        }

        DateTimeOffset? finish = null;
        if (!result.IsCached && !result.IsOffline && result.Tray.IsCharging
            && minutesToTarget is >= 0 and <= 10080 && reading is { } read)
        {
            var estimate = read.FetchedAt.AddMinutes(minutesToTarget.Value);
            finish = estimate > DateTimeOffset.UtcNow ? estimate : null;
        }

        var renderedCarId = now.SelectedCarId;
        var cars = providers?.Fleet.VisibleVehicles
            .Select(vehicle => new TrayCarInput(
                CarId(vehicle),
                VehicleDisplayName(vehicle),
                CarId(vehicle) == renderedCarId))
            .ToArray() ?? Array.Empty<TrayCarInput>();
        return new TrayMenuInputs
        {
            HasCar = result.Selected,
            CarName = now.ModelName,
            BatteryText = now.BatteryText,
            RangeText = now.RangeText,
            IsOffline = result.IsOffline || result.IsCached,
            IsLocked = exterior ? NowTelemetry.Flag(reading, NowTelemetry.Locked) : null,
            CheckedAt = reading?.FetchedAt,
            ChargeFinishAt = finish,
            Cars = cars
        };
    }
}
