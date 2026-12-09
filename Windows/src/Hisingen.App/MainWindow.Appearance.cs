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
using Windows.Storage;
using Windows.System;
using WinRT.Interop;

namespace Hisingen.App;

public sealed partial class MainWindow
{
    private void ApplyAppearancePreference()
    {
        if (appearance is { } service && preferences is { } store)
        {
            service.RequestedAppearance =
                ThemeSelectionMap.Appearance(store.Get(PreferenceKeys.AppearanceMode));
        }
    }

    private TripHistoryScope? themedVehicle;

    private void ApplyTheme(AppearanceSnapshot? snapshot = null)
    {
        var appearanceSnapshot = snapshot ?? appearance?.Current
            ?? new AppearanceSnapshot(ThemeService.IsSystemDark(), AppearanceService.IsSystemHighContrast());
        themedVehicle = session?.SelectedScope();
        var tokens = VehicleThemeTokens(themedVehicle);
        ThemeService.ApplyAll(tokens, appearanceSnapshot, themeBrushes);

        // Pages resolve ThemeResource keys through the application. Keep one dictionary so a
        // system appearance change updates its brushes in place instead of stacking merged
        // dictionaries. High contrast leaves the theme at Default so the system dictionary wins.
        if (!appBrushesRegistered)
        {
            Application.Current.Resources.MergedDictionaries.Add(themeBrushes);
            appBrushesRegistered = true;
        }

        // The requested theme switches the theme dictionaries and the lightweight control keys
        // under the root, and carries the Mica backdrop with it.
        RootPanel.RequestedTheme = appearanceSnapshot.HighContrast
            ? ElementTheme.Default
            : appearanceSnapshot.Dark ? ElementTheme.Dark : ElementTheme.Light;

        // Drop the material under High Contrast or battery saver; the flat canvas carries the
        // Hisingen content and the system draws the window chrome either way.
        SystemBackdrop = BackdropPolicy.UseSolid(
            appearanceSnapshot.HighContrast, appearanceSnapshot.BatterySaver)
            ? null
            : MainMica;

        // The header sits on the same flat canvas as the pages.
        HeaderRoot.Background = themeBrushes.TryGetValue(ThemeService.CanvasKey, out var canvas)
            && canvas is Brush canvasBrush
                ? canvasBrush
                : new SolidColorBrush(Colors.Transparent);

        ApplyCaptionColours(appearanceSnapshot);
    }

    private ThemeTokens VehicleThemeTokens(TripHistoryScope? scope)
    {
        if (preferences is not { } store)
        {
            return ThemeSelectionMap.TokensFor(ThemeSelection.ForShipped(ThemeId.Hisingen));
        }

        ThemeTokens? Tokens(string? id)
        {
            var selection = ThemeCatalog.ResolveSelection(id);
            if (selection is not { } choice)
            {
                return null;
            }

            if (choice.CustomId is { } customId)
            {
                return new ThemeDefinitionStore(store).Find(customId) is { } definition
                    ? ThemeSelectionMap.TokensFor(choice, definition) : null;
            }

            return ThemeSelectionMap.TokensFor(choice);
        }

        // Per-car, then the car's brand, then the global theme. A car with no saved choice uses
        // its brand default; a brand with no saved choice falls through to the app theme.
        var perVehicle = scope is null ? null : Tokens(VehiclePreferenceStore.Theme(store, scope.Vin));
        var perBrand = scope is null ? null : Tokens(VehiclePreferenceStore.BrandTheme(store, scope.Provider));
        return perVehicle ?? perBrand ?? Tokens(store.Get(PreferenceKeys.AppTheme))
            ?? ThemeSelectionMap.TokensFor(ThemeSelection.ForShipped(ThemeId.Hisingen));
    }

    private void ConfigureTitleBar()
    {
        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(HeaderRoot);
            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
            }

            HeaderRoot.SizeChanged += (_, _) => UpdateTitleBarLayout();
            MainTabs.SizeChanged += (_, _) => UpdateTitleBarLayout();
            SettingsButton.SizeChanged += (_, _) => UpdateTitleBarLayout();
            RefreshButton.SizeChanged += (_, _) => UpdateTitleBarLayout();
            RootPanel.Loaded += (_, _) =>
            {
                if (Content.XamlRoot is { } root)
                {
                    root.Changed += (_, _) => UpdateTitleBarLayout();
                }

                UpdateTitleBarLayout();
            };
        }
        catch (Exception exception)
        {
            StartupLog.Write("title-bar", exception);
        }
    }

    /// <summary>
    /// Keeps the caption buttons clear of the gear and carves the tabs and the gear out of the
    /// drag region so they stay clickable. Rectangles are physical pixels in client space.
    /// </summary>
    private void UpdateTitleBarLayout()
    {
        try
        {
            if (Content?.XamlRoot is not { } root)
            {
                return;
            }

            var scale = root.RasterizationScale;
            if (!double.IsFinite(scale) || scale <= 0)
            {
                return;
            }

            var inset = AppWindowTitleBar.IsCustomizationSupported()
                ? AppWindow.TitleBar.RightInset / scale
                : 0;
            // Some window states report a negative right inset. GridLength rejects anything
            // below zero, so clamp the non-client reservation before it reaches the column.
            if (!double.IsFinite(inset) || inset < 0)
            {
                inset = 0;
            }

            // The wordmark lines up with the page's gutter, which grows on a large window.
            var gutter = 32d * Views.PageCanvas.ScaleFor(HeaderRoot.ActualWidth);
            if (!double.IsFinite(gutter) || gutter < 0)
            {
                return;
            }
            if (Math.Abs(CaptionInsetColumn.Width.Value - inset) > 0.5
                || Math.Abs(HeaderRoot.Padding.Left - gutter) > 0.5)
            {
                CaptionInsetColumn.Width = new GridLength(inset);
                HeaderRoot.Padding = new Thickness(gutter, 0, 0, 0);
                // The header buttons move with the inset without changing size, so lay out now
                // or their passthrough regions would be read from the old positions.
                HeaderRoot.UpdateLayout();
            }

            Wordmark.Visibility = HeaderRoot.ActualWidth > 0 && HeaderRoot.ActualWidth < WordmarkMinimumWidthDip
                ? Visibility.Collapsed
                : Visibility.Visible;

            if (!AppWindowTitleBar.IsCustomizationSupported())
            {
                return;
            }

            var regions = new List<RectInt32>();
            foreach (var element in new FrameworkElement[] { MainTabs, RefreshButton, SettingsButton })
            {
                if (element.Visibility != Visibility.Visible
                    || !double.IsFinite(element.ActualWidth) || element.ActualWidth <= 0
                    || !double.IsFinite(element.ActualHeight) || element.ActualHeight <= 0
                    || !double.IsFinite(scale) || scale <= 0)
                {
                    continue;
                }

                var bounds = element.TransformToVisual(null)
                    .TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
                if (!double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y)
                    || !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height)
                    || bounds.Width <= 0 || bounds.Height <= 0)
                {
                    continue;
                }

                regions.Add(new RectInt32(
                    (int)Math.Floor(bounds.X * scale),
                    (int)Math.Floor(bounds.Y * scale),
                    (int)Math.Ceiling(bounds.Width * scale),
                    (int)Math.Ceiling(bounds.Height * scale)));
            }

            var source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            if (regions.Count == 0)
            {
                source.ClearRegionRects(NonClientRegionKind.Passthrough);
            }
            else
            {
                source.SetRegionRects(NonClientRegionKind.Passthrough, regions.ToArray());
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("title-bar-layout", exception);
        }
    }

    /// <summary>Caption buttons follow the palette; high contrast hands them back to the system.</summary>
    private void ApplyCaptionColours(AppearanceSnapshot snapshot)
    {
        try
        {
            if (!AppWindowTitleBar.IsCustomizationSupported())
            {
                return;
            }

            var bar = AppWindow.TitleBar;
            if (snapshot.HighContrast
                || !TryColour(ThemeService.InkKey, out var ink)
                || !TryColour(ThemeService.MutedKey, out var muted)
                || !TryColour(ThemeService.StudioKey, out var studio)
                || !TryColour(ThemeService.HairlineKey, out var hairline))
            {
                bar.ButtonBackgroundColor = null;
                bar.ButtonInactiveBackgroundColor = null;
                bar.ButtonForegroundColor = null;
                bar.ButtonInactiveForegroundColor = null;
                bar.ButtonHoverBackgroundColor = null;
                bar.ButtonHoverForegroundColor = null;
                bar.ButtonPressedBackgroundColor = null;
                bar.ButtonPressedForegroundColor = null;
                return;
            }

            bar.ButtonBackgroundColor = Colors.Transparent;
            bar.ButtonInactiveBackgroundColor = Colors.Transparent;
            bar.ButtonForegroundColor = ink;
            bar.ButtonInactiveForegroundColor = muted;
            bar.ButtonHoverBackgroundColor = studio;
            bar.ButtonHoverForegroundColor = ink;
            bar.ButtonPressedBackgroundColor = hairline;
            bar.ButtonPressedForegroundColor = ink;
        }
        catch (Exception exception)
        {
            StartupLog.Write("caption-colours", exception);
        }
    }

    private bool TryColour(string key, out Windows.UI.Color colour)
    {
        if (themeBrushes.TryGetValue(key, out var value) && value is SolidColorBrush brush)
        {
            colour = brush.Color;
            return true;
        }

        colour = default;
        return false;
    }

    /// <summary>Names and tooltips that live in resources but not on a XAML x:Uid.</summary>
    private void LocalizeShell()
    {
        var settingsName = Localized("Tab.Settings.Header", BuiltInTabs.Title(BuiltInTab.Settings));
        AutomationProperties.SetName(SettingsButton, settingsName);
        ToolTipService.SetToolTip(SettingsButton, settingsName);
        AutomationProperties.SetName(
            CommandNotice, Localized("CommandNotice.Name", "Command result"));
    }

    private void SubscribeAppearanceChanges()
    {
        try
        {
            var service = new AppearanceService();
            service.AppearanceChanged += OnAppearanceChanged;
            service.AttachWindow(this);
            appearance = service;
            ApplyAppearancePreference();
        }
        catch (Exception exception)
        {
            StartupLog.Write("appearance-subscribe", exception);
        }
    }

    private void OnAppearanceChanged(object? sender, AppearanceSnapshot snapshot)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                ApplyTheme(snapshot);
            }
            catch (Exception exception)
            {
                StartupLog.Write("appearance-change", exception);
            }
        });
    }

    /// <summary>Sizes the expanded window from the monitor it will open on, before it is shown.</summary>
    private void ApplyInitialSizeFromMonitor()
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            var monitor = MonitorFromWindow(hwnd, 2);
            var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (monitor == 0 || !GetMonitorInfo(monitor, ref info))
            {
                return;
            }

            ApplyInitialSize(
                new ShellRect(
                    info.Work.Left,
                    info.Work.Top,
                    info.Work.Right - info.Work.Left,
                    info.Work.Bottom - info.Work.Top),
                TrayIcon.GetWindowDpi(hwnd),
                SavedMainWindowFrame());
        }
        catch (Exception exception)
        {
            StartupLog.Write("window-size", exception);
        }
    }

    /// <summary>Opens at the instrument size, centred and clamped to the monitor's work area.
    /// A saved frame is honoured when it still fits and stays readable.</summary>
    internal void ApplyInitialSize(ShellRect workArea, int dpi, ShellRect? saved = null)
    {
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            return;
        }

        var bounds = ShellViewModel.ResolveInitialBounds(workArea, dpi, saved, ShellWindowPreset.Standard);

        try
        {
            AppWindow.MoveAndResize(new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        }
        catch (Exception exception)
        {
            StartupLog.Write("window-size", exception);
        }
    }

    private const string MainWindowFrameKey = "main_window_frame_v1";

    private ShellRect? SavedMainWindowFrame()
    {
        var text = preferences?.Get(PreferenceKeys.MainWindowFrame);
        if (string.IsNullOrWhiteSpace(text)
            && OAuthProtocolRegistration.HasPackagedIdentity())
        {
            // Migrate the packaged-only ApplicationData value once; unpackaged builds never
            // touch it, so they cannot turn a missing package identity into a startup warning.
            text = ReadPackagedMainWindowFrame();
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var parts = text.Split(',');
        if (parts.Length == 4
            && int.TryParse(parts[0], out var x)
            && int.TryParse(parts[1], out var y)
            && int.TryParse(parts[2], out var width)
            && int.TryParse(parts[3], out var height)
            && width > 0 && height > 0)
        {
            return new ShellRect(x, y, width, height);
        }

        return null;
    }

    private static string? ReadPackagedMainWindowFrame()
    {
        try
        {
            return ApplicationData.Current.LocalSettings.Values[MainWindowFrameKey] as string;
        }
        catch (Exception exception)
        {
            StartupLog.Write("window-frame-read", exception);
            return null;
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidPositionChange && !args.DidSizeChange)
        {
            return;
        }

        try
        {
            var position = sender.Position;
            var size = sender.Size;
            if (size.Width <= 0 || size.Height <= 0)
            {
                return;
            }

            SaveMainWindowFrame($"{position.X},{position.Y},{size.Width},{size.Height}");
        }
        catch (Exception exception)
        {
            StartupLog.Write("window-frame-save", exception);
        }
    }

    private void SaveMainWindowFrame(string text)
    {
        if (preferences is { } store)
        {
            store.Set(PreferenceKeys.MainWindowFrame, text);
            return;
        }

        try
        {
            ApplicationData.Current.LocalSettings.Values[MainWindowFrameKey] = text;
        }
        catch (Exception exception)
        {
            StartupLog.Write("window-frame-save", exception);
        }
    }
}
