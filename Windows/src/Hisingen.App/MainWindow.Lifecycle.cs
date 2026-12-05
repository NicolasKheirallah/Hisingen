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
    /// <summary>Shows the expanded window. The host drives shell state through the controller.</summary>
    public void ShowExpanded()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                AppWindow.SetPresenter(expandedPresenter);
                AppWindow.IsShownInSwitchers = true;
                RestoreExpanded();
                FindPage<NowPage>()?.SetAmbientMotionAllowed(true);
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

    private void RestoreExpanded()
    {
        if (expandedPresenter.State == OverlappedPresenterState.Minimized)
        {
            expandedPresenter.Restore();
        }

        Activate();
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (quitting || trayIcon?.IsRegistered != true)
        {
            return;
        }

        args.Cancel = true;
        TaskbarProgress?.Clear();
        HideForPanel();
    }
}
