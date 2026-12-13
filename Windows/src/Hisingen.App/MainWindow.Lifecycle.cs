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
    /// <summary>Visible and not minimized: the reader can see the expanded window.</summary>
    internal bool IsOnScreen =>
        !quitting && AppWindow.IsVisible && expandedPresenter.State != OverlappedPresenterState.Minimized;

    /// <summary>The reader closed the window and it went to the tray.</summary>
    internal event Action? HiddenToTray;

    private bool expandedPresenterApplied;

    /// <summary>Shows the expanded window. The host drives shell state through the controller.</summary>
    /// <param name="activate">False shows it without taking focus from the reader's current app.</param>
    public void ShowExpanded(bool activate = true)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                // A taskbar re-activation of an already-visible but stranded window fires no
                // visibility change, so clamp here as well as in RestoreExpanded.
                EnsureWindowOnScreen();
                // Applied once: setting the presenter again can drop the maximized state.
                if (!expandedPresenterApplied)
                {
                    AppWindow.SetPresenter(expandedPresenter);
                    expandedPresenterApplied = true;
                }

                AppWindow.IsShownInSwitchers = true;
                RestoreExpanded(activate);
                FindPage<NowPage>()?.SetAmbientMotionAllowed(true);
                // A rebuild deferred while the window was hidden runs now that Car can be seen.
                FindPage<CarPage>()?.SetWindowShown(true);
                UpdateTrayStatus();
            }
            catch (Exception exception)
            {
                StartupLog.Write("panel-expanded", exception);
            }
        });
    }

    /// <summary>Hides the expanded window when the transient panel takes over.</summary>
    internal void HideForPanel()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                if (quitting || Content is null)
                {
                    return;
                }

                FindPage<NowPage>()?.SetAmbientMotionAllowed(false);
                FindPage<CarPage>()?.SetWindowShown(false);
                AppWindow.Hide();
                UpdateTrayStatus();
            }
            catch (NullReferenceException)
            {
                // The native window was already released. That is a no-op, but note it once so a
                // genuine regression is still visible instead of filling the log on every hide.
                if (!panelHideAfterCloseNoted)
                {
                    panelHideAfterCloseNoted = true;
                    StartupLog.Write("panel-hide-after-close",
                        new InvalidOperationException("The expanded window was already closed."));
                }
            }
            catch (Exception exception)
            {
                StartupLog.Write("panel-hide", exception);
            }
        });
    }

    internal void CloseForQuit()
    {
        quitting = true;
        Close();
    }

    /// <summary>Synchronously writes any frame still waiting on the debounce. Never throws:
    /// a failed write leaves the previously saved frame as the fallback.</summary>
    internal void FlushPendingWindowFrame() => FlushPendingFrame();

    private void RestoreExpanded(bool activate)
    {
        EnsureWindowOnScreen();
        EnsureSessionEndHook();
        if (!activate)
        {
            AppWindow.Show(false);
            return;
        }

        if (expandedPresenter.State == OverlappedPresenterState.Minimized)
        {
            expandedPresenter.Restore();
            // Restoring can land on the stranded frame EnsureWindowOnScreen just skipped
            // (it leaves minimized/maximized windows alone), so clamp again after it.
            EnsureWindowOnScreen();
        }

        AppWindow.Show();
        if (maximizeOnFirstShow)
        {
            maximizeOnFirstShow = false;
            expandedPresenter.Maximize();
        }

        Activate();
        SetForegroundWindow(WindowNative.GetWindowHandle(this));
    }

    /// <summary>Close-to-tray applies only to a reader closing the window: an explicit quit
    /// and a Windows session end (shutdown or logoff) both let the close proceed.</summary>
    internal static bool ShouldHideToTrayOnClosing(bool quitting, bool sessionEnding, bool trayRegistered) =>
        !quitting && !sessionEnding && trayRegistered;

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!ShouldHideToTrayOnClosing(quitting, sessionEnding, trayIcon?.IsRegistered == true))
        {
            return;
        }

        args.Cancel = true;
        TaskbarProgress?.Clear();
        HideForPanel();
        HiddenToTray?.Invoke();
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetForegroundWindow(nint window);
}
