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
    internal void ShowExpanded()
    {
        if (window is { } main)
        {
            panelController?.OpenExpanded();
            main.ShowExpanded();
            return;
        }

        recoveryWindow?.Activate();
    }

    private void HideExpandedSurface()
    {
        taskbarProgress?.Clear();
        window?.HideForPanel();
    }

    private static ShellRect DesktopWorkArea(DisplayArea display)
    {
        var workArea = display.WorkArea;
        var outerBounds = display.OuterBounds;
        return new ShellRect(
            outerBounds.X + workArea.X, outerBounds.Y + workArea.Y, workArea.Width, workArea.Height);
    }

    /// <summary>The app menu's Quit item and the tray Quit item share one shutdown path.</summary>
    internal void RequestQuit() => Quit();

    private void Quit()
    {
        Enqueue(() =>
        {
            StopRefreshSchedule();
            keepAwakeTimer?.Stop();
            keepAwakeTimer = null;
            keepAwake?.Dispose();
            keepAwake = null;
            taskbarProgress?.Clear();
            taskbarProgress?.Dispose();
            taskbarProgress = null;
            powerWatcher?.Dispose();
            powerWatcher = null;
            panelController?.Shutdown();
            compactPanel?.HidePanel();
            // The frame debounce may not have fired yet; write it now (never-throw, and the
            // previously saved frame stays valid if the write fails).
            window?.FlushPendingWindowFrame();
            window?.CloseForQuit();
            instanceLease?.Dispose();
            instanceLease = null;
            Application.Current.Exit();
        });
    }

    private void ShowRecoveryWindow()
    {
        if (window is not null || recoveryWindow is not null)
        {
            return;
        }

        try
        {
            var retry = new Button { Content = Localized("WelcomeRetryButton.Content", "Retry") };
            var quit = new Button { Content = Localized("QuitHisingen", "Quit Hisingen") };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            buttons.Children.Add(retry);
            buttons.Children.Add(quit);
            var content = new StackPanel { Padding = new Thickness(24), Spacing = 16 };
            content.Children.Add(new TextBlock
            {
                Text = Localized("RecoveryWindowMessage", "Hisingen could not open its window. Try again or quit the app."),
                TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(buttons);
            var fallback = new Window { Title = "Hisingen", Content = content };
            recoveryWindow = fallback;
            retry.Click += (_, _) =>
            {
                recoveryWindow = null;
                fallback.Close();
                CreateWindow();
            };
            quit.Click += (_, _) => Quit();
            fallback.Closed += (_, _) =>
            {
                if (ReferenceEquals(recoveryWindow, fallback))
                {
                    recoveryWindow = null;
                    Quit();
                }
            };
            fallback.Activate();
        }
        catch (Exception exception)
        {
            StartupLog.Write("recovery-window", exception);
        }
    }

    // Called on the UI thread by the hidden window when Windows suspends.
    private void OnSystemSuspend() => TryRun("suspend", () =>
    {
        schedule?.Suspend();
        lifecycle?.Suspend();
        SetDisplaySleeping(true);
        keepAwake?.Release();
    });

    // Called on the UI thread by the hidden window: system resume or a session unlock.
    private void OnSystemResume() => TryRun("resume", () =>
    {
        lifecycle?.Resume();
        schedule?.Resume();
        SetDisplaySleeping(powerWatcher?.DisplaySleeping == true);
        UpdateKeepAwake();
        plannerController?.VehicleStateDidUpdate();
        // Docking, lid and remote-session changes often happen while asleep or locked.
        OnDisplayChanged();
    });

    /// <summary>Monitors, scale or work area changed: nothing may stay off screen.</summary>
    private void OnDisplayChanged() => TryRun("display-changed", () =>
    {
        panelController?.OnDisplayChanged();
        window?.EnsureWindowOnScreen();
    });

    private void SetDisplaySleeping(bool sleeping)
    {
        panelController?.SetDisplaySleeping(sleeping);
        window?.Tray?.SetDisplaySleeping(sleeping);
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (currentInstance is { } current)
        {
            current.Activated -= OnAppActivated;
            currentInstance = null;
        }

        TryRun("instance-lock-dispose", () =>
        {
            instanceLease?.Dispose();
            instanceLease = null;
        });
        TryRun("schedule-dispose", StopRefreshSchedule);
        TryRun("keep-awake-dispose", () =>
        {
            keepAwakeTimer?.Stop();
            keepAwakeTimer = null;
            keepAwake?.Dispose();
            keepAwake = null;
        });
        TryRun("taskbar-progress-dispose", () =>
        {
            taskbarProgress?.Dispose();
            taskbarProgress = null;
        });
        TryRun("notifications-dispose", () => notifications?.Dispose());
        TryRun(Identifier("cli-host-stop", "CLI host stop"), () => cliCommandHost?.Dispose());
        cliCommandHost = null;
        TryRun(
            Identifier("protocol-dispose", "protocol dispose"),
            () => protocolRegistration?.Dispose());
        TryRun("animation-events-dispose", () =>
        {
            if (animationSettings is { } settings)
            {
                settings.AnimationsEnabledChanged -= OnAnimationsEnabledChanged;
                animationSettings = null;
            }
        });
        compactPanel?.HidePanel();
        panelController = null;
        shell = null;
    }

    private static async Task ObserveStartupRestoreAsync(Task restore, string stage)
    {
        try
        {
            await restore.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            StartupLog.Write(stage, exception);
        }
    }
}
