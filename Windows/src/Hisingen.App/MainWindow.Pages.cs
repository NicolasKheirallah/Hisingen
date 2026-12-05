using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.History;
using Hisingen.Persistence.Lifecycle;
using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.App.Views.History;
using Hisingen.App.Views.Settings;
using Hisingen.Domain;
using Hisingen.Persistence.Auth;
using Hisingen.Persistence.Automation;
using Hisingen.Persistence.Commands;
using Hisingen.Persistence.Energy;
using Hisingen.Persistence.Preferences;
using Hisingen.Persistence.Providers;
using Hisingen.Persistence.Refresh;
using Hisingen.Persistence.Security;
using Hisingen.Persistence.Trips;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class MainWindow
{
    private void ComposePages()
    {
        TryAddSurfaceTab(ViewSurface.Now, () => new NowPage());
        TryAddSurfaceTab(ViewSurface.Plan, () => new PlanPage());
        TryAddSurfaceTab(ViewSurface.Log, () => new LogPage());
        TryAddSurfaceTab(ViewSurface.Car, () => new CarPage());

        try
        {
            settingsPage = preferences is null
                ? new SettingsPage()
                : new SettingsPage(preferences, launchAtLogin);
            settingsPage.Diagnostics = diagnostics;
            settingsPage.PreferencesChanged += OnSettingsPreferencesChanged;
            settingsPage.VehicleDataEnabled += () => RefreshRequested?.Invoke();
            settingsPage.FloatingAutoShowChanged += () => FloatingAutoShowChanged?.Invoke();
            // BUG-30: the account destination raises this with its stable id, so Cancel/Skip is
            // never the end of the road. The host owns the HWND used by import/export pickers.
            settingsPage.SignInRequested += OnSettingsSignInRequested;
            settingsPage.WindowHandle = WindowNative.GetWindowHandle(this);
            WireSettingsActions();
            // SignedIn and EnabledFeatures are set by App's projection, not assumed here.
            SettingsButton.Visibility = Visibility.Visible;
            RefreshButton.Visibility = Visibility.Visible;
        }
        catch (Exception exception)
        {
            StartupLog.Write("page-settings", exception);
        }

        if (surfaceTabs.TryGetValue(ViewSurface.Now, out var nowTab))
        {
            MainTabs.SelectedItem = nowTab;
        }
        else if (surfaceTabs.Count > 0)
        {
            MainTabs.SelectedItem = MainTabs.Items[0];
        }
        else
        {
            SelectSettings();
        }

        UpdateTitleBarLayout();
    }

    /// <summary>Settings' account destination asks to add an account; onboarding is the way back in.</summary>
    private void OnSettingsSignInRequested(object? sender, string stableId)
    {
        if (string.IsNullOrWhiteSpace(stableId)
            || string.Equals(stableId, "account", StringComparison.Ordinal))
        {
            OpenAccountSetup();
        }
    }

    private void TryAddSurfaceTab(ViewSurface surface, Func<UIElement> create)
    {
        try
        {
            var page = create();
            var item = new SelectorBarItem
            {
                Text = Localized("Tab." + ViewSurfaces.Token(surface) + ".Header",
                    BuiltInTabs.Title(ViewSurfaces.Tab(surface))),
                Tag = ViewSurfaces.Token(surface)
            };
            if (Application.Current.Resources.TryGetValue("HisTabStripItemStyle", out var style)
                && style is Style tabStyle)
            {
                item.Style = tabStyle;
            }

            AutomationProperties.SetName(item, ViewSurfaces.AccessibleName(surface));
            WirePage(page);
            MainTabs.Items.Add(item);
            tabPages[item] = page;
            surfaceTabs[surface] = item;
        }
        catch (Exception exception)
        {
            StartupLog.Write("page-" + ViewSurfaces.Token(surface), exception);
        }
    }

    private void OnTabSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (suppressTabSelection)
        {
            return;
        }

        if (sender.SelectedItem is SelectorBarItem item && tabPages.TryGetValue(item, out var page))
        {
            ShowPage(page, settings: false);
        }
    }

    private void OnSettingsButtonClick(object sender, RoutedEventArgs args) => SelectSettings();

    private void OnRefreshButtonClick(object sender, RoutedEventArgs args) => RequestRefresh();

    /// <summary>Pages are kept alive and swapped in place, so each tab keeps its own state.</summary>
    private void ShowPage(UIElement page, bool settings)
    {
        PageHost.Content = page;
        SettingsUnderline.Opacity = settings ? 1 : 0;
    }

    private void SelectSettings()
    {
        if (settingsPage is null)
        {
            return;
        }

        suppressTabSelection = true;
        try
        {
            MainTabs.SelectedItem = null;
        }
        finally
        {
            suppressTabSelection = false;
        }

        ShowPage(settingsPage, settings: true);
    }

    /// <summary>The nth tab in reading order, Settings last, as the Ctrl+number shortcuts count them.</summary>
    private void SelectTabByIndex(int index)
    {
        if (onboardingActive)
        {
            return;
        }

        var order = new[] { ViewSurface.Now, ViewSurface.Plan, ViewSurface.Log, ViewSurface.Car }
            .Where(surfaceTabs.ContainsKey)
            .ToList();
        if (index < order.Count)
        {
            SelectSurface(order[index]);
        }
        else if (index == order.Count)
        {
            SelectSettings();
        }
    }

    private void InstallShortcuts()
    {
        try
        {
            RootPanel.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
            for (var number = 1; number <= 9; number++)
            {
                var index = number - 1;
                AddShortcut(VirtualKey.Number1 + index, VirtualKeyModifiers.Control, () => SelectTabByIndex(index));
            }

            AddShortcut(VirtualKey.R, VirtualKeyModifiers.Control, RequestRefresh);
            AddShortcut(VirtualKey.F5, VirtualKeyModifiers.None, RequestRefresh);
            AddShortcut((VirtualKey)0xBC, VirtualKeyModifiers.Control, () =>
            {
                if (!onboardingActive)
                {
                    SelectSettings();
                }
            });
        }
        catch (Exception exception)
        {
            StartupLog.Write("shortcuts", exception);
        }
    }

    private void AddShortcut(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            try
            {
                action();
            }
            catch (Exception exception)
            {
                StartupLog.Write("shortcut", exception);
            }
        };
        RootPanel.KeyboardAccelerators.Add(accelerator);
    }

    private void RequestRefresh()
    {
        if (!onboardingActive)
        {
            RefreshRequested?.Invoke();
        }
    }

    private void WirePage(object page)
    {
        switch (page)
        {
            case NowPage now:
                now.SetAmbientMotionAllowed(AppWindow.IsVisible);
                now.NavigateRequested += OnNavigateRequested;
                now.SettingsRequested += OnSettingsRequested;
                now.CommandRequested += OnCommandRequested;
                now.CarSelected += (_, id) => NowCarSelected?.Invoke(id);
                now.LimitEditRequested += OnNowLimitEditRequested;
                now.PlannerOpenPlanRequested += (_, _) => SelectSurface(ViewSurface.Plan);
                now.HomeChargerActionRequested += async (_, action) =>
                {
                    if (action == NowHomeChargerAction.SignIn)
                    {
                        OnSettingsRequested(now, "homeCharging");
                    }
                    else if (action is NowHomeChargerAction.OpenPlan or NowHomeChargerAction.EditPlan)
                    {
                        SelectSurface(ViewSurface.Plan);
                    }
                    else if (lastNowSnapshot?.SelectedCarId is { } selected && Application.Current is App app)
                    {
                        await app.RequestNowChargerActionAsync(selected, action);
                    }
                };
                now.ReceiptActionRequested += (_, action) =>
                {
                    if (action == NowReceiptAction.Verify)
                    {
                        RefreshRequested?.Invoke();
                    }
                    else if (action == NowReceiptAction.Dismiss && lastNowSnapshot?.Receipt?.ReceiptId is { } receiptId
                        && session?.SelectedScope() is { } scope && lastNowSnapshot.SelectedCarId == VehicleId(scope))
                    {
                        DismissCommandReceipt?.Invoke(receiptId);
                    }
                };
                ApplyNow(now, new NowVehicleSnapshot(
                    new NowPlacementContext(null, default(NowCardTelemetry), false),
                    IsSignedIn: false,
                    ReducedMotion: ReducedMotion));
                break;
            case PlanPage plan:
                plan.NavigateRequested += OnNavigateRequested;
                plan.SettingsRequested += OnSettingsRequested;
                plan.HomeChargerActionRequested += async (vehicle, action) =>
                {
                    if (Application.Current is App app)
                    {
                        await app.RequestNowChargerActionAsync(vehicle, action);
                    }
                };
                plan.ApplyAvailability(false, false, false, false);
                plan.ApplySchedules(null, DateTimeOffset.UtcNow);
                plan.ConfigureClimateTemperature(null, null);
                plan.ConfigureClimateHeat(null, null, null, null);
                plan.ApplyFigures(null);
                plan.ApplyError(null);
                break;
            case LogPage log:
                log.NavigateRequested += OnNavigateRequested;
                log.SettingsRequested += OnSettingsRequested;
                log.HistoryRefreshRequested += OnHistoryRefreshRequested;
                log.WindowHandle = WindowNative.GetWindowHandle(this);
                log.ApplyFormatPolicy(AppDisplayPreferences.CreateFormatPolicy(preferences));
                log.TripPurposeRequested += OnTripPurposeRequested;
                log.TripVisibilityRequested += OnTripVisibilityRequested;
                log.ApplySamples(null);
                log.ApplyTrips(null);
                log.ApplyChargingSessions(null);
                break;
            case CarPage car:
                car.NavigateRequested += OnNavigateRequested;
                car.SettingsRequested += OnSettingsRequested;
                car.ApplyContext(false, false, false, null);
                car.ApplySpecifications(null);
                break;
        }
    }

    private void OnHistoryRefreshRequested(object? sender, EventArgs args) =>
        HistoryRefreshRequested?.Invoke();

    private void OnNavigateRequested(object? sender, ViewSurface surface) =>
        SelectSurface(surface);

    private void OnSettingsRequested(object? sender, string stableId)
    {
        // Now's empty state asks for the account destination. With no car connected, the way to
        // add an account is the sign-in, so it opens there rather than an account list.
        if (stableId == "account" && session is { } host && host.SelectedScope() is null)
        {
            OpenAccountSetup();
            return;
        }

        if (settingsPage is null)
        {
            return;
        }

        SelectSettings();
        settingsPage.SelectDestination(stableId);
    }

    private void OnTripPurposeRequested(object? sender, (string TripId, string Purpose) value)
    {
        if (historyStore is null || session?.SelectedScope() is not { } scope)
        {
            return;
        }

        try
        {
            historyStore.Append(scope, HistoryKind.TripPurpose, DateTimeOffset.UtcNow,
                JsonSerializer.Serialize(new { id = value.TripId, purpose = value.Purpose }));
        }
        catch (Exception exception)
        {
            StartupLog.Write("trip-purpose", exception);
        }
    }

    private void OnTripVisibilityRequested(object? sender, (string TripId, bool Hidden) value)
    {
        if (historyStore is null || session?.SelectedScope() is not { } scope)
        {
            return;
        }

        try
        {
            historyStore.Append(scope,
                value.Hidden ? HistoryKind.HiddenTrip : HistoryKind.TripPurpose, DateTimeOffset.UtcNow,
                JsonSerializer.Serialize(new { id = value.TripId, hidden = value.Hidden }));
        }
        catch (Exception exception)
        {
            StartupLog.Write("trip-visibility", exception);
        }
    }

    private void SelectSurface(ViewSurface surface)
    {
        if (surfaceTabs.TryGetValue(surface, out var item))
        {
            MainTabs.SelectedItem = item;
        }
    }

    /// <summary>Opens a surface from a shell activation such as a jump-list task.</summary>
    public void OpenSurface(ViewSurface surface) => DispatcherQueue.TryEnqueue(() => SelectSurface(surface));

    private T? FindPage<T>() where T : UIElement
    {
        foreach (var pair in tabPages)
        {
            if (pair.Value is T typed)
            {
                return typed;
            }
        }

        return null;
    }
}
