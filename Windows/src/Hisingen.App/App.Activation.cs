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
    /// <summary>
    /// Returns false when this launch belongs to the running instance. Runs before any store is
    /// opened. The launch arguments travel with the redirect, so the running instance can run a CLI
    /// command; a CLI launch waits for that instance's reply and returns its exit code.
    /// </summary>
    private async Task<bool> RegisterSingleInstanceAsync(bool cliRequested)
    {
        dispatcher = DispatcherQueue.GetForCurrentThread();
        var current = AppInstance.GetCurrent();
        currentInstance = current;
        current.Activated += OnAppActivated;
        try
        {
            var instance = AppInstance.FindOrRegisterForKey(InstanceKey);
            if (instance.IsCurrent)
            {
                return true;
            }

            // This launch is a second instance. It must not open stores, so it either hands off or exits.
            var listener = cliRequested ? CliReplyListener.TryCreate() : null;
            if (cliRequested && listener is null)
            {
                Console.Error.WriteLine(Localized(
                    "CliReplyChannelUnavailable",
                    "The running app could not be given a private reply channel. Nothing was sent."));
                ProcessExitCode = (int)CliEntryPoint.ExitCode.NotSent;
                return EndSecondLaunch(current);
            }

            if (listener is not null)
            {
                var command = Environment.GetCommandLineArgs().Skip(1).ToArray();
                using var handoffTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                if (!await CliCommandSender.SendAsync(
                    listener.PipeName, command, TimeSpan.FromSeconds(5), handoffTimeout.Token))
                {
                    listener.Dispose();
                    ProcessExitCode = (int)CliEntryPoint.ExitCode.NotSent;
                    await Console.Error.WriteLineAsync(
                        Localized("CliHandoffUnavailable",
                            "The running Hisingen app did not accept the command. Nothing was sent."));
                    return EndSecondLaunch(current);
                }

                ProcessExitCode = await AwaitForwardedReplyAsync(listener);
                listener.Dispose();
                return EndSecondLaunch(current);
            }

            try
            {
                await instance.RedirectActivationToAsync(current.GetActivatedEventArgs());
            }
            catch (Exception exception)
            {
                // The running instance may not have received this launch; do not open stores here.
                StartupLog.Write("activation-redirect", exception);
                listener?.Dispose();
                ProcessExitCode = cliRequested ? (int)CliEntryPoint.ExitCode.NotSent : 0;
                return EndSecondLaunch(current);
            }

            return EndSecondLaunch(current);
        }
        catch (Exception exception)
        {
            StartupLog.Write("activation", exception);
            startupReady.TrySetResult(false);
            current.Activated -= OnAppActivated;
            currentInstance = null;
            ProcessExitCode = (int)CliEntryPoint.ExitCode.Failure;
            if (cliRequested)
            {
                await Console.Error.WriteLineAsync(
                    Localized("CliLaunchRegistrationFailed",
                        "The app could not register this launch. The outcome of the command is unknown."));
                ProcessExitCode = (int)CliEntryPoint.ExitCode.UnknownOutcome;
                Exit();
            }
            else
            {
                ShowRecoveryWindow();
            }

            return false;
        }
    }

    /// <summary>Detaches this launch from the instance it handed off to and ends it. Always false.</summary>
    private bool EndSecondLaunch(AppInstance current)
    {
        current.Activated -= OnAppActivated;
        currentInstance = null;
        Exit();
        return false;
    }

    private void OnAppActivated(object? sender, AppActivationArguments activation)
    {
        if (activation.Kind == ExtendedActivationKind.Protocol)
        {
            if (TryProtocolUri(activation, out var callback))
            {
                Enqueue(() => _ = HandleProtocolActivationAsync(callback));
            }
            else
            {
                Enqueue(ShowProtocolActivationFailure);
            }

            return;
        }

        if (activation.Kind != ExtendedActivationKind.Launch)
        {
            return;
        }

        // A forwarded CLI launch carries its arguments in the launch data; it never shows the window.
        if (activation.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch)
        {
            var raw = CliArgumentLine.Split(launch.Arguments);
            // Jump-list tasks arrive as navigation tokens, never as vehicle commands.
            var jumpToken = raw.FirstOrDefault(token => JumpListTokens.TryParseToken(token, out _));
            if (jumpToken is not null)
            {
                Enqueue(() => _ = HandleJumpActivationAsync(jumpToken));
                return;
            }
        }

        Enqueue(ShowExpanded);
    }

    private async Task HandleJumpActivationAsync(string token)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            if (!await startupReady.Task.WaitAsync(timeout.Token))
            {
                ShowExpanded();
                return;
            }
        }
        catch (OperationCanceledException)
        {
            ShowExpanded();
            return;
        }

        TryHandleJumpActivation(token);
    }

    private void OnNotificationActivated(ActivationRequest request) =>
        Enqueue(() => _ = RouteNotificationActivationAsync(request));

    private async Task RouteNotificationActivationAsync(ActivationRequest request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        bool ready;
        try
        {
            ready = await startupReady.Task.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            ready = false;
        }

        if (!ready)
        {
            ShowRecoveryWindow();
            return;
        }

        ShowExpanded();
        if (request.Confirmed
            && ViewNavigation.TryParseDeepLink(request.DeepLink, out var surface, out _))
        {
            window?.OpenSurface(surface);
            return;
        }

        window?.OpenSurface(ViewSurface.Now);
        window?.ShowFailureNotice(
            Identifier("notification-activation", "notification activation"), Localized(
            "NotificationActivationFallback",
            "This notification could not be opened at its destination. Hisingen opened Now instead."));
    }

    private static bool TryProtocolUri(AppActivationArguments activation, out Uri callback)
    {
        callback = null!;
        return activation.Data is Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs protocol
            && protocol.Uri is { } candidate
            && PackagedProtocolActivation.TryParseCallback(new Uri(candidate.AbsoluteUri, UriKind.Absolute),
                out var parsed)
            && parsed is not null
            && (callback = parsed) is not null;
    }

    private async Task HandleProtocolActivationAsync(Uri callback)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        bool ready;
        try
        {
            ready = await startupReady.Task.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            ready = false;
        }

        if (!ready)
        {
            ShowProtocolActivationFailure();
            return;
        }

        if (!OAuthProtocolRegistration.HasPackagedIdentity()
            || protocolRegistration?.IsRegistered != true
            || !PackagedProtocolActivation.TryParseCallback(callback, out var accepted)
            || accepted is null)
        {
            ShowProtocolActivationFailure();
            return;
        }

        try
        {
            ShowExpanded();
            if (window is not null && await window.HandleProtocolActivationAsync(accepted))
            {
                return;
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write(
                Identifier("protocol-activation", "protocol activation"), exception);
        }

        ShowProtocolActivationFailure();
    }

    private void ShowProtocolActivationFailure()
    {
        ShowExpanded();
        window?.ShowFailureNotice(
            Identifier("protocol-activation", "protocol activation"), Localized(
            "ProtocolActivationUnavailable",
            "That sign-in link could not be used because no matching sign-in is waiting. Open sign-in in Hisingen and try again."));
    }

    /// <summary>
    /// Handles a jump-list navigation token. A car is addressed by its index in the current fleet,
    /// never by provider, account or VIN, so shell storage cannot leak vehicle identity.
    /// </summary>
    private bool TryHandleJumpActivation(string? token)
    {
        if (!JumpListTokens.TryParseToken(token, out var jump))
        {
            return false;
        }

        Enqueue(() =>
        {
            switch (jump.Action)
            {
                case JumpListTokens.JumpAction.Refresh:
                    OnRefreshRequested();
                    break;
                case JumpListTokens.JumpAction.Plan:
                    ShowExpanded();
                    window?.OpenSurface(ViewSurface.Plan);
                    break;
                case JumpListTokens.JumpAction.SwitchCar:
                    var vehicles = providers?.Fleet.VisibleVehicles;
                    if (vehicles is { } cars && jump.CarIndex is >= 0 && jump.CarIndex < cars.Count)
                    {
                        ShowExpanded();
                        SwitchCar(CarId(cars[jump.CarIndex]));
                    }

                    break;
            }
        });

        return true;
    }

    private void RefreshJumpList()
    {
        var vehicles = providers?.Fleet.VisibleVehicles ?? [];
        var tasks = new List<JumpListService.JumpListTask>
        {
            new(Localized("Settings.Hotkeys.Action.Refresh", "Refresh"), JumpListTokens.RefreshToken),
            new(Localized("Settings.Hotkeys.Action.Plan", "Plan"), JumpListTokens.PlanToken)
        };
        for (var index = 0; index < vehicles.Count && index < 10; index++)
        {
            var vehicle = vehicles[index];
            tasks.Add(new JumpListService.JumpListTask(
                VehicleDisplayName(vehicle, forJumpList: true), JumpListTokens.CarToken(index)));
        }

        JumpListService.Refresh(tasks);
    }
}
