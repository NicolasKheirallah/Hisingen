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
    private bool narrowTabStrip;
    private bool tabStripSizeHooked;

    private void ComposePages()
    {
        LoadTabComposition();
        ComposeTabBar();
        startupMilestoneProbe?.Invoke("startup-window-tabbar");
        if (!tabStripSizeHooked)
        {
            tabStripSizeHooked = true;
            // Density keys off the header width, so re-evaluate when the header (window) resizes;
            // the Auto-sized bar alone does not resize with the window. The bar hook covers
            // rebuilds where new items change its content width at a fixed window size.
            HeaderRoot.SizeChanged += (_, _) => UpdateTabStripDensity();
            MainTabs.SizeChanged += (_, _) => UpdateTabStripDensity();
        }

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

        startupMilestoneProbe?.Invoke("startup-window-settings-page");
        SelectInitialSurface();
        UpdateTitleBarLayout();
    }

    /// <summary>
    /// Reads the saved tab composition once for the shell. A corrupt value falls back to the
    /// shipped layout so the window still opens; the settings editor keeps its own read-only
    /// failure state so a bad value is not overwritten.
    /// </summary>
    private void LoadTabComposition()
    {
        try
        {
            tabCompositionJson = preferences?.Get(TabLayoutSection.CompositionKey) ?? string.Empty;
            tabComposition = TabComposition.FromJson(tabCompositionJson);
        }
        catch (Exception exception)
        {
            StartupLog.Write("tab-composition", exception);
            tabCompositionJson = string.Empty;
            tabComposition = TabComposition.Default;
        }
    }

    /// <summary>Keeps the current surface when a settings edit rebuilds the bar, if it is still shown.</summary>
    private void SelectInitialSurface()
    {
        if (surfaceTabs.TryGetValue(ViewSurface.Now, out var nowTab))
        {
            MainTabs.SelectedItem = nowTab;
        }
        else if (MainTabs.Items.Count > 0)
        {
            MainTabs.SelectedItem = MainTabs.Items[0];
        }
        else
        {
            SelectSettings();
        }
    }

    /// <summary>
    /// Draws the tab bar from the saved composition. Hidden tabs are not created, the reader's
    /// order is kept, and a reader-built tab gets a composed page. Built-in pages stay alive
    /// across a rebuild so their own state is not thrown away by a settings edit.
    /// </summary>
    private void ComposeTabBar()
    {
        // While Settings is the hosted surface there is no tab to restore: re-selecting the
        // tab that was selected before Settings opened would raise its SelectionChanged
        // after the suppression below lifts and swap PageHost out of Settings (live136:
        // applying Appearance landed on Plan/Car, the last tab before Settings). The tab
        // selection stays cleared, exactly as SelectSettings leaves it.
        var settingsShowing = PageHost.Content is SettingsPage;
        var previous = !settingsShowing
            && MainTabs.SelectedItem is SelectorBarItem selected
            && tabPages.TryGetValue(selected, out var page) ? page : null;
        suppressTabSelection = true;
        try
        {
            MainTabs.Items.Clear();
            tabPages.Clear();
            surfaceTabs.Clear();
        }
        finally
        {
            suppressTabSelection = false;
        }

        foreach (var tab in TabRuntimePlan.Build(tabComposition))
        {
            if (tab.Surface is { } surface)
            {
                TryAddSurfaceTab(surface, tab);
            }
            else
            {
                TryAddCustomTab(tab);
            }
        }

        suppressTabSelection = true;
        try
        {
            if (previous is not null && tabPages.Values.Contains(previous))
            {
                MainTabs.SelectedItem = tabPages.First(pair => ReferenceEquals(pair.Value, previous)).Key;
            }
        }
        finally
        {
            suppressTabSelection = false;
        }
    }

    /// <summary>
    /// P3-35: below 620 DIP of header width the tab strip drops labels and keeps glyph plus the
    /// accessible name, rather than overflowing or hiding surfaces. Settings is unaffected.
    /// Measured on HeaderRoot (the full window width), not MainTabs: the SelectorBar sits in an
    /// Auto column and reports only its content width, which stays below the threshold at any
    /// window size and would pin the strip to icons permanently.
    /// </summary>
    private void UpdateTabStripDensity()
    {
        var narrow = HeaderRoot.ActualWidth is > 0 and < 620;
        if (narrow == narrowTabStrip)
        {
            return;
        }

        narrowTabStrip = narrow;
        foreach (var item in MainTabs.Items.OfType<SelectorBarItem>())
        {
            var name = AutomationProperties.GetName(item);
            if (narrow)
            {
                item.Icon ??= new FontIcon
                {
                    Glyph = item.Tag switch
                    {
                        "now" => "\uE80F",
                        "plan" => "\uE787",
                        "log" => "\uE81C",
                        "car" => "\uE7C0",
                        _ => "\uE8B7"
                    }
                };
                item.Text = string.Empty;
            }
            else
            {
                item.Text = string.IsNullOrWhiteSpace(name) ? item.Text : name;
            }
        }
    }

    /// <summary>Applies a settings edit to the running shell without a restart.</summary>
    private void ReloadTabComposition()
    {
        var json = preferences?.Get(TabLayoutSection.CompositionKey) ?? string.Empty;
        if (string.Equals(json, tabCompositionJson, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            tabComposition = TabComposition.FromJson(json);
            tabCompositionJson = json;
        }
        catch (Exception exception)
        {
            StartupLog.Write("tab-composition", exception);
            return;
        }

        ComposeTabBar();
        if (MainTabs.SelectedItem is null && PageHost.Content is not SettingsPage)
        {
            SelectInitialSurface();
        }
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

    private void TryAddSurfaceTab(ViewSurface surface, TabRuntimeTab tab)
    {
        try
        {
            if (!builtInPages.TryGetValue(surface, out var page))
            {
                page = CreateSurfacePage(surface);
                if (page is null)
                {
                    return;
                }

                builtInPages[surface] = page;
                WirePage(page);
                startupMilestoneProbe?.Invoke("startup-window-page-" + ViewSurfaces.Token(surface));
            }

            if (page is PlanPage plan)
            {
                plan.ApplyTabComposition(tabComposition);
            }
            else if (page is LogPage log)
            {
                log.ApplyTabComposition(tabComposition);
            }
            else if (page is CarPage car)
            {
                car.ApplyTabComposition(tabComposition);
            }

            var item = TabItem(surface, tab.Title);
            MainTabs.Items.Add(item);
            tabPages[item] = page;
            surfaceTabs[surface] = item;
        }
        catch (Exception exception)
        {
            StartupLog.Write("page-" + ViewSurfaces.Token(surface), exception);
        }
    }

    private UIElement? CreateSurfacePage(ViewSurface surface) => surface switch
    {
        ViewSurface.Now => new NowPage(),
        ViewSurface.Plan => new PlanPage(),
        ViewSurface.Log => new LogPage(),
        ViewSurface.Car => new CarPage(),
        _ => null
    };

    private SelectorBarItem TabItem(ViewSurface surface, string title)
    {
        var item = new MainTabItem
        {
            SelectionRequested = OnTabAutomationSelected,
            Text = string.IsNullOrWhiteSpace(title)
                ? Localized("Tab." + ViewSurfaces.Token(surface) + ".Header",
                    BuiltInTabs.Title(ViewSurfaces.Tab(surface)))
                : title,
            Tag = ViewSurfaces.Token(surface)
        };
        ApplyTabStripStyle(item);
        AutomationProperties.SetName(item, ViewSurfaces.AccessibleName(surface));
        return item;
    }

    // The keyed strip style targets SelectorBarItem; WinUI can reject applying it in
    // code to the MainTabItem runtime type (0x800F1000 in unpackaged builds). A rejected
    // style must never abort tab creation: the item keeps the default style instead.
    private static void ApplyTabStripStyle(SelectorBarItem item)
    {
        if (Application.Current.Resources.TryGetValue("HisTabStripItemStyle", out var style)
            && style is Style tabStyle)
        {
            try
            {
                item.Style = tabStyle;
            }
            catch (Exception exception)
            {
                StartupLog.Write("tab-item-style", exception);
            }
        }
    }

    private void TryAddCustomTab(TabRuntimeTab tab)
    {
        try
        {
            var page = new ComposedTabPage();
            page.Apply(tab);
            page.OpenSourceRequested += (_, surface) => SelectSurface(surface);
            var item = new MainTabItem
            {
                SelectionRequested = OnTabAutomationSelected,
                Text = tab.Title,
                Tag = tab.Ref.StorageKey
            };
            ApplyTabStripStyle(item);
            AutomationProperties.SetName(item, tab.Title);
            MainTabs.Items.Add(item);
            tabPages[item] = page;
        }
        catch (Exception exception)
        {
            StartupLog.Write("page-custom-tab", exception);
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

    /// <summary>
    /// A UIA SelectionItem Select() on a tab (MainTabItem's peer): activate the tab and
    /// dismiss the Settings surface exactly like a click. The stock peer's Select only
    /// sets the item's IsSelected flag, which does not raise SelectionChanged when the
    /// bar has no selection (Settings open), so without this the overlay stayed while
    /// automation reported success. Pointer input is untouched: it still arrives
    /// through OnTabSelectionChanged above.
    /// </summary>
    private void OnTabAutomationSelected(SelectorBarItem item)
    {
        try
        {
            if (suppressTabSelection || !tabPages.TryGetValue(item, out var page))
            {
                return;
            }

            suppressTabSelection = true;
            try
            {
                MainTabs.SelectedItem = item;
            }
            finally
            {
                suppressTabSelection = false;
            }

            ShowPage(page, settings: false);
        }
        catch (Exception exception)
        {
            StartupLog.Write("tab-automation-select", exception);
        }
    }

    private void OnSettingsButtonClick(object sender, RoutedEventArgs args) => SelectSettings();

    private void OnAppMenuClick(object sender, RoutedEventArgs args)
    {
        if (sender is not Button button)
        {
            return;
        }

        var flyout = new MenuFlyout();
        var refresh = new MenuFlyoutItem
        {
            Text = Localized("TrayMenuRefresh", "Refresh"),
            Icon = new FontIcon { Glyph = "\uE72C" }
        };
        refresh.Click += (_, _) => RequestRefresh();
        flyout.Items.Add(refresh);

        var settings = new MenuFlyoutItem
        {
            Text = Localized("TrayMenuSettings", "Settings."),
            Icon = new FontIcon { Glyph = "\uE713" }
        };
        settings.Click += (_, _) => SelectSettings();
        flyout.Items.Add(settings);

        var updates = new MenuFlyoutItem
        {
            Text = Localized("TrayMenuCheckForUpdates", "Check for Updates."),
            Icon = new FontIcon { Glyph = "\uE895" }
        };
        updates.Click += (_, _) =>
        {
            SelectSettings();
            settingsPage?.SelectDestination("updates");
        };
        flyout.Items.Add(updates);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var about = new MenuFlyoutItem
        {
            Text = Localized("MenuAbout", "About Hisingen"),
            Icon = new FontIcon { Glyph = "\uE946" }
        };
        about.Click += async (_, _) => await ShowAboutDialogAsync();
        flyout.Items.Add(about);

        var quit = new MenuFlyoutItem
        {
            Text = Localized("QuitHisingen", "Quit Hisingen"),
            Icon = new FontIcon { Glyph = "\uE7E8" }
        };
        quit.Click += (_, _) => (Application.Current as App)?.RequestQuit();
        flyout.Items.Add(quit);

        flyout.ShowAt(button);
    }

    private async Task ShowAboutDialogAsync()
    {
        try
        {
            var version = GetType().Assembly.GetName().Version?.ToString() ?? "development";
            var dialog = new ContentDialog
            {
                XamlRoot = RootPanel.XamlRoot,
                PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
                CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
                Title = "Hisingen",
                Content = Localized("Parity.AboutProduct", "Hisingen for Windows") + "\n"
                    + Localized("AboutVersion", "Version") + " " + version + "\n\n"
                    + Localized("AboutDescription",
                        "A native Windows companion for Polestar and Volvo."),
                CloseButtonText = Localized("NoticeClose", "Close"),
                DefaultButton = ContentDialogButton.Close
            };
            DialogTheme.Apply(dialog);
            await dialog.ShowAsync();
        }
        catch (Exception exception)
        {
            StartupLog.Write("about-dialog", exception);
        }
    }

    private void OnRefreshButtonClick(object sender, RoutedEventArgs args) => RequestRefresh();

    /// <summary>Pages are kept alive and swapped in place, so each tab keeps its own state.</summary>
    private void ShowPage(UIElement page, bool settings)
    {
        PageHost.Content = page;
        SettingsUnderline.Opacity = settings ? 1 : 0;
        if (page is NowPage now)
        {
            // Returning to Now must realize the latest snapshot's figures and controls: the
            // swap alone shows whatever the last (possibly detached or pre-compose) render
            // left, which is how the hero figures and the controls grid came up blank until
            // the next refresh projection happened to land.
            RePresentNowOnShow(now);
        }

        // The notice depends on which page is showing.
        if (noticeSnapshot is { } notice)
        {
            ApplyShellNotice(notice);
        }

        DispatcherQueue.TryEnqueue(ScrollCurrentPageToTop);
    }

    private void SelectSettings()
    {
        // Settings is an explicit destination: a connected reader still on Welcome lands
        // on the shell first, then on Settings, instead of the request no-oping.
        ExitWelcomeOnboardingToSignedInShell();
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

        if (settingsReadingsStale && PageHost.Content is not SettingsPage)
        {
            settingsReadingsStale = false;
            settingsPage.RefreshServices();
        }

        ShowPage(settingsPage, settings: true);
    }

    /// <summary>The nth tab in the bar's current order, Settings last, as Ctrl+number counts them.</summary>
    private void SelectTabByIndex(int index)
    {
        if (onboardingActive)
        {
            return;
        }

        var order = MainTabs.Items.OfType<SelectorBarItem>()
            .Where(item => tabPages.ContainsKey(item))
            .ToList();
        if (index < order.Count)
        {
            MainTabs.SelectedItem = order[index];
        }
        else if (index == order.Count)
        {
            SelectSettings();
        }
    }

    /// <summary>The keyboard equivalent of a tab swipe; it wraps and never enters onboarding.</summary>
    private void CycleTab(int offset)
    {
        if (onboardingActive)
        {
            return;
        }

        var order = MainTabs.Items.OfType<SelectorBarItem>()
            .Where(item => tabPages.ContainsKey(item))
            .ToList();
        if (order.Count < 2)
        {
            return;
        }

        var current = order.FindIndex(item => ReferenceEquals(item, MainTabs.SelectedItem));
        if (current < 0)
        {
            current = 0;
        }

        var next = ((current + offset) % order.Count + order.Count) % order.Count;
        MainTabs.SelectedItem = order[next];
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
            AddShortcut(VirtualKey.K, VirtualKeyModifiers.Control, ShowCommandPalette);
            AddShortcut(
                VirtualKey.D,
                VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
                OpenDashboardWindow);
            AddShortcut(
                VirtualKey.Left,
                VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
                () => CycleCar(-1));
            AddShortcut(
                VirtualKey.Right,
                VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
                () => CycleCar(1));
            AddShortcut(VirtualKey.PageUp, VirtualKeyModifiers.Control, () => CycleTab(-1));
            AddShortcut(VirtualKey.PageDown, VirtualKeyModifiers.Control, () => CycleTab(1));
            AddShortcut(VirtualKey.Home, VirtualKeyModifiers.Control, ScrollCurrentPageToTop);
            AddShortcut(VirtualKey.End, VirtualKeyModifiers.Control, ScrollCurrentPageToBottom);
            for (var car = 1; car <= 9; car++)
            {
                var index = car - 1;
                AddShortcut(
                    VirtualKey.Number1 + index,
                    VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
                    () => SelectCarByIndex(index));
            }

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

    /// <summary>P1-11/P3-40: the main dashboard is a window, not a tab; this raises it directly.</summary>
    private void OpenDashboardWindow()
    {
        ShowExpanded();
        Activate();
    }

    private void CycleCar(int offset)
    {
        var cars = lastNowSnapshot?.Cars ?? [];
        if (cars.Count < 2)
        {
            return;
        }

        var current = Array.FindIndex(
            cars.ToArray(),
            car => string.Equals(car.Id, lastNowSnapshot?.SelectedCarId, StringComparison.Ordinal));
        if (current < 0)
        {
            current = 0;
        }

        var next = ((current + offset) % cars.Count + cars.Count) % cars.Count;
        NowCarSelected?.Invoke(cars[next].Id);
    }

    private void SelectCarByIndex(int index)
    {
        var cars = lastNowSnapshot?.Cars ?? [];
        if (index >= 0 && index < cars.Count && cars[index].Id != lastNowSnapshot?.SelectedCarId)
        {
            NowCarSelected?.Invoke(cars[index].Id);
        }
    }

    /// <summary>Opens a built-in or custom tab by the stored key the compact panel supplies.</summary>
    internal void OpenTab(string storageKey)
    {
        if (string.IsNullOrWhiteSpace(storageKey))
        {
            return;
        }

        // A delegated compact tab is a navigation request: a connected reader still on
        // Welcome lands on the shell first, then on the requested tab.
        ExitWelcomeOnboardingToSignedInShell();

        if (TabRef.FromStorageKey(storageKey) is { } tab)
        {
            if (tab.BuiltIn == BuiltInTab.Settings)
            {
                SelectSettings();
                return;
            }

            if (tab.BuiltIn is { } builtIn)
            {
                SelectSurface(ViewSurfaces.FromTab(builtIn));
                return;
            }
        }

        foreach (var pair in tabPages)
        {
            if (string.Equals(pair.Key.Tag as string, storageKey, StringComparison.Ordinal))
            {
                MainTabs.SelectedItem = pair.Key;
                return;
            }
        }
    }

    private sealed record PaletteEntry(
        string Title, Action Run, bool IsEnabled = true, string? DisabledReason = null)
    {
        public string Display => IsEnabled || string.IsNullOrWhiteSpace(DisabledReason)
            ? Title
            : $"{Title} - {DisabledReason}";
    }

    /// <summary>A keyboard-first way to reach every shell surface and the seven macOS remote
    /// commands. Navigation stays local; every command row is enabled by the shared authority and
    /// dispatched through the same router, verifier and sink as a Now card or the tray.</summary>
    private async void ShowCommandPalette()
    {
        try
        {
            await ShowCommandPaletteCoreAsync();
        }
        catch (Exception exception)
        {
            AsyncFaults.Report("show-command-palette", exception,
                () => ShowFailureNotice("show-command-palette", Localized("AsyncActionFailed", "That did not finish. Check the car's status before trying again. Details are in the log.")));
        }
    }

    private async Task ShowCommandPaletteCoreAsync()
    {
        if (onboardingActive || RootPanel.XamlRoot is not { } root)
        {
            return;
        }

        var entries = new List<PaletteEntry>
        {
            new(Localized("PaletteDashboard", "Open Dashboard Window"), OpenDashboardWindow),
            new(Localized("PaletteNow", "Now"), () => SelectSurface(ViewSurface.Now)),
            new(Localized("PalettePlan", "Plan"), () => SelectSurface(ViewSurface.Plan)),
            new(Localized("PaletteLog", "Log"), () => SelectSurface(ViewSurface.Log)),
            new(Localized("PaletteCar", "Car"), () => SelectSurface(ViewSurface.Car)),
            new(Localized("PaletteSettings", "Settings"), SelectSettings),
            new(Localized("PaletteRefresh", "Refresh"), RequestRefresh),
            new(Localized("PaletteAbout", "About Hisingen"), () => _ = ShowAboutDialogAsync())
        };
        var cars = lastNowSnapshot?.Cars ?? [];
        if (cars.Count > 1)
        {
            entries.Add(new(Localized("PalettePreviousCar", "Previous car"), () => CycleCar(-1)));
            entries.Add(new(Localized("PaletteNextCar", "Next car"), () => CycleCar(1)));
            for (var index = 0; index < cars.Count && index < 9; index++)
            {
                var car = cars[index];
                entries.Add(new(
                    string.Format(Localized("PaletteSwitchCar", "Switch to {0}"), car.Name),
                    () => NowCarSelected?.Invoke(car.Id)));
            }
        }

        var remoteCommands = (Application.Current as App)?.BuildCommandPaletteRemoteCommands()
            ?? CommandPaletteCommands.Build(
                Localized("QuickControlUnavailable",
                    "Remote commands aren't connected in this session. Nothing was sent."),
                _ => null);
        foreach (var remote in remoteCommands)
        {
            entries.Add(new PaletteEntry(
                Localized(remote.TitleKey, remote.TitleFallback),
                () => RunRemoteCommand(remote),
                remote.IsEnabled,
                remote.DisabledReason));
        }

        var box = new AutoSuggestBox
        {
            PlaceholderText = Localized("PalettePlaceholder", "Type a destination or action"),
            TextMemberPath = nameof(PaletteEntry.Display),
            ItemsSource = entries
        };
        var reason = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(box);
        content.Children.Add(reason);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            PrimaryButtonStyle = (Style)Application.Current.Resources["HisPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["HisOutlinedButtonStyle"],
            Title = Localized("PaletteTitle", "Command palette"),
            Content = content,
            CloseButtonText = Localized("NoticeClose", "Close"),
            DefaultButton = ContentDialogButton.Close
        };
        DialogTheme.Apply(dialog);

        void RunRemoteCommand(CommandPaletteRemoteCommand remote)
        {
            if (lastNowSnapshot?.SelectedCarId is not { } vehicleId)
            {
                ShowCommandNotice(new CommandMessage(Localized("QuickControlNoCar",
                    "Select a car first. Nothing was sent.")));
                return;
            }

            RequestRemoteCommand(new NowCommandRequest(
                remote.Control, remote.Command, remote.Parameters,
                RequiresValue: false, VehicleId: vehicleId));
        }

        void Choose(PaletteEntry? entry)
        {
            if (entry is null)
            {
                return;
            }

            if (!entry.IsEnabled)
            {
                var text = entry.DisabledReason
                    ?? Localized("PaletteUnavailable", "This action is not available right now.");
                // The suggestion text is applied just after this event; show the reason last so a
                // programmatic TextChanged cannot clear it.
                DispatcherQueue.TryEnqueue(() =>
                {
                    reason.Text = text;
                    reason.Visibility = Visibility.Visible;
                });
                return;
            }

            dialog.Hide();
            entry.Run();
        }

        box.TextChanged += (_, args) =>
        {
            reason.Text = string.Empty;
            reason.Visibility = Visibility.Collapsed;
            var query = args.Reason == AutoSuggestionBoxTextChangeReason.UserInput
                ? box.Text?.Trim() : null;
            IEnumerable<PaletteEntry> filtered = string.IsNullOrEmpty(query)
                ? entries
                : entries.Where(entry => entry.Title.Contains(query, StringComparison.OrdinalIgnoreCase));
            box.ItemsSource = filtered;
            box.IsSuggestionListOpen = true;
        };
        box.SuggestionChosen += (_, args) => Choose(args.SelectedItem as PaletteEntry);
        box.QuerySubmitted += (_, args) =>
            Choose(args.ChosenSuggestion as PaletteEntry
                ?? (box.ItemsSource as IEnumerable<PaletteEntry>)?.FirstOrDefault());

        dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception exception)
        {
            StartupLog.Write("command-palette", exception);
        }
    }

    /// <summary>The settings command link toggles the same destination the button opens.</summary>
    internal void ToggleSettings()
    {
        if (PageHost.Content is SettingsPage)
        {
            SelectInitialSurface();
        }
        else
        {
            SelectSettings();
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
                now.ReceiptActionRequested += (_, request) => HandleReceiptAction(request);
                // A present that arrived before the tab bar existed is stored in
                // lastNowSnapshot but was never applied; wiring the page with that stored
                // snapshot keeps it instead of overwriting it with the blank no-car state.
                ApplyNow(now, lastNowSnapshot ?? new NowVehicleSnapshot(
                    new NowPlacementContext(null, default(NowCardTelemetry), false),
                    IsSignedIn: false,
                    ReducedMotion: ReducedMotion));
                break;
            case PlanPage plan:
                plan.NavigateRequested += OnNavigateRequested;
                plan.SettingsRequested += OnSettingsRequested;
                plan.ChargingCommandRequested += OnPlanChargingCommandRequested;
                plan.HomeChargerActionRequested += async (vehicle, action) =>
                {
                    if (Application.Current is App app)
                    {
                        await app.RequestNowChargerActionAsync(vehicle, action);
                    }
                };
                plan.ReceiptActionRequested += (_, request) => HandleReceiptAction(request);
                plan.RetryRequested += (_, _) => RefreshRequested?.Invoke();
                plan.ChargerTimerSaveRequested += async (_, draft) =>
                {
                    if (Application.Current is App app)
                    {
                        await app.SavePlanChargerTimerAsync(plan, draft);
                    }
                };
                plan.ApplyAvailability(false, false, false, false);
                plan.ApplyChargingFeature(false);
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
                log.SessionEditRequested += OnChargingSessionEditRequested;
                log.ApplySamples(null);
                log.ApplyTrips(null);
                log.ApplyChargingSessions(null);
                break;
            case CarPage car:
                car.NavigateRequested += OnNavigateRequested;
                car.SettingsRequested += OnSettingsRequested;
                car.RetryRequested += (_, _) => RefreshRequested?.Invoke();
                car.ApplyContext(false, false, false, null);
                car.ApplySpecifications(null);
                break;
        }
    }

    private void OnHistoryRefreshRequested(object? sender, EventArgs args) =>
        HistoryRefreshRequested?.Invoke();

    private void OnNavigateRequested(object? sender, ViewSurface surface) =>
        SelectSurface(surface);

    /// <summary>One receipt action path for Now and Plan: the receipt id selects the filed row,
    /// and the shell owns verify/retry/undo/authorize/dismiss.</summary>
    private void HandleReceiptAction(NowReceiptActionRequest request)
    {
        var receipts = lastNowSnapshot?.Receipts
            ?? (lastNowSnapshot?.Receipt is { } single
                ? new[] { single }
                : Array.Empty<CommandReceiptViewModel>());
        var receipt = request.ReceiptId is { } id
            ? receipts.FirstOrDefault(candidate => candidate.ReceiptId == id)
            : receipts.FirstOrDefault();
        switch (request.Action)
        {
            case NowReceiptAction.Verify:
                RefreshRequested?.Invoke();
                break;
            case NowReceiptAction.Dismiss when receipt?.ReceiptId is { } receiptId
                && session?.SelectedScope() is { } scope
                && lastNowSnapshot?.SelectedCarId == VehicleId(scope):
                DismissCommandReceipt?.Invoke(receiptId);
                break;
            case NowReceiptAction.Retry when receipt is not null:
                RetryReceipt(receipt);
                break;
            case NowReceiptAction.Authorize:
                OnRemoteAuthorizationRequested();
                break;
            case NowReceiptAction.Undo when receipt?.ReceiptId is { } undoId:
                AsyncFaults.FireAndForget("undo-receipt", () => UndoReceiptAsync(undoId));
                break;
            case NowReceiptAction.DismissFeedback:
                ShowCommandNotice(null);
                ClearControlFeedback();
                break;
        }
    }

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

    /// <summary>
    /// Persists reader-owned session facts through the history store. Only the fields the editor
    /// supplied are merged, so an empty box cannot erase a charger's measured total.
    /// </summary>
    private void OnChargingSessionEditRequested(object? sender, ChargingSessionEditArgs args)
    {
        var saved = false;
        try
        {
            if (historyStore is { } store && session?.SelectedScope() is { } scope)
            {
                saved = store.UpdateChargingSessionMetadata(scope, args.SessionId,
                    new ChargingSessionMetadata(
                        LocationName: args.LocationName,
                        WallboxEnergyKwh: args.WallboxEnergyKwh,
                        WallboxCost: args.WallboxCost,
                        StoredCost: args.StoredCost,
                        CurrencySymbol: args.CurrencySymbol));
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("session-edit", exception);
        }

        args.Completion?.TrySetResult(saved);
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
            // Hidden and restored are both a HiddenTrip record; the flag says which.
            historyStore.Append(scope, HistoryKind.HiddenTrip, DateTimeOffset.UtcNow,
                JsonSerializer.Serialize(new { id = value.TripId, hidden = value.Hidden }));
        }
        catch (Exception exception)
        {
            StartupLog.Write("trip-visibility", exception);
        }
    }

    /// <summary>True when navigation must leave welcome onboarding for the signed-in shell:
    /// the welcome page is showing (not the post-sign-in setup pass), an account is
    /// connected, and no explicit sign-in attempt is in flight whose callback is pending.
    /// An explicit sign-in keeps its page; completing it lands on the shell by itself.</summary>
    internal static bool ShouldExitWelcomeOnboarding(
        bool onboardingActive, bool welcomePageShowing, bool setupPassShowing,
        bool signedIn, bool signInInProgress) =>
        onboardingActive && welcomePageShowing && !setupPassShowing && signedIn && !signInInProgress;

    private bool SignedInForOnboardingExit =>
        session?.SelectedScope() is not null
        || lastNowSnapshot?.IsSignedIn == true
        || settingsServices?.Accounts.Count > 0;

    private bool SignInInProgressForOnboardingExit =>
        onboardingFlow?.Flow.ConnectRequested == true
        || interactiveSignIn?.HasPending == true
        || volvoSignIn?.HasPending == true;

    /// <summary>Leaves welcome onboarding for the shell when a connected account makes the
    /// welcome/sign-in surface the wrong landing place, recording completion so the next
    /// launch composes the shell directly. Returns false when onboarding should stay: no
    /// account, the setup pass, or an in-flight explicit sign-in.</summary>
    internal bool ExitWelcomeOnboardingToSignedInShell()
    {
        if (!ShouldExitWelcomeOnboarding(
                onboardingActive, welcomePage is not null, setupPassPage is not null,
                SignedInForOnboardingExit, SignInInProgressForOnboardingExit))
        {
            return false;
        }

        try
        {
            preferences?.Set(PreferenceKeys.OnboardingComplete, true);
        }
        catch (Exception exception)
        {
            StartupLog.Write("onboarding-complete", exception);
        }

        onboardingAwaitingDiscovery = false;
        FinishOnboarding();
        if (surfaceTabs.Count == 0)
        {
            ComposePages();
        }

        return true;
    }

    /// <summary>Routes a destination-less activation to Now when an account is connected:
    /// exits welcome onboarding first (composing the shell selects Now), otherwise selects
    /// Now in the existing shell. Never enters onboarding or sign-in.</summary>
    internal void ShowSignedInShellForActivation()
    {
        if (DispatcherQueue is { } queue && !queue.HasThreadAccess)
        {
            queue.TryEnqueue(ShowSignedInShellForActivation);
            return;
        }

        if (ExitWelcomeOnboardingToSignedInShell())
        {
            return;
        }

        if (!onboardingActive)
        {
            SelectSurface(ViewSurface.Now);
        }
    }

    private void SelectSurface(ViewSurface surface)
    {
        // A surface request is an explicit destination: a connected reader still on
        // Welcome lands on the shell first, then on the requested surface, instead of
        // the request no-oping against the not-yet-composed tab bar.
        ExitWelcomeOnboardingToSignedInShell();
        if (surfaceTabs.TryGetValue(surface, out var item))
        {
            MainTabs.SelectedItem = item;
        }
    }

    /// <summary>Opens a surface from a shell activation such as a jump-list task.</summary>
    public void OpenSurface(ViewSurface surface) => DispatcherQueue.TryEnqueue(() => SelectSurface(surface));

    /// <summary>Opens a Log section or session from a protocol link.</summary>
    public void OpenLogDeepLink(Uri uri) =>
        DispatcherQueue.TryEnqueue(() => FindPage<LogPage>()?.OpenDeepLink(uri));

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
